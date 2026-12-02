using HpskSite.Services;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten: GDPR-kartan (SubjectTables + AssignmentColumns) mot den riktiga databasen. Varje kolumn i en chatttabell
    /// som pekar ut en medlem (…MemberId) ska vara antingen raderad/flyttad (SubjectTables) eller släppt med raden kvar
    /// (AssignmentColumns) — annars överlever en person en radering. Körs bara med HPSK_TEST_SQL.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatGdprMapSchemaTests
    {
        /// <summary>
        /// Chatttabellerna HÄRLEDS ur databasen (alla som heter ClubChat…, ClubChannel… eller ChannelReadMarker, plus MemberNotificationPreference). En hårdkodad lista lät en ny
        /// tabell passera grönt när någon glömde lägga till den: ett påstående som inte kan falla. Nu fäller en ny tabell med en …MemberId-kolumn bygget av sig själv.
        /// </summary>
        private static List<string> ChatTables(SiteSqlFixture f) => f.Db.Fetch<string>(
            "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = 'dbo' AND TABLE_TYPE = 'BASE TABLE' "
            + "AND (TABLE_NAME LIKE 'ClubChat%' OR TABLE_NAME LIKE 'ClubChannel%' OR TABLE_NAME = 'ChannelReadMarker' OR TABLE_NAME = 'MemberNotificationPreference')");

        [SqlFact]
        public void Chatttabellerna_harleds_ur_schemat_och_ar_inte_en_tom_lista()
        {
            using var f = new SiteSqlFixture();
            var t = ChatTables(f);
            foreach (var must in new[] { "ClubChannel", "ClubChannelMember", "ClubChatMessage", "ClubChatImage", "ClubChannelDelegation", "ClubChatRetentionRun" })
                Assert.Contains(must, t);
        }

        [SqlFact]
        public void Varje_medlemskolumn_i_chatttabellerna_finns_i_kartan()
        {
            using var f = new SiteSqlFixture();
            var tables = ChatTables(f);
            var cols = f.Db.Fetch<(string T, string C)>(
                "SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME IN ("
                + string.Join(",", tables.Select(t => "'" + t + "'")) + ") AND COLUMN_NAME LIKE '%MemberId'");

            var mapped = MemberDataPurgeService.SubjectTables
                .Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Select(x => (x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant()))
                .ToHashSet();

            Assert.NotEmpty(cols);
            var missing = cols.Where(c => !mapped.Contains((c.T.ToLowerInvariant(), c.C.ToLowerInvariant()))).Select(c => c.T + "." + c.C).ToList();
            Assert.True(missing.Count == 0, "Medlemskolumner som saknas i GDPR-kartan: " + string.Join(", ", missing));
        }

        /// <summary>
        /// Startvakten (<c>ChatSchemaGuardHostedService</c>) kontrollerar <c>ChatStore.RequiredTables</c>. Listan jämförs här mot tabellerna i schemat i BÅDA riktningarna:
        /// en ny chatttabell som glöms i vakten, eller en vakttabell som inte finns, fäller bygget. Och dev (kört migreringen) ska inte ha något som saknas.
        /// </summary>
        [SqlFact]
        public void Startvaktens_lista_ar_lika_med_chatttabellerna_och_dev_saknar_inget()
        {
            using var f = new SiteSqlFixture();
            var derived = ChatTables(f).Where(t => t != "MemberNotificationPreference").OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
            var guarded = HpskSite.Services.Chat.ChatStore.RequiredTables.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(derived, guarded);

            var missing = HpskSite.Services.Chat.ChatStore.SchemaProblemsIn(f.Db);
            Assert.True(missing.Count == 0, "Saknas i dev: " + string.Join(", ", missing));
        }

        [SqlFact]
        public void Varje_kartrad_for_chatttabellerna_pekar_pa_en_riktig_kolumn()
        {
            using var f = new SiteSqlFixture();
            var tables = ChatTables(f);
            var real = f.Db.Fetch<(string T, string C)>(
                "SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo'")
                .Select(x => (x.T.ToLowerInvariant(), x.C.ToLowerInvariant())).ToHashSet();

            var rows = MemberDataPurgeService.SubjectTables
                .Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Where(x => tables.Contains(x.Table, StringComparer.OrdinalIgnoreCase));
            var bad = rows.Where(x => !real.Contains((x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant()))).Select(x => x.Table + "." + x.Column).ToList();
            Assert.True(bad.Count == 0, "Kartrader utan motsvarande kolumn i databasen: " + string.Join(", ", bad));
        }
    }
}
