namespace HpskSite.Services.Competitions
{
    /// <summary>Det sajtadmin skriver in för ett år (datumen är dagar, inga klockslag). Tom = inte satt.</summary>
    public sealed class NationalSeasonInput
    {
        public DateTime? PeriodStart { get; set; }
        public DateTime? PeriodEnd { get; set; }
        public DateTime? RegistrationClosesOn { get; set; }
        /// <summary>Avgift för en individuell start i hela kronor, tom = ingen avgift angiven.</summary>
        public int? FeePerStart { get; set; }
        /// <summary>Avgift för en lagstart (ett föranmält lag) i hela kronor, tom = ingen avgift angiven.</summary>
        public int? FeePerTeam { get; set; }
    }

    /// <summary>
    /// Regler för sajtadmins årsinställningar (wireframens tavla 10). Rena funktioner, prövade i <c>NationalSeasonRulesTests</c>.
    /// Datum är dagar: "anmälan stänger 15 april" gäller HELA dagen och lagras som dagens sista sekund. Det följer sidans text ("Sista anmälningsdag: 15 april").
    /// </summary>
    public static class NationalSeasonRules
    {
        public const string Draft = "Draft", Open = "Open", Closed = "Closed", Published = "Published";

        public static DateTime EndOfDay(DateTime d) => d.Date.AddDays(1).AddSeconds(-1);

        /// <summary>Felet i inställningarna på klarspråk, eller null när de går att spara. Ofyllda fält är tillåtna (utkast).</summary>
        public static string? Validate(NationalSeasonInput i)
        {
            if (i.PeriodStart is DateTime s && i.PeriodEnd is DateTime e && e.Date < s.Date)
                return "Perioden slutar före den börjar.";
            if (i.RegistrationClosesOn is DateTime r && i.PeriodEnd is DateTime pe && r.Date > pe.Date)
                return "Anmälan kan inte stänga efter att perioden slutat.";
            if (i.FeePerStart is int fee && (fee < 0 || fee > MaxFee))
                return $"Avgiften för en individuell start ska vara mellan 0 och {MaxFee} kr.";
            if (i.FeePerTeam is int team && (team < 0 || team > MaxFee))
                return $"Avgiften för en lagstart ska vara mellan 0 och {MaxFee} kr.";
            return null;
        }

        public const int MaxFee = 10000;

        /// <summary>
        /// Avgiften för en individuell start som en rad på sidan, eller null när ingen är angiven. 0 kr = "ingen avgift".
        /// Betalas inte via pistol.nu, så sidan säger aldrig hur den betalas.
        /// </summary>
        public static string? FeeLine(int? feePerStart) =>
            feePerStart is int f ? (f == 0 ? "Ingen avgift" : $"Individuell start: {f} kr") : null;

        /// <summary>Avgiften för en lagstart som en rad på sidan, eller null när ingen är angiven.</summary>
        public static string? TeamFeeLine(int? feePerTeam) =>
            feePerTeam is int f ? (f == 0 ? "Lagstart: ingen avgift" : $"Lagstart: {f} kr") : null;

        /// <summary>Vad som fattas innan anmälan kan öppnas (tom lista = klart).</summary>
        public static IReadOnlyList<string> MissingToOpen(NationalCompetitionInfo n)
        {
            var m = new List<string>();
            if (n.PeriodStart == null || n.PeriodEnd == null) m.Add("period");
            if (n.RegistrationClosesAt == null) m.Add("när anmälan stänger");
            return m;
        }

        /// <summary>
        /// Tillåtna lägesbyten. Utkast → Öppen → Publicerad, och ett steg tillbaka; tillbaka till utkast bara utan anmälda
        /// (<paramref name="hasEntries"/>), annars försvinner sidan för dem som anmält sig. Anmälan stänger av sig själv på förbundets sista
        /// anmälningsdag, så läget Stängd sätts inte längre för hand (en äldre rad kan ha det och behandlas som Öppen). Resultaten blir
        /// publika när sajtadmin trycker Publicera: förbundets tid att publicera går inte att veta i förväg, så inget datum styr det.
        /// </summary>
        public static string? CanChangeStatus(NationalCompetitionInfo n, string to, bool hasEntries, DateTime now)
        {
            if (n.IsArchived) return "Året är arkiverat.";
            if (to == n.Status) return "Året har redan det läget.";
            switch (to)
            {
                case Open:
                    if (n.Status == Published) return null;   // "Ta tillbaka publiceringen": resultaten döljs igen, anmälan följer sista dagen
                    var miss = MissingToOpen(n);
                    if (miss.Count > 0) return "Fyll först i: " + string.Join(", ", miss) + ".";
                    // Utan regler (serier, åldrar) kan klubbens tävling inte skapas: skytten får "saknar regler" i stället för en anmälan.
                    return HpskSite.Models.NationalRules.For(n.RulesYear) == null
                        ? $"Reglerna för {n.RulesYear} är inte inlagda i sajten än. De läggs in i koden när förbundets inbjudan finns, och först därefter kan anmälan öppnas."
                        : null;
                case Closed:
                    return "Anmälan stänger av sig själv på sista anmälningsdagen.";
                case Published:
                    return n.Status is Open or Closed ? null : "Öppna anmälan först.";
                case Draft:
                    return hasEntries ? "Det finns anmälda skyttar — året kan inte göras till utkast." : null;
                default:
                    return "Okänt läge.";
            }
        }

        /// <summary>Statusens svenska ord (samma som wireframen: Utkast · Öppen · Stängd · Publicerad).</summary>
        public static string StatusLabel(string status) => status switch
        {
            Draft => "Utkast", Open => "Öppen", Closed => "Stängd", Published => "Publicerad", _ => status
        };

        /// <summary>Tävlingens namn för ett år. Användaren ser "Hemortens Banor", aldrig "Rikstävlingen".</summary>
        public static string DefaultName(int year) => $"Hemortens Banor {year}";

        /// <summary>
        /// "Skapa {år} från {förra året}": förra årets datum flyttas lika många år fram, veckodagen får glida (1 dag per skottår-hopp
        /// är ofarligt: datumen granskas av sajtadmin innan anmälan öppnas). Ett år utan förlaga skapas utan datum.
        /// </summary>
        public static NationalSeasonInput CopyDates(NationalCompetitionInfo? from, int toYear)
        {
            if (from == null) return new NationalSeasonInput();
            var years = toYear - from.SeasonYear;
            DateTime? Shift(DateTime? d) => d?.Date.AddYears(years);
            return new NationalSeasonInput
            {
                PeriodStart = Shift(from.PeriodStart), PeriodEnd = Shift(from.PeriodEnd),
                RegistrationClosesOn = Shift(from.RegistrationClosesAt),
                FeePerStart = from.FeePerStart, FeePerTeam = from.FeePerTeam
            };
        }

        public static bool YearInRange(int year) => year >= 2020 && year <= 2100;
    }
}
