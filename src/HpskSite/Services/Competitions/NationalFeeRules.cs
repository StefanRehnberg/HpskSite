namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Hemortens Banor, avgiften (steg 4). Skytten betalar KLUBBEN: förbundets avgift per start plus klubbens eventuella påslag.
    /// Klubben betalar sedan förbundet en klumpsumma för sina starter — bara förbundets del, aldrig påslaget. Rena funktioner.
    /// Inget betalas via pistol.nu till förbundet; sidan rapporterar bara vad klubben ska betala.
    /// </summary>
    public static class NationalFeeRules
    {
        /// <summary>Högsta påslag per start (skydd mot en felskrivning, t.ex. ett extra nolltecken).</summary>
        public const int MaxSurcharge = 1000;

        /// <summary>Det skytten betalar klubben per start. Null när förbundets avgift inte är angiven (då tar värdtävlingen ingen avgift).</summary>
        public static int? ShooterFee(int? feePerStart, int? surcharge) =>
            feePerStart is int f ? f + Math.Max(0, surcharge ?? 0) : null;

        /// <summary>Värdet för <c>CompetitionInfo.RegistrationFee</c> (en sträng, som tävlingarnas egna). Null = ingen avgift angiven.</summary>
        public static string? RegistrationFeeText(int? feePerStart, int? surcharge) =>
            ShooterFee(feePerStart, surcharge)?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Klubbens skuld till förbundet: antal starter × förbundets avgift. Påslaget ingår aldrig.</summary>
        public static int? PayableToFederation(int starts, int? feePerStart) =>
            feePerStart is int f ? Math.Max(0, starts) * f : null;

        /// <summary>
        /// Klubbens skuld till förbundet med lagen (steg 5): starter × avgift per individuell start + lagstarter × avgift per lagstart.
        /// En lagstart är ett anmält lag (Lag A, B, C och damlaget; ofullständiga lag räknas, lägre klasser är automatiska och kostar inget).
        /// En avgift som saknas bidrar inte; saknas båda, eller finns inget att betala för, är svaret null. Påslaget ingår aldrig.
        /// </summary>
        public static int? PayableToFederation(int starts, int? feePerStart, int teams, int? feePerTeam)
        {
            var individual = PayableToFederation(starts, feePerStart);
            // Lagdelen finns bara när klubben har anmält lag: en lagavgift utan lag ger ingen skuld (annars skulle "Att betala" visas som 0 kr).
            int? team = feePerTeam is int t && teams > 0 ? teams * t : null;
            return individual == null && team == null ? null : (individual ?? 0) + (team ?? 0);
        }

        /// <summary>Klubbens påslag ur ett formulärvärde: tom = inget (0). Null när värdet inte är ett helt antal kronor mellan 0 och taket.</summary>
        public static int? ParseSurcharge(string? raw, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            if (!int.TryParse(raw.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v))
            { error = "Påslaget ska vara ett helt antal kronor (siffror, utan mellanslag)."; return null; }
            if (v > MaxSurcharge)
            { error = $"Påslaget kan vara högst {MaxSurcharge} kr per start."; return null; }
            return v;
        }

        /// <summary>Skyttens besked om vad som betalas till klubben, eller null utan avgift: "Du betalar 130 kr per start till klubben (förbundets avgift 100 kr + klubbens påslag 30 kr)."</summary>
        public static string? ShooterSummary(int? feePerStart, int? surcharge)
        {
            var fee = ShooterFee(feePerStart, surcharge);
            if (fee == null) return null;
            if (fee == 0) return "Ingen avgift.";
            var s = Math.Max(0, surcharge ?? 0);
            return s == 0
                ? $"Du betalar {fee} kr per start (förbundets avgift)."
                : $"Du betalar {fee} kr per start: förbundets {feePerStart} kr + klubben {s} kr.";
        }
    }
}
