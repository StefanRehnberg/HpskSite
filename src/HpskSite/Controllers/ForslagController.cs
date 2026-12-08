using HpskSite.Models;
using HpskSite.Services;
using HpskSite.Services.Chat;
using HpskSite.Services.Hosting;
using HpskSite.Services.SitePages;
using HpskSite.Services.Suggestions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Controllers
{
    /// <summary>
    /// <c>/forslag</c>: Förslagslistan — medlemmar föreslår funktioner för pistol.nu, andra röstar (en siffra) och diskuterar. Routad controller utan Umbraco-nod (som /pqt och /klubbchatt).
    ///
    /// <para><b>Vem får vad (Stefan 2026-12-08):</b> bara inloggade medlemmar som fyllt 18 ser sidan och allt innehåll. En utloggad skickas till inloggningen och ser ingenting om funktionen;
    /// en inloggad under 18 (eller med en ålder som inte går att fastställa) får en kort förklaring. Sajtadministratören (<see cref="AdminAuthorizationService.IsCurrentUserAdminAsync"/>) är ensam om
    /// status, sammanslagning och att dölja och ser alltid vem som är författare och vilka som röstat. Klubbens administratörer och styrelser har ingen del i det.</para>
    ///
    /// <para><b>Ordningen i varje POST:</b> inloggad FÖRST (authn före authz, ingen räknare och ingen databas för en anonym), sedan ålder och brytare, sedan räknare per medlem, sedan skrivningen med
    /// villkoren i SAMMA SQL-sats (<see cref="SuggestionStore"/>). Ingen brytare: funktionen är live så fort den deployas (Stefan 2026-12-08).
    /// Ingen IP lagras. Texten visas som text (kodad): en länk blir aldrig klickbar.</para>
    /// </summary>
    [Route("forslag")]
    public class ForslagController : Controller
    {
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly IMemberManager _members;
        private readonly IMemberService _memberService;
        private readonly IScopeProvider _scopes;
        private readonly RateCounterService _rate;
        private readonly AdminAuthorizationService _auth;
        private readonly SuggestionAlerts _alerts;

        public ForslagController(IUmbracoContextAccessor umbracoContextAccessor, IMemberManager members, IMemberService memberService, IScopeProvider scopes,
            RateCounterService rate, AdminAuthorizationService auth, SuggestionAlerts alerts)
        {
            _umbracoContextAccessor = umbracoContextAccessor;
            _members = members;
            _memberService = memberService;
            _scopes = scopes;
            _rate = rate;
            _auth = auth;
            _alerts = alerts;
        }

        private sealed record Me(int Id, string Name, SuggestionRules.Access Access);

        private IActionResult Fail(string message, string? code = null) => Json(new { success = false, message, code });

        private bool Throttled(string key, int limit, TimeSpan window) => _rate.Increment(key, window) > limit;

        /// <summary>Den inloggade medlemmen och hens åldersläge, eller null (anonym). Ingen databas för en anonym.</summary>
        private async Task<Me?> CurrentAsync()
        {
            var cur = await _members.GetCurrentMemberAsync();
            if (cur?.Email == null) return null;
            var member = _memberService.GetByEmail(cur.Email);
            if (member == null) return null;
            bool attested;
            using (var scope = _scopes.CreateScope(autoComplete: true))
                attested = ChatStore.AttestedIn(scope.Database, new[] { member.Id }).Contains(member.Id);
            var age = ChatAge.Evaluate(member.GetValue("personNumber")?.ToString(), DateOnly.FromDateTime(DateTime.Now), attested);
            return new Me(member.Id, member.Name ?? "", SuggestionRules.AccessFor(age.Status));
        }

        /// <summary>Alla POST går hit först. Ger en medlem som får använda sidan, eller ett färdigt felsvar.</summary>
        private async Task<(Me? Me, bool Admin, IActionResult? Error)> WriterAsync(bool adminOnly = false)
        {
            var me = await CurrentAsync();
            if (me == null) return (null, false, Fail("Logga in.", "login"));
            if (me.Access != SuggestionRules.Access.Allowed) return (null, false, Fail("Förslagslistan är för medlemmar som fyllt 18.", "age"));
            var admin = await _auth.IsCurrentUserAdminAsync();
            if (adminOnly && !SuggestionRules.CanSetStatus(admin)) return (null, false, Fail("Bara administratören kan göra det.", "denied"));
            return (me, admin, null);
        }

        // ── Sidorna ───────────────────────────────────────────────────────────
        private bool TryRoot(out Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent? root)
        {
            root = null;
            if (!_umbracoContextAccessor.TryGetUmbracoContext(out var ctx) || ctx.Content == null) return false;
            root = ctx.Content.GetAtRoot().FirstOrDefault();
            return root != null;
        }

        private IActionResult Login(string returnPath) => Redirect($"/login-register/?tab=login&returnUrl={Uri.EscapeDataString(returnPath)}");

        [HttpGet("")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18 (annars inloggning eller en förklaring); allt innehåll prövas per anrop")]
        public async Task<IActionResult> Index(string? status, string? q, string? sort, int page = 1, bool mine = false)
        {
            if (!TryRoot(out var root)) return StatusCode(500, "Umbraco-kontext saknas.");
            var me = await CurrentAsync();
            var query = "/forslag" + Request.QueryString.Value;
            if (me == null) return Login(query);
            var admin = await _auth.IsCurrentUserAdminAsync();
            if (me.Access != SuggestionRules.Access.Allowed)
            {
                ViewData["Locked"] = new SuggestionLockedModel { Minor = me.Access == SuggestionRules.Access.Minor };
                return View("ForslagLocked", root);
            }

            var tokens = SuggestionRules.Tokenize(q);
            var byVotes = !string.Equals(sort, "new", StringComparison.Ordinal);
            page = Math.Max(1, page);
            using var scope = _scopes.CreateScope(autoComplete: true);
            var (rows, total) = SuggestionStore.List(scope.Database, me.Id, admin, status, tokens, byVotes, mine, (page - 1) * SuggestionRules.PageSize, SuggestionRules.PageSize);
            ViewData["Forslag"] = new SuggestionListModel
            {
                Cards = BuildCards(rows, me, admin),
                Total = total,
                TotalVisible = SuggestionStore.CountVisible(scope.Database, admin),
                Page = page,
                PageCount = Math.Max(1, (int)Math.Ceiling(total / (double)SuggestionRules.PageSize)),
                Status = SuggestionRules.IsStatus(status) ? status : null,
                Query = q ?? "",
                Sort = byVotes ? "top" : "new",
                OnlyMine = mine,
                Admin = admin,
                Unread = SuggestionStore.UnreadCount(scope.Database, me.Id),
            };
            return View("Forslag", root);
        }

        [HttpGet("{id:int}")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; ett dolt förslag finns bara för administratören (404 annars); id:t prövas i SQL-satsen")]
        public async Task<IActionResult> Detail(int id)
        {
            if (!TryRoot(out var root)) return StatusCode(500, "Umbraco-kontext saknas.");
            var me = await CurrentAsync();
            if (me == null) return Login("/forslag/" + id);
            var admin = await _auth.IsCurrentUserAdminAsync();
            if (me.Access != SuggestionRules.Access.Allowed)
            {
                ViewData["Locked"] = new SuggestionLockedModel { Minor = me.Access == SuggestionRules.Access.Minor };
                return View("ForslagLocked", root);
            }

            var now = DateTime.Now;
            using var scope = _scopes.CreateScope();
            var row = SuggestionStore.Get(scope.Database, id, me.Id, admin);
            if (row == null) return NotFound();
            if (row.MergedIntoId is int target && !admin) return Redirect("/forslag/" + target);
            if (row.HasUnread == 1) SuggestionStore.MarkRead(scope.Database, me.Id, id, now);
            scope.Complete();

            using var read = _scopes.CreateScope(autoComplete: true);
            var card = BuildCards(new List<SuggestionRow> { row }, me, admin).First();
            var events = SuggestionStore.Events(read.Database, id, admin).Select(e => EventModel(e, row)).ToList();
            var voterNames = new List<string>();
            var gone = 0;
            var targets = new List<(int, string)>();
            if (admin)
            {
                var ids = SuggestionStore.Voters(read.Database, id).Select(v => v.MemberId).ToList();
                var names = NamesOf(ids);
                foreach (var v in ids) { if (names.TryGetValue(v, out var n)) voterNames.Add(n); else gone++; }
                voterNames.Sort(StringComparer.CurrentCultureIgnoreCase);
                targets = SuggestionStore.MergeCandidates(read.Database, id);
            }
            ViewData["ForslagDetail"] = new SuggestionDetailModel
            {
                Card = card,
                Events = events,
                Comments = BuildComments(read.Database, row, me, admin),
                Admin = admin,
                CanReport = !card.IsMine && row.HiddenDate == null,
                VoterNames = voterNames,
                GoneVoters = gone,
                MergeTargets = targets,
            };
            return View("ForslagDetail", root);
        }

        /// <summary>Kommentarsdelen som HTML, som sidan byter in efter varje åtgärd.</summary>
        [HttpGet("{id:int}/kommentarer")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; id:t prövas i SQL-satsen; ett dolt förslag finns bara för administratören")]
        public async Task<IActionResult> Comments(int id)
        {
            var me = await CurrentAsync();
            if (me == null || me.Access != SuggestionRules.Access.Allowed) return NotFound();
            var admin = await _auth.IsCurrentUserAdminAsync();
            using var scope = _scopes.CreateScope(autoComplete: true);
            var row = SuggestionStore.Get(scope.Database, id, me.Id, admin);
            if (row == null) return NotFound();
            return PartialView("~/Views/Partials/_ForslagComments.cshtml", BuildComments(scope.Database, row, me, admin));
        }

        /// <summary>Menyns prick: bara för den som får använda sidan. Ger {show, unread}; en anonym eller minderårig får show=false utan att något avslöjas.</summary>
        [HttpGet("nav")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18 (annars show=false); returnerar bara antalet olästa för medlemmen själv")]
        public async Task<IActionResult> Nav()
        {
            Response.Headers["Cache-Control"] = "no-store";
            var me = await CurrentAsync();
            if (me == null || me.Access != SuggestionRules.Access.Allowed) return Json(new { show = false, unread = 0 });
            using var scope = _scopes.CreateScope(autoComplete: true);
            return Json(new { show = true, unread = SuggestionStore.UnreadCount(scope.Database, me.Id) });
        }

        /// <summary>"Finns det redan?": liknande förslag medan man skriver rubriken. Bara inloggade som får använda sidan; räknare per medlem.</summary>
        [HttpGet("finns-redan")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; räknare per medlem; minst 3 tecken; LIKE-tecken escapade; dolda och sammanslagna förslag ingår aldrig")]
        public async Task<IActionResult> Similar(string? q)
        {
            Response.Headers["Cache-Control"] = "no-store";
            var me = await CurrentAsync();
            if (me == null || me.Access != SuggestionRules.Access.Allowed) return Fail("Logga in.", "login");
            if (Throttled($"forslag-find:{me.Id}", SuggestionRules.SearchPerMinute, TimeSpan.FromMinutes(1))) return Fail("För många sökningar på kort tid.", "rate");
            var tokens = SuggestionRules.Tokenize(q);
            if (tokens.Count == 0) return Json(new { success = true, items = Array.Empty<object>() });
            using var scope = _scopes.CreateScope(autoComplete: true);
            var items = SuggestionStore.Similar(scope.Database, tokens, SuggestionRules.MaxSimilar)
                .Select(s => new { id = s.Id, title = s.Title, status = s.Status, statusLabel = SuggestionRules.Label(s.Status), votes = s.VoteCount, open = SuggestionRules.IsOpen(s.Status), url = "/forslag/" + s.Id });
            return Json(new { success = true, items });
        }

        // ── Förslag ───────────────────────────────────────────────────────────
        [HttpPost("nytt")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18 (WriterAsync), räknare per medlem; taken (3 per dygn, 10 öppna) sitter i INSERT-satsen")]
        public async Task<IActionResult> Create(string? title, string? body, bool showName = false)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            var (t, tError) = SuggestionRules.ValidateTitle(title);
            if (t == null) return Fail(tError!, "invalid");
            var (b, bError) = SuggestionRules.ValidateBody(body);
            if (b == null) return Fail(bError!, "invalid");
            if (Throttled($"forslag-new-m:{me!.Id}", 3, TimeSpan.FromMinutes(10))) return Fail("Du har skickat många förslag på kort tid. Vänta en stund.", "rate");
            SuggestionCreateResult result; int id;
            using (var scope = _scopes.CreateScope())
            {
                (result, id) = SuggestionStore.Create(scope.Database, me.Id, t, b, anonymous: !showName, DateTime.Now);
                if (result == SuggestionCreateResult.Ok) scope.Complete();
            }
            return result switch
            {
                SuggestionCreateResult.Ok => Json(new { success = true, id, url = "/forslag/" + id }),
                SuggestionCreateResult.TooManyToday => Fail($"Du kan skicka högst {SuggestionRules.NewPerDay} förslag per dygn. Försök igen i morgon.", "limit"),
                _ => Fail($"Du har redan {SuggestionRules.OpenPerMember} öppna förslag. Vänta tills något av dem har fått svar.", "limit"),
            };
        }

        [HttpPost("{id:int}/andra")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; bara förslagets egen författare (AuthorMemberId i SQL-satsen), högst 15 minuter och ingen annan har röstat eller kommenterat")]
        public async Task<IActionResult> EditSuggestion(int id, string? title, string? body)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            var (t, tError) = SuggestionRules.ValidateTitle(title);
            if (t == null) return Fail(tError!, "invalid");
            var (b, bError) = SuggestionRules.ValidateBody(body);
            if (b == null) return Fail(bError!, "invalid");
            if (Throttled($"forslag-edit:{me!.Id}", 10, TimeSpan.FromMinutes(10))) return Fail("För många ändringar på kort tid.", "rate");
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.EditText(scope.Database, id, me.Id, t, b, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail($"Förslaget går inte att ändra: det är inte ditt, är äldre än {SuggestionRules.EditMinutes} minuter eller så har någon annan hunnit rösta eller kommentera.", "expired");
        }

        // ── Röster ────────────────────────────────────────────────────────────
        [HttpPost("{id:int}/rosta")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; en röst per medlem (unikt index); bara öppna, synliga förslag (villkoret i INSERT-satsen)")]
        public async Task<IActionResult> Vote(int id) => await VoteState(id, vote: true);

        [HttpPost("{id:int}/ta-tillbaka")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; tar bara bort den egna raden (MemberId i SQL-satsen)")]
        public async Task<IActionResult> Unvote(int id) => await VoteState(id, vote: false);

        private async Task<IActionResult> VoteState(int id, bool vote)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            if (Throttled($"forslag-vote-m:{me!.Id}", SuggestionRules.VotesPerMinute, TimeSpan.FromMinutes(1)) || Throttled($"forslag-vote-d:{me.Id}", SuggestionRules.VotesPerDay, TimeSpan.FromDays(1)))
                return Fail("För många tryck på kort tid. Vänta en stund.", "rate");
            SuggestionVoteResult result = SuggestionVoteResult.Ok;
            using (var scope = _scopes.CreateScope())
            {
                if (vote) result = SuggestionStore.Vote(scope.Database, me.Id, id, DateTime.Now); else SuggestionStore.Unvote(scope.Database, me.Id, id);
                scope.Complete();
            }
            if (result == SuggestionVoteResult.Closed) return Fail("Det går inte att rösta på det här förslaget längre.", "closed");
            using var read = _scopes.CreateScope(autoComplete: true);
            return Json(new { success = true, voted = SuggestionStore.HasVoted(read.Database, me.Id, id), count = SuggestionStore.VoteCount(read.Database, id) });
        }

        // ── Kommentarer ───────────────────────────────────────────────────────
        [HttpPost("{id:int}/kommentar")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; bara öppna, synliga förslag och taket (villkoren i INSERT-satsen)")]
        public async Task<IActionResult> AddComment(int id, string? body)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            var (text, vError) = SiteCommentRules.Validate(body);
            if (text == null) return Fail(vError!, "invalid");
            if (Throttled($"forslagcmt-m:{me!.Id}", SuggestionRules.CommentsPerMinute, TimeSpan.FromMinutes(1)) || Throttled($"forslagcmt-d:{me.Id}", SuggestionRules.CommentsPerDay, TimeSpan.FromDays(1)))
                return Fail("Du har skrivit många kommentarer på kort tid. Vänta en stund.", "rate");
            int? cid;
            using (var scope = _scopes.CreateScope())
            {
                cid = SuggestionStore.AddComment(scope.Database, id, me.Id, me.Name, text, DateTime.Now);
                if (cid != null) scope.Complete();
            }
            return cid != null ? Json(new { success = true, id = cid }) : Fail("Förslaget tar inte emot kommentarer längre.", "closed");
        }

        [HttpPost("{id:int}/kommentar/andra")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; bara kommentarens egen skribent (AuthorMemberId och SuggestionId i SQL-satsen), högst 15 minuter")]
        public async Task<IActionResult> EditComment(int id, int commentId, string? body)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            var (text, vError) = SiteCommentRules.Validate(body);
            if (text == null) return Fail(vError!, "invalid");
            if (Throttled($"forslagcmt-m:{me!.Id}", SuggestionRules.CommentsPerMinute, TimeSpan.FromMinutes(1))) return Fail("Du har skrivit många kommentarer på kort tid. Vänta en stund.", "rate");
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.EditComment(scope.Database, commentId, id, me.Id, text, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail($"Kommentaren går inte att ändra: den är inte din, är borttagen eller är äldre än {SiteCommentRules.EditMinutes} minuter.", "expired");
        }

        [HttpPost("{id:int}/kommentar/ta-bort")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18; kommentarens egen skribent eller sajtadministratör (IsCurrentUserAdminAsync) — villkoret sitter i SQL-satsen tillsammans med SuggestionId")]
        public async Task<IActionResult> DeleteComment(int id, int commentId)
        {
            var (me, admin, error) = await WriterAsync();
            if (error != null) return error;
            if (Throttled($"forslagcmt-m:{me!.Id}", SuggestionRules.CommentsPerMinute * 3, TimeSpan.FromMinutes(1))) return Fail("För många ändringar på kort tid. Vänta en stund.", "rate");
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.SoftDelete(scope.Database, commentId, id, me.Id, admin ? null : me.Id, DateTime.Now);
                if (ok && admin) SuggestionStore.HandleCommentReports(scope.Database, commentId, id, me.Id, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail("Kommentaren finns inte eller är redan borttagen.", "notfound");
        }

        [HttpPost("{id:int}/kommentar/aterstall")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (IsCurrentUserAdminAsync via WriterAsync(adminOnly)); SuggestionId i SQL-satsen")]
        public async Task<IActionResult> RestoreComment(int id, int commentId)
        {
            var (_, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.RestoreComment(scope.Database, commentId, id, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail($"Kommentaren finns inte eller är äldre än {SiteCommentRules.RestoreDays} dagar.", "notfound");
        }

        [HttpPost("{id:int}/kommentar/anmal")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; en anmälan per person och kommentar (unikt index); inte den egna kommentaren")]
        public async Task<IActionResult> ReportComment(int id, int commentId, string? reason)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            if (Throttled($"forslag-rep:{me!.Id}", SuggestionRules.ReportsPerDay, TimeSpan.FromDays(1))) return Fail("Du har anmält många i dag.", "rate");
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.ReportComment(scope.Database, commentId, id, me.Id, reason, DateTime.Now);
                if (ok) scope.Complete();
            }
            if (ok) await _alerts.ReportedAsync(id, commentId, isComment: true, Request.PublicBase());
            return ok ? Json(new { success = true }) : Fail("Du har redan anmält kommentaren, eller så går den inte att anmäla.", "exists");
        }

        [HttpPost("{id:int}/kommentar/hanterad")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly))")]
        public async Task<IActionResult> HandleCommentReport(int id, int commentId)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            int n;
            using (var scope = _scopes.CreateScope())
            {
                n = SuggestionStore.HandleCommentReports(scope.Database, commentId, id, me!.Id, DateTime.Now);
                if (n > 0) scope.Complete();
            }
            return n > 0 ? Json(new { success = true }) : Fail("Det finns ingen anmälan att hantera.", "notfound");
        }

        [HttpPost("{id:int}/anmal")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; en anmälan per person och förslag (unikt index); inte det egna förslaget")]
        public async Task<IActionResult> ReportSuggestion(int id, string? reason)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            if (Throttled($"forslag-rep:{me!.Id}", SuggestionRules.ReportsPerDay, TimeSpan.FromDays(1))) return Fail("Du har anmält många i dag.", "rate");
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.ReportSuggestion(scope.Database, id, me.Id, reason, DateTime.Now);
                if (ok) scope.Complete();
            }
            if (ok) await _alerts.ReportedAsync(id, 0, isComment: false, Request.PublicBase());
            return ok ? Json(new { success = true }) : Fail("Du har redan anmält förslaget, eller så går det inte att anmäla.", "exists");
        }

        [HttpPost("{id:int}/anmal-hanterad")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly))")]
        public async Task<IActionResult> HandleSuggestionReport(int id)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            int n;
            using (var scope = _scopes.CreateScope())
            {
                n = SuggestionStore.HandleSuggestionReports(scope.Database, id, me!.Id, DateTime.Now);
                if (n > 0) scope.Complete();
            }
            return n > 0 ? Json(new { success = true }) : Fail("Det finns ingen anmälan att hantera.", "notfound");
        }

        // ── Administratören ───────────────────────────────────────────────────
        [HttpPost("{id:int}/status")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly)); villkorat UPDATE på förväntad status; händelse och notiser i samma transaktion; Inte aktuellt kräver motivering")]
        public async Task<IActionResult> SetStatus(int id, string? status, string? expected, string? note)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            var (n, nError) = SuggestionRules.ValidateNote(note);
            if (nError != null) return Fail(nError, "invalid");
            var problem = SuggestionRules.CheckStatusChange(expected, status, n);
            if (problem != null) return Fail(problem, "invalid");
            SuggestionChangeResult result;
            using (var scope = _scopes.CreateScope())
            {
                result = SuggestionStore.SetStatus(scope.Database, id, expected!, status!, n, me!.Id, DateTime.Now);
                if (result == SuggestionChangeResult.Ok) scope.Complete();
            }
            return result switch
            {
                SuggestionChangeResult.Ok => Json(new { success = true }),
                SuggestionChangeResult.NotFound => Fail("Förslaget finns inte.", "notfound"),
                _ => Fail("Förslaget har ändrats av någon annan medan du tittade. Ladda om sidan.", "conflict"),
            };
        }

        [HttpPost("{id:int}/sla-ihop")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly)); låser båda förslagen i id-ordning; röster flyttas utan dubbelräkning")]
        public async Task<IActionResult> Merge(int id, int targetId, string? note)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            var (n, nError) = SuggestionRules.ValidateNote(note);
            if (nError != null) return Fail(nError, "invalid");
            (SuggestionChangeResult Result, string? Error, int MovedVotes) r;
            using (var scope = _scopes.CreateScope())
            {
                r = SuggestionStore.Merge(scope.Database, id, targetId, n, me!.Id, DateTime.Now);
                if (r.Result == SuggestionChangeResult.Ok) scope.Complete();
            }
            return r.Result == SuggestionChangeResult.Ok ? Json(new { success = true, url = "/forslag/" + targetId, moved = r.MovedVotes }) : Fail(r.Error ?? "Det gick inte att slå ihop.", "refused");
        }

        [HttpPost("{id:int}/dolj")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly)); mjukt, loggas som en intern händelse")]
        public async Task<IActionResult> Hide(int id, string? reason)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.Hide(scope.Database, id, reason, me!.Id, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail("Förslaget finns inte eller är redan dolt.", "notfound");
        }

        [HttpPost("{id:int}/visa")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly))")]
        public async Task<IActionResult> Unhide(int id)
        {
            var (me, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            bool ok;
            using (var scope = _scopes.CreateScope())
            {
                ok = SuggestionStore.Unhide(scope.Database, id, me!.Id, DateTime.Now);
                if (ok) scope.Complete();
            }
            return ok ? Json(new { success = true }) : Fail("Förslaget finns inte eller är inte dolt.", "notfound");
        }

        [HttpPost("{id:int}/ta-bort-forslag")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem som fyllt 18, räknare per medlem; bara förslagets egen författare (AuthorMemberId i SQL-satsen): raderas helt om ingen annan engagerat sig, annars dras det tillbaka (döljs)")]
        public async Task<IActionResult> DeleteOwnSuggestion(int id)
        {
            var (me, _, error) = await WriterAsync();
            if (error != null) return error;
            if (Throttled($"forslag-del:{me!.Id}", 10, TimeSpan.FromMinutes(10))) return Fail("För många borttagningar på kort tid. Vänta en stund.", "rate");
            SuggestionDeleteResult result;
            using (var scope = _scopes.CreateScope())
            {
                result = SuggestionStore.DeleteOwn(scope.Database, id, me.Id, DateTime.Now);
                if (result is SuggestionDeleteResult.Deleted or SuggestionDeleteResult.Withdrawn) scope.Complete();
            }
            return result switch
            {
                SuggestionDeleteResult.Deleted => Json(new { success = true, outcome = "deleted", url = "/forslag" }),
                SuggestionDeleteResult.Withdrawn => Json(new { success = true, outcome = "withdrawn", url = "/forslag" }),
                _ => Fail("Förslaget finns inte eller är inte ditt.", "notfound"),
            };
        }

        [HttpPost("{id:int}/radera")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadministratör (WriterAsync(adminOnly)); raderar vilket förslag som helst (oavsett författare) och allt som hör till det för gott, även förslag som slagits ihop i det")]
        public async Task<IActionResult> DeleteSuggestion(int id)
        {
            var (_, _, error) = await WriterAsync(adminOnly: true);
            if (error != null) return error;
            SuggestionDeleteResult result;
            using (var scope = _scopes.CreateScope())
            {
                result = SuggestionStore.DeleteHard(scope.Database, id);
                if (result == SuggestionDeleteResult.Deleted) scope.Complete();
            }
            return result switch
            {
                SuggestionDeleteResult.Deleted => Json(new { success = true, url = "/forslag" }),
                _ => Fail("Förslaget finns inte.", "notfound"),
            };
        }

        // ── Åldern ────────────────────────────────────────────────────────────
        [HttpPost("intyg")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; bara medlemmen själv; vägras när personnumret visar under 18 (intyget ersätter bara ett saknat eller oläsligt personnummer) — samma regel som klubbchattens intyg")]
        public async Task<IActionResult> AttestAdult()
        {
            var cur = await _members.GetCurrentMemberAsync();
            if (cur?.Email == null) return Fail("Logga in.", "login");
            var member = _memberService.GetByEmail(cur.Email);
            if (member == null) return Fail("Logga in.", "login");
            if (Throttled($"forslag-age:{member.Id}", 10, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");
            var status = ChatAge.Evaluate(member.GetValue("personNumber")?.ToString(), DateOnly.FromDateTime(DateTime.Now)).Status;
            if (status == ChatAgeStatus.Minor) return Fail("Ditt personnummer visar att du är under 18 år, så Förslagslistan är inte öppen för dig än.", "minor");
            if (status is ChatAgeStatus.Missing or ChatAgeStatus.Invalid)
            {
                using var scope = _scopes.CreateScope();
                scope.Database.Execute("IF NOT EXISTS (SELECT 1 FROM ClubChatAgeAttestation WITH (UPDLOCK, HOLDLOCK) WHERE MemberId = @0) INSERT INTO ClubChatAgeAttestation (MemberId) VALUES (@0)", member.Id);
                scope.Complete();
            }
            return Json(new { success = true });
        }

        // ── Bygga modeller (servern avgör namnet innan modellen finns) ────────
        private Dictionary<int, string> NamesOf(IEnumerable<int> ids)
        {
            var result = new Dictionary<int, string>();
            foreach (var chunk in ids.Distinct().Chunk(1000))
                foreach (var m in _memberService.GetAllMembers(chunk)) result[m.Id] = m.Name ?? "";
            return result;
        }

        private List<SuggestionCardModel> BuildCards(List<SuggestionRow> rows, Me me, bool admin)
        {
            var now = DateTime.Now;
            // Namn slås bara upp för dem som tittaren får se (utan kryss ser andra "Utan namn"): ett namn som inte ska visas hämtas aldrig.
            var needNames = rows.Where(r => r.AuthorMemberId != null && (!r.IsAnonymous || admin || r.AuthorMemberId == me.Id)).Select(r => r.AuthorMemberId!.Value).ToList();
            var names = NamesOf(needNames);
            return rows.Select(r =>
            {
                var isMine = r.AuthorMemberId == me.Id;
                string? name = r.AuthorMemberId is int a && names.TryGetValue(a, out var n) ? n : null;
                var view = SuggestionRules.ProposerName(r.IsAnonymous, admin, isMine, name);
                return new SuggestionCardModel
                {
                    Id = r.Id,
                    Title = r.Title,
                    Body = r.Body,
                    Status = r.Status,
                    AuthorLabel = view.Display,
                    NameHiddenFromOthers = view.HiddenFromOthers,
                    CreatedDate = r.CreatedDate,
                    EditedDate = r.EditedDate,
                    VoteCount = r.VoteCount,
                    CommentCount = r.CommentCount,
                    MyVote = r.MyVote == 1,
                    HasUnread = r.HasUnread == 1,
                    IsMine = isMine,
                    Hidden = r.HiddenDate != null,
                    OpenReports = admin ? r.OpenReports : 0,
                    CanVote = SuggestionRules.CanVote(r.Status, r.HiddenDate != null, r.MergedIntoId != null),
                    CanComment = SuggestionRules.CanComment(r.Status, r.HiddenDate != null, r.MergedIntoId != null),
                    CanDelete = isMine && r.MergedIntoId == null,
                    HasOtherActivity = r.OthersEngaged > 0,
                    CanEdit = (r.Status == SuggestionRules.New || r.Status == SuggestionRules.Considering) && SuggestionRules.CanEdit(isMine, r.CreatedDate, now, r.OthersEngaged > 0),
                };
            }).ToList();
        }

        private SuggestionCommentsModel BuildComments(NPoco.IDatabase db, SuggestionRow row, Me me, bool admin)
        {
            var now = DateTime.Now;
            var (rows, total) = SuggestionStore.ListComments(db, row.Id, admin, 0, SuggestionRules.CommentPageSize);
            var canComment = SuggestionRules.CanComment(row.Status, row.HiddenDate != null, row.MergedIntoId != null);
            string? closed = SuggestionRules.IsOpen(row.Status) ? null : "Förslaget är avgjort, så kommentarerna är stängda.";
            return new SuggestionCommentsModel
            {
                SuggestionId = row.Id,
                CanComment = canComment,
                Admin = admin,
                ClosedReason = canComment ? null : closed,
                Total = total,
                Rows = rows.Select(c =>
                {
                    var isMine = c.AuthorMemberId == me.Id;
                    var view = SuggestionRules.CommenterName(c.IsAuthorOfSuggestion, row.IsAnonymous, admin, isMine, c.AuthorName, memberGone: c.AuthorMemberId == null);
                    var real = view.Display != SuggestionRules.AuthorLabel && view.Display != SuggestionRules.FormerMember;
                    return new SuggestionCommentModel
                    {
                        Id = c.Id,
                        Display = c.IsDeleted && !admin ? "" : view.Display,
                        Initials = SuggestionRules.Initials(view.Display, real),
                        HiddenFromOthers = view.HiddenFromOthers,
                        Body = c.Body,
                        CreatedDate = c.CreatedDate,
                        EditedDate = c.EditedDate,
                        IsDeleted = c.IsDeleted,
                        IsMine = isMine,
                        CanEdit = isMine && !c.IsDeleted && SiteCommentRules.CanEdit(true, c.CreatedDate, now),
                        CanDelete = !c.IsDeleted && (isMine || admin),
                        CanReport = !c.IsDeleted && !isMine,
                        CanRestore = admin && c.IsDeleted && c.DeletedDate is DateTime d && SiteCommentRules.CanRestore(d, now),
                        OpenReports = admin ? c.OpenReports : 0,
                    };
                }).ToList(),
            };
        }

        private static SuggestionEventModel EventModel(SuggestionEventRow e, SuggestionRow suggestion)
        {
            string text = e.Kind switch
            {
                "created" => "Nytt. Förslaget lades in.",
                "status" => SuggestionRules.Label(e.ToStatus) + ".",
                "merged" when suggestion.MergedIntoId == e.RelatedSuggestionId => $"Sammanslaget med förslag {e.RelatedSuggestionId}.",
                "merged" => $"Ett liknande förslag slogs ihop med det här{(e.MovedVotes is int v && v > 0 ? $" ({v} röster flyttades hit)" : "")}.",
                "hidden" => "Dolt (syns bara för administratören).",
                "unhidden" => "Visas igen.",
                _ => "",
            };
            return new SuggestionEventModel { Kind = e.Kind, Text = text, Note = e.Note, CreatedDate = e.CreatedDate, RelatedId = e.RelatedSuggestionId };
        }
    }
}
