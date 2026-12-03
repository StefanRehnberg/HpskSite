using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-4: överlämning av ansvar mot den riktiga databasen (HPSK_TEST_SQL), med de riktiga <see cref="ChatStore"/>-metoderna. Fejkklubb 2147483005.
    /// Ansvaret ligger kvar hos den som lämnar över tills mottagaren godkänt; godkännandet är EN transaktion som prövar allt på nytt.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatDelegationSqlTests
    {
        private const int Club = 2147483005;
        private const int Anna = 2147480041, Bo = 2147480042, Cia = 2147480043, Dan = 2147480044;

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
            var o = cmd.ExecuteScalar();
            return o == null || o is DBNull ? default! : (T)Convert.ChangeType(o, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
        }

        private static void Cleanup(SqlConnection c)
        {
            Exec(c, @"DELETE FROM ClubChannelDelegation WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelResponsibility WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelMember WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;
DELETE FROM ClubMembership WHERE ClubId = @c;", ("@c", Club));
        }

        private static void Seed(SqlConnection c)
        {
            Cleanup(c);
            foreach (var m in new[] { Anna, Bo, Cia, Dan })
                Exec(c, @"INSERT INTO ClubMembership (MemberId, ClubId, MembershipStatus, BackgroundCheckApproved, RegisteredInMap, HouseholdPrimary, CreatedDate) VALUES (@m, @c, N'Aktiv', 0, 0, 0, GETDATE())", ("@m", m), ("@c", Club));
        }

        /// <summary>En kanal där Anna är ansvarig och Bo är aktiv medlem (Cia är inbjuden, Dan är inte med).</summary>
        private static int Channel(ChatStore s, SqlConnection c, string name = "Kanal")
        {
            var (_, id) = s.CreateCustomChannel(Club, name, null, Anna, "Anna");
            Assert.True(s.SendInvite(id, Bo, Anna, ChatInviteDecision.Invite)); Assert.True(s.AcceptInvite(id, Bo));
            Assert.True(s.SendInvite(id, Cia, Anna, ChatInviteDecision.Invite));
            return id;
        }

        private static string DelegationState(SqlConnection c, int id) => Scalar<string>(c, "SELECT State FROM ClubChannelDelegation WHERE Id = @i", ("@i", id));

        [SqlFact]
        public void Forslaget_ligger_kvar_som_vantande_och_ansvaret_ar_orort_tills_mottagaren_godkant()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                Assert.Equal(ChatStore.ProposeOutcome.Created, s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14)));
                var p = s.PendingDelegation(ch)!;
                Assert.Equal((Anna, Bo, "Pending"), (p.FromMemberId, p.ToMemberId, p.State));
                Assert.Equal(Anna, s.CurrentResponsibility(ch)!.ResponsibleMemberId);
                Assert.Equal(1, s.ChannelView(Club, Anna, ch)!.RespIsActiveMember);
                Assert.Single(s.PendingDelegationsTo(Bo, Club));
                Assert.Empty(s.PendingDelegationsTo(Anna, Club));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Bara_den_nuvarande_ansvariga_far_lamna_over_till_en_aktiv_medlem_och_bara_en_vantande_at_gangen()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                var expires = DateTime.Now.AddDays(14);
                Assert.Equal(ChatStore.ProposeOutcome.NotResponsible, s.ProposeDelegation(ch, Bo, Anna, expires));
                Assert.Equal(ChatStore.ProposeOutcome.NotActiveMember, s.ProposeDelegation(ch, Anna, Cia, expires));   // bara inbjuden
                Assert.Equal(ChatStore.ProposeOutcome.NotActiveMember, s.ProposeDelegation(ch, Anna, Dan, expires));   // inte med alls
                Assert.Equal(ChatStore.ProposeOutcome.NotActiveMember, s.ProposeDelegation(ch, Anna, Anna, expires));  // sig själv
                Assert.Equal(ChatStore.ProposeOutcome.Created, s.ProposeDelegation(ch, Anna, Bo, expires));
                Assert.Equal(ChatStore.ProposeOutcome.AlreadyPending, s.ProposeDelegation(ch, Anna, Bo, expires));
                Assert.True(s.CloseChannel(ch));
                var ch2 = Channel(s, c, "Stangd");
                Assert.True(s.CloseChannel(ch2));
                Assert.Equal(ChatStore.ProposeOutcome.Closed, s.ProposeDelegation(ch2, Anna, Bo, expires));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Godkannandet_byter_ansvaret_i_en_transaktion_med_systemrad_och_lank_till_ansvarsraden()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                var d = s.PendingDelegation(ch)!;
                var lastBefore = s.GetChannel(ch)!.LastMessageId;

                Assert.Equal(ChatDelegationAccept.Ok, s.AcceptDelegation(d.Id, Bo, "Bo"));
                Assert.Equal("Accepted", DelegationState(c, d.Id));
                var resp = s.CurrentResponsibility(ch)!;
                Assert.Equal(Bo, resp.ResponsibleMemberId);
                Assert.Equal("Bo", resp.AcceptedByName);
                Assert.Equal("Delegated", Scalar<string>(c, "SELECT EndedReason FROM ClubChannelResponsibility WHERE ChannelId = @i AND ResponsibleMemberId = @m", ("@i", ch), ("@m", Anna)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChannelResponsibility WHERE ChannelId = @i AND EndedDate IS NULL", ("@i", ch)));
                Assert.Equal(resp.Id, Scalar<int>(c, "SELECT ResponsibilityId FROM ClubChannelDelegation WHERE Id = @i", ("@i", d.Id)));
                Assert.Equal("delegated", Scalar<string>(c, "SELECT SystemKey FROM ClubChatMessage WHERE ChannelId = @i AND Kind = N'System'", ("@i", ch)));
                Assert.Equal(Bo, Scalar<int>(c, "SELECT AuthorMemberId FROM ClubChatMessage WHERE ChannelId = @i AND Kind = N'System'", ("@i", ch)));
                Assert.True(s.GetChannel(ch)!.LastMessageId > lastBefore);
                Assert.Equal(1, s.ChannelView(Club, Anna, ch)!.IsActiveMember);   // den som lämnade över är kvar som vanlig medlem

                Assert.Equal(ChatDelegationAccept.Conflict, s.AcceptDelegation(d.Id, Bo, "Bo"));   // andra gången
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Godkannandet_vagras_for_fel_mottagare_forfallet_forslag_och_nar_forutsattningarna_andrats()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                var d = s.PendingDelegation(ch)!;
                Assert.Equal(ChatDelegationAccept.Conflict, s.AcceptDelegation(d.Id, Cia, "Cia"));   // någon annan än mottagaren
                Assert.Equal("Pending", DelegationState(c, d.Id));

                Exec(c, "UPDATE ClubChannelDelegation SET ExpiresDate = DATEADD(MINUTE, -1, SYSDATETIME()) WHERE Id = @i", ("@i", d.Id));
                Assert.Equal(ChatDelegationAccept.Expired, s.AcceptDelegation(d.Id, Bo, "Bo"));
                Exec(c, "UPDATE ClubChannelDelegation SET ExpiresDate = DATEADD(DAY, 14, SYSDATETIME()) WHERE Id = @i", ("@i", d.Id));

                // Mottagaren lämnade kanalen innan godkännandet.
                Exec(c, "UPDATE ClubChannelMember SET State = N'Removed' WHERE ChannelId = @i AND MemberId = @m", ("@i", ch), ("@m", Bo));
                Assert.Equal(ChatDelegationAccept.RecipientNotMember, s.AcceptDelegation(d.Id, Bo, "Bo"));
                Exec(c, "UPDATE ClubChannelMember SET State = N'Active' WHERE ChannelId = @i AND MemberId = @m", ("@i", ch), ("@m", Bo));

                // Styrelsen tog över medan förslaget låg: avsändaren är inte längre ansvarig.
                Assert.True(s.TakeOver(ch, Dan, "Dan", "takeover-board"));
                Assert.Equal(ChatDelegationAccept.SenderNoLongerResponsible, s.AcceptDelegation(d.Id, Bo, "Bo"));
                Assert.Equal(Dan, s.CurrentResponsibility(ch)!.ResponsibleMemberId);
                Assert.Equal("Pending", DelegationState(c, d.Id));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Godkannande_i_en_stangd_kanal_vagras()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                var d = s.PendingDelegation(ch)!;
                s.CloseChannel(ch);
                Assert.Equal(ChatDelegationAccept.ChannelClosed, s.AcceptDelegation(d.Id, Bo, "Bo"));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Avboj_och_dra_tillbaka_ger_ratt_tillstand_och_kan_inte_goras_tva_ganger()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c);
                s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                var d = s.PendingDelegation(ch)!;
                Assert.False(s.DeclineDelegation(d.Id, Cia), "fel mottagare");
                Assert.False(s.CancelDelegation(ch, Bo), "fel avsändare");
                Assert.True(s.DeclineDelegation(d.Id, Bo));
                Assert.Equal("Declined", DelegationState(c, d.Id));
                Assert.False(s.DeclineDelegation(d.Id, Bo));
                Assert.Equal(Anna, s.CurrentResponsibility(ch)!.ResponsibleMemberId);

                Assert.Equal(ChatStore.ProposeOutcome.Created, s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14)));
                Assert.True(s.CancelDelegation(ch, Anna));
                Assert.False(s.CancelDelegation(ch, Anna));
                Assert.Null(s.PendingDelegation(ch));
                Assert.Equal(2, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChannelDelegation WHERE ChannelId = @i", ("@i", ch)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Obesvarade_forslag_forfaller_och_avsandaren_far_veta_vilka()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var ch = Channel(s, c); var ch2 = Channel(s, c, "Annan");
                s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                s.ProposeDelegation(ch2, Anna, Bo, DateTime.Now.AddDays(14));
                Exec(c, "UPDATE ClubChannelDelegation SET ExpiresDate = DATEADD(MINUTE, -5, SYSDATETIME()) WHERE ChannelId = @i", ("@i", ch));
                Assert.Empty(s.PendingDelegationsTo(Cia, Club));
                var expired = s.ExpireDueDelegations();
                Assert.Single(expired);
                Assert.Equal(ch, expired[0].ChannelId); Assert.Equal(Anna, expired[0].FromMemberId);
                Assert.Empty(s.ExpireDueDelegations());
                Assert.Equal("Expired", Scalar<string>(c, "SELECT State FROM ClubChannelDelegation WHERE ChannelId = @i", ("@i", ch)));
                Assert.Equal("Pending", Scalar<string>(c, "SELECT State FROM ClubChannelDelegation WHERE ChannelId = @i", ("@i", ch2)));
                Assert.Equal(ChatStore.ProposeOutcome.Created, s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14)));   // ett förfallet förslag hindrar inte ett nytt
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Godkannande_och_overtagande_samtidigt_ger_en_gallande_ansvarsrad_och_inga_undantag()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                for (int round = 0; round < 10; round++)
                {
                    var ch = Channel(s, c, "Race " + round);
                    s.ProposeDelegation(ch, Anna, Bo, DateTime.Now.AddDays(14));
                    var d = s.PendingDelegation(ch)!;
                    var a = Task.Run(() => s.AcceptDelegation(d.Id, Bo, "Bo"));
                    var b = Task.Run(() => s.TakeOver(ch, Dan, "Dan", "takeover-board"));
                    Task.WaitAll(a, b);
                    Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChannelResponsibility WHERE ChannelId = @i AND EndedDate IS NULL", ("@i", ch)));
                }
            }
            finally { Cleanup(c); }
        }
    }
}
