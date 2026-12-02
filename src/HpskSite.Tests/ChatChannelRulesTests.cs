using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatChannelRulesTests
    {
        private static ChatChannelFacts Ch(ChatChannelKind kind = ChatChannelKind.Club, ChatWriteMode mode = ChatWriteMode.All, bool resp = true, bool closed = false)
            => new(kind, mode, resp, closed);

        private static ChatViewerFacts Vw(ChatAccessDecision access = ChatAccessDecision.Allowed, bool board = false, bool admin = false,
            bool channelMember = false, bool responsible = false, bool clubHasBoard = true)
            => new(access, board, admin, channelMember, responsible, clubHasBoard);

        // ── Läsa ──

        [Fact]
        public void Hela_klubben_kan_alla_tillatna_lasa()
        {
            Assert.True(ChatChannelRules.CanRead(Ch(), Vw()));
        }

        [Theory]
        [InlineData(ChatAccessDecision.NotApproved)]
        [InlineData(ChatAccessDecision.Locked)]
        [InlineData(ChatAccessDecision.NotMember)]
        [InlineData(ChatAccessDecision.AgeUnknown)]
        [InlineData(ChatAccessDecision.AgeInvalid)]
        [InlineData(ChatAccessDecision.Minor)]
        public void Ingen_ej_tillaten_laser_eller_skriver_ens_som_styrelseledamot_eller_admin(ChatAccessDecision a)
        {
            var v = Vw(a, board: true, admin: true, channelMember: true, responsible: true);
            foreach (var kind in Enum.GetValues<ChatChannelKind>())
            {
                Assert.False(ChatChannelRules.CanRead(Ch(kind), v));
                Assert.False(ChatChannelRules.CanWrite(Ch(kind), v));
                Assert.False(ChatChannelRules.CanModerate(Ch(kind), v));
                Assert.False(ChatChannelRules.CanReport(Ch(kind), v));
            }
        }

        [Fact]
        public void Styrelsekanalen_ar_bara_for_styrelsen_aven_klubbadmin_nekas()
        {
            var c = Ch(ChatChannelKind.Board);
            Assert.True(ChatChannelRules.CanRead(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanRead(c, Vw()));
            Assert.False(ChatChannelRules.CanRead(c, Vw(admin: true)));
            Assert.False(ChatChannelRules.CanRead(c, Vw(admin: true, clubHasBoard: false)));
        }

        [Fact]
        public void Egen_kanal_ar_for_dess_medlemmar_styrelsen_laser_som_reserv_men_skriver_inte()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.True(ChatChannelRules.CanRead(c, Vw(channelMember: true)));
            Assert.False(ChatChannelRules.CanRead(c, Vw()));
            Assert.False(ChatChannelRules.CanRead(c, Vw(admin: true)));
            Assert.True(ChatChannelRules.CanRead(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanWrite(c, Vw(board: true)));
            Assert.Equal("not-a-member", ChatChannelRules.ReadOnlyReason(c, Vw(board: true)));
            Assert.True(ChatChannelRules.CanWrite(c, Vw(board: true, channelMember: true)));
        }

        // ── Skriva ──

        [Fact]
        public void Utan_godkand_ansvarig_ar_kanalen_skrivskyddad_men_inte_dold()
        {
            var c = Ch(resp: false);
            Assert.True(ChatChannelRules.CanRead(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanWrite(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanWrite(c, Vw()));
            Assert.Equal("no-responsible", ChatChannelRules.ReadOnlyReason(c, Vw()));
        }

        [Fact]
        public void Stangd_kanal_ar_skrivskyddad_for_alla()
        {
            var c = Ch(closed: true);
            Assert.False(ChatChannelRules.CanWrite(c, Vw(board: true)));
            Assert.Equal("closed", ChatChannelRules.ReadOnlyReason(c, Vw()));
        }

        [Fact]
        public void Alla_skriver_ar_forvalet()
        {
            Assert.True(ChatChannelRules.CanWrite(Ch(), Vw()));
            Assert.Null(ChatChannelRules.ReadOnlyReason(Ch(), Vw()));
        }

        [Fact]
        public void Bara_admin_skriver_styrelsen_skriver_medlemmen_laser()
        {
            var c = Ch(mode: ChatWriteMode.AdminOnly);
            Assert.True(ChatChannelRules.CanWrite(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanWrite(c, Vw()));
            Assert.True(ChatChannelRules.CanRead(c, Vw()));
            Assert.Equal("admin-only", ChatChannelRules.ReadOnlyReason(c, Vw()));
        }

        [Fact]
        public void Klubbadmin_ar_reserv_bara_nar_ingen_styrelse_finns()
        {
            var c = Ch(mode: ChatWriteMode.AdminOnly);
            Assert.False(ChatChannelRules.CanWrite(c, Vw(admin: true, clubHasBoard: true)));
            Assert.True(ChatChannelRules.CanWrite(c, Vw(admin: true, clubHasBoard: false)));
            Assert.True(ChatChannelRules.CanModerate(Ch(), Vw(admin: true, clubHasBoard: false)));
            Assert.False(ChatChannelRules.CanModerate(Ch(), Vw(admin: true, clubHasBoard: true)));
        }

        [Fact]
        public void Reserven_betyder_att_kanalen_inte_blir_skrivskyddad_utan_styrelse()
        {
            // Klubb utan registrerad styrelse: ansvarsraden finns (klubbadmin godkände), alla skriver.
            Assert.True(ChatChannelRules.CanWrite(Ch(resp: true), Vw(clubHasBoard: false)));
        }

        [Fact]
        public void Egen_kanals_ansvarige_modererar_men_en_vanlig_medlem_gor_det_inte()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.True(ChatChannelRules.CanModerate(c, Vw(channelMember: true, responsible: true)));
            Assert.False(ChatChannelRules.CanModerate(c, Vw(channelMember: true)));
            Assert.False(ChatChannelRules.CanModerate(c, Vw(responsible: true))); // ansvarig men inte längre med i kanalen
        }

        [Fact]
        public void Vanlig_medlem_modererar_aldrig_klubbkanalen()
        {
            Assert.False(ChatChannelRules.CanModerate(Ch(), Vw()));
            Assert.True(ChatChannelRules.CanModerate(Ch(), Vw(board: true)));
        }

        // ── Historik från inträdet ──

        [Fact]
        public void Golvet_ar_det_senaste_av_medlem_sedan_och_radens_skapande()
        {
            var since = new DateTime(2015, 3, 1);
            var created = new DateTime(2026, 12, 2, 10, 0, 0);
            Assert.Equal(created, ChatChannelRules.HistoryFloor(ChatChannelKind.Club, since, created, null));
            Assert.Equal(since, ChatChannelRules.HistoryFloor(ChatChannelKind.Club, since, null, null));
            Assert.Equal(created, ChatChannelRules.HistoryFloor(ChatChannelKind.Club, null, created, null));
        }

        [Fact]
        public void Okant_inkomst_faller_stangt()
        {
            Assert.Equal(DateTime.MaxValue, ChatChannelRules.HistoryFloor(ChatChannelKind.Club, null, null, null));
            Assert.Equal(DateTime.MaxValue, ChatChannelRules.HistoryFloor(ChatChannelKind.Custom, null, null, null));
            Assert.Equal(DateTime.MaxValue, ChatChannelRules.HistoryFloor(ChatChannelKind.Board, null, null, null));
        }

        [Fact]
        public void Egen_kanal_borjar_den_dag_man_gick_med()
        {
            var joined = new DateTime(2026, 12, 2);
            Assert.Equal(joined, ChatChannelRules.HistoryFloor(ChatChannelKind.Custom, new DateTime(2010, 1, 1), new DateTime(2010, 1, 1), joined));
        }

        [Fact]
        public void Styrelsekanalens_golv_ar_aven_rollens_tilldelning()
        {
            var role = new DateTime(2026, 11, 1);
            Assert.Equal(role, ChatChannelRules.HistoryFloor(ChatChannelKind.Board, new DateTime(2015, 1, 1), new DateTime(2020, 1, 1), null, role));
        }
    }
}
