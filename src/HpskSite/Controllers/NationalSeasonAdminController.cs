using System.Globalization;
using HpskSite.Services;
using HpskSite.Services.Competitions;
using HpskSite.Services.Security;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Web.Website.Controllers;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Sajtadmins flik "Hemortens" på /admin-page (wireframens tavla 10): skapa ett år och ställ in period, anmälan, sista inmatning,
    /// publicering och läge utan SQL. Bara sajtadmin. Allt som varierar mellan åren är inställningar i <c>NationalCompetition</c>.
    /// Datumen är dagar (se <see cref="NationalSeasonRules"/>); läget byts bara enligt <see cref="NationalSeasonRules.CanChangeStatus"/>.
    /// </summary>
    public class NationalSeasonAdminController : SurfaceController
    {
        private const string Discipline = "Precision";
        private readonly IScopeProvider _scopes;
        private readonly AdminAuthorizationService _auth;
        private readonly ClubService _clubs;
        private readonly ILogger<NationalSeasonAdminController> _logger;

        public NationalSeasonAdminController(IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory, ServiceContext services,
            AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            IScopeProvider scopes, AdminAuthorizationService auth, ClubService clubs, ILogger<NationalSeasonAdminController> logger)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _scopes = scopes; _auth = auth; _clubs = clubs; _logger = logger;
        }

        private static readonly CultureInfo Sv = new("sv-SE");
        private static IActionResult Fail(string message) => new JsonResult(new { success = false, message });

        private static DateTime? Day(string? s) =>
            DateTime.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        private static string? Iso(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>Ett års inställningar som klienten ritar dem. Datum som ISO-dagar och som läsbar text.</summary>
        private object Dto(NationalSeasonSummary s, int? previousYear)
        {
            var n = s.Info;
            string? Long(DateTime? d) => d?.ToString("d MMMM yyyy", Sv);
            var hasEntries = s.Entries > 0;
            var now = DateTime.Now;
            string? Why(string to) => NationalSeasonRules.CanChangeStatus(n, to, hasEntries, now);
            return new
            {
                id = n.Id, year = n.SeasonYear, name = n.Name, status = n.Status, statusLabel = NationalSeasonRules.StatusLabel(n.Status),
                address = HpskSite.Services.Competitions.NationalDisciplines.PathFor(n),
                periodStart = Iso(n.PeriodStart), periodEnd = Iso(n.PeriodEnd),
                registrationClosesOn = Iso(n.RegistrationClosesAt), lastEntryOn = Iso(n.LastEntryAt), publishOn = Iso(n.PublishAt),
                periodText = n.PeriodStart is DateTime a && n.PeriodEnd is DateTime b ? $"{a.ToString("d MMM", Sv).Replace(".", "")} – {Long(b)}" : null,
                registrationClosesText = Long(n.RegistrationClosesAt), lastEntryText = Long(n.LastEntryAt), publishText = Long(n.PublishAt),
                feePerStart = n.FeePerStart, feeText = n.FeeText,
                feeLineText = n.FeePerStart == null ? null : NationalSeasonRules.FeeLine(n.FeePerStart) + (string.IsNullOrWhiteSpace(n.FeeText) ? "" : " · " + n.FeeText),
                entries = s.Entries, hostsClaimed = s.HostsClaimed, hostsWithCompetition = s.HostsWithCompetition,
                previousYear,
                // Bara de lägesbyten som just nu går att göra, med skälet när något inte går (visas som hjälptext, aldrig tyst).
                transitions = new[] { NationalSeasonRules.Open, NationalSeasonRules.Closed, NationalSeasonRules.Published, NationalSeasonRules.Draft }
                    .Where(t => t != n.Status)
                    .Select(t => new { to = t, label = TransitionLabel(n.Status, t), blocked = Why(t) })
                    .ToList()
            };
        }

        private static string TransitionLabel(string from, string to) => to switch
        {
            NationalSeasonRules.Open => from == NationalSeasonRules.Closed ? "Öppna anmälan igen" : "Öppna anmälan",
            NationalSeasonRules.Closed => from == NationalSeasonRules.Published ? "Tillbaka till Stängd" : "Stäng anmälan",
            NationalSeasonRules.Published => "Markera som publicerad",
            _ => "Tillbaka till utkast"
        };

        [HttpGet]
        [InCodeAuth("sajtadmin: IsCurrentUserAdminAsync")]
        public async Task<IActionResult> GetNationalSeason(int year)
        {
            if (!await _auth.IsCurrentUserAdminAsync()) return Fail("Bara sajtadministratören ställer in Hemortens.");
            using var scope = _scopes.CreateScope();
            var years = NationalSeasonRows.Years(scope.Database, Discipline).ToList();
            var thisYear = DateTime.Today.Year;
            if (!NationalSeasonRules.YearInRange(year))
            {
                // Förval: närmaste kommande år som finns, annars det senaste som finns, annars nästa år (att skapa).
                var upcoming = years.Where(y => y >= thisYear).ToList();
                year = upcoming.Count > 0 ? upcoming.Min() : years.Count > 0 ? years.Max() : thisYear + 1;
            }
            var s = NationalSeasonRows.Summary(scope.Database, Discipline, year);
            var prev = years.Where(y => y < year).DefaultIfEmpty(0).Max();
            object? hostsOpen = null;
            if (s != null)
            {
                var without = NationalHostRows.HostsWithoutCompetition(scope.Database, s.Info.Id);
                hostsOpen = without.Select(c => new { clubId = c, name = _clubs.GetClubNameById(c) ?? $"Klubb {c}" }).ToList();
            }
            scope.Complete();
            // Valbara år: de som finns + innevarande och nästa (så att nästa år går att skapa).
            var choices = years.Concat(new[] { thisYear, thisYear + 1 }).Distinct().OrderByDescending(y => y).ToList();
            return Json(new { success = true, year, years = choices, exists = s != null, season = s == null ? null : Dto(s, prev > 0 ? prev : null), previousYear = prev > 0 ? prev : (int?)null, hostsWithoutCompetition = hostsOpen });
        }

        /// <summary>Skapar året som utkast, med förra årets datum flyttade ett år fram när <paramref name="copyPrevious"/> är satt.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("sajtadmin: IsCurrentUserAdminAsync")]
        public async Task<IActionResult> CreateNationalSeason(int year, bool copyPrevious)
        {
            if (!await _auth.IsCurrentUserAdminAsync()) return Fail("Bara sajtadministratören ställer in Hemortens.");
            if (!NationalSeasonRules.YearInRange(year)) return Fail("Året är inte giltigt.");
            using var scope = _scopes.CreateScope();
            NationalCompetitionInfo? from = null;
            if (copyPrevious)
            {
                var prev = NationalSeasonRows.Years(scope.Database, Discipline).Where(y => y < year).DefaultIfEmpty(0).Max();
                from = prev > 0 ? NationalHostRows.FindBySeason(scope.Database, Discipline, prev) : null;
            }
            var input = NationalSeasonRules.CopyDates(from, year);
            var id = NationalSeasonRows.Create(scope.Database, Discipline, year, NationalSeasonRules.DefaultName(year), input);
            scope.Complete();
            if (id == 0) return Fail($"{year} finns redan.");
            _logger.LogInformation("Hemortens {Year} skapades som utkast{Copy}", year, from != null ? $" med datum från {from.SeasonYear}" : "");
            return Json(new { success = true, year, copiedFrom = from?.SeasonYear });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("sajtadmin: IsCurrentUserAdminAsync")]
        public async Task<IActionResult> SaveNationalSeason(int year, string? name, string? periodStart, string? periodEnd,
            string? registrationClosesOn, string? lastEntryOn, string? publishOn, string? feePerStart = null, string? feeText = null)
        {
            if (!await _auth.IsCurrentUserAdminAsync()) return Fail("Bara sajtadministratören ställer in Hemortens.");
            // Ett ifyllt datum som inte går att läsa vägras — annars blir det tyst inget datum.
            foreach (var (label, raw) in new[] { ("Periodens början", periodStart), ("Periodens slut", periodEnd), ("Anmälan stänger", registrationClosesOn), ("Sista inmatning", lastEntryOn), ("Resultaten publiceras", publishOn) })
                if (!string.IsNullOrWhiteSpace(raw) && Day(raw) == null) return Fail($"{label}: datumet går inte att läsa (skriv ÅÅÅÅ-MM-DD).");
            int? fee = null;
            if (!string.IsNullOrWhiteSpace(feePerStart))
            {
                if (!int.TryParse(feePerStart.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var f)) return Fail("Avgiften ska vara ett helt antal kronor (siffror, utan mellanslag).");
                fee = f;
            }
            var input = new NationalSeasonInput
            {
                PeriodStart = Day(periodStart), PeriodEnd = Day(periodEnd), RegistrationClosesOn = Day(registrationClosesOn),
                LastEntryOn = Day(lastEntryOn), PublishOn = Day(publishOn), FeePerStart = fee, FeeText = feeText
            };
            var why = NationalSeasonRules.Validate(input);
            if (why != null) return Fail(why);
            var cleanName = (name ?? "").Trim();
            if (cleanName.Length == 0) return Fail("Tävlingen behöver ett namn.");
            if (cleanName.Length > 200) return Fail("Namnet är för långt (högst 200 tecken).");

            using var scope = _scopes.CreateScope();
            var s = NationalSeasonRows.Summary(scope.Database, Discipline, year);
            if (s == null) return Fail($"{year} finns inte.");
            // Ett öppet år kan inte tappa ett datum som anmälan hänger på.
            // Bara det som TAS BORT stoppas: ett år som redan saknar ett datum (t.ex. äldre rader) ska ändå gå att döpa om eller få ett annat datum rättat.
            if (s.Info.Status != NationalSeasonRules.Draft)
            {
                var before = NationalSeasonRules.MissingToOpen(s.Info);
                var removed = NationalSeasonRules.MissingToOpen(ApplyInput(s.Info, input)).Except(before).ToList();
                if (removed.Count > 0)
                    return Fail("Ett öppnat år kan inte tappa " + string.Join(", ", removed) + ". Gå först tillbaka till utkast.");
            }
            var ok = NationalSeasonRows.Update(scope.Database, s.Info.Id, cleanName, input);
            scope.Complete();
            return ok ? Json(new { success = true }) : Fail("Året kunde inte sparas.");
        }

        private static NationalCompetitionInfo ApplyInput(NationalCompetitionInfo n, NationalSeasonInput i) => new()
        {
            Id = n.Id, SeasonYear = n.SeasonYear, Status = n.Status, IsArchived = n.IsArchived, PublishedAt = n.PublishedAt,
            PeriodStart = i.PeriodStart, PeriodEnd = i.PeriodEnd,
            RegistrationClosesAt = i.RegistrationClosesOn, LastEntryAt = i.LastEntryOn, PublishAt = i.PublishOn,
            FeePerStart = i.FeePerStart, FeeText = i.FeeText
        };

        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("sajtadmin: IsCurrentUserAdminAsync")]
        public async Task<IActionResult> SetNationalSeasonStatus(int year, string? to)
        {
            if (!await _auth.IsCurrentUserAdminAsync()) return Fail("Bara sajtadministratören ställer in Hemortens.");
            if (to is not (NationalSeasonRules.Draft or NationalSeasonRules.Open or NationalSeasonRules.Closed or NationalSeasonRules.Published)) return Fail("Okänt läge.");
            using var scope = _scopes.CreateScope();
            var s = NationalSeasonRows.Summary(scope.Database, Discipline, year);
            if (s == null) return Fail($"{year} finns inte.");
            var why = NationalSeasonRules.CanChangeStatus(s.Info, to, s.Entries > 0, DateTime.Now);
            if (why != null) return Fail(why);
            // Villkorat på det läge vi just prövade: en annan sajtadmin som hann före får ett svar i stället för en tyst överskrivning.
            if (!NationalSeasonRows.SetStatus(scope.Database, s.Info.Id, s.Info.Status, to))
                return Fail("Läget ändrades av någon annan just nu — ladda om och försök igen.");
            scope.Complete();
            _logger.LogInformation("Hemortens {Year}: läget {From} → {To}", year, s.Info.Status, to);
            return Json(new { success = true });
        }
    }
}
