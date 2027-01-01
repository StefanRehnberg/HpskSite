using System.Globalization;
using HpskSite.Services.Staffing;

namespace HpskSite.Services
{
    /// <summary>Home-page summary of a member's functionary commitments — mirrors BoardHubService, powering
    /// the "Dina funktionärsuppdrag" card next to "Ditt styrelsearbete".</summary>
    public class StaffHubService
    {
        /// <summary>How long a finished uppdrag lingers on the card. Functionaries routinely look
        /// something up in the days after a comp (who worked what, what was logged), so cutting it off
        /// at midnight is too sharp. Past ones render muted and never count as "att svara på".
        /// Shared with /mina-uppdrag, which uses it to auto-expand its "Tidigare" section.</summary>
        public const int RecentGraceDays = 3;

        private readonly StaffingService _staffing;
        private readonly StaffingSignupService _signup;
        private readonly CompetitionCalls.CompetitionManagerService _managers;
        private readonly Competitions.CompetitionLinks _links;
        private readonly Competitions.ICompetitionStore _competitions;
        private readonly ILogger<StaffHubService> _logger;

        public StaffHubService(StaffingService staffing, StaffingSignupService signup, CompetitionCalls.CompetitionManagerService managers,
            Competitions.CompetitionLinks links, Competitions.ICompetitionStore competitions, ILogger<StaffHubService> logger)
        {
            _staffing = staffing;
            _signup = signup;
            _managers = managers;
            _links = links;
            _competitions = competitions;
            _logger = logger;
        }

