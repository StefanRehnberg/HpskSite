namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>Vad det dagliga jobbet ska göra med en öppen tillfällig roll.</summary>
    public enum ProvisionalAction
    {
        /// <summary>Inget just nu.</summary>
        None,
        /// <summary>Påminn personen: tio dagar kvar.</summary>
        Remind,
        /// <summary>Fristen har gått och klubben har en annan bestående admin: ta bort rollen.</summary>
        Remove,
        /// <summary>Personen är inte längre admin (någon tog bort rollen): avsluta raden.</summary>
        Cancel
    }

    /// <summary>
    /// Reglerna för den tillfälliga första klubbadmin som rena funktioner (Stefan 2026-12-16).
    ///
    /// <para><b>Tillfällig bara när klubben saknar admin och SAJTADMIN utser:</b> det är då rollen ges "för att komma igång" till en
    /// person som kanske bara var nyfiken. En admin som utses av klubbens egen admin, eller godkänns via en förfrågan (personen bad
    /// själv), är bestående från början.</para>
    ///
    /// <para><b>Rollen tas aldrig bort om klubben då blir utan bestående admin.</b> En annan tillfällig admin räknas inte som bestående —
    /// annars kunde två obekräftade admin ta bort varandra och lämna klubben tom.</para>
    /// </summary>
    public static class ClubAdminProvisionalRules
    {
        public const int Days = 30;
        public const int ReminderDaysBefore = 10;

        public static bool ShouldBeProvisional(bool grantedBySiteAdmin, int adminsInClubBefore) =>
            grantedBySiteAdmin && adminsInClubBefore == 0;

        public static DateTime ExpiresAt(DateTime grantedAt) => grantedAt.AddDays(Days);

        /// <param name="stillAdmin">Personen är fortfarande med i klubbens adminroll.</param>
        /// <param name="permanentOtherAdmins">Antal andra admin i klubben som INTE själva är en öppen tillfällig roll.</param>
        public static ProvisionalAction ActionFor(DateTime now, DateTime expiresAt, DateTime? reminderSentAt, bool stillAdmin, int permanentOtherAdmins)
        {
            if (!stillAdmin) return ProvisionalAction.Cancel;
            if (now >= expiresAt) return permanentOtherAdmins > 0 ? ProvisionalAction.Remove : ProvisionalAction.None;
            if (reminderSentAt == null && now >= expiresAt.AddDays(-ReminderDaysBefore)) return ProvisionalAction.Remind;
            return ProvisionalAction.None;
        }

        /// <summary>Dagar kvar till fristen, avrundat uppåt och aldrig under 0 (för bannern).</summary>
        public static int DaysLeft(DateTime now, DateTime expiresAt) =>
            expiresAt <= now ? 0 : (int)Math.Ceiling((expiresAt - now).TotalDays);
    }
}
