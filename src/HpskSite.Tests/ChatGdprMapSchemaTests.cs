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
        private static readonly string[] ChatTables =
        {
            "ClubChatSetting", "ClubChannel", "ClubChannelResponsibility", "ClubChannelMember",
            "ClubChatMessage", "ChannelReadMarker", "ClubChatReport", "MemberNotificationPreference",
        };

        [SqlFact]
        public void Varje_medlemskolumn_i_chatttabellerna_finns_i_kartan()
        {
            using var f = new SiteSqlFixture();
            var cols = f.Db.Fetch<(string T, string C)>(
                "SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME IN ("
                + string.Join(",", ChatTables.Select(t => "'" + t + "'")) + ") AND COLUMN_NAME LIKE '%MemberId'");

            var mapped = MemberDataPurgeService.SubjectTables
                .Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Select(x => (x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant()))
                .ToHashSet();

            Assert.NotEmpty(cols);
            var missing = cols.Where(c => !mapped.Contains((c.T.ToLowerInvariant(), c.C.ToLowerInvariant()))).Select(c => c.T + "." + c.C).ToList();
            Assert.True(missing.Count == 0, "Medlemskolumner som saknas i GDPR-kartan: " + string.Join(", ", missing));
        }

        [SqlFact]
        public void Varje_kartrad_for_chatttabellerna_pekar_pa_en_riktig_kolumn()
        {
            using var f = new SiteSqlFixture();
            var real = f.Db.Fetch<(string T, string C)>(
                "SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo'")
                .Select(x => (x.T.ToLowerInvariant(), x.C.ToLowerInvariant())).ToHashSet();

            var rows = MemberDataPurgeService.SubjectTables
                .Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Where(x => ChatTables.Contains(x.Table, StringComparer.OrdinalIgnoreCase));
            var bad = rows.Where(x => !real.Contains((x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant()))).Select(x => x.Table + "." + x.Column).ToList();
            Assert.True(bad.Count == 0, "Kartrader utan motsvarande kolumn i databasen: " + string.Join(", ", bad));
        }
    }
}
