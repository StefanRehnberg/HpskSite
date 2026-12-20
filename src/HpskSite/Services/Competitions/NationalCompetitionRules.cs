using HpskSite.Models;
using HpskSite.Models.Competitions;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingen på hemortens banor: normalisering vid skrivning (Expertgruppen K4, lager 1).
    /// En klubbs värdtävling i den nationella tävlingen (<see cref="CompetitionInfo.NationalSeasonId"/> &gt; 0) får aldrig
    /// bära avgifter, standardmedaljer, mästerskap, mergning eller egenbokning av banan. Ren funktion, ingen databas.
    /// En vanlig tävling (0) rörs aldrig av <see cref="Normalize"/>.
    /// </summary>
    public static class NationalCompetitionRules
    {
        /// <summary>Tvingar värdtävlingens fält till det rikstävlingen tillåter. Gör inget när <c>NationalSeasonId</c> är 0.</summary>
        public static void Normalize(CompetitionInfo c, DateTime? periodStart = null, DateTime? periodEnd = null)
        {
            if (c.NationalSeasonId <= 0) return;

            // Avgiften (RegistrationFee = förbundets avgift per start + klubbens påslag, se NationalFeeRules) och klubbens Swish är
            // värdtävlingens ENDA betalfält och rörs inte här: avgiften sätts av NationalFeeService, Swish av klubben, och båda är
            // utestängda ur det generella formuläret av RestrictFormFields. Allt annat om avgifter finns inte i Hemortens
            // (lag och juniorer får egna regler i steg 5).
            c.JuniorRegistrationFee = null;
            c.TeamRegistrationFee = null;
            c.StafettRegistrationFee = null;
            c.SubCompetitionFee = null;
            c.SubCompetitionFeeMode = null;

            c.IsAwardingStandardMedals = false;
            c.CompetitionScope = null;
            c.MedalGroupingMode = null;
            c.MedalPlaces = 0;
            c.MedalTieRule = null;
            c.MergeConfig = null;
            c.AllowSelfReporting = true;
            // Skjutbanan (rangeId, vall, tider) är KLUBBENS: klubben kan dela upp Hemortens i flera tävlingar, och många klubbar har olika banor
            // för olika vapengrupper (tillstånd gäller bana och vapen). Banan rörs därför inte här (Stefan 2026-12-19; var nollad i steg 3).

            if (c.NationalOccasionNo < 1) c.NationalOccasionNo = 1;

            if (periodStart.HasValue && periodEnd.HasValue)
            {
                var from = periodStart.Value.Date;
                var to = periodEnd.Value.Date;
                if (c.CompetitionDate.HasValue) c.CompetitionDate = Clamp(c.CompetitionDate.Value, from, to);
                if (c.CompetitionEndDate.HasValue) c.CompetitionEndDate = Clamp(c.CompetitionEndDate.Value, from, to);
            }
        }

        /// <summary>Fälten (formulärnycklarna) en klubb får ändra på sin värdtävling. Allt annat styrs av rikstävlingen.</summary>
        public static readonly IReadOnlySet<string> HostFormFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "competitionName", "description", "venue", "competitionDate", "competitionEndDate",
            "competitionDirector", "contactEmail", "contactPhone", "competitionManagers",
            "confirmDateChange",
            "registrationCloseDate",  // klubbens egen sista anmälningsdag (aldrig efter förbundets), se NationalRegistrationClosing
            "swishNumber",            // klubbens eget Swish: skytten betalar klubben
            "rangeId", "rangeSectionIds", "rangeStartTime", "rangeEndTime",   // skjutbana, vall och tider (klubbens)
            "registrationOpenDate",   // när klubbens anmälan öppnar (förbundets stänger anmälan; öppnandet är klubbens)
            WeaponGroupsKey,          // vilka vapengrupper just det här tillfället erbjuder (lagras som klasslista i ShootingClassIds)
            SurchargeKey              // klubbens påslag per start ovanpå förbundets avgift (ingen tävlingsegenskap, sparas på värdraden)
        };

        /// <summary>Formulärnyckeln för klubbens påslag. Tas bort ur fältpåsen före den vanliga sparningen och lagras på <c>NationalClubHost</c>.</summary>
        public const string SurchargeKey = "nationalSurcharge";

        /// <summary>
        /// Formulärnyckeln för vapengrupperna ("A_M,A,C" = enum-namnen, kommaseparerat). Ingen tävlingsegenskap: <see cref="ApplyWeaponGroups"/> översätter den till
        /// <c>ShootingClassIds</c> (rikstävlingens klass-id) och tar bort nyckeln ur fältpåsen.
        /// </summary>
        public const string WeaponGroupsKey = "nationalWeaponGroups";

        /// <summary>
        /// Tar ut <see cref="WeaponGroupsKey"/> ur fältpåsen och sätter <c>shootingClassIds</c> till klasserna i de valda vapengrupperna. Svarar ett
        /// felmeddelande (inga grupper valda eller okänd grupp), annars null. Utan nyckeln rörs inget.
        /// </summary>
        public static string? ApplyWeaponGroups(IDictionary<string, object> fields)
        {
            if (!fields.TryGetValue(WeaponGroupsKey, out var raw)) return null;
            fields.Remove(WeaponGroupsKey);
            var wanted = (raw?.ToString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var groups = new List<WeaponClass>();
            foreach (var w in wanted)
            {
                var g = HpskSite.Models.NationalClasses.PrecisionWeaponGroups.FirstOrDefault(x => x.ToString().Equals(w, StringComparison.OrdinalIgnoreCase));
                if (g == default && !Enum.TryParse<WeaponClass>(w, true, out g)) return $"Okänd vapengrupp: {w}.";
                if (!HpskSite.Models.NationalClasses.PrecisionWeaponGroups.Contains(g)) return $"Vapengruppen {w} finns inte i Hemortens.";
                if (!groups.Contains(g)) groups.Add(g);
            }
            if (groups.Count == 0) return "Välj minst en vapengrupp som tävlingen erbjuder.";
            fields["shootingClassIds"] = CompetitionClassMenu.StoreForGroups(groups)!;
            return null;
        }

        /// <summary>Tar bort alla formulärfält som en värdtävling inte får ändra. Returnerar de borttagna nycklarna.</summary>
        public static IReadOnlyList<string> RestrictFormFields(IDictionary<string, object> fields)
        {
            var removed = fields.Keys.Where(k => !HostFormFields.Contains(k)).ToList();
            foreach (var k in removed) fields.Remove(k);
            return removed;
        }

        /// <summary>
        /// Vid uppdatering: identiteten (säsong, klubb, tillfälle) är spärrad. En vanlig tävling kan aldrig göras nationell
        /// och en nationell kan aldrig bli vanlig genom en redigering.
        /// </summary>
        public static void ApplyUpdate(CompetitionInfo after, int beforeSeasonId, int beforeOccasionNo, int beforeClubId,
            DateTime? periodStart = null, DateTime? periodEnd = null)
        {
            after.NationalSeasonId = beforeSeasonId;
            after.NationalOccasionNo = beforeOccasionNo;
            if (beforeSeasonId <= 0) return;
            after.ClubId = beforeClubId;
            Normalize(after, periodStart, periodEnd);
        }

        /// <summary>
        /// Klubben väljer sina dagar fritt men bara inom rikstävlingens period (tavla 9): ett datum utanför VÄGRAS med besked (till skillnad från
        /// <see cref="Normalize"/>, som lägger tillbaka ett datum i perioden vid en skrivning som aldrig går genom formuläret). Null = godkänt.
        /// </summary>
        public static string? DateRefusal(DateTime date, DateTime periodStart, DateTime periodEnd)
        {
            if (date.Date >= periodStart.Date && date.Date <= periodEnd.Date) return null;
            return $"Datumet ligger utanför Hemortens period ({periodStart:d MMM} – {periodEnd:d MMM yyyy}). Välj en dag inom perioden.";
        }

        private static DateTime Clamp(DateTime value, DateTime from, DateTime to)
        {
            if (value.Date < from) return from + value.TimeOfDay;
            if (value.Date > to) return to + value.TimeOfDay;
            return value;
        }
    }
}
