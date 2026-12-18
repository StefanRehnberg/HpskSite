using HpskSite.CompetitionTypes.Common;
using HpskSite.Models;
using HpskSite.Models.Competitions;
using HpskSite.Services.Hosting;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingen på hemortens banor, steg 3: klubbens värdtävling skapas av sig själv när första skytten tävlar eller skjuter där.
    /// <para>Idempotent och kraschsäker: <c>DatabaseLock national-host:{säsong}:{klubb}</c> håller en skapare åt gången; anspråket
    /// (<c>NationalClubHost</c>) skrivs först, och en tävling som skapades innan id:t hann sparas (krasch) hittas igen på (säsong, klubb, tillfälle 1)
    /// i stället för att skapas en gång till.</para>
    /// <para>Värdtävlingen är en vanlig precisionstävling men dold ur alla vanliga listor (<c>includeNational</c>) och normaliserad av
    /// <see cref="NationalCompetitionRules"/>: ingen avgift, inga medaljer, ingen sammanslagning. Perioden är tävlingens datum (periodtävling).</para>
    /// </summary>
    public class NationalHostService
    {
        private readonly IScopeProvider _scopes;
        private readonly ICompetitionStore _competitions;
        private readonly DatabaseLock _lock;
        private readonly ILogger<NationalHostService> _logger;

        public NationalHostService(IScopeProvider scopes, ICompetitionStore competitions, DatabaseLock dbLock, ILogger<NationalHostService> logger)
        {
            _scopes = scopes;
            _competitions = competitions;
            _lock = dbLock;
            _logger = logger;
        }

        /// <summary>Värdtävlingens namn: den nationella tävlingens namn och klubben.</summary>
        public static string HostName(string nationalName, string clubName) =>
            string.IsNullOrWhiteSpace(clubName) ? nationalName : $"{nationalName} – {clubName}";

        /// <summary>
        /// Klubbens första värdtävling (tillfälle 1), som skapas om den saknas. Kastar <see cref="InvalidOperationException"/> med ett
        /// meddelande som kan visas när den nationella tävlingen inte finns, är arkiverad eller saknar regler/period, eller när skapandet pågår.
        /// </summary>
        public async Task<int> EnsureHostAsync(int nationalId, int clubId, string clubName)
        {
            if (nationalId <= 0 || clubId <= 0) throw new InvalidOperationException("Klubben eller tävlingen saknas.");

            await using var lease = await _lock.TryAcquireAsync($"national-host:{nationalId}:{clubId}", TimeSpan.FromSeconds(10));
            if (lease == null) throw new InvalidOperationException("Klubbens Hemortens-tävling håller på att skapas. Försök igen om en stund.");

            NationalCompetitionInfo national;
            int existing;
            using (var scope = _scopes.CreateScope())
            {
                national = NationalHostRows.GetCompetition(scope.Database, nationalId)
                           ?? throw new InvalidOperationException("Hemortens Banor finns inte.");
                if (national.IsArchived) throw new InvalidOperationException("Hemortens Banor är arkiverat.");
                existing = NationalHostRows.ClaimHost(scope.Database, nationalId, clubId);
                scope.Complete();
            }
            if (existing > 0 && _competitions.GetSaved(existing) != null) return existing;

            if (NationalRules.For(national.RulesYear) == null || national.PeriodStart == null || national.PeriodEnd == null)
                throw new InvalidOperationException("Hemortens Banor saknar regler eller period.");

            // Kraschåterhämtning: en värdtävling kan finnas utan att id:t sparats.
            var found = _competitions.List(includeDrafts: true, includeNational: true)
                .FirstOrDefault(c => c.NationalSeasonId == nationalId && c.ClubId == clubId && c.NationalOccasionNo == 1);
            var competitionId = found?.Id ?? 0;
            if (competitionId == 0)
            {
                using (var scope = _scopes.CreateScope())
                {
                    NationalHostRows.MarkCreating(scope.Database, nationalId, clubId);
                    scope.Complete();
                }
                var from = national.PeriodStart.Value.Date;
                var to = national.PeriodEnd.Value.Date;
                var created = _competitions.Create(null, HostName(national.Name, clubName), c =>
                {
                    c.IsVisible = true;
                    c.IsDraft = false;
                    c.ClubId = clubId;
                    c.CompetitionType = national.Discipline;
                    c.CompetitionName = HostName(national.Name, clubName);
                    c.CompetitionLevel = CompetitionLevel.Forening;
                    c.CompetitionDate = from;
                    c.CompetitionEndDate = to;
                    c.NumberOfSeriesOrStations = NationalRules.For(national.RulesYear)!.Series;
                    c.NationalSeasonId = nationalId;
                    c.NationalOccasionNo = 1;
                    c.RegistrationCloseDate = NationalRegistrationClosing.DefaultClubCloseDate(national.RegistrationClosesAt);   // klubben ändrar själv, aldrig efter förbundets
                    NationalCompetitionRules.Normalize(c, from, to);
                });
                if (created.PublishProblem != null || created.Record == null)
                    throw new InvalidOperationException(created.PublishProblem ?? "Klubbens Hemortens-tävling skapades inte.");
                competitionId = created.Record.Id;
                _logger.LogInformation("Rikstävlingen {National}: värdtävling {Competition} skapad för klubb {Club}", nationalId, competitionId, clubId);
            }

            using (var scope = _scopes.CreateScope())
            {
                NationalHostRows.SetDefaultCompetition(scope.Database, nationalId, clubId, competitionId);
                scope.Complete();
            }
            return competitionId;
        }

        /// <summary>Största antalet tillfällen en klubb kan ha i en rikstävling (skydd mot en skenande knapp).</summary>
        public const int MaxOccasions = 20;

        /// <summary>
        /// Klubbens "Lägg till tillfälle" (tavla 4): ytterligare en värdtävling, med nästa tillfälle (2, 3 …) och perioden som datum; klubben ändrar
        /// dagarna med den vanliga Redigera tävlingen. Namnet bär tillfället: "… – Klubb (2)". Ett tillfälle åt gången per klubb (lås).
        /// </summary>
        public async Task<int> AddOccasionAsync(int nationalId, int clubId, string clubName)
        {
            await EnsureHostAsync(nationalId, clubId, clubName);   // klubbens första tillfälle finns alltid före det andra

            await using var lease = await _lock.TryAcquireAsync($"national-occasion:{nationalId}:{clubId}", TimeSpan.FromSeconds(10));
            if (lease == null) throw new InvalidOperationException("Ett tillfälle håller på att läggas till. Försök igen om en stund.");

            NationalCompetitionInfo national;
            using (var scope = _scopes.CreateScope())
            {
                national = NationalHostRows.GetCompetition(scope.Database, nationalId) ?? throw new InvalidOperationException("Hemortens Banor finns inte.");
                scope.Complete();
            }
            if (national.IsArchived) throw new InvalidOperationException("Hemortens Banor är arkiverat.");
            if (NationalRules.For(national.RulesYear) == null || national.PeriodStart == null || national.PeriodEnd == null)
                throw new InvalidOperationException("Hemortens Banor saknar regler eller period.");

            var mine = _competitions.List(includeDrafts: true, includeNational: true)
                .Where(c => c.NationalSeasonId == nationalId && c.ClubId == clubId).ToList();
            var next = (mine.Count == 0 ? 0 : mine.Max(c => c.NationalOccasionNo)) + 1;
            if (next > MaxOccasions) throw new InvalidOperationException($"En klubb kan ha högst {MaxOccasions} tillfällen i Hemortens.");

            var from = national.PeriodStart.Value.Date;
            var to = national.PeriodEnd.Value.Date;
            var name = OccasionName(national.Name, clubName, next);
            var created = _competitions.Create(null, name, c =>
            {
                c.IsVisible = true;
                c.IsDraft = false;
                c.ClubId = clubId;
                c.CompetitionType = national.Discipline;
                c.CompetitionName = name;
                c.CompetitionLevel = CompetitionLevel.Forening;
                c.CompetitionDate = from;
                c.CompetitionEndDate = to;
                c.NumberOfSeriesOrStations = NationalRules.For(national.RulesYear)!.Series;
                c.NationalSeasonId = nationalId;
                c.NationalOccasionNo = next;
                c.RegistrationCloseDate = NationalRegistrationClosing.DefaultClubCloseDate(national.RegistrationClosesAt);
                NationalCompetitionRules.Normalize(c, from, to);
            });
            if (created.PublishProblem != null || created.Record == null)
                throw new InvalidOperationException(created.PublishProblem ?? "Tillfället skapades inte.");
            _logger.LogInformation("Rikstävlingen {National}: tillfälle {Occasion} ({Competition}) skapat för klubb {Club}", nationalId, next, created.Record.Id, clubId);
            return created.Record.Id;
        }

        /// <summary>Tillfälle 1 heter som värdtävlingen; från 2 bär namnet tillfället.</summary>
        public static string OccasionName(string nationalName, string clubName, int occasionNo) =>
            occasionNo <= 1 ? HostName(nationalName, clubName) : $"{HostName(nationalName, clubName)} ({occasionNo})";
    }
}
