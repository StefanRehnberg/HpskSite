using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-0: <c>ClubChannel.LastMessageId</c> får aldrig gå bakåt. Två samtidiga inlägg: T1 infogar (id 10), T2 infogar (id 11), uppdaterar kanalen och committar,
    /// och först DÅ kör T1 sin uppdatering. Med den gamla satsen (<c>SET LastMessageId = SCOPE_IDENTITY()</c>) hamnar värdet på 10 fast 11 finns: olästa, läsmarkörens tak och
    /// pushvillkoret (<c>LastMessageId &gt; PushedUpToId</c>) blir fel. Körs mot den riktiga databasen med HPSK_TEST_SQL; testet skapar och tar bara bort sina egna rader.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatLastMessageIdRaceTests
    {
        // I ChatStore.Post ligger INSERT och UPDATE i samma batch, så SCOPE_IDENTITY() är giltig. Provet måste köra dem som SEPARATA anrop för att kunna lägga en annan
        // transaktion mellan dem, så det infogade id:t skickas som parameter (@id) i stället. Själva villkoret (CASE WHEN … <) är oförändrat och är det som provas.
        private const string OldSql = "UPDATE ClubChannel SET LastMessageId = @id WHERE Id = @ch;";

        private static string NewSql => ChatStore.AdvanceLastMessageSql.Replace("@0", "@ch").Replace("CAST(SCOPE_IDENTITY() AS INT)", "@id");

        private static SqlConnection Open()
        {
            var c = new SqlConnection(Environment.GetEnvironmentVariable("HPSK_TEST_SQL"));
            c.Open();
            return c;
        }

        private static int ScalarInt(SqlConnection c, SqlTransaction? tx, string sql, int channelId)
        {
            using var cmd = new SqlCommand(sql, c, tx);
            cmd.Parameters.AddWithValue("@ch", channelId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static int Exec(SqlConnection c, SqlTransaction tx, string sql, int channelId, int insertedId)
        {
            using var cmd = new SqlCommand(sql, c, tx);
            cmd.Parameters.AddWithValue("@ch", channelId);
            cmd.Parameters.AddWithValue("@id", insertedId);
            return cmd.ExecuteNonQuery();
        }

        private const string InsertSql =
            "INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body) VALUES (@ch, NULL, N'test', N'x'); SELECT CAST(SCOPE_IDENTITY() AS INT);";

        /// <summary>Returnerar (id1, id2, kanalens LastMessageId efteråt) för exakt den ordning som ger racet.</summary>
        private static (int Id1, int Id2, int Last) Interleave(string updateSql)
        {
            using var admin = Open();
            // Egen, avgränsad ägare: ingen riktig klubb rörs. Ett unikt namn per körning.
            var name = "ZZ-race-" + Guid.NewGuid().ToString("N")[..12];
            using (var cmd = new SqlCommand(
                "INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', 2147483000, N'Custom', @n); SELECT CAST(SCOPE_IDENTITY() AS INT);", admin))
            {
                cmd.Parameters.AddWithValue("@n", name);
                var ch = Convert.ToInt32(cmd.ExecuteScalar());
                try
                {
                    using var c1 = Open();
                    using var c2 = Open();
                    using var t1 = c1.BeginTransaction();
                    var id1 = ScalarInt(c1, t1, InsertSql, ch);          // T1 har infogat, men inte uppdaterat kanalen än
                    using var t2 = c2.BeginTransaction();
                    var id2 = ScalarInt(c2, t2, InsertSql, ch);          // T2 infogar efter T1 (högre id)
                    Exec(c2, t2, updateSql, ch, id2);                    // T2 uppdaterar kanalen och committar först
                    t2.Commit();
                    Exec(c1, t1, updateSql, ch, id1);                    // först nu kör T1 sin uppdatering
                    t1.Commit();
                    var last = ScalarInt(admin, null, "SELECT LastMessageId FROM ClubChannel WHERE Id = @ch", ch);
                    return (id1, id2, last);
                }
                finally
                {
                    using var del = new SqlCommand("DELETE FROM ClubChatMessage WHERE ChannelId = @ch; DELETE FROM ClubChannel WHERE Id = @ch;", admin);
                    del.Parameters.AddWithValue("@ch", ch);
                    del.ExecuteNonQuery();
                }
            }
        }

        [SqlFact]
        public void Den_gamla_satsen_later_LastMessageId_ga_bakat_vilket_visar_att_racet_finns()
        {
            var (id1, id2, last) = Interleave(OldSql);
            Assert.True(id2 > id1);
            Assert.Equal(id1, last);   // fel värde: kanalen pekar på det äldre meddelandet fast ett nyare finns
            Assert.NotEqual(id2, last);
        }

        [SqlFact]
        public void Den_nya_satsen_flyttar_LastMessageId_bara_framat()
        {
            var (id1, id2, last) = Interleave(NewSql);
            Assert.True(id2 > id1);
            Assert.Equal(id2, last);
        }
    }
}
