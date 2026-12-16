namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// "Vem tar hand om den här väntande medlemmen?" — läget per rad i sajtadmins ruta Väntande godkännanden (Stefan 2026-12-16).
    /// Samma aktivitetsregel som resten av sajten (<see cref="ClubAdminRequestRules.IsActive"/>: en admin är inaktiv efter 30 dagar).
    ///
    /// <para>Fyra lägen, i den ordning de sorteras (det som kräver sajtadmin först):</para>
    /// <list type="bullet">
    /// <item><b>act</b> (röd): ingen aktiv klubb- eller kretsadmin — sajtadmin släpper in personen.</item>
    /// <item><b>region</b> (gul): klubben saknar aktiv admin men en kretsadmin är aktiv.</item>
    /// <item><b>club-slow</b> (gul): klubbens admin är aktiv men personen har väntat minst <see cref="SlowAfterDays"/> dag — en aktiv admin
    ///   som inte släpper in folk ska synas.</item>
    /// <item><b>club-ok</b> (grön): klubbens admin är aktiv och personen har precis registrerat sig. Inget för sajtadmin att göra.</item>
    /// </list>
    /// </summary>
    public static class PendingMemberCoverageRules
    {
        public const int SlowAfterDays = 1;

        public const string Act = "act";
        public const string Region = "region";
        public const string ClubSlow = "club-slow";
        public const string ClubOk = "club-ok";

        public static string Level(bool clubHasActiveAdmin, bool regionHasActiveAdmin, double waitedDays)
        {
            if (clubHasActiveAdmin) return waitedDays >= SlowAfterDays ? ClubSlow : ClubOk;
            return regionHasActiveAdmin ? Region : Act;
        }

        /// <summary>Sorteringsordning: lägre först.</summary>
        public static int Priority(string level) => level switch
        {
            Act => 0,
            Region => 1,
            ClubSlow => 1,
            _ => 2
        };

        /// <summary>Hela dygn som personen väntat (aldrig negativt).</summary>
        public static int WaitedDays(DateTime now, DateTime registered) =>
            registered >= now ? 0 : (int)Math.Floor((now - registered).TotalDays);
    }
}
