using System.Text.RegularExpressions;

namespace HpskSite.CompetitionTypes.Common
{
    /// <summary>
    /// Vad anmälan frågar efter om skytten: pistolkortsnummer och personnummer. Arrangören väljer per tävling och fält
    /// (Stefan 2026-12-19): ingen fråga, en valfri fråga, eller ett krav. Lagras som <c>off</c> / <c>ask</c> / <c>require</c>;
    /// tomt (null) = tävlingens förval (<see cref="Effective"/>).
    ///
    /// <para>Förbundets Hemortens frågar efter båda (förval <c>ask</c>), men kräver ingen av dem av skytten: SHB kräver att den som
    /// deltar utanför föreningen har kortet, inte att numret skrivs in, och en nybörjare (klass 1u) har kanske inte fått kortet än.
    /// Andra tävlingar har förvalet <c>off</c>; en arrangör som vill ha numret slår på det.</para>
    /// </summary>
    public static class RegistrationIdentityPolicy
    {
        public const string Off = "off";
        public const string Ask = "ask";
        public const string Require = "require";

        public static readonly string[] All = { Off, Ask, Require };

        /// <summary>Ett lagrat värde som ett av de tre, annars null ("följ förvalet"). Okänt från en klient blir null, inte ett 500.</summary>
        public static string? Normalize(string? value)
        {
            var v = (value ?? "").Trim().ToLowerInvariant();
            return All.Contains(v) ? v : null;
        }

        /// <summary>Det som gäller: det lagrade, annars förvalet (<c>ask</c> för rikstävlingens värdtävling, annars <c>off</c>).</summary>
        public static string Effective(string? stored, bool isNationalHost) =>
            Normalize(stored) ?? (isNationalHost ? Ask : Off);

        /// <summary>Texten i tävlingsdialogerna.</summary>
        public static string Label(string policy) => policy switch
        {
            Ask => "Fråga, men det är valfritt",
            Require => "Kräv — anmälan stoppas utan",
            _ => "Fråga inte",
        };

        // ── Värdena själva ──────────────────────────────────────────────────

        /// <summary>Pistolkortsnumret som kortet visar: 3–30 tecken, bokstäver, siffror, bindestreck och mellanslag. Null = ser inte rätt ut.</summary>
        public static string? NormalizeShooterId(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length < 3 || s.Length > 30) return null;
            return s.All(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == ' ') ? s : null;
        }

        /// <summary>Personnummer som <c>ÅÅÅÅMMDD-NNNN</c> (kontrollsiffran måste stämma). Null = ser inte rätt ut.</summary>
        public static string? NormalizePersonNumber(string? raw, DateTime today) =>
            string.IsNullOrWhiteSpace(raw) ? null : HpskSite.Services.SitePages.SiteSignupRules.NormalizePersonalNumber(raw, today);

        // ── Beslutet vid anmälan ────────────────────────────────────────────

        public enum Outcome
        {
            /// <summary>Inget att göra: policyn är av, värdet finns redan, eller det är valfritt och lämnades tomt.</summary>
            Fine,

            /// <summary>Skytten har skrivit ett giltigt värde som ska sparas på profilen (<see cref="IdentityDecision.Save"/>).</summary>
            Save,

            /// <summary>Krävs, saknas, och det är skytten själv som anmäler: fältet ska visas.</summary>
            NeedsFromSelf,

            /// <summary>Krävs, saknas, och någon annan anmäler skytten: skytten måste lägga in det själv.</summary>
            NeedsFromOther,

            /// <summary>Skytten skrev något som inte ser rätt ut.</summary>
            Invalid,
        }

        public readonly record struct IdentityDecision(Outcome Outcome, string? Save);

        /// <summary>
        /// Beslutet för ETT fält. <paramref name="hasStored"/> = skytten har redan ett värde på profilen (då frågas inget).
        /// <paramref name="isSelf"/> = det är skytten själv som anmäler. Bara skytten själv kan skriva in värdet — det sparas på hens profil.
        /// <paramref name="normalize"/> ger det normaliserade värdet eller null.
        /// </summary>
        public static IdentityDecision Evaluate(string policy, bool hasStored, bool isSelf, string? typed, Func<string, string?> normalize)
        {
            if (policy == Off || hasStored) return new(Outcome.Fine, null);
            var t = (typed ?? "").Trim();
            if (t.Length == 0)
                return policy == Require
                    ? new(isSelf ? Outcome.NeedsFromSelf : Outcome.NeedsFromOther, null)
                    : new(Outcome.Fine, null);
            if (!isSelf)
                return policy == Require ? new(Outcome.NeedsFromOther, null) : new(Outcome.Fine, null);
            var n = normalize(t);
            return n == null ? new(Outcome.Invalid, null) : new(Outcome.Save, n);
        }
    }
}
