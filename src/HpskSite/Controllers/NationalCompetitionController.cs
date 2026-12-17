using HpskSite.Services;
using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>En klubb skytten kan tävla för i rikstävlingen.</summary>
    public record NationalClubChoice(int ClubId, string Name);

    /// <summary>En klubb vars värdtävling finns, med länk till dess sida.</summary>
    public record NationalHostLink(string ClubName, string Url);

    public record NationalPageModel(
        NationalCompetitionInfo National, bool LoggedIn, bool RegistrationOpen, string? Notice,
        IReadOnlyList<NationalClubChoice> MyClubs, IReadOnlyList<NationalHostLink> Hosts);

    /// <summary>
    /// Rikstävlingen på hemortens banor: tävlingens egen sida <c>/hemortens/{år}/</c> (wireframens tavla 1). Routad controller utan Umbraco-nod,
    /// som SM-sidorna; allt som varierar mellan åren (namn, period, anmälningsdag, status) läses ur <c>NationalCompetition</c>.
    /// Själva anmälan görs på klubbens värdtävling, som skapas när skytten väljer vilken klubb hen tävlar för.
    /// </summary>
    [Route("hemortens/{year:int}")]
    public class NationalCompetitionController : Controller
    {
        private const string Discipline = "Precision";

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

        private NationalCompetitionInfo? Find(int year, out IReadOnlyList<(int ClubId, int CompetitionId)> hosts)
        {
            using var scope = _scopes.CreateScope();
            var n = NationalHostRows.FindBySeason(scope.Database, Discipline, year);
            hosts = n == null ? Array.Empty<(int, int)>() : NationalHostRows.CreatedHosts(scope.Database, n.Id);
            scope.Complete();
            // Ett utkast eller arkiverat år finns inte för besökaren.
            return n == null || n.IsArchived || n.Status == "Draft" ? null : n;
        }

        [HttpGet("")]
        [HpskSite.Services.Security.PublicEndpoint("Rikstävlingens publika sida (anmälan kräver inloggning i Register)")]
        public async Task<IActionResult> Index(int year, string? notice = null)
        {
            var national = Find(year, out var hostRows);
            if (national == null) return NotFound();
            if (!_umbraco.TryGetUmbracoContext(out var ctx) || ctx.Content?.GetAtRoot().FirstOrDefault() is not { } root)
                return StatusCode(500, "Umbraco-kontext saknas.");

            var memberId = await CurrentMemberIdAsync();
            var myClubs = new List<NationalClubChoice>();
            if (memberId > 0)
                foreach (var m in _memberships.GetForMember(memberId).Where(m => m.MembershipStatus != "Utträdd" && m.MembershipStatus != "Avliden"))
                    myClubs.Add(new NationalClubChoice(m.ClubId, _clubs.GetClubNameById(m.ClubId) ?? $"Klubb {m.ClubId}"));

            var hosts = hostRows
                .Select(h => new NationalHostLink(_clubs.GetClubNameById(h.ClubId) ?? "", _links.Url(h.CompetitionId)))
                .Where(h => h.ClubName != "")
                .OrderBy(h => h.ClubName, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), true)).ToList();

            var open = national.Status == "Open" && (national.RegistrationClosesAt == null || DateTime.Now <= national.RegistrationClosesAt);
            ViewBag.Title = national.Name;
            // Master.cshtml kräver en IPublishedContent som modell (som SM-sidorna); sidans egna data ligger i ViewData.
            ViewData["National"] = new NationalPageModel(national, memberId > 0, open, notice, myClubs, hosts);
            return View("NationalCompetition", root);
        }

        /// <summary>Skytten väljer klubb: värdtävlingen skapas om den saknas och skytten skickas dit, där den vanliga anmälan finns.</summary>
        [HttpPost("anmal")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; klubben prövas mot medlemskapet")]
        public async Task<IActionResult> Register(int year, int clubId)
        {
            var national = Find(year, out _);
            if (national == null) return NotFound();
            var memberId = await CurrentMemberIdAsync();
            if (memberId <= 0) return Redirect($"/login-register?returnUrl={Uri.EscapeDataString($"/hemortens/{year}/")}");
            if (national.Status != "Open" || (national.RegistrationClosesAt != null && DateTime.Now > national.RegistrationClosesAt))
                return Redirect($"/hemortens/{year}/?notice={Uri.EscapeDataString("Anmälan är inte öppen.")}");
            // Servern prövar medlemskapet; ett klubb-id från formuläret litas aldrig på.
            var member = _memberships.Get(memberId, clubId);
            if (member == null || member.MembershipStatus is "Utträdd" or "Avliden")
                return Redirect($"/hemortens/{year}/?notice={Uri.EscapeDataString("Du är inte aktiv medlem i den klubben.")}");
            try
            {
                var hostId = await _hosts.EnsureHostAsync(national.Id, clubId, _clubs.GetClubNameById(clubId) ?? "");
                return Redirect(_links.Url(hostId));
            }
            catch (InvalidOperationException ex)
            {
                return Redirect($"/hemortens/{year}/?notice={Uri.EscapeDataString(ex.Message)}");
            }
        }

        /// <summary>Dialogen "Flytta start" (tavla 3): skyttens starter per klass, klubbarna hen får skjuta hos, och vilka som är låsta.</summary>
        [HttpGet("min-start")]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; bara den egna startlistan")]
        public async Task<IActionResult> MyStarts(int year)
        {
            var national = Find(year, out _);
            if (national == null) return NotFound();
            var memberId = await CurrentMemberIdAsync();
            if (memberId <= 0) return Unauthorized();
            var clubs = _memberships.GetForMember(memberId).Where(m => m.MembershipStatus != "Utträdd" && m.MembershipStatus != "Avliden")
                .Select(m => new { id = m.ClubId, name = _clubs.GetClubNameById(m.ClubId) ?? $"Klubb {m.ClubId}" }).ToList();
            using var scope = _scopes.CreateScope();
            var starts = NationalEntryRows.StartsFor(scope.Database, national.Id, memberId)
                .Select(s => new
                {
                    group = s.WeaponGroup,
                    label = HpskSite.Models.NationalClasses.GetById(s.ClassKey)?.Label ?? s.ClassKey,
                    hostClubId = s.HostClubId,
                    locked = NationalEntryRows.SeriesEntered(scope.Database, s.HostCompetitionId, memberId, s.ClassKey)
                }).ToList();
            scope.Complete();
            return Json(new { clubs, starts });
        }

        /// <summary>Flyttar skyttens start i en vapengrupp till en annan av hens klubbar. Klubben prövas mot medlemskapet på servern.</summary>
        [HttpPost("flytta")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("Inloggad medlem; klubben prövas mot medlemskapet")]
        public async Task<IActionResult> MoveStart(int year, string group, int clubId)
        {
            var national = Find(year, out _);
            if (national == null) return NotFound();
            var current = await _members.GetCurrentMemberAsync();
            if (current == null || !int.TryParse(current.Id, out var memberId)) return Unauthorized();
            var r = await _entries.MoveStartAsync(national.Id, memberId, current.Name ?? "", group ?? "", clubId, _clubs.GetClubNameById(clubId) ?? "");
            if (r.Ok) _caches.RuntimeCache.Clear($"member_competitions_{memberId}");   // profilens lista är cachad i 30 s
            return Json(new { success = r.Ok, message = r.Ok ? "Starten är flyttad." : r.Error });
        }

        private const int ListPageSize = 50;

        /// <summary>
        /// Den nationella listan (steg 5). Publik först när <c>PublishAt</c> passerat (räknas ur datumet vid läsning, Expertgruppen K10);
        /// före det ser bara sajtadmin den, märkt som förhandsvisning. Utan <c>klass</c>: klasserna med antal. Med <c>klass</c>: en sida av listan
        /// (sök på namn eller klubb med <c>q</c>). Inloggad får dessutom sina egna placeringar (<c>mine</c>).
        /// </summary>
        [HttpGet("resultat")]
        [HpskSite.Services.Security.PublicEndpoint("Publik nationell lista; visas bara efter PublishAt (sajtadmin ser förhandsvisning)")]
        public async Task<IActionResult> Results(int year, string? klass = null, string? q = null, int skip = 0)
        {
            var national = Find(year, out _);
            if (national == null) return NotFound();
            var published = NationalListRows.IsPublished(national.PublishAt, DateTime.Now);
            var preview = false;
            if (!published)
            {
                if (!await _auth.IsCurrentUserAdminAsync())
                    return Json(new { published = false, publishAt = national.PublishAt?.ToString("yyyy-MM-dd") });
                preview = true;
            }

            var rules = HpskSite.Models.NationalRules.For(national.RulesYear > 0 ? national.RulesYear : national.SeasonYear);
            var all = _caches.RuntimeCache.GetCacheItem($"national-list_{national.Id}", () =>
            {
                using var scope = _scopes.CreateScope(autoComplete: true);
                return NationalListRows.Load(scope.Database, national.Id, rules?.Series ?? 6);
            }, TimeSpan.FromSeconds(60)) ?? new List<NationalListRow>();

            var byClass = all.GroupBy(r => r.ClassId).ToDictionary(g => g.Key, g => g.Count());
            var groups = HpskSite.Models.NationalClasses.PrecisionWeaponGroups.Select(w => new
            {
                group = HpskSite.Models.ShootingClasses.WeaponGroupLabel(w),
                classes = HpskSite.Models.NationalClasses.ForWeapon(w).Select(c => new { id = c.Id, name = c.Name, count = byClass.GetValueOrDefault(c.Id) }).ToList()
            }).ToList();

            var memberId = await CurrentMemberIdAsync();
            var mine = memberId <= 0 ? null : all.Where(r => r.MemberId == memberId).Select(r => new
            {
                classId = r.ClassId, label = HpskSite.Models.NationalClasses.GetById(r.ClassId)?.Label ?? r.ClassId,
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
            return Json(new { published = true, preview, groups, mine, rows = rowsOut, total, more });
        }

        private async Task<int> CurrentMemberIdAsync()
        {
            var current = await _members.GetCurrentMemberAsync();
            return current != null && int.TryParse(current.Id, out var id) ? id : 0;
        }
    }
}