        public StaffHubSummary GetSummary(int memberId)
        {
            var s = new StaffHubSummary();
            var today = DateTime.Today;
            var cutoff = today.AddDays(-RecentGraceDays);
            try
            {
                foreach (var g in _staffing.GetMyAssignments(memberId))
                {
                    if (g.Assignments.Count == 0) continue;
                    var day = ParseDay(g.CompDate);
                    if (day != null && day < cutoff) continue;      // long over — lives on /mina-uppdrag
                    var isPast = day != null && day < today;
                    s.Assignments.Add(new StaffHubItem
                    {
                        CompetitionId = g.CompetitionId,
                        SignupPath = g.SignupPath,
                        CompName = g.CompName,
                        CompDate = g.CompDate,
                        IsPast = isPast,
                        RoleSummary = string.Join(", ", g.Assignments.Select(a => a.RoleName).Distinct()),
                        OtherRoles = string.Join(", ", g.Assignments.Where(a => a.RoleKey != "tavlingsledning").Select(a => a.RoleName).Distinct()),
                    });
                }
                AddManagerRows(s, memberId, today);
                // En rad per öppning, så att varje tävling har en egen länk. Visas i "Tävlingar som behöver hjälp", aldrig bland uppdragen.
                s.OpenItems = OpenItems(memberId, today);

                // Upcoming first (in GetMyAssignments' order), the recent-past tail newest-first.
                s.Assignments = s.Assignments.Where(a => !a.IsPast)
                    .Concat(s.Assignments.Where(a => a.IsPast).OrderByDescending(a => a.CompDate, StringComparer.Ordinal))
                    .ToList();
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Medlem {Member}: startsidans funktionärsuppdrag kunde inte läsas.", memberId); /* never break the home page */ }
            return s;
        }

        // Volunteering for a finished comp is pointless, so open sign-ups get no grace window.
        private List<StaffHubItem> OpenItems(int memberId, DateTime today) => _signup.GetOpenSignups(memberId)
            .Where(o => { var d = ParseDay(o.CompDate); return d == null || d >= today; })
            .Select(o => new StaffHubItem
            {
                CompetitionId = o.CompetitionId,
                SignupPath = o.PlanningId > 0 ? $"/bemanna?p={o.PlanningId}" : $"/bemanna?c={o.CompetitionId}",
                CompName = o.CompName,
                CompDate = o.CompDate,
            }).ToList();

        /// <summary>
        /// Klubbsidans ruta: de tävlingar KLUBBEN arrangerar som söker funktionärer och där medlemmen kan anmäla sig. En tävling som söker i hela kretsen
        /// syns alltså bara på arrangörens sida, inte på varje klubbs.
        /// </summary>
        public List<StaffHubItem> OpenSignupsForClub(int memberId, int clubId)
        {
            if (memberId <= 0 || clubId <= 0) return new();
            try
            {
                return OpenItems(memberId, DateTime.Today).Where(o => o.CompetitionId > 0 && _competitions.Get(o.CompetitionId)?.ClubId == clubId).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Klubb {Club}, medlem {Member}: tävlingar som söker funktionärer kunde inte läsas.", clubId, memberId);
                return new();   // klubbsidan klarar sig utan
            }
        }

        /// <summary>
        /// Tävlingar där medlemmen är utsedd till tävlingsledare: raden får texten och knappen Tacka nej. De flesta finns redan bland uppdragen (rostern);
        /// en tävlingsledare som bara står i tävlingens egen lista (ingen planering ännu) får en egen rad. Eget skydd: ett fel här tar inte bort uppdragen.
        /// </summary>
        private void AddManagerRows(StaffHubSummary s, int memberId, DateTime today)
        {
            try
            {
                foreach (var c in _managers.MemberRows(memberId, today).Where(r => r.State == "appointed").Select(r => r.Comp))
                {
                    var item = s.Assignments.FirstOrDefault(a => a.CompetitionId == c.Id);
                    if (item == null)
                    {
                        item = new StaffHubItem
                        {
                            CompetitionId = c.Id,
                            SignupPath = _links.Url(c.Id),
                            CompName = c.DisplayName,
                            CompDate = c.CompetitionDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        };
                        s.Assignments.Add(item);
                    }
                    item.IsManager = true;
                    item.RoleSummary = "Du är utsedd till tävlingsledare" + (item.OtherRoles.Length > 0 ? " · " + item.OtherRoles : "");
                }
                s.Assignments = s.Assignments.OrderBy(a => a.CompDate == null).ThenBy(a => a.CompDate, StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Medlem {Member}: uppdragen som tävlingsledare kunde inte läsas.", memberId); }
        }

        /// <summary>The competition day, or null when undated. Undated comps are always kept — we can't
        /// tell whether they're over, and silently hiding a real commitment is the worse failure.</summary>
        private static DateTime? ParseDay(string? compDate) =>
            DateTime.TryParseExact(compDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d.Date : null;
    }

    public class StaffHubSummary
    {
        /// <summary>Det medlemmen har åtagit sig ("Dina funktionärsuppdrag").</summary>
        public List<StaffHubItem> Assignments { get; set; } = new();
        /// <summary>Alla öppna anmälningar, i datumordning ("Tävlingar som behöver hjälp").</summary>
        public List<StaffHubItem> OpenItems { get; set; } = new();

        /// <summary>
        /// The rows this card should still show once the home page's "Ditt schema" card has taken over
        /// some competitions — pass it that card's <c>ShownCompetitionIds</c> (null = suppress nothing).
        /// A manager row stays: the schedule card has no "Tacka nej".
        ///
        /// Lives here rather than in the view on purpose: the equivalent Razor needed explicit generic
        /// type arguments, which Razor mis-parses as HTML tags inside an @ code block.
        /// </summary>
        public List<StaffHubItem> VisibleRows(HashSet<int>? suppressedCompetitionIds)
        {
            if (suppressedCompetitionIds == null || suppressedCompetitionIds.Count == 0) return Assignments;
            return Assignments
                .Where(a => a.IsManager || !suppressedCompetitionIds.Contains(a.CompetitionId))
                .ToList();
        }
    }

    public class StaffHubItem
    {
        public int CompetitionId { get; set; }
        /// <summary>P2b: /bemanna?p= för en planering, /bemanna?c= annars.</summary>
        public string SignupPath { get; set; } = "";
        public string CompName { get; set; } = "";
        public string? CompDate { get; set; }
        public string RoleSummary { get; set; } = "";
        /// <summary>Rollerna utom tävlingsledning.</summary>
        public string OtherRoles { get; set; } = "";
        /// <summary>Medlemmen är utsedd till tävlingsledare och kan tacka nej.</summary>
        public bool IsManager { get; set; }
        /// <summary>Comp day has passed but it's still inside the grace window — show it muted.</summary>
        public bool IsPast { get; set; }
    }
}
