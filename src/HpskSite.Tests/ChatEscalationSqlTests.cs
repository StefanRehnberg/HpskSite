using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Eskaleringen av obehandlade rapporter (1a, bakgrundsvarvet var 15:e minut): en vanlig rapport vars frist gått ut blir Escalated och returneras (så att sajtadmin mejlas).
    /// Provet finns för att satsen är en UPDATE ... OUTPUT som hämtas med <c>Fetch</c>, och NPoco lägger på ett eget SELECT på en sats som inte börjar med SELECT.
    /// Fejkklubb 2147483006.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatEscalationSqlTests
    {
        private const int Club = 2147483006;
        private static string Conn => Environment.GetEnvironmentVariable("HPSK_TEST_SQL")!;
        private static SqlConnection Open() { var c = new SqlConnection(Conn); c.Open(); return c; }
        private static ChatStore Store() => new(() => new NPoco.Database(Conn, NPoco.DatabaseType.SqlServer2012, SqlClientFactory.Instance));

        private static void Exec(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        private static string StateOf(SqlConnection c, int id)
        {
            using var cmd = new SqlCommand("SELECT State FROM ClubChatReport WHERE Id = @i", c);
            cmd.Parameters.AddWithValue("@i", id);
            return (string)cmd.ExecuteScalar()!;
        }

        private static void Cleanup(SqlConnection c) => Exec(c, @"DELETE FROM ClubChatReport WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;", ("@c", Club));

        [SqlFact]
        public void En_rapport_vars_frist_gatt_ut_eskaleras_och_returneras_men_inte_en_allvarlig_eller_en_ny()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                using var cmd = new SqlCommand("INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', @c, N'Custom', N'Esk'); SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
                cmd.Parameters.AddWithValue("@c", Club);
                var ch = Convert.ToInt32(cmd.ExecuteScalar());
                int Report(string category, int dueDaysFromNow)
                {
                    var m = s.Post(ch, 2147480051, "Anna", "Text " + Guid.NewGuid(), null).MessageId;
                    using var r = new SqlCommand(@"INSERT INTO ClubChatReport (ChannelId, MessageId, ReporterMemberId, Category, BodySnapshot, AuthorMemberId, AuthorName, MessageCreatedDate, DueDate, State)
VALUES (@ch, @m, @rep, @cat, N'x', 2147480051, N'Anna', SYSDATETIME(), DATEADD(DAY, @d, SYSDATETIME()), N'Open'); SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
                    r.Parameters.AddWithValue("@ch", ch); r.Parameters.AddWithValue("@m", m); r.Parameters.AddWithValue("@rep", 2147480052 + dueDaysFromNow + 100);
                    r.Parameters.AddWithValue("@cat", category); r.Parameters.AddWithValue("@d", dueDaysFromNow);
                    return Convert.ToInt32(r.ExecuteScalar());
                }
                var due = Report("Spam", -1);
                var fresh = Report("Spam", 5);
                var serious = Report("Serious", -3);   // allvarliga går redan direkt till sajtadmin: eskaleringen rör dem inte
                var escalated = s.EscalateDue(DateTime.Now);
                Assert.Contains(escalated, r => r.Id == due);
                Assert.True(!escalated.Any(r => r.Id == fresh || r.Id == serious), "due=" + due + " fresh=" + fresh + " serious=" + serious + " returned=" + string.Join(",", escalated.Select(r => r.Id + ":" + r.Category + ":" + r.State)));
                Assert.Equal("Escalated", StateOf(c, due));
                Assert.Equal("Open", StateOf(c, fresh));
                Assert.Equal("Open", StateOf(c, serious));
                Assert.DoesNotContain(s.EscalateDue(DateTime.Now), r => r.Id == due);   // idempotent
            }
            finally { Cleanup(c); }
        }
    }
}
