using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-1: egna kanaler mot den riktiga databasen (HPSK_TEST_SQL), med de riktiga <see cref="ChatStore"/>-metoderna. Allt sker i en påhittad klubb
    /// (2147483001) med påhittade medlemmar; testet skapar och tar bara bort sina egna rader. Varje tillståndsbyte är en villkorad sats, så "två samtidiga" bevisas
    /// här med två anslutningar och inte bara över HTTP.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatCustomChannelSqlTests
    {
        private const int Club = 2147483001;
        private const int Owner = 2147480011, Invitee = 2147480012, Board = 2147480013, Board2 = 2147480014, Plain = 2147480015;

        private static string Conn => Environment.GetEnvironmentVariable("HPSK_TEST_SQL")!;

        private static SqlConnection Open()
        {
            var c = new SqlConnection(Conn);
            c.Open();
            return c;
        }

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
            Exec(c, @"DELETE FROM ChannelReadMarker WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelResponsibility WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelMember WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;
DELETE FROM ClubMembership WHERE ClubId = @c;", ("@c", Club));
        }

        private static void Membership(SqlConnection c, int member, string status = "Aktiv")
            => Exec(c, @"INSERT INTO ClubMembership (MemberId, ClubId, MembershipStatus, BackgroundCheckApproved, RegisteredInMap, HouseholdPrimary, CreatedDate)
VALUES (@m, @c, @s, 0, 0, 0, GETDATE())", ("@m", member), ("@c", Club), ("@s", status));

        private static string State(SqlConnection c, int ch, int member)
            => Scalar<string>(c, "SELECT State FROM ClubChannelMember WHERE ChannelId = @c AND MemberId = @m", ("@c", ch), ("@m", member));

        private static int NewChannel(ChatStore s, string name = "Nybörjargrupp 2027")
        {
            var (outcome, id) = s.CreateCustomChannel(Club, name, "Syfte", Owner, "Anna Ägare");
            Assert.Equal(ChatStore.CreateOutcome.Created, outcome);
            return id;
        }

        private static void Seed(SqlConnection c)
        {
            Cleanup(c);
            foreach (var m in new[] { Owner, Invitee, Board, Board2, Plain }) Membership(c, m);
        }

        [SqlFact]
        public void Skapa_ger_kanal_ansvar_och_skaparen_som_aktiv_medlem_med_golvet_nu()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var before = DateTime.Now.AddSeconds(-2);
                var id = NewChannel(s);
                Assert.Equal("Custom", Scalar<string>(c, "SELECT Kind FROM ClubChannel WHERE Id = @i", ("@i", id)));
                Assert.Equal("Active", State(c, id, Owner));
                Assert.True(Scalar<DateTime>(c, "SELECT JoinedDate FROM ClubChannelMember WHERE ChannelId = @i AND MemberId = @m", ("@i", id), ("@m", Owner)) >= before);
                var resp = s.CurrentResponsibility(id)!;
                Assert.Equal("Member", resp.ResponsibleKind);
                Assert.Equal(Owner, resp.ResponsibleMemberId);
                Assert.Equal(ChatStore.TextVersion, resp.TextVersion);
                var view = s.ChannelView(Club, Owner, id)!;
                Assert.Equal(1, view.IsActiveMember);
                Assert.Equal(1, view.MemberCount);
                Assert.Equal("Anna Ägare", view.RespName);
                Assert.Equal("Syfte", view.Description);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Samma_namn_bland_oppna_kanaler_nekas_men_en_stangd_frigor_namnet()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s, "Fest 2027");
                Assert.Equal(ChatStore.CreateOutcome.NameTaken, s.CreateCustomChannel(Club, "Fest 2027", null, Owner, "Anna").Outcome);
                Assert.True(s.CloseChannel(id));
                Assert.Equal(ChatStore.CreateOutcome.Created, s.CreateCustomChannel(Club, "Fest 2027", null, Owner, "Anna").Outcome);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Klubbtaket_25_stoppas_i_satsen()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                for (int i = 0; i < ChatCustomChannelRules.MaxOpenChannelsPerClub; i++)
                    Assert.Equal(ChatStore.CreateOutcome.Created, s.CreateCustomChannel(Club, "Kanal " + i, null, Owner, "Anna").Outcome);
                Assert.Equal(25, s.OpenCustomCount(Club));
                Assert.Equal(ChatStore.CreateOutcome.ClubFull, s.CreateCustomChannel(Club, "En för mycket", null, Owner, "Anna").Outcome);
                Assert.Equal(25, s.OpenCustomCount(Club));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Tjugosex_samtidiga_skapanden_ger_hogst_25()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var results = Enumerable.Range(0, 30).Select(i => Task.Run(() => s.CreateCustomChannel(Club, "Samtidig " + i, null, Owner, "Anna").Outcome)).ToArray();
                Task.WaitAll(results);
                Assert.Equal(25, results.Count(r => r.Result == ChatStore.CreateOutcome.Created));
                Assert.Equal(5, results.Count(r => r.Result == ChatStore.CreateOutcome.ClubFull));
                Assert.Equal(25, s.OpenCustomCount(Club));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Inbjudan_godkanns_en_gang_och_historiken_borjar_den_dagen()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.False(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite), "samma inbjudan två gånger får inte lyckas");
                Assert.Equal("Invited", State(c, id, Invitee));
                Assert.Equal(1, s.PendingInviteCount(Club, Invitee));
                var invitedView = s.ChannelView(Club, Invitee, id)!;
                Assert.Equal(0, invitedView.IsActiveMember);        // inbjuden är inte medlem
                Assert.Null(invitedView.MyJoinedDate);              // och har inget historikgolv
                Assert.Equal("Invited", invitedView.MyState);
                Assert.Equal(Owner, invitedView.MyInvitedBy);

                Assert.True(s.AcceptInvite(id, Invitee));
                Assert.False(s.AcceptInvite(id, Invitee), "den som redan gått med kan inte godkänna igen");
                Assert.Equal("Active", State(c, id, Invitee));
                Assert.Equal(0, s.PendingInviteCount(Club, Invitee));
                Assert.NotNull(s.ChannelView(Club, Invitee, id)!.MyJoinedDate);
                Assert.Equal(2, s.ChannelView(Club, Owner, id)!.MemberCount);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Avbojd_inbjudan_ger_ingen_medlemsrad_med_ratt_och_en_ny_inbjudan_skriver_om_raden()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.DeclineInvite(id, Invitee));
                Assert.False(s.DeclineInvite(id, Invitee));
                Assert.False(s.AcceptInvite(id, Invitee), "en avböjd inbjudan går inte att godkänna i efterhand");
                var row = s.GetMember(id, Invitee)!;
                Assert.Equal("Declined", row.State);
                Assert.Equal("Declined", row.EndedReason);
                Assert.NotNull(row.EndedDate);
                Assert.Single(s.DeclinedInvites(id));

                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.ReInvite));
                var again = s.GetMember(id, Invitee)!;
                Assert.Equal("Invited", again.State);
                Assert.Null(again.EndedDate); Assert.Null(again.EndedReason); Assert.Null(again.JoinedDate);
                Assert.Empty(s.DeclinedInvites(id));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Aterinbjudan_efter_lamnat_skriver_om_joinedDate_aldrig_det_gamla()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.AcceptInvite(id, Invitee));
                // Låtsas att hen gick med för länge sedan.
                Exec(c, "UPDATE ClubChannelMember SET JoinedDate = '2020-01-01' WHERE ChannelId = @i AND MemberId = @m", ("@i", id), ("@m", Invitee));
                Assert.True(s.Leave(id, Invitee));
                Assert.Equal("Left", s.GetMember(id, Invitee)!.EndedReason);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.ReInvite));
                Assert.Null(s.GetMember(id, Invitee)!.JoinedDate);   // en ny inbjudan har inget gammalt golv kvar, inte ens innan hen svarat
                Assert.True(s.AcceptInvite(id, Invitee));
                var floor = s.ChannelView(Club, Invitee, id)!.MyJoinedDate!.Value;
                Assert.True(floor > new DateTime(2026, 1, 1), "golvet är den NYA inbjudans godkännande, inte 2020: " + floor);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Tva_samtidiga_godkannanden_ger_exakt_ett()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                for (int round = 0; round < 15; round++)
                {
                    var id = NewChannel(s, "Race " + round);
                    Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                    var a = Task.Run(() => s.AcceptInvite(id, Invitee));
                    var b = Task.Run(() => s.DeclineInvite(id, Invitee));
                    Task.WaitAll(a, b);
                    // Antingen gick hen med eller tackade nej, aldrig båda.
                    Assert.Equal(1, new[] { a.Result, b.Result }.Count(x => x));
                    Assert.Contains(State(c, id, Invitee), new[] { "Active", "Declined" });
                }
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Den_ansvariga_kan_inte_lamna_och_inte_tas_bort_en_vanlig_medlem_kan_bada()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.AcceptInvite(id, Invitee));
                Assert.False(s.Leave(id, Owner), "ansvarig lämnar inte");
                Assert.False(s.RemoveMember(id, Owner, Invitee), "ansvarig tas inte bort");
                Assert.Equal("Active", State(c, id, Owner));

                Assert.True(s.RemoveMember(id, Invitee, Owner));
                var removed = s.GetMember(id, Invitee)!;
                Assert.Equal("Removed", removed.State);
                Assert.Equal("Removed", removed.EndedReason);
                Assert.Equal(Owner, removed.EndedByMemberId);
                Assert.False(s.RemoveMember(id, Invitee, Owner), "redan borttagen");
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Ansvarig_kan_dra_tillbaka_en_inbjudan()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.RemoveMember(id, Invitee, Owner));
                Assert.False(s.AcceptInvite(id, Invitee), "en indragen inbjudan går inte att godkänna");
                Assert.Equal(0, s.PendingInviteCount(Club, Invitee));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Den_som_lamnat_klubben_lamnar_kanalerna_och_aterinträde_ger_ingen_gammal_atkomst()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.AcceptInvite(id, Invitee));
                Assert.Equal(2, s.ChannelView(Club, Owner, id)!.MemberCount);

                // Utträdd: antalet och medlemslistan räknar bara aktiva klubbmedlemmar direkt, innan varvet hunnit köra.
                Exec(c, "UPDATE ClubMembership SET MembershipStatus = N'Utträdd' WHERE ClubId = @c AND MemberId = @m", ("@c", Club), ("@m", Invitee));
                Assert.Equal(1, s.ChannelView(Club, Owner, id)!.MemberCount);
                Assert.DoesNotContain(s.ChannelMembers(id, Club), m => m.MemberId == Invitee);
                Assert.DoesNotContain(Invitee, s.CustomPushCandidates(id, Club));

                Assert.True(s.RemoveFormerMembers() >= 1);
                var row = s.GetMember(id, Invitee)!;
                Assert.Equal("Removed", row.State);
                Assert.Equal("LeftClub", row.EndedReason);

                // Återinträde i klubben återaktiverar klubbmedlemskapet, men inte kanalraden: det krävs en NY inbjudan.
                Exec(c, "UPDATE ClubMembership SET MembershipStatus = N'Aktiv' WHERE ClubId = @c AND MemberId = @m", ("@c", Club), ("@m", Invitee));
                Assert.Equal(0, s.ChannelView(Club, Invitee, id)!.IsActiveMember);
                Assert.Equal(1, s.ChannelView(Club, Owner, id)!.MemberCount);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.ReInvite));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_ansvarig_som_lamnat_klubben_far_sitt_ansvar_avslutat_och_kanalen_saknar_ansvarig()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Exec(c, "UPDATE ClubMembership SET MembershipStatus = N'Utträdd' WHERE ClubId = @c AND MemberId = @m", ("@c", Club), ("@m", Owner));
                s.RemoveFormerMembers();
                Assert.Null(s.CurrentResponsibility(id));
                Assert.Equal("Left", Scalar<string>(c, "SELECT EndedReason FROM ClubChannelResponsibility WHERE ChannelId = @i", ("@i", id)));
                Assert.Equal("Removed", State(c, id, Owner));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_medlem_utan_klubbmedlemsrad_lamnar_ocksa()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Exec(c, "INSERT INTO ClubChannelMember (ChannelId, MemberId, State, JoinedDate) VALUES (@i, @m, N'Active', SYSDATETIME())", ("@i", id), ("@m", 2147480099));
                s.RemoveFormerMembers();
                Assert.Equal("Removed", State(c, id, 2147480099));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Ta_over_gor_styrelsen_till_aktiv_medlem_och_ansvarig_med_systemrad_och_golv_nu()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.Post(id, Owner, "Anna", "Hej", null).MessageId > 0);
                // Tiden lagras i hela sekunder: låt meddelandet vara en minut gammalt, så att testet inte hänger på samma sekund som övertagandet.
                Exec(c, "UPDATE ClubChatMessage SET CreatedDate = DATEADD(MINUTE, -1, SYSDATETIME()) WHERE ChannelId = @i", ("@i", id));
                var lastBefore = s.GetChannel(id)!.LastMessageId;
                var before = DateTime.Now.AddSeconds(-2);

                Assert.True(s.TakeOver(id, Board, "Per Holm", "takeover-board"));

                Assert.Equal("Active", State(c, id, Board));
                Assert.True(s.ChannelView(Club, Board, id)!.MyJoinedDate >= before, "styrelsen ser bara framåt: golvet är nu, inte kanalens början");
                var resp = s.CurrentResponsibility(id)!;
                Assert.Equal(Board, resp.ResponsibleMemberId);
                Assert.Equal("Per Holm", resp.AcceptedByName);
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChannelResponsibility WHERE ChannelId = @i AND EndedDate IS NULL", ("@i", id)));
                Assert.Equal("Replaced", Scalar<string>(c, "SELECT EndedReason FROM ClubChannelResponsibility WHERE ChannelId = @i AND ResponsibleMemberId = @m", ("@i", id), ("@m", Owner)));

                var sys = Scalar<string>(c, "SELECT SystemKey FROM ClubChatMessage WHERE ChannelId = @i AND Kind = N'System'", ("@i", id));
                Assert.Equal("takeover-board", sys);
                Assert.Equal(Board, Scalar<int>(c, "SELECT AuthorMemberId FROM ClubChatMessage WHERE ChannelId = @i AND Kind = N'System'", ("@i", id)));
                Assert.True(s.GetChannel(id)!.LastMessageId > lastBefore, "systemraden flyttar kanalens LastMessageId framåt");

                // Styrelsen ser inte det som skrevs innan: golvet är senare än den första raden.
                var floor = s.ChannelView(Club, Board, id)!.MyJoinedDate!.Value;
                Assert.DoesNotContain(s.ListMessages(id, floor, null, null), m => m.Kind == "User");
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Ta_over_en_stangd_eller_okand_kanal_gor_ingenting()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.CloseChannel(id));
                Assert.False(s.TakeOver(id, Board, "Per", "takeover-board"));
                Assert.Null(s.GetMember(id, Board));
                Assert.False(s.TakeOver(int.MaxValue, Board, "Per", "takeover-board"));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Tva_samtidiga_overtaganden_ger_en_gallande_ansvarsrad_och_inga_undantag()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                for (int round = 0; round < 10; round++)
                {
                    var id = NewChannel(s, "Övertag " + round);
                    var a = Task.Run(() => s.TakeOver(id, Board, "Per", "takeover-board"));
                    var b = Task.Run(() => s.TakeOver(id, Board2, "Pia", "takeover-board"));
                    Task.WaitAll(a, b);
                    Assert.True(a.Result && b.Result);
                    Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChannelResponsibility WHERE ChannelId = @i AND EndedDate IS NULL", ("@i", id)));
                }
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Stangd_kanal_avslutar_ansvaret_tar_inga_nya_inbjudningar_och_inbjudna_kan_inte_ga_med()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.CloseChannel(id));
                Assert.False(s.CloseChannel(id), "redan stängd");
                Assert.Null(s.CurrentResponsibility(id));
                Assert.Equal("Closed", Scalar<string>(c, "SELECT EndedReason FROM ClubChannelResponsibility WHERE ChannelId = @i", ("@i", id)));
                Assert.False(s.AcceptInvite(id, Invitee));
                Assert.False(s.SendInvite(id, Plain, Owner, ChatInviteDecision.Invite));
                Assert.Equal(0, s.PendingInviteCount(Club, Invitee));
                Assert.Equal(0, s.OpenCustomCount(Club));
                Assert.NotNull(s.ChannelView(Club, Owner, id)!.ClosedDate);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Medlemslistan_har_ansvarig_forst_aktiva_for_inbjudna_och_inte_de_som_lamnat_eller_tackat_nej()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                var id = NewChannel(s);
                Assert.True(s.SendInvite(id, Invitee, Owner, ChatInviteDecision.Invite));
                Assert.True(s.AcceptInvite(id, Invitee));
                Assert.True(s.SendInvite(id, Plain, Owner, ChatInviteDecision.Invite));          // väntar
                Assert.True(s.SendInvite(id, Board, Owner, ChatInviteDecision.Invite));
                Assert.True(s.DeclineInvite(id, Board));                                         // tackade nej
                var list = s.ChannelMembers(id, Club);
                Assert.Equal(new[] { Owner, Invitee, Plain }, list.Select(m => m.MemberId).ToArray());
                Assert.Equal(1, list[0].IsResponsible);
                Assert.Equal("Invited", list[2].State);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Skapade_senaste_dygnet_raknas_per_medlem_ur_kanalerna()
        {
            using var c = Open();
            Seed(c);
            try
            {
                var s = Store();
                NewChannel(s, "Ett"); NewChannel(s, "Två");
                Assert.Equal(2, s.CustomCreatedByMemberLast24h(Club, Owner));
                Assert.Equal(0, s.CustomCreatedByMemberLast24h(Club, Invitee));
                Exec(c, "UPDATE ClubChannel SET CreatedDate = DATEADD(HOUR, -25, SYSDATETIME()) WHERE OwnerId = @c AND Name = N'Ett'", ("@c", Club));
                Assert.Equal(1, s.CustomCreatedByMemberLast24h(Club, Owner));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Klubbens_val_har_forval_och_sparas()
        {
            using var c = Open();
            Seed(c);
            Exec(c, "DELETE FROM ClubChatSetting WHERE ClubId = @c", ("@c", Club));
            try
            {
                var s = Store();
                Assert.Equal("Board", s.GetClubSettings(Club).WhoCanCreate);
                Assert.Equal(12, s.GetClubSettings(Club).RetentionMonths);
                s.SetWhoCanCreate(Club, ChatWhoCanCreate.Members);
                Assert.Equal("Members", s.GetClubSettings(Club).WhoCanCreate);
                s.SetWhoCanCreate(Club, ChatWhoCanCreate.Board);
                Assert.Equal("Board", s.GetClubSettings(Club).WhoCanCreate);
            }
            finally { Exec(c, "DELETE FROM ClubChatSetting WHERE ClubId = @c", ("@c", Club)); Cleanup(c); }
        }
    }
}
