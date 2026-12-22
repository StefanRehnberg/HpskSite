using HpskSite.Services;
using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>En klubb skytten kan tävla för i Hemortens.</summary>
    public record NationalClubChoice(int ClubId, string Name);

    /// <summary>En klubb vars värdtävling finns, med länk till dess sida.</summary>
    public record NationalHostLink(string ClubName, string Url);

    /// <summary>En av skyttens starter: klassen, klubben hen skjuter hos och länken till klubbens tävlingssida.</summary>
    public record NationalMyStart(string Label, string ClubName, string Url);

    /// <summary>Grenens sidor (start, resultat, regler, klubbar). Allt sidorna visar kommer ur den här modellen och ur årets inställningar.</summary>
    public record NationalPageModel(
        NationalCompetitionInfo National, NationalDiscipline Discipline, bool LoggedIn, bool RegistrationOpen, string? Notice,
        IReadOnlyList<NationalClubChoice> MyClubs, IReadOnlyList<NationalHostLink> Hosts,
        int Shooters, int Clubs, bool ResultsPublished, IReadOnlyList<NationalMyStart> MyStarts);

    /// <summary>Ett kort på landningssidan: en gren, med läge, period och vart den leder.</summary>
    public record NationalLandingCard(NationalDiscipline Discipline, NationalCompetitionInfo? National, string StatusLabel, string StatusKind,
        string Period, string Facts, string Url);

    public record NationalLandingModel(int Year, IReadOnlyList<NationalLandingCard> Cards, IReadOnlyList<NationalMyStart> MyStarts, bool LoggedIn);

    /// <summary>
    /// Hemortens Banor (förbundets rikstävling på hemortens banor). Routad controller utan Umbraco-nod, som SM-sidorna. Adressen
    /// <c>/hemortens/{år}/</c> är en landningssida för alla grenar; varje gren har egna sidor under <c>/hemortens/{år}/{gren}/</c>
    /// (start, regler, klubbar, resultat). Allt som varierar mellan åren och grenarna läses ur <c>NationalCompetition</c>.
    /// Själva anmälan görs på klubbens värdtävling, som skapas när skytten väljer vilken klubb hen tävlar för.
    /// Vi rapporterar resultat, vi bedömer inget (förbundet gör det): listorna är inofficiella.
    /// </summary>
    [Route("hemortens/{year:int}")]
    public class NationalCompetitionController : Controller
    {
        private readonly IUmbracoContextAccessor _umbraco;
        private readonly IScopeProvider _scopes;
        private readonly IMemberManager _members;
        private readonly ClubMembershipService _memberships;
        private readonly ClubService _clubs;
        private readonly NationalHostService _hosts;
        private readonly CompetitionLinks _links;
        private readonly NationalEntryService _entries;
        private readonly Umbraco.Cms.Core.Cache.AppCaches _caches;
        private readonly AdminAuthorizationService _auth;
        private readonly Umbraco.Cms.Core.Services.IMemberService _memberService;

        public NationalCompetitionController(IUmbracoContextAccessor umbraco, IScopeProvider scopes, IMemberManager members,
            ClubMembershipService memberships, ClubService clubs, NationalHostService hosts, CompetitionLinks links, NationalEntryService entries, Umbraco.Cms.Core.Cache.AppCaches caches,
            AdminAuthorizationService auth, Umbraco.Cms.Core.Services.IMemberService memberService)
        {
            _umbraco = umbraco; _scopes = scopes; _members = members; _memberships = memberships; _clubs = clubs; _hosts = hosts; _links = links; _entries = entries; _caches = caches;
            _auth = auth; _memberService = memberService;
        }

        private static bool Visible(NationalCompetitionInfo? n) => n != null && !n.IsArchived && n.Status != "Draft";

        /// <summary>Årets rad i en gren, eller null: ett utkast eller arkiverat år finns inte för besökaren.</summary>
        private NationalCompetitionInfo? Find(int year, NationalDiscipline d, out IReadOnlyList<(int ClubId, int CompetitionId)> hosts)
        {
            using var scope = _scopes.CreateScope();
            var n = NationalHostRows.FindBySeason(scope.Database, d.Key, year);
            hosts = n == null ? Array.Empty<(int, int)>() : NationalHostRows.CreatedHosts(scope.Database, n.Id);
            scope.Complete();
            return Visible(n) ? n : null;
        }

        /// <summary>Gren ur adressen + årets rad. NotFound för en okänd gren och för en byggd gren utan synligt år; <c>soon</c> för en gren som inte är byggd.</summary>
        private bool Resolve(int year, string gren, out NationalDiscipline d, out NationalCompetitionInfo? national, out IReadOnlyList<(int, int)> hosts, out IActionResult? early)
        {
            hosts = Array.Empty<(int, int)>(); national = null; early = null;
            var found = NationalDisciplines.BySlug(gren);
            if (found == null) { d = NationalDisciplines.Precision; early = NotFound(); return false; }
            d = found;
            if (!d.Supported) return true;   // "Kommer"-sida: inget år att slå upp
            national = Find(year, d, out var h);
            hosts = h;
            if (national == null)
            {
                // En byggd gren utan eget synligt år visar "Inbjudan kommer" så länge en annan gren har året (landningssidans kort länkar hit);
                // ett år utan någon synlig gren finns inte.
                var thisKey = found.Key;
                var otherVisible = NationalDisciplines.All.Where(x => x.Supported && x.Key != thisKey).Any(x => Find(year, x, out _) != null);
                if (!otherVisible) { early = NotFound(); return false; }
            }
            return true;
        }

        /// <summary>
        /// Förhandsvisning för en byggd gren som saknar årets rad (sajtadmin har inte skapat säsongen än): samma sidor som en öppen gren utan datum,
        /// med anmälan stängd. Bara de publika informationssidorna använder den; anmälan, resultat och dialoger kräver en riktig rad.
        /// </summary>
        private static NationalCompetitionInfo PreviewOf(int year, NationalDiscipline d) => new()
        {
            Id = 0, Discipline = d.Key, SeasonYear = year, RulesYear = year, Name = $"Hemortens banor {d.Name} {year}", Status = "Open"
        };

        private IActionResult? WithRoot(out Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent root)
        {
            root = null!;
            if (!_umbraco.TryGetUmbracoContext(out var ctx) || ctx.Content?.GetAtRoot().FirstOrDefault() is not { } r)
                return StatusCode(500, "Umbraco-kontext saknas.");
            root = r;
            return null;
        }

        private List<NationalClubChoice> MyClubs(int memberId)
        {
            var list = new List<NationalClubChoice>();
            if (memberId > 0)
                foreach (var m in _memberships.GetForMember(memberId).Where(m => m.MembershipStatus != "Utträdd" && m.MembershipStatus != "Avliden"))
                    list.Add(new NationalClubChoice(m.ClubId, _clubs.GetClubNameById(m.ClubId) ?? $"Klubb {m.ClubId}"));
            return list;
        }

        private List<NationalMyStart> MyStartsOf(NationalCompetitionInfo national, int memberId)
        {
            if (memberId <= 0) return new();
            using var scope = _scopes.CreateScope();
            var starts = NationalEntryRows.StartsFor(scope.Database, national.Id, memberId)
                .Select(s => new NationalMyStart(HpskSite.Services.Competitions.NationalResultTables.LabelOf(s.ClassKey),
                    _clubs.GetClubNameById(s.HostClubId) ?? "", _links.Url(s.HostCompetitionId))).ToList();
            scope.Complete();
            return starts;
        }

        // ── Landningssidan: alla grenar ────────────────────────────────────────────────────────────────

        [HttpGet("")]
        [HpskSite.Services.Security.PublicEndpoint("Hemortens landningssida: en kort per gren (anmälan kräver inloggning på grenens sida)")]
        public async Task<IActionResult> Landing(int year)
        {
            var cards = new List<NationalLandingCard>();
            List<NationalMyStart> mine = new();
            var memberId = await CurrentMemberIdAsync();
            using (var scope = _scopes.CreateScope())
            {
                foreach (var d in NationalDisciplines.All)
                {
                    var n = d.Supported ? NationalHostRows.FindBySeason(scope.Database, d.Key, year) : null;
                    if (!Visible(n)) n = null;
                    var (status, kind, period, facts) = CardTexts(n, d);
                    cards.Add(new NationalLandingCard(d, n, status, kind, period, facts, NationalDisciplines.Path(year, d)));
                    if (n != null && d.Supported && memberId > 0) mine.AddRange(MyStartsOf(n, memberId).Select(s => s with { Label = $"{d.Name}: {s.Label}" }));
                }
                scope.Complete();
            }
            if (cards.All(c => c.National == null)) return NotFound();   // ett år utan någon synlig gren finns inte
            if (WithRoot(out var root) is { } err) return err;
            ViewBag.Title = $"Hemortens Banor {year}";
            ViewData["NationalLanding"] = new NationalLandingModel(year, cards, mine, memberId > 0);
            return View("NationalLanding", root);
        }

        private static (string Status, string Kind, string Period, string Facts) CardTexts(NationalCompetitionInfo? n, NationalDiscipline d)
        {
            if (n == null || HpskSite.Services.Competitions.NationalSeasonRules.IsAnnouncedOnly(n))
                return ("Kommer", "soon", "Förbundets inbjudan är inte ute än", d.Supported ? "Anmälan öppnar när inbjudan är publicerad" : "");
            var sv = new System.Globalization.CultureInfo("sv-SE");
            string D(DateTime x) => x.ToString("d MMMM", sv);
            var period = n.PeriodStart is DateTime s && n.PeriodEnd is DateTime e ? $"{D(s)} – {D(e)} {e.Year}" : "";
            var open = HpskSite.Services.Competitions.NationalSeasonRules.AcceptsRegistration(n, DateTime.Now);
            var published = NationalListRows.IsPublished(n, DateTime.Now);
            var (status, kind) = published && n.Status != "Open" ? ("Resultat", "done") : open ? ("Anmälan öppen", "open") : ("Anmälan stängd", "closed");
            var facts = open && n.RegistrationClosesAt is DateTime c ? $"Förbundets sista anmälningsdag {D(c)}" : "";
            return (status, kind, period, facts);
        }

        // ── Grenens startsida ────────────────────────────────────────────────────────────────────────────

        [HttpGet("{gren}")]
        [HpskSite.Services.Security.PublicEndpoint("Grenens publika startsida (anmälan kräver inloggning i Register)")]
        public async Task<IActionResult> Index(int year, string gren, string? notice = null)
        {
            if (!Resolve(year, gren, out var d, out var national, out var hostRows, out var early)) return early!;
            if (WithRoot(out var root) is { } err) return err;
            if (national == null && d.Supported) national = PreviewOf(year, d);
            if (national == null)
            {
                ViewBag.Title = $"{d.Name} {year}";
                ViewData["NationalSoon"] = (year, d);
                return View("NationalSoon", root);
            }
            return await PageAsync("NationalCompetition", "start", year, d, national, hostRows, notice, root);
        }

        [HttpGet("{gren}/regler")]
        [HpskSite.Services.Security.PublicEndpoint("Regler och klasser (publik information)")]
        public async Task<IActionResult> Rules(int year, string gren)
        {
            if (!Resolve(year, gren, out var d, out var national, out var hostRows, out var early)) return early!;
            if (national == null && d.Supported) national = PreviewOf(year, d);
            if (national == null) return Redirect(NationalDisciplines.Path(year, d));
            if (WithRoot(out var root) is { } err) return err;
            return await PageAsync("NationalRulesPage", "regler", year, d, national, hostRows, null, root);
        }

        [HttpGet("{gren}/klubbar")]
        [HpskSite.Services.Security.PublicEndpoint("Klubbar som deltar (publik information)")]
        public async Task<IActionResult> Clubs(int year, string gren)
        {
            if (!Resolve(year, gren, out var d, out var national, out var hostRows, out var early)) return early!;
            if (national == null && d.Supported) national = PreviewOf(year, d);
            if (national == null) return Redirect(NationalDisciplines.Path(year, d));
            if (WithRoot(out var root) is { } err) return err;
            return await PageAsync("NationalClubs", "klubbar", year, d, national, hostRows, null, root);
        }

        /// <summary>Resultatsidan (öppnas i ny flik från "Visa resultat"). Själva listan hämtas från <c>resultat/data</c>.</summary>
        [HttpGet("{gren}/resultat")]
        [HpskSite.Services.Security.PublicEndpoint("Resultatsidan; listan visas bara när året är publicerat (sajtadmin ser förhandsvisning)")]
        public async Task<IActionResult> ResultsPage(int year, string gren)
        {
            if (!Resolve(year, gren, out var d, out var national, out var hostRows, out var early)) return early!;
            if (national == null) return Redirect(NationalDisciplines.Path(year, d));
            if (WithRoot(out var root) is { } err) return err;
            return await PageAsync("NationalResults", "resultat", year, d, national, hostRows, null, root);
        }

        private async Task<IActionResult> PageAsync(string view, string active, int year, NationalDiscipline d, NationalCompetitionInfo national,
            IReadOnlyList<(int, int)> hostRows, string? notice, Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent root)
        {
            var memberId = await CurrentMemberIdAsync();
            var hosts = hostRows
                .Select(h => new NationalHostLink(_clubs.GetClubNameById(h.Item1) ?? "", _links.Url(h.Item2)))
                .Where(h => h.ClubName != "")
                .OrderBy(h => h.ClubName, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), true)).ToList();
            NationalSeasonSummary? sum;
            using (var scope = _scopes.CreateScope()) { sum = NationalSeasonRows.Summary(scope.Database, d.Key, year); scope.Complete(); }
            var open = HpskSite.Services.Competitions.NationalSeasonRules.AcceptsRegistration(national, DateTime.Now);
            ViewBag.Title = $"{national.Name} · {d.Name}";
            ViewData["ActivePage"] = active;
            ViewData["NationalBase"] = NationalDisciplines.Path(year, d);
            ViewData["NationalYear"] = year;
            ViewData["NationalDisciplineName"] = d.Name;
            // Master.cshtml kräver en IPublishedContent som modell (som SM-sidorna); sidans egna data ligger i ViewData.
            ViewData["National"] = new NationalPageModel(national, d, memberId > 0, open, notice, MyClubs(memberId), hosts,
                sum?.Entries ?? 0, sum?.Clubs ?? 0, NationalListRows.IsPublished(national, DateTime.Now), MyStartsOf(national, memberId));
            return View(view, root);
        }

        // ── Anmälan och skyttens start ───────────────────────────────────────────────────────────────────

        /// <summary>Skytten väljer klubb: värdtävlingen skapas om den saknas och skytten skickas dit, där den vanliga anmälan finns.</summary>
        [HttpPost("{gren}/anmal")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; klubben prövas mot medlemskapet")]
        public async Task<IActionResult> Register(int year, string gren, int clubId)
        {
            if (!Resolve(year, gren, out var d, out var national, out _, out var early) || national == null) return early ?? NotFound();
            var back = NationalDisciplines.Path(year, d);
            var memberId = await CurrentMemberIdAsync();
            if (memberId <= 0) return Redirect($"/login-register?returnUrl={Uri.EscapeDataString(back)}");
            if (!HpskSite.Services.Competitions.NationalSeasonRules.AcceptsRegistration(national, DateTime.Now))
                return Redirect($"{back}?notice={Uri.EscapeDataString("Anmälan är inte öppen.")}");
            // Servern prövar medlemskapet; ett klubb-id från formuläret litas aldrig på.
            var member = _memberships.Get(memberId, clubId);
            if (member == null || member.MembershipStatus is "Utträdd" or "Avliden")
                return Redirect($"{back}?notice={Uri.EscapeDataString("Du är inte aktiv medlem i den klubben.")}");
            try
            {
                var hostId = await _hosts.EnsureHostAsync(national.Id, clubId, _clubs.GetClubNameById(clubId) ?? "");
                return Redirect(_links.Url(hostId));
            }
            catch (InvalidOperationException ex)
            {
                return Redirect($"{back}?notice={Uri.EscapeDataString(ex.Message)}");
            }
        }

        /// <summary>Dialogen "Flytta start" (tavla 3): skyttens starter per klass, klubbarna hen får skjuta hos, och vilka som är låsta.</summary>
        [HttpGet("{gren}/min-start")]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; bara den egna startlistan")]
        public async Task<IActionResult> MyStarts(int year, string gren)
        {
            if (!Resolve(year, gren, out _, out var national, out _, out var early) || national == null) return early ?? NotFound();
            var memberId = await CurrentMemberIdAsync();
            if (memberId <= 0) return Unauthorized();
            var clubs = _memberships.GetForMember(memberId).Where(m => m.MembershipStatus != "Utträdd" && m.MembershipStatus != "Avliden")
                .Select(m => new { id = m.ClubId, name = _clubs.GetClubNameById(m.ClubId) ?? $"Klubb {m.ClubId}" }).ToList();
            using var scope = _scopes.CreateScope();
            var starts = NationalEntryRows.StartsFor(scope.Database, national.Id, memberId)
                .Select(s => new
                {
                    group = s.StartSlot,   // startplatsen: Precisions vapengrupp, Magnums M-klass (flytten nycklar på den)
                    label = HpskSite.Services.Competitions.NationalResultTables.LabelOf(s.ClassKey),
                    hostClubId = s.HostClubId,
                    locked = NationalEntryRows.SeriesEntered(scope.Database, s.HostCompetitionId, memberId, s.ClassKey)
                }).ToList();
            scope.Complete();
            return Json(new { clubs, starts });
        }

        /// <summary>Flyttar skyttens start i en vapengrupp till en annan av hens klubbar. Klubben prövas mot medlemskapet på servern.</summary>
        [HttpPost("{gren}/flytta")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; klubben prövas mot medlemskapet")]
        public async Task<IActionResult> MoveStart(int year, string gren, string group, int clubId)
        {
            if (!Resolve(year, gren, out _, out var national, out _, out var early) || national == null) return early ?? NotFound();
            var current = await _members.GetCurrentMemberAsync();
            if (current == null || !int.TryParse(current.Id, out var memberId)) return Unauthorized();
            var r = await _entries.MoveStartAsync(national.Id, memberId, current.Name ?? "", group ?? "", clubId, _clubs.GetClubNameById(clubId) ?? "");
            if (r.Ok) _caches.RuntimeCache.Clear($"member_competitions_{memberId}");   // profilens lista är cachad i 30 s
            return Json(new { success = r.Ok, message = r.Ok ? "Starten är flyttad." : r.Error });
        }

        // ── Listan (data till resultatsidan) ─────────────────────────────────────────────────────────────

        private const int ListPageSize = 50;

        private sealed record CachedList(List<NationalListRow> Rows, DateTime At);

        /// <summary>
        /// Den nationella listan (steg 5). Publik först när tävlingsperioden är över (dagen efter periodens sista dag);
        /// före det ser bara sajtadmin den, märkt som förhandsvisning. Utan <c>klass</c>: klasserna med antal. Med <c>klass</c>: en sida av listan
        /// (sök på namn eller klubb med <c>q</c>). Inloggad får dessutom sina egna placeringar (<c>mine</c>). Svaret bär <c>updated</c>:
        /// när listan räknades (den cachas i 60 s).
        /// </summary>
        [HttpGet("{gren}/resultat/data")]
        [HpskSite.Services.Security.PublicEndpoint("Publik nationell lista; visas bara när året är publicerat (sajtadmin ser förhandsvisning)")]
        public async Task<IActionResult> Results(int year, string gren, string? klass = null, string? q = null, int skip = 0)
        {
            if (!Resolve(year, gren, out _, out var national, out _, out var early) || national == null) return early ?? NotFound();
            var published = NationalListRows.IsPublished(national, DateTime.Now);
            var preview = false;
            if (!published)
            {
                if (!await _auth.IsCurrentUserAdminAsync())
                    return Json(new { published = false });
                preview = true;
            }

            var rules = HpskSite.Models.NationalRules.For(national.RulesYear > 0 ? national.RulesYear : national.SeasonYear);
            var cached = _caches.RuntimeCache.GetCacheItem($"national-list2_{national.Id}", () =>
            {
                using var scope = _scopes.CreateScope(autoComplete: true);
                return new CachedList(NationalListRows.Load(scope.Database, national.Id, rules?.Series ?? 6).ToList(), DateTime.Now);
            }, TimeSpan.FromSeconds(60)) ?? new CachedList(new List<NationalListRow>(), DateTime.Now);
            var all = cached.Rows;

            var byClass = all.GroupBy(r => r.ClassId).ToDictionary(g => g.Key, g => g.Count());
            var isMagnum = string.Equals(national.Discipline, HpskSite.Services.Competitions.NationalDisciplines.Magnum.Key, StringComparison.OrdinalIgnoreCase);
            // Magnum: EN grupp med M1–M9 (klassen är startplatsen); Precision: en grupp per vapengrupp.
            var groups = isMagnum
                ? new List<object> { new
                {
                    group = "Magnum",
                    classes = HpskSite.Services.Competitions.CompetitionClassMenu.MagnumIds.Select(id => new { id, name = id, count = byClass.GetValueOrDefault(id) }).ToList()
                } }
                : HpskSite.Models.NationalClasses.PrecisionWeaponGroups.Select(w => (object)new
                {
                    group = HpskSite.Models.ShootingClasses.WeaponGroupLabel(w),
                    classes = HpskSite.Models.NationalClasses.ForWeapon(w).Select(c => new { id = c.Id, name = c.Name, count = byClass.GetValueOrDefault(c.Id) }).ToList()
                }).ToList();

            var memberId = await CurrentMemberIdAsync();
            var mine = memberId <= 0 ? null : all.Where(r => r.MemberId == memberId).Select(r => new
            {
                classId = r.ClassId, label = HpskSite.Services.Competitions.NationalResultTables.LabelOf(r.ClassId),
                place = r.Place, of = byClass.GetValueOrDefault(r.ClassId), total = r.Total, xs = r.Xs
            }).ToList();

            object? rowsOut = null; var total = 0; var more = false;
            if (!string.IsNullOrWhiteSpace(klass) && byClass.ContainsKey(klass))
            {
                var inClass = all.Where(r => r.ClassId == klass).ToList();
                var names = inClass.Select(r => r.MemberId).Distinct().Chunk(1000).SelectMany(ids => _memberService.GetAllMembers(ids)).ToDictionary(m => m.Id, m => m.Name ?? "");
                var named = inClass.Select(r => (Row: r, Name: names.GetValueOrDefault(r.MemberId, ""),
                    Club: r.RepresentedClubId > 0 ? _clubs.GetClubNameById(r.RepresentedClubId) ?? "" : "")).ToList();
                var term = (q ?? "").Trim();
                if (term.Length > 0)
                    named = named.Where(n => n.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || n.Club.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();
                total = named.Count;
                skip = Math.Max(0, skip);
                var page = named.Skip(skip).Take(ListPageSize).ToList();
                more = skip + page.Count < total;
                rowsOut = page.Select(n => new { place = n.Row.Place, name = n.Name, club = n.Club, total = n.Row.Total, xs = n.Row.Xs, series = n.Row.SeriesScores, mine = n.Row.MemberId == memberId });
            }
            var updated = cached.At.ToString("d MMMM HH:mm", new System.Globalization.CultureInfo("sv-SE"));
            return Json(new { published = true, preview, updated, groups, mine, rows = rowsOut, total, more });
        }

        /// <summary>
        /// Resultatexporten (Excel, CSV, JSON, XML) av den nationella listan. Sajtadmin tills vi vet vem förbundet vill att det ska vara:
        /// filerna bär pistolkortsnummer, som inte är publikt. Exporterar bara kontrollerade kort (samma lista som sidan visar), även som förhandsvisning.
        /// </summary>
        [HttpGet("{gren}/resultat/export")]
        [HpskSite.Services.Security.InCodeAuth("Sajtadmin; filerna bär pistolkortsnummer")]
        public async Task<IActionResult> ExportResults(int year, string gren, string? format = null)
        {
            if (!Resolve(year, gren, out var d, out var national, out _, out var early) || national == null) return early ?? NotFound();
            if (!await _auth.IsCurrentUserAdminAsync()) return Forbid();
            var exporter = HpskSite.Services.Competitions.Export.ResultExporters.Find(format);
            if (exporter == null) return BadRequest("Okänt format. Välj xlsx, csv, json eller xml.");

            var rules = HpskSite.Models.NationalRules.For(national.RulesYear > 0 ? national.RulesYear : national.SeasonYear);
            List<NationalListRow> rows;
            using (var scope = _scopes.CreateScope(autoComplete: true)) rows = NationalListRows.Load(scope.Database, national.Id, rules?.Series ?? 6).ToList();
            var ids = rows.Select(r => r.MemberId).Distinct().ToList();
            var members = ids.Chunk(1000).SelectMany(c => _memberService.GetAllMembers(c)).ToList();
            var names = members.ToDictionary(m => m.Id, m => m.Name ?? "");
            var shooterIds = members.ToDictionary(m => m.Id, m => m.GetValue<string>("shooterIdNumber") ?? "");
            var model = HpskSite.Services.Competitions.Export.ResultExportBuilder.Build(national.Id, national.Name, national.SeasonYear, d.Name, DateTime.Now,
                rows, names, shooterIds, id => _clubs.GetClubNameById(id) ?? "");
            return File(exporter.Render(model), exporter.ContentType, HpskSite.Services.Competitions.Export.ResultExporters.FileName(model, exporter));
        }

        private sealed record CachedTeams(NationalTeamTables Tables, DateTime At, IReadOnlyDictionary<int, string> CustomNames);

        /// <summary>
        /// Lagresultaten (steg 5, tavla 11): en tabell per lagtävling (Lag A, B, C, Lag C – Dam, Lägre klasser). Publik först när tävlingsperioden är över, som den nationella
        /// listan (sajtadmin ser en förhandsvisning). Lagets resultat räknas ur skyttarnas godkända kort (<see cref="NationalTeamResults"/>); ofullständiga lag visas utan placering.
        /// Vi rapporterar, vi bedömer inget: listan är inofficiell.
        /// </summary>
        [HttpGet("{gren}/resultat/lag")]
        [HpskSite.Services.Security.PublicEndpoint("Publika lagresultat; visas bara när året är publicerat (sajtadmin ser förhandsvisning)")]
        public async Task<IActionResult> TeamResults(int year, string gren)
        {
            if (!Resolve(year, gren, out _, out var national, out _, out var early) || national == null) return early ?? NotFound();
            var published = NationalListRows.IsPublished(national, DateTime.Now);
            var preview = false;
            if (!published)
            {
                if (!await _auth.IsCurrentUserAdminAsync())
                    return Json(new { published = false });
                preview = true;
            }

            var rules = HpskSite.Models.NationalRules.For(national.RulesYear > 0 ? national.RulesYear : national.SeasonYear);
            var cached = _caches.RuntimeCache.GetCacheItem($"national-teams_{national.Id}", () =>
            {
                using var scope = _scopes.CreateScope(autoComplete: true);
                var list = NationalListRows.Load(scope.Database, national.Id, rules?.Series ?? 6);
                return new CachedTeams(NationalTeamResultRows.Load(scope.Database, national.Id, list), DateTime.Now, NationalTeamRows.CustomNames(scope.Database, national.Id));
            }, TimeSpan.FromSeconds(60));
            if (cached == null) return Json(new { published = true, preview, tables = Array.Empty<object>() });

            var allMembers = cached.Tables.Named.Values.Concat(new[] { cached.Tables.Dam, cached.Tables.Lower })
                .SelectMany(t => t).SelectMany(t => t.Members).Select(m => m.MemberId).Distinct().ToList();
            var names = allMembers.Chunk(1000).SelectMany(ids => _memberService.GetAllMembers(ids)).ToDictionary(m => m.Id, m => m.Name ?? "");
            string Club(int id) => id > 0 ? HpskSite.Helpers.ClubNameHelper.Shorten(_clubs.GetClubNameById(id) ?? $"Klubb {id}") : "";

            object Row(NationalTeamResult t, NationalTeamKind? kind) => new
            {
                place = t.Place, teamName = kind == null ? null : NationalTeamRules.DisplayName(Club(t.ClubId), kind, cached.CustomNames.GetValueOrDefault(t.TeamId)), clubName = Club(t.ClubId),
                complete = t.Complete, total = t.Total, xs = t.Xs,
                members = t.Members.Select(m => new
                {
                    name = names.GetValueOrDefault(m.MemberId, ""), isSpare = m.IsSpare, counted = m.Counted,
                    status = m.Status.ToString().ToLowerInvariant(), total = m.Total, xs = m.Xs
                })
            };

            var tables = new List<object>();
            foreach (var kind in NationalTeamRules.KindsFor(national.Discipline).Where(k => k.Named))
            {
                var rows = cached.Tables.Named.GetValueOrDefault(kind.Key) ?? Array.Empty<NationalTeamResult>();
                tables.Add(new { key = kind.Key, label = kind.Label, named = true, rows = rows.Select(r => Row(r, kind)).ToList() });
            }
            // Damlaget och Lägre klasser finns bara i Precision; Magnum har bara de namngivna lagen M1–M9.
            if (!string.Equals(national.Discipline, HpskSite.Services.Competitions.NationalDisciplines.Magnum.Key, StringComparison.OrdinalIgnoreCase))
            {
                tables.Add(new { key = "CDam", label = "Lag C – Dam", named = false, rows = cached.Tables.Dam.Select(r => Row(r, null)).ToList() });
                tables.Add(new { key = "Lagre", label = "Lägre klasser", named = false, rows = cached.Tables.Lower.Select(r => Row(r, null)).ToList() });
            }
            return Json(new { published = true, preview, updated = cached.At.ToString("d MMMM HH:mm", new System.Globalization.CultureInfo("sv-SE")), tables });
        }

        private async Task<int> CurrentMemberIdAsync()
        {
            var current = await _members.GetCurrentMemberAsync();
            return current != null && int.TryParse(current.Id, out var id) ? id : 0;
        }
    }
}
