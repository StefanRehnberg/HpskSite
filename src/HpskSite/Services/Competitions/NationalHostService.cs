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
        private readonly HpskSite.Services.CompetitionFees.CompetitionFeeService _fees;

        public NationalHostService(IScopeProvider scopes, ICompetitionStore competitions, DatabaseLock dbLock, ILogger<NationalHostService> logger,
            HpskSite.Services.CompetitionFees.CompetitionFeeService fees)
        {
            _scopes = scopes;
            _competitions = competitions;
            _lock = dbLock;
            _logger = logger;
            _fees = fees;
        }

        /// <summary>
        /// Skytten betalar klubben, och klubben ska kunna se vem som betalat: betalningsintyget ("Jag har betalat") är PÅ som förval på
        /// en ny värdtävling (Stefan 2026-12-18). Klubben kan stänga av det i Betalning. Ett fel (kolumnen saknas före migreringen) fäller inte skapandet.
        /// </summary>
        private void DefaultPaymentClaim(int competitionId)
        {
            try { _fees.SetRequirePaymentClaim(competitionId, true, 0); }
            catch (Exception ex) { _logger.LogWarning(ex, "Hemortens: betalningsintyget kunde inte slås på som förval för {Competition}", competitionId); }
        }

        /// <summary>Klubbens påslag per start (0 = inget).</summary>
        public int Surcharge(int nationalId, int clubId)
        {
            using var scope = _scopes.CreateScope();
            var v = NationalHostRows.Surcharge(scope.Database, nationalId, clubId);
            scope.Complete();
            return v;
        }

        /// <summary>
        /// Sparar klubbens påslag och räknar om avgiften på klubbens värdtävlingar i den nationella tävlingen (alla tillfällen).
        /// Förbundets avgift ändras aldrig härifrån. Bara anmälningar som görs efter ändringen får det nya beloppet: avgiftsraderna
        /// för redan gjorda anmälningar står kvar (en skytt som redan betalat får inte en ny skuld).
        /// </summary>
        public void SetSurcharge(int nationalId, int clubId, int amount)
        {
            if (amount < 0 || amount > NationalFeeRules.MaxSurcharge) throw new InvalidOperationException($"Påslaget ska vara mellan 0 och {NationalFeeRules.MaxSurcharge} kr.");
            using (var scope = _scopes.CreateScope())
            {
                NationalHostRows.SetSurcharge(scope.Database, nationalId, clubId, amount);
                scope.Complete();
            }
            SyncFees(nationalId, clubId);
        }

        /// <summary>
        /// Lägger avgiften på värdtävlingarna: förbundets avgift per start plus klubbens påslag. Utan <paramref name="onlyClubId"/> gäller det alla klubbar
        /// (sajtadmin ändrade årets avgift). Idempotent: en tävling som redan har rätt värde skrivs inte. Svarar antalet tävlingar som ändrades.
        /// </summary>
        public int SyncFees(int nationalId, int? onlyClubId = null)
        {
            NationalCompetitionInfo? national;
            IReadOnlyDictionary<int, int> surcharges;
            using (var scope = _scopes.CreateScope())
            {
                national = NationalHostRows.GetCompetition(scope.Database, nationalId);
                surcharges = NationalHostRows.Surcharges(scope.Database, nationalId);
                scope.Complete();
            }
            if (national == null) return 0;
            var changed = 0;
            foreach (var c in _competitions.List(includeDrafts: true, includeNational: true).Where(x => x.NationalSeasonId == nationalId))
            {
                if (onlyClubId is int only && c.ClubId != only) continue;
                var want = NationalFeeRules.RegistrationFeeText(national.FeePerStart, surcharges.GetValueOrDefault(c.ClubId));
                if (string.Equals(c.RegistrationFee, want, StringComparison.Ordinal)) continue;
                _competitions.Update(c.Id, null, info => info.RegistrationFee = want);
                changed++;
            }
            if (changed > 0) _logger.LogInformation("Hemortens {National}: avgiften lades på {Count} värdtävlingar", nationalId, changed);
            return changed;
        }

        /// <summary>Värdtävlingens namn: den nationella tävlingens namn och klubben.</summary>
        public static string HostName(string nationalName, string clubName) =>
            string.IsNullOrWhiteSpace(clubName) ? nationalName : $"{nationalName} – {HpskSite.Helpers.ClubNameHelper.Shorten(clubName.Trim())}";

        /// <summary>Tävlingens basnamn, kort: "Hemortens Precision 2027" (gren och år, aldrig årets fria namn).</summary>
        public static string BaseName(NationalCompetitionInfo n) =>
            $"Hemortens {(NationalDisciplines.ByKey(n.Discipline)?.Name ?? n.Discipline)} {n.SeasonYear}";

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

            if (NationalRules.For(national.RulesYear, national.Discipline) == null || national.PeriodStart == null || national.PeriodEnd == null)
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
                var surchargeNow = Surcharge(nationalId, clubId);
                var created = _competitions.Create(null, HostName(BaseName(national), clubName), c =>
                {
                    c.IsVisible = true;
                    c.IsDraft = false;
                    c.ClubId = clubId;
                    c.CompetitionType = NationalDisciplines.TypeIdFor(national.Discipline);
                    c.CompetitionName = HostName(BaseName(national), clubName);
                    c.RegistrationOpenDate = DateTime.Today;   // klubbens anmälan öppnar när tävlingen skapas; klubben ändrar själv
                    c.Venue = clubName;   // Plats är obligatorisk: klubbens namn som förslag, klubben anger banan
                    c.CompetitionLevel = CompetitionLevel.Forening;
                    c.CompetitionDate = from;
                    c.CompetitionEndDate = to;
                    c.NumberOfSeriesOrStations = NationalRules.For(national.RulesYear, national.Discipline)!.Series;
                    c.NationalSeasonId = nationalId;
                    c.NationalOccasionNo = 1;
                    c.RegistrationCloseDate = NationalRegistrationClosing.DefaultClubCloseDate(national.RegistrationClosesAt);   // klubben ändrar själv, aldrig efter förbundets
                    c.RegistrationFee = NationalFeeRules.RegistrationFeeText(national.FeePerStart, surchargeNow);
                    NationalCompetitionRules.Normalize(c, from, to);
                });
                if (created.PublishProblem != null || created.Record == null)
                    throw new InvalidOperationException(created.PublishProblem ?? "Klubbens Hemortens-tävling skapades inte.");
                competitionId = created.Record.Id;
                DefaultPaymentClaim(competitionId);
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
            if (NationalRules.For(national.RulesYear, national.Discipline) == null || national.PeriodStart == null || national.PeriodEnd == null)
                throw new InvalidOperationException("Hemortens Banor saknar regler eller period.");

            var mine = _competitions.List(includeDrafts: true, includeNational: true)
                .Where(c => c.NationalSeasonId == nationalId && c.ClubId == clubId).ToList();
            var next = (mine.Count == 0 ? 0 : mine.Max(c => c.NationalOccasionNo)) + 1;
            if (next > MaxOccasions) throw new InvalidOperationException($"En klubb kan ha högst {MaxOccasions} tillfällen i Hemortens.");

            var from = national.PeriodStart.Value.Date;
            var to = national.PeriodEnd.Value.Date;
            var name = OccasionName(BaseName(national), clubName, next);
            var surchargeNow = Surcharge(nationalId, clubId);
            var created = _competitions.Create(null, name, c =>
            {
                c.IsVisible = true;
                c.IsDraft = false;
                c.ClubId = clubId;
                c.CompetitionType = NationalDisciplines.TypeIdFor(national.Discipline);
                c.CompetitionName = name;
                c.CompetitionLevel = CompetitionLevel.Forening;
                c.CompetitionDate = from;
                c.CompetitionEndDate = to;
                c.NumberOfSeriesOrStations = NationalRules.For(national.RulesYear, national.Discipline)!.Series;
                c.NationalSeasonId = nationalId;
                c.NationalOccasionNo = next;
                c.RegistrationCloseDate = NationalRegistrationClosing.DefaultClubCloseDate(national.RegistrationClosesAt);
                c.RegistrationFee = NationalFeeRules.RegistrationFeeText(national.FeePerStart, surchargeNow);
                c.RegistrationOpenDate = DateTime.Today;
                c.Venue = mine.OrderBy(x => x.NationalOccasionNo).Select(x => x.Venue).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? clubName;   // som första tillfället; klubben anger banan
                // Klubbens Swish följer med från första tillfället, så att klubben inte behöver skriva det en gång till.
                c.SwishNumber = mine.OrderBy(x => x.NationalOccasionNo).Select(x => x.SwishNumber).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                NationalCompetitionRules.Normalize(c, from, to);
            });
            if (created.PublishProblem != null || created.Record == null)
                throw new InvalidOperationException(created.PublishProblem ?? "Tillfället skapades inte.");
            DefaultPaymentClaim(created.Record.Id);
            _logger.LogInformation("Rikstävlingen {National}: tillfälle {Occasion} ({Competition}) skapat för klubb {Club}", nationalId, next, created.Record.Id, clubId);
            return created.Record.Id;
        }

        /// <summary>Tillfälle 1 heter som värdtävlingen; från 2 bär namnet tillfället.</summary>
        public static string OccasionName(string nationalName, string clubName, int occasionNo) =>
            occasionNo <= 1 ? HostName(nationalName, clubName) : $"{HostName(nationalName, clubName)} ({occasionNo})";
    }
}
