namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Reglerna för "Be om adminrättigheter" som rena funktioner. Samma regel styr vad medlemmen ser (knapp eller
    /// "fråga klubbens admin") och vad servern tillåter — knappen är aldrig ensam om att hålla någon ute.
    ///
    /// <para><b>En admin är inaktiv efter högst 30 dagar</b> (Stefan 2026-12-16). Aktiviteten är <c>MemberActivityService</c>
    /// (UTC, skrivs av middlewaren och fångar även den som är kvar inloggad via kaka) — inte Umbracos <c>LastLoginDate</c>,
    /// som bara ändras vid en ny inloggning. Aldrig sedd alls = inaktiv.</para>
    ///
    /// <para><b>En klubb är "aktiv" om minst en av dess admin är aktiv.</b> Då behövs ingen förfrågan: medlemmen ber admin direkt.
    /// Är alla admin inaktiva, eller finns ingen, går förfrågan till klubbens och kretsens admin och till sajtadmin.</para>
    /// </summary>
    public static class ClubAdminRequestRules
    {
        public const int InactiveAfterDays = 30;
        public const int MaxMessageLength = 1000;
        public const int MaxNoteLength = 500;

        public static bool IsActive(DateTime? lastSeenUtc, DateTime nowUtc) =>
            lastSeenUtc.HasValue && (nowUtc - lastSeenUtc.Value).TotalDays <= InactiveAfterDays;

        public static bool ClubHasActiveAdmin(IEnumerable<DateTime?> adminLastSeenUtc, DateTime nowUtc) =>
            adminLastSeenUtc.Any(seen => IsActive(seen, nowUtc));

        /// <summary>Läget för medlemmen i klubben — styr vad rutan på klubbsidan visar.</summary>
        public static string StateFor(bool isActiveMember, bool isAdmin, bool hasOpenRequest, bool clubHasActiveAdmin)
        {
            if (!isActiveMember) return "not-member";
            if (isAdmin) return "is-admin";
            if (hasOpenRequest) return "pending";
            return clubHasActiveAdmin ? "ask-admin" : "can-request";
        }

        /// <summary>Varför en förfrågan inte får ställas, eller null när den får det. Serverns svar till klienten.</summary>
        public static string? WhyNotSubmit(string state) => state switch
        {
            "can-request" => null,
            "not-member" => "Du måste vara medlem i klubben för att be om adminrättigheter.",
            "is-admin" => "Du är redan klubbadmin.",
            "pending" => "Du har redan en förfrågan som väntar.",
            "ask-admin" => "Klubben har en aktiv admin. Fråga hen direkt.",
            _ => "Förfrågan kan inte ställas just nu."
        };

        public static string CleanText(string? text, int max)
        {
            var t = (text ?? "").Trim();
            return t.Length <= max ? t : t[..max];
        }
    }
}
