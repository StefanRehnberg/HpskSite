using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Redigera ett meddelande mot databasen: EN villkorad UPDATE (radantal) avgör författare, fönster, rapport och borttagning, och mot en samtidig borttagning
    /// finns exakt en vinnare. Fejkklubb 2147483010.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatEditSqlTests
    {
        private const int Club = 2147483010, Author = 2147480061, Other = 2147480062;
        private static string Conn => Environment.GetEnvironmentVariable("HPSK_TEST_SQL")!;
        private static SqlConnection Open() { var c = new SqlConnection(Conn); c.Open(); return c; }
        private static ChatStore Store() => new(() => new NPoco.Database(Conn, NPoco.DatabaseType.SqlServer2012, SqlClientFactory.Instance));

        private static void Exec(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        private static T Scalar<T>(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
        }

        private static void Cleanup(SqlConnection c) => Exec(c, @"DELETE FROM ClubChatReport WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;", ("@c", Club));

        private static int Channel(SqlConnection c) => Scalar<int>(c, "INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', @c, N'Custom', N'Red'); SELECT CAST(SCOPE_IDENTITY() AS INT);", ("@c", Club));
        private static string BodyOf(SqlConnection c, int id) => Scalar<string>(c, "SELECT Body FROM ClubChatMessage WHERE Id = @i", ("@i", id));

        [SqlFact]
        public void Forfattaren_andrar_sin_text_och_den_markeras_som_redigerad_men_ingen_annan_far()
        {
            using var c = Open(); Cleanup(c);
            try
            {
                var s = Store(); var ch = Channel(c);
                var id = s.Post(ch, Author, "Anna", "Fore", null).MessageId;
                Assert.Equal(ChatEditResult.NotAllowed, s.EditMessage(ch, id, Other, "Kapat"));
                Assert.Equal("Fore", BodyOf(c, id));
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @i AND EditedDate IS NOT NULL", ("@i", id)));
                Assert.Equal(ChatEditResult.Edited, s.EditMessage(ch, id, Author, "Efter"));
                Assert.Equal("Efter", BodyOf(c, id));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @i AND EditedDate IS NOT NULL", ("@i", id)));
                Assert.Equal(ChatEditResult.NotFound, s.EditMessage(ch + 1000000, id, Author, "Fel kanal"));   // rätt id men fel kanal
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Efter_24_timmar_rapporterat_och_borttaget_kan_inte_andras()
        {
            using var c = Open(); Cleanup(c);
            try
            {
                var s = Store(); var ch = Channel(c);
                var old = s.Post(ch, Author, "Anna", "Gammalt", null).MessageId;
                Exec(c, "UPDATE ClubChatMessage SET CreatedDate = DATEADD(HOUR, -25, SYSDATETIME()) WHERE Id = @i", ("@i", old));
                Assert.Equal(ChatEditResult.TooOld, s.EditMessage(ch, old, Author, "Nytt"));
                Assert.Equal("Gammalt", BodyOf(c, old));
                Exec(c, "UPDATE ClubChatMessage SET CreatedDate = DATEADD(HOUR, -23, SYSDATETIME()) WHERE Id = @i", ("@i", old));
                Assert.Equal(ChatEditResult.Edited, s.EditMessage(ch, old, Author, "Inom fonstret"));

                var rep = s.Post(ch, Author, "Anna", "Rapporterat", null).MessageId;
                Exec(c, @"INSERT INTO ClubChatReport (ChannelId, MessageId, ReporterMemberId, Category, BodySnapshot, AuthorMemberId, AuthorName, MessageCreatedDate, DueDate, State)
VALUES (@ch, @m, @r, N'Spam', N'Rapporterat', @a, N'Anna', SYSDATETIME(), DATEADD(DAY, 7, SYSDATETIME()), N'Open')", ("@ch", ch), ("@m", rep), ("@r", Other), ("@a", Author));
                Assert.Equal(ChatEditResult.Reported, s.EditMessage(ch, rep, Author, "Omskrivet"));
                Assert.Equal("Rapporterat", BodyOf(c, rep));
                Assert.Contains(rep, s.ReportedMessageIds(new[] { rep, old }));
                Assert.DoesNotContain(old, s.ReportedMessageIds(new[] { rep, old }));

                var del = s.Post(ch, Author, "Anna", "Borttaget", null).MessageId;
                Exec(c, "UPDATE ClubChatMessage SET DeletedDate = SYSDATETIME() WHERE Id = @i", ("@i", del));
                Assert.Equal(ChatEditResult.NotFound, s.EditMessage(ch, del, Author, "Uppvackt"));
                Assert.Equal("Borttaget", BodyOf(c, del));

                var sys = Scalar<int>(c, "INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, Kind) VALUES (@ch, NULL, N'System', N'Rad', N'System'); SELECT CAST(SCOPE_IDENTITY() AS INT);", ("@ch", ch));
                Assert.Equal(ChatEditResult.NotAllowed, s.EditMessage(ch, sys, Author, "Skriv om systemraden"));
            }
            finally { Cleanup(c); }
        }
    }
}
