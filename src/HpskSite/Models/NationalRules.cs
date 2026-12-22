namespace HpskSite.Models
{
    /// <summary>
    /// The numbers of one year's Rikstävling på hemortens banor. ⚠️ A year's rules live HERE, in one file,
    /// with the year in the name — never as a literal ("1956", "60") in a view or a service. 2027's
    /// invitation may change them; add a new <see cref="NationalRulesYear"/> and the year switch below.
    /// </summary>
    public sealed record NationalRulesYear(
        int Year,
        int Series,
        int ShotsPerSeries,
        int JuniorMaxAge,
        int VeteranYoungerMinAge,
        int VeteranOlderMinAge,
        int SupportHandMinAge,
        int CountBackSeries = 1)
    {
        public int TotalShots => Series * ShotsPerSeries;
        public int MaxPoints => TotalShots * 10;

        // Ages are "turns this year" — the invitation says "fyller … under aktuellt tävlingsår", so a
        // shooter's age is the year minus the birth year, whatever the birthday.
        public int AgeIn(int birthYear) => Year - birthYear;

        /// <summary>Junior: fills at most 20 during the year (born year−20 or later).</summary>
        public bool IsJuniorAge(int birthYear) => AgeIn(birthYear) <= JuniorMaxAge;

        /// <summary>Veteran Yngre: fills 60 or more during the year.</summary>
        public bool IsVeteranYoungerAge(int birthYear) => AgeIn(birthYear) >= VeteranYoungerMinAge;

        /// <summary>Veteran Äldre: fills 70 or more during the year.</summary>
        public bool IsVeteranOlderAge(int birthYear) => AgeIn(birthYear) >= VeteranOlderMinAge;

        /// <summary>
        /// May shoot with a support hand: born (year−70) or earlier, in AM, AP, AG, A, A Opt and B and in
        /// the class Veteran Äldre (so also C Vet Ä). Invitation 2026 "Skjutställning m.m." — wider than SHB
        /// F.6.3.3. The site never asks about it; the skjutledare checks.
        /// </summary>
        public bool MaySupportHand(NationalClass cls, int birthYear) =>
            AgeIn(birthYear) >= SupportHandMinAge
            && (cls.Weapon != WeaponClass.C || cls.Kind == NationalClassKind.VeteranOlder);
    }

    public static class NationalRules
    {
        /// <summary>Invitation Rikstävlingen Precision 2026: 6 × 5 shots, junior ≤ 20, Vet Y 60+, Vet Ä 70+, support hand born 1956 or earlier.</summary>
        public static readonly NationalRulesYear Y2026 = new(2026, 6, 5, 20, 60, 70, 70);

        /// <summary>
        /// 2027's invitation is not out. Until it is, the 2026 numbers apply to 2027 (the period is 24 Apr–6 Jun
        /// 2027 per the stomprogram) — the year is carried, so "age in 2027" is computed against 2027.
        /// </summary>
        public static readonly NationalRulesYear Y2027 = Y2026 with { Year = 2027 };

        /// <summary>
        /// The rules for a season and a discipline (<c>NationalCompetition.Discipline</c>), or null when the season has no rules yet (a new year must be
        /// added on purpose). Militär snabbmatch: 3 rounds × 4 series × 5 shots = 12 series, and equal results are separated by 10-shot blocks
        /// (<see cref="NationalRulesYear.CountBackSeries"/> = 2 series). The ages are the same in all three invitations.
        /// </summary>
        public static NationalRulesYear? For(int year, string? disciplineKey)
        {
            var rules = year switch
            {
                2026 => Y2026,
                2027 => Y2027,
                _ => null
            };
            if (rules == null || !string.Equals(disciplineKey, "MilSnabb", StringComparison.OrdinalIgnoreCase)) return rules;
            return rules with { Series = 12, CountBackSeries = 2 };
        }
    }
}
