using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-0 (K4): uppsättningsfrågan som State och gaten delar. Provas mot den riktiga databasen (HPSK_TEST_SQL) med en egen kanal i en
    /// påhittad klubb (2147483000); testet skapar och tar bara bort sina egna rader.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatChannelViewSqlTests
    {
        private const int Club = 2147483000;
        private const int Me = 2147480001, Other = 2147480002, Responsible = 2147480003;

        private static SqlConnection Open()
        {
            var c = new SqlConnection(Environment.GetEnvironmentVariable("HPSK_TEST_SQL"));
            c.Open();
            return c;
        }

        private static void Exec(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        private sealed record Row(int Id, int IsActive, DateTime? Joined, int RespActive, string? RespKind, int? LastRead, bool? Muted);

        private static List<Row> Query(SqlConnection c, int member, int? channel, bool includeClosed)
        {
            using var cmd = new SqlCommand(ChatStore.ChannelViewSql, c);
            cmd.Parameters.AddWithValue("@0", Club);
            cmd.Parameters.AddWithValue("@1", member);
            cmd.Parameters.Add("@2", System.Data.SqlDbType.Int).Value = channel.HasValue ? channel.Value : DBNull.Value;
            cmd.Parameters.AddWithValue("@3", includeClosed ? 1 : 0);
            var rows = new List<Row>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new Row(r.GetInt32(r.GetOrdinal("Id")), r.GetInt32(r.GetOrdinal("IsActiveMember")),
                    r.IsDBNull(r.GetOrdinal("MyJoinedDate")) ? null : r.GetDateTime(r.GetOrdinal("MyJoinedDate")),
                    r.GetInt32(r.GetOrdinal("RespIsActiveMember")),
                    r.IsDBNull(r.GetOrdinal("RespKind")) ? null : r.GetString(r.GetOrdinal("RespKind")),
                    r.IsDBNull(r.GetOrdinal("LastReadMessageId")) ? null : r.GetInt32(r.GetOrdinal("LastReadMessageId")),
                    r.IsDBNull(r.GetOrdinal("Muted")) ? null : r.GetBoolean(r.GetOrdinal("Muted"))));
            return rows;
        }

        private static int NewChannel(SqlConnection c, string kind, string name)
        {
            using var cmd = new SqlCommand("INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', @c, @k, @n); SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
            cmd.Parameters.AddWithValue("@c", Club);
            cmd.Parameters.AddWithValue("@k", kind);
            cmd.Parameters.AddWithValue("@n", name);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static void Member(SqlConnection c, int ch, int member, string state, DateTime? joined)
            => Exec(c, "INSERT INTO ClubChannelMember (ChannelId, MemberId, State, JoinedDate) VALUES (@c, @m, @s, @j)",
                ("@c", ch), ("@m", member), ("@s", state), ("@j", joined));

        private static void Cleanup(SqlConnection c)
        {
            Exec(c, @"DELETE FROM ChannelReadMarker WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelResponsibility WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelMember WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;", ("@c", Club));
        }

        [SqlFact]
        public void Raden_bar_medlemskap_golv_ansvarigs_medlemskap_och_markor_i_ett_svar()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var joined = new DateTime(2026, 11, 5, 12, 0, 0);
                var active = NewChannel(c, "Custom", "ZZ-vy-aktiv");
                Member(c, active, Me, "Active", joined);
                Member(c, active, Responsible, "Active", joined);
                Exec(c, "INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, TextVersion) VALUES (@c, N'Member', @m, 1)", ("@c", active), ("@m", Responsible));
                Exec(c, "INSERT INTO ChannelReadMarker (ChannelId, MemberId, LastReadMessageId, Muted) VALUES (@c, @m, 7, 1)", ("@c", active), ("@m", Me));

                var invited = NewChannel(c, "Custom", "ZZ-vy-inbjuden");
                Member(c, invited, Me, "Invited", null);

                var ownerGone = NewChannel(c, "Custom", "ZZ-vy-ansvarig-borta");
                Member(c, ownerGone, Me, "Active", joined);
                Member(c, ownerGone, Responsible, "Removed", joined);
                Exec(c, "INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, TextVersion) VALUES (@c, N'Member', @m, 1)", ("@c", ownerGone), ("@m", Responsible));

                var closed = NewChannel(c, "Custom", "ZZ-vy-stangd");
                Exec(c, "UPDATE ClubChannel SET ClosedDate = SYSDATETIME() WHERE Id = @c", ("@c", closed));

                var mine = Query(c, Me, null, false).ToDictionary(r => r.Id);
                Assert.Equal(3, mine.Count);                                  // den stängda är inte med
                Assert.Equal((1, joined, 1, "Member", 7, true), (mine[active].IsActive, mine[active].Joined, mine[active].RespActive, mine[active].RespKind, mine[active].LastRead, mine[active].Muted));
                Assert.Equal(0, mine[invited].IsActive);                      // inbjuden är inte medlem
                Assert.Null(mine[invited].Joined);                            // och har inget historikgolv
                Assert.Equal(0, mine[ownerGone].RespActive);                  // en ansvarig som tagits bort är inte aktiv
                Assert.Equal(1, mine[ownerGone].IsActive);

                var stranger = Query(c, Other, null, false).ToDictionary(r => r.Id);
                Assert.All(stranger.Values, r => { Assert.Equal(0, r.IsActive); Assert.Null(r.Joined); Assert.Null(r.LastRead); });

                Assert.Single(Query(c, Me, closed, true));                    // gaten tar med en stängd kanal
                Assert.Empty(Query(c, Me, closed, false));
                Assert.Single(Query(c, Me, active, false));                   // en kanal i taget = samma rad som i listan
            }
            finally { Cleanup(c); }
        }
    }
}
