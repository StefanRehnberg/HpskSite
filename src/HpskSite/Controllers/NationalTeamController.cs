using HpskSite.Models;
using HpskSite.Services;
using HpskSite.Services.Competitions;
using HpskSite.Services.Security;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Web.Website.Controllers;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    public class NationalCreateTeamRequest
    {
        public int NationalId { get; set; }
        public int ClubId { get; set; }
        public string TeamKind { get; set; } = "";
        public int[]? MemberIds { get; set; }
        public int[]? SpareIds { get; set; }
        /// <summary>Lagets eget namn. Tomt = det härledda namnet ("Förening Lag A").</summary>
        public string? TeamName { get; set; }
    }

    public class NationalUpdateTeamRequest
    {
        public int TeamId { get; set; }
        /// <summary>Lagets eget namn. Tomt = det härledda namnet. Skickas alltid med och gäller som det är.</summary>
        public string? TeamName { get; set; }
        public int[]? MemberIds { get; set; }
        public int[]? SpareIds { get; set; }
    }

    public class NationalDeleteTeamRequest { public int TeamId { get; set; } }

    /// <summary>
    /// Hemortens lag (steg 5, tavla 11): Laganmälan på klubbens värdtävling för rikstävlingens föranmälda lag (Lag A, B, C och damlaget).
    /// Lagen är NATIONELLA (de bor på <c>NationalCompetition</c>) eftersom lagets skyttar har sina kort hos klubbarnas olika värdtävlingar.
    /// Svarens form följer <c>CompetitionTeamController</c> så att Laganmälan känns igen. Reglerna ligger i <see cref="NationalTeamRules"/>.
    /// Ingen faktura skapas: lagavgiften betalas via klubben till förbundet och räknas i "Att betala till förbundet".
    /// </summary>
    [InCodeAuth("varje åtgärd kräver inloggad medlem; ändring kräver föreningens medlem, klubbadministratör, kretsadministratör eller sajtadmin (se CanManageClub)")]
    public class NationalTeamController : SurfaceController
    {
        private readonly IScopeProvider _scopes;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _memberService;
        private readonly AdminAuthorizationService _auth;
        private readonly ClubService _clubs;
        private readonly ILogger<NationalTeamController> _logger;

        public NationalTeamController(IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory, ServiceContext services,
            AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            IScopeProvider scopes, IMemberManager memberManager, IMemberService memberService, AdminAuthorizationService auth, ClubService clubs,
            ILogger<NationalTeamController> logger)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _scopes = scopes; _memberManager = memberManager; _memberService = memberService; _auth = auth; _clubs = clubs; _logger = logger;
        }

        private static IActionResult Fail(string message) => new JsonResult(new { success = false, message });

        private async Task<(Umbraco.Cms.Core.Models.IMember? Member, int PrimaryClubId)> CurrentAsync()
        {
            var current = await _memberManager.GetCurrentMemberAsync();
            if (current == null) return (null, 0);
            var data = _memberService.GetByEmail(current.Email ?? "");
            if (data == null) return (null, 0);
            int.TryParse(data.GetValue<string>("primaryClubId"), out var primary);
            return (data, primary);
        }

        /// <summary>Samma regel som Laganmälan på andra tävlingar: sajtadmin, klubb-/kretsadmin för föreningen, eller en medlem vars HUVUDklubb är föreningen.</summary>
        private async Task<bool> CanManageClub(int clubId, int primaryClubId)
        {
            if (clubId <= 0) return false;
            if (await _auth.IsCurrentUserAdminAsync()) return true;
            if (await _auth.IsClubAdminForClub(clubId)) return true;
            return primaryClubId == clubId;
        }

        private NationalCompetitionInfo? VisibleNational(Umbraco.Cms.Infrastructure.Scoping.IScope scope, int nationalId)
        {
            var n = NationalHostRows.GetCompetition(scope.Database, nationalId);
            return n == null || n.IsArchived || n.Status == "Draft" ? null : n;
        }

        private string ClubName(int clubId) => HpskSite.Helpers.ClubNameHelper.Shorten(_clubs.GetClubNameById(clubId) ?? $"Klubb {clubId}");

        private Dictionary<int, string> NamesOf(IEnumerable<int> memberIds)
        {
            var ids = memberIds.Distinct().ToArray();
            return ids.Length == 0 ? new() : _memberService.GetAllMembers(ids).ToDictionary(m => m.Id, m => m.Name ?? "");
        }

        // ── Läsa ───────────────────────────────────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> GetTeams(int nationalId)
        {
            try
            {
                var (member, primary) = await CurrentAsync();
                if (member == null) return Fail("Du måste vara inloggad.");
                var isAdmin = await _auth.IsCurrentUserAdminAsync();

                using var scope = _scopes.CreateScope();
                var n = VisibleNational(scope, nationalId);
                if (n == null) return Fail("Rikstävlingen finns inte.");
                var teams = NationalTeamRows.Teams(scope.Database, nationalId);
                var members = NationalTeamRows.Members(scope.Database, teams.Select(t => t.Id).ToList());
                scope.Complete();

                var names = NamesOf(members.Select(m => m.MemberId));
                var rows = new List<object>();
                foreach (var t in teams)
                {
                    var kind = NationalTeamRules.Kind(n.Discipline, t.TeamKind);
                    if (kind == null) continue;
                    var ms = members.Where(m => m.TeamId == t.Id).OrderBy(m => m.SortOrder).ToList();
                    var ordinary = ms.Count(m => !m.IsSpare);
                    rows.Add(new
                    {
                        id = t.Id, teamKind = kind.Key, kindLabel = kind.Label, clubId = t.ClubId, clubName = ClubName(t.ClubId),
                        teamName = NationalTeamRules.DisplayName(ClubName(t.ClubId), kind, t.TeamName), defaultName = NationalTeamRules.TeamName(ClubName(t.ClubId), kind),
                        customName = NationalTeamRules.NormalizeName(t.TeamName), named = kind.Named,
                        count = ms.Count, maxTotal = kind.MaxTotal, missing = NationalTeamRules.Missing(kind, ordinary),
                        canManage = await CanManageClub(t.ClubId, primary),
                        members = ms.Select(m => new { memberId = m.MemberId, name = names.GetValueOrDefault(m.MemberId, ""), isSpare = m.IsSpare })
                    });
                }
                return Json(new
                {
                    success = true, teams = rows,
                    kinds = NationalTeamRules.KindsFor(n.Discipline).Select(k => new { key = k.Key, label = k.Label, weaponGroup = k.WeaponGroup, startSlot = k.StartSlot, coreMembers = k.CoreMembers, maxSpares = k.MaxSpares, named = k.Named }),
                    closedText = NationalTeamRules.ClosedText(n, DateTime.Now, isAdmin),
                    feePerTeam = n.FeePerTeam
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hemortens: kunde inte hämta lag för {NationalId}", nationalId);
                return Fail("Kunde inte hämta lag.");
            }
        }

        /// <summary>Föreningens skyttar i rikstävlingen med sina starter (vapengrupp, klass, värdtävling, kortets läge) och de lag de redan ingår i.</summary>
        [HttpGet]
        public async Task<IActionResult> GetClubShooters(int nationalId, int clubId)
        {
            try
            {
                var (member, _) = await CurrentAsync();
                if (member == null) return Fail("Du måste vara inloggad.");

                using var scope = _scopes.CreateScope();
                var n = VisibleNational(scope, nationalId);
                if (n == null) return Fail("Rikstävlingen finns inte.");
                var starts = NationalTeamRows.ClubShooters(scope.Database, nationalId, clubId);
                var memberIds = starts.Select(s => s.MemberId).Distinct().ToList();
                var inTeams = NationalTeamRows.MemberTeams(scope.Database, nationalId, memberIds);
                var cards = starts.Select(s => s.HostCompetitionId).Distinct().ToDictionary(h => h, h => NationalTeamRows.CardStates(scope.Database, h));
                var teamsById = NationalTeamRows.Teams(scope.Database, nationalId).ToDictionary(t => t.Id);
                scope.Complete();

                var names = NamesOf(memberIds);
                var shooters = memberIds.Select(id => new
                {
                    memberId = id,
                    name = names.GetValueOrDefault(id, ""),
                    starts = starts.Where(s => s.MemberId == id).Select(s => new
                    {
                        weaponGroup = s.WeaponGroup, startSlot = s.StartSlot, classKey = s.ClassKey,
                        classLabel = NationalResultTables.LabelOf(s.ClassKey, n.Discipline),
                        hostCompetitionId = s.HostCompetitionId, hostName = s.HostClubId > 0 ? ClubName(s.HostClubId) : s.HostName,
                        card = cards[s.HostCompetitionId].GetValueOrDefault((id, NationalCardRows.Norm(s.ClassKey)), "none")
                    }),
                    inTeams = inTeams.Where(t => t.MemberId == id && teamsById.ContainsKey(t.TeamId)).Select(t =>
                    {
                        var team = teamsById[t.TeamId]; var kind = NationalTeamRules.Kind(n.Discipline, t.TeamKind);
                        return new { teamId = t.TeamId, weaponGroup = kind?.WeaponGroup ?? "", startSlot = kind?.StartSlot ?? "", teamName = kind == null ? "" : NationalTeamRules.DisplayName(ClubName(team.ClubId), kind, team.TeamName) };
                    })
                }).OrderBy(s => s.name, StringComparer.CurrentCultureIgnoreCase).ToList();
                return Json(new { success = true, shooters });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hemortens: kunde inte hämta föreningens skyttar {NationalId}/{ClubId}", nationalId, clubId);
                return Fail("Kunde inte hämta skyttarna.");
            }
        }

        // ── Skriva ─────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Prövar lagets namn mot föreningens övriga lag i rikstävlingen (utom <paramref name="exceptTeamId"/>). Svarar ett meddelande, eller null.</summary>
        private string? CheckName(Umbraco.Cms.Infrastructure.Scoping.IScope scope, NationalCompetitionInfo n, int clubId, NationalTeamKind kind, string? customName, int exceptTeamId)
        {
            var club = ClubName(clubId);
            var others = NationalTeamRows.Teams(scope.Database, n.Id, clubId).Where(t => t.Id != exceptTeamId)
                .Select(t => NationalTeamRules.Kind(n.Discipline, t.TeamKind) is { } k ? NationalTeamRules.DisplayName(club, k, t.TeamName) : "");
            return NationalTeamRules.NameError(customName, NationalTeamRules.DisplayName(club, kind, customName), others);
        }

        /// <summary>Prövar uppställningen mot databasen: skyttarnas anmälan för föreningen, start i vapengruppen och lag de redan ingår i (utom <paramref name="exceptTeamId"/>).</summary>
        private string? CheckRoster(Umbraco.Cms.Infrastructure.Scoping.IScope scope, NationalCompetitionInfo n, int clubId, NationalTeamKind kind,
            IReadOnlyList<int> memberIds, IReadOnlyCollection<int> spareIds, int exceptTeamId)
        {
            var starts = NationalTeamRows.ClubShooters(scope.Database, n.Id, clubId);
            var teams = NationalTeamRows.Teams(scope.Database, n.Id).ToDictionary(t => t.Id);
            var names = NamesOf(memberIds);
            var candidates = new Dictionary<int, NationalTeamRules.Candidate>();
            foreach (var id in memberIds.Distinct())
            {
                var mine = starts.Where(s => s.MemberId == id).ToList();
                string? blocked = null;
                foreach (var t in NationalTeamRows.MemberTeams(scope.Database, n.Id, new[] { id }))
                {
                    if (t.TeamId == exceptTeamId || !teams.TryGetValue(t.TeamId, out var other)) continue;
                    var otherKind = NationalTeamRules.Kind(n.Discipline, t.TeamKind);
                    if (otherKind != null && otherKind.StartSlot == kind.StartSlot)
                        blocked = $"{names.GetValueOrDefault(id, "Skytten")} ingår redan i {NationalTeamRules.DisplayName(ClubName(other.ClubId), otherKind, other.TeamName)}. En skytt kan bara ingå i ett lag per {(kind.StartSlot == kind.WeaponGroup ? "vapengrupp" : "lagtävling")}.";
                }
                candidates[id] = new NationalTeamRules.Candidate(id, mine.Count > 0, mine.Any(s => s.StartSlot == kind.StartSlot), blocked);
            }
            return NationalTeamRules.Validate(kind, memberIds, spareIds, candidates);
        }

        [HttpPost]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> CreateTeam([FromBody] NationalCreateTeamRequest request)
        {
            try
            {
                if (request == null || request.ClubId <= 0) return Fail("Välj en förening för laget.");
                var (member, primary) = await CurrentAsync();
                if (member == null) return Fail("Du måste vara inloggad.");
                if (!await CanManageClub(request.ClubId, primary)) return Fail("Du kan bara skapa lag för din egen förening.");
                var memberIds = (request.MemberIds ?? Array.Empty<int>()).ToList();
                var spareIds = (request.SpareIds ?? Array.Empty<int>()).Distinct().ToList();

                using var scope = _scopes.CreateScope();
                var n = VisibleNational(scope, request.NationalId);
                if (n == null) return Fail("Rikstävlingen finns inte.");
                var kind = NationalTeamRules.Kind(n.Discipline, request.TeamKind);
                if (kind == null) return Fail("Välj en lagtävling.");
                var closed = NationalTeamRules.ClosedText(n, DateTime.Now, await _auth.IsCurrentUserAdminAsync());
                if (closed != null) return Fail(closed);

                var error = CheckRoster(scope, n, request.ClubId, kind, memberIds, spareIds, 0);
                if (error != null) return Fail(error);
                var custom = kind.Named ? NationalTeamRules.NormalizeName(request.TeamName) : null;
                var nameError = CheckName(scope, n, request.ClubId, kind, custom, 0);
                if (nameError != null) return Fail(nameError);
                var id = NationalTeamRows.Create(scope.Database, n.Id, request.ClubId, kind.Key, memberIds, spareIds, custom);
                if (id == 0) return Fail($"{ClubName(request.ClubId)} har redan ett {kind.Label}. Ändra det laget i stället.");
                if (id < 0) return Fail($"Föreningen har redan ett lag som heter \"{custom}\". Välj ett annat namn.");
                scope.Complete();

                var name = NationalTeamRules.DisplayName(ClubName(request.ClubId), kind, custom);
                var fee = NationalTeamRules.FeeSentence(n.FeePerTeam);
                return Json(new { success = true, teamId = id, message = $"{name} har skapats." + (fee == null ? "" : " " + fee) });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hemortens: kunde inte skapa lag");
                return Fail("Ett fel uppstod vid skapande av lag.");
            }
        }

        [HttpPost]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> UpdateTeam([FromBody] NationalUpdateTeamRequest request)
        {
            try
            {
                var (member, primary) = await CurrentAsync();
                if (member == null) return Fail("Du måste vara inloggad.");

                using var scope = _scopes.CreateScope();
                var team = request == null ? null : NationalTeamRows.Get(scope.Database, request.TeamId);
                if (team == null) return Fail("Laget hittades inte.");
                if (!await CanManageClub(team.ClubId, primary)) return Fail("Du har inte behörighet att ändra det här laget.");
                var n = VisibleNational(scope, team.NationalId);
                if (n == null) return Fail("Rikstävlingen finns inte.");
                var kind = NationalTeamRules.Kind(n.Discipline, team.TeamKind);
                if (kind == null || !kind.Named) return Fail("Det här laget namnges inte.");
                var closed = NationalTeamRules.ClosedText(n, DateTime.Now, await _auth.IsCurrentUserAdminAsync());
                if (closed != null) return Fail(closed);

                var memberIds = (request!.MemberIds ?? Array.Empty<int>()).ToList();
                var spareIds = (request.SpareIds ?? Array.Empty<int>()).Distinct().ToList();
                var error = CheckRoster(scope, n, team.ClubId, kind, memberIds, spareIds, team.Id);
                if (error != null) return Fail(error);
                var custom = NationalTeamRules.NormalizeName(request.TeamName);
                var nameError = CheckName(scope, n, team.ClubId, kind, custom, team.Id);
                if (nameError != null) return Fail(nameError);
                if (!NationalTeamRows.Rename(scope.Database, team.Id, custom)) return Fail($"Föreningen har redan ett lag som heter \"{custom}\". Välj ett annat namn.");
                NationalTeamRows.ReplaceMembers(scope.Database, team.Id, memberIds, spareIds);
                scope.Complete();
                return Json(new { success = true, message = $"{NationalTeamRules.DisplayName(ClubName(team.ClubId), kind, custom)} har uppdaterats." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hemortens: kunde inte uppdatera lag");
                return Fail("Ett fel uppstod vid uppdatering av lag.");
            }
        }

        [HttpPost]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> DeleteTeam([FromBody] NationalDeleteTeamRequest request)
        {
            try
            {
                var (member, primary) = await CurrentAsync();
                if (member == null) return Fail("Du måste vara inloggad.");

                using var scope = _scopes.CreateScope();
                var team = request == null ? null : NationalTeamRows.Get(scope.Database, request.TeamId);
                if (team == null) return Fail("Laget hittades inte.");
                if (!await CanManageClub(team.ClubId, primary)) return Fail("Du har inte behörighet att ta bort det här laget.");
                var n = VisibleNational(scope, team.NationalId);
                if (n == null) return Fail("Rikstävlingen finns inte.");
                var kind = NationalTeamRules.Kind(n.Discipline, team.TeamKind);
                var closed = NationalTeamRules.ClosedText(n, DateTime.Now, await _auth.IsCurrentUserAdminAsync());
                if (closed != null) return Fail(closed);

                NationalTeamRows.Delete(scope.Database, team.Id);
                scope.Complete();
                var name = kind == null ? "Laget" : NationalTeamRules.DisplayName(ClubName(team.ClubId), kind, team.TeamName);
                return Json(new { success = true, message = kind is { Named: false } ? $"Anmälan av {name} har tagits bort." : $"{name} har tagits bort." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hemortens: kunde inte ta bort lag");
                return Fail("Ett fel uppstod.");
            }
        }
    }
}
