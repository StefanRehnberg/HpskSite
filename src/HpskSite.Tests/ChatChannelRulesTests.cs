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
        public void Egen_kanal_ar_bara_for_dess_medlemmar_styrelsen_laser_den_inte()
        {
            // Stefan 2026-12-02: styrelsen läser INTE egna kanaler. Den kan ta över ansvaret (blir då medlem) eller stänga.
            var c = Ch(ChatChannelKind.Custom);
            Assert.True(ChatChannelRules.CanRead(c, Vw(channelMember: true)));
            Assert.False(ChatChannelRules.CanRead(c, Vw()));
            Assert.False(ChatChannelRules.CanRead(c, Vw(admin: true)));
            Assert.False(ChatChannelRules.CanRead(c, Vw(admin: true, clubHasBoard: false)));
            Assert.False(ChatChannelRules.CanRead(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanWrite(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanModerate(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanReport(c, Vw(board: true)));
            Assert.Null(ChatChannelRules.ReadOnlyReason(c, Vw(board: true)));   // inget att förklara: kanalen är inte läsbar för den
            Assert.True(ChatChannelRules.CanWrite(c, Vw(board: true, channelMember: true)));
        }

        [Fact]
        public void Styrelseledamot_som_ar_medlem_i_en_egen_kanal_modererar_den_bara_som_ansvarig()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.False(ChatChannelRules.CanModerate(c, Vw(board: true, channelMember: true)));
            Assert.True(ChatChannelRules.CanModerate(c, Vw(board: true, channelMember: true, responsible: true)));
        }

        [Fact]
        public void Klubbadmin_ar_aldrig_moderator_i_en_egen_kanal_ens_utan_styrelse()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.False(ChatChannelRules.CanModerate(c, Vw(admin: true, clubHasBoard: false, channelMember: true)));
            Assert.False(ChatChannelRules.CanModerate(c, Vw(admin: true, clubHasBoard: false)));
        }

        // ── Ta över ansvaret och se att en egen kanal finns ──

        [Fact]
        public void Styrelsen_kan_ta_over_en_egen_kanal_men_inte_den_man_redan_ansvarar_for()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.True(ChatChannelRules.CanTakeOver(c, Vw(board: true)));
            Assert.False(ChatChannelRules.CanTakeOver(c, Vw(board: true, channelMember: true, responsible: true)));
            Assert.True(ChatChannelRules.CanTakeOver(c, Vw(board: true, channelMember: true)));   // medlem men inte ansvarig
            Assert.False(ChatChannelRules.CanTakeOver(c, Vw()));
        }

        [Fact]
        public void Klubbadmin_kan_ta_over_bara_nar_ingen_styrelse_finns()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.False(ChatChannelRules.CanTakeOver(c, Vw(admin: true, clubHasBoard: true)));
            Assert.True(ChatChannelRules.CanTakeOver(c, Vw(admin: true, clubHasBoard: false)));
        }

        [Fact]
        public void Ta_over_galler_bara_egna_oppna_kanaler_och_kraver_tillatet_konto()
        {
            Assert.False(ChatChannelRules.CanTakeOver(Ch(ChatChannelKind.Club), Vw(board: true)));
            Assert.False(ChatChannelRules.CanTakeOver(Ch(ChatChannelKind.Board), Vw(board: true)));
            Assert.False(ChatChannelRules.CanTakeOver(Ch(ChatChannelKind.Custom, closed: true), Vw(board: true)));
            Assert.False(ChatChannelRules.CanTakeOver(Ch(ChatChannelKind.Custom), Vw(ChatAccessDecision.Minor, board: true)));
            Assert.False(ChatChannelRules.CanTakeOver(Ch(ChatChannelKind.Custom), Vw(ChatAccessDecision.NotMember, board: true)));
        }

        [Fact]
        public void Styrelsen_ser_att_en_egen_kanal_finns_men_en_vanlig_medlem_ser_inte_andras()
        {
            var c = Ch(ChatChannelKind.Custom);
            Assert.True(ChatChannelRules.CanSeeExistence(c, Vw(board: true)));
            Assert.True(ChatChannelRules.CanSeeExistence(c, Vw(admin: true, clubHasBoard: false)));
            Assert.False(ChatChannelRules.CanSeeExistence(c, Vw(admin: true, clubHasBoard: true)));
            Assert.False(ChatChannelRules.CanSeeExistence(c, Vw()));
            Assert.False(ChatChannelRules.CanSeeExistence(c, Vw(ChatAccessDecision.Minor, board: true)));
            Assert.False(ChatChannelRules.CanSeeExistence(Ch(ChatChannelKind.Club), Vw(board: true)));   // gäller bara egna kanaler
        }

        // ── Ansvaret härleds, det lagras inte ──

        [Fact]
        public void Ansvaret_ar_giltigt_bara_om_raden_finns_och_ansvarig_fortfarande_kan_ansvara()
        {
            Assert.False(ChatResponsibilityRules.IsValid(new(RowExists: false, IsBoardKind: true, ResponsibleIsActiveChannelMember: true, ResponsibleHasChatAccess: true)));
            Assert.True(ChatResponsibilityRules.IsValid(new(true, true, false, false)));   // styrelsen som roll: följer rollerna, ingen enskild person
            Assert.True(ChatResponsibilityRules.IsValid(new(true, false, true, true)));
            Assert.False(ChatResponsibilityRules.IsValid(new(true, false, false, true)));   // ansvarig är inte längre med i kanalen
            Assert.False(ChatResponsibilityRules.IsValid(new(true, false, true, false)));   // ansvarig har lämnat klubben, blivit låst eller minderårig
            Assert.False(ChatResponsibilityRules.IsValid(new(true, false, false, false)));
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
        public void Klubbadmin_modererar_klubbkanalen_med_eller_utan_styrelse_men_aldrig_styrelsekanalen()
        {
            var c = Ch(mode: ChatWriteMode.AdminOnly);
            foreach (var hasBoard in new[] { true, false })
            {
                Assert.True(ChatChannelRules.CanWrite(c, Vw(admin: true, clubHasBoard: hasBoard)));
                Assert.True(ChatChannelRules.CanModerate(Ch(), Vw(admin: true, clubHasBoard: hasBoard)));
                Assert.False(ChatChannelRules.CanRead(Ch(ChatChannelKind.Board), Vw(admin: true, clubHasBoard: hasBoard)));
                Assert.False(ChatChannelRules.CanModerate(Ch(ChatChannelKind.Board), Vw(admin: true, clubHasBoard: hasBoard)));
            }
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
