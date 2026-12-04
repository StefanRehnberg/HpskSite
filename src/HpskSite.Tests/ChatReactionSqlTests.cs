using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Reaktioner (gilla) på chattmeddelanden mot databasen: villkoret ligger i SAMMA sats som skrivningen (andras meddelanden, inte system, inte borttaget/dolt, inte före historikgolvet),
    /// EN reaktion per medlem och meddelande, och gallringen hårdraderar ett skal först när reaktionerna är borta. Fejkklubb 2147483020.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatReactionSqlTests
    {
        private const int Club = 2147483020, Author = 2147480071, Fan = 2147480072, Fan2 = 2147480073;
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

        private static void Cleanup(SqlConnection c) => Exec(c, @"DELETE FROM ClubChatReaction WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;", ("@c", Club));

        private static int Channel(SqlConnection c) => Scalar<int>(c, "INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', @c, N'Custom', N'Gilla'); SELECT CAST(SCOPE_IDENTITY() AS INT);", ("@c", Club));
        private static readonly DateTime Past = new(2000, 1, 1);

        [SqlFact]
        public void Andras_meddelanden_kan_reageras_pa_en_per_medlem_och_den_byts_eller_tas_bort()
        {
            using var c = Open(); Cleanup(c);
            try
            {
                var s = Store(); var ch = Channel(c);
                var id = s.Post(ch, Author, "Anna", "Hej", null).MessageId;
                Assert.True(s.SetReaction(ch, id, Fan, "heart", Past));
                Assert.True(s.SetReaction(ch, id, Fan2, "fire", Past));
                Assert.True(s.SetReaction(ch, id, Fan, "thumbs", Past));   // byter, ingen andra rad
                Assert.Equal(2, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatReaction WHERE MessageId = @i", ("@i", id)));
                var sum = s.ReactionsFor(ch, new List<int> { id }, Fan)[id];
                Assert.Equal("thumbs", sum.Mine);
                Assert.Equal(1, sum.ByKind["thumbs"]); Assert.Equal(1, sum.ByKind["fire"]); Assert.False(sum.ByKind.ContainsKey("heart"));
                s.ClearReaction(ch, id, Fan);
                s.ClearReaction(ch, id, Fan);   // idempotent
                Assert.Null(s.ReactionsFor(ch, new List<int> { id }, Fan)[id].Mine);
                Assert.False(s.SetReaction(ch, id, Fan, "tomato", Past));   // okänd sort
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Eget_meddelande_systemrad_borttaget_dolt_fel_kanal_och_for_gammalt_kan_inte_reageras_pa()
        {
            using var c = Open(); Cleanup(c);
            try
            {
                var s = Store(); var ch = Channel(c);
                var own = s.Post(ch, Author, "Anna", "Mitt", null).MessageId;
                Assert.False(s.SetReaction(ch, own, Author, "heart", Past));   // inte sitt eget

                var sys = Scalar<int>(c, "INSERT INTO ClubChatMessage (ChannelId, Kind, SystemKey, AuthorName, Body) VALUES (@ch, N'System', N'takeover-board', N'', N''); SELECT CAST(SCOPE_IDENTITY() AS INT);", ("@ch", ch));
                Assert.False(s.SetReaction(ch, sys, Fan, "heart", Past));      // inte en systemrad

                var gone = s.Post(ch, Author, "Anna", "Bort", null).MessageId;
                s.SoftDelete(ch, gone, Author, "Author");
                Assert.False(s.SetReaction(ch, gone, Fan, "heart", Past));     // inte ett borttaget

                var hidden = s.Post(ch, Author, "Anna", "Dolt", null).MessageId;
                Exec(c, "UPDATE ClubChatMessage SET HiddenDate = SYSDATETIME() WHERE Id = @i", ("@i", hidden));
                Assert.False(s.SetReaction(ch, hidden, Fan, "heart", Past));   // inte ett dolt

                var ok = s.Post(ch, Author, "Anna", "Vanligt", null).MessageId;
                Assert.False(s.SetReaction(ch + 1000000, ok, Fan, "heart", Past));                 // rätt id, fel kanal
                Assert.False(s.SetReaction(ch, ok, Fan, "heart", DateTime.Now.AddDays(1)));        // före medlemmens historikgolv
                Assert.True(s.SetReaction(ch, ok, Fan, "heart", Past));
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatReaction WHERE MessageId IN (@a, @b, @c, @d, @e)", ("@a", own), ("@b", sys), ("@c", gone), ("@d", hidden), ("@e", 0)));
            }
            finally { Cleanup(c); }
        }
    }
}
