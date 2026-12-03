using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatCustomChannelRulesTests
    {
        private static ChatChannelFacts Custom(bool resp = true, bool closed = false) => new(ChatChannelKind.Custom, ChatWriteMode.All, resp, closed);

        private static ChatViewerFacts Vw(ChatAccessDecision access = ChatAccessDecision.Allowed, bool board = false, bool admin = false,
            bool member = false, bool responsible = false, bool clubHasBoard = true)
            => new(access, board, admin, member, responsible, clubHasBoard);

        private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

        /// <summary>Markörerna i testdatan blir riktiga riktningstecken här, så att inga osynliga tecken står i källan.</summary>
        private static string? Z(string? s) => s?.Replace("<RLO>", ((char)0x202E).ToString()).Replace("<LRM>", ((char)0x200E).ToString());

        // ── Skapa ──

        [Fact]
        public void Forval_Board_styrelsen_och_klubbadmin_far_skapa_en_vanlig_medlem_inte()
        {
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(board: true), ChatWhoCanCreate.Board, 0, 0));
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(admin: true), ChatWhoCanCreate.Board, 0, 0));
            Assert.Equal(ChatCreateRefusal.NotAllowed, ChatCustomChannelRules.CanCreate(Vw(), ChatWhoCanCreate.Board, 0, 0));
        }

        [Fact]
        public void Members_ger_alla_tillatna_medlemmar_ratt_att_skapa()
        {
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(), ChatWhoCanCreate.Members, 0, 0));
        }

        [Theory]
        [InlineData(ChatAccessDecision.NotApproved)]
        [InlineData(ChatAccessDecision.Locked)]
        [InlineData(ChatAccessDecision.NotMember)]
        [InlineData(ChatAccessDecision.Minor)]
        public void Ingen_ej_tillaten_far_skapa_ens_som_styrelse_eller_admin(ChatAccessDecision a)
        {
            foreach (var who in Enum.GetValues<ChatWhoCanCreate>())
                Assert.Equal(ChatCreateRefusal.NotAllowed, ChatCustomChannelRules.CanCreate(Vw(a, board: true, admin: true), who, 0, 0));
        }

        [Fact]
        public void Klubbtaket_25_galler_alla_aven_styrelsen()
        {
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(board: true), ChatWhoCanCreate.Board, 0, 24));
            Assert.Equal(ChatCreateRefusal.ClubFull, ChatCustomChannelRules.CanCreate(Vw(board: true), ChatWhoCanCreate.Board, 0, 25));
            Assert.Equal(ChatCreateRefusal.ClubFull, ChatCustomChannelRules.CanCreate(Vw(admin: true), ChatWhoCanCreate.Members, 0, 26));
            Assert.Equal(ChatCreateRefusal.ClubFull, ChatCustomChannelRules.CanCreate(Vw(), ChatWhoCanCreate.Members, 0, 25));
        }

        [Fact]
        public void Tre_nya_per_dygn_galler_vanliga_medlemmar_aldrig_styrelse_eller_klubbadmin()
        {
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(), ChatWhoCanCreate.Members, 2, 0));
            Assert.Equal(ChatCreateRefusal.TooManyToday, ChatCustomChannelRules.CanCreate(Vw(), ChatWhoCanCreate.Members, 3, 0));
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(board: true), ChatWhoCanCreate.Members, 9, 0));
            Assert.Equal(ChatCreateRefusal.None, ChatCustomChannelRules.CanCreate(Vw(admin: true), ChatWhoCanCreate.Members, 9, 0));
        }

        [Fact]
        public void ParseWho_okant_varde_ger_det_strangaste()
        {
            Assert.Equal(ChatWhoCanCreate.Members, ChatCustomChannelRules.ParseWho("Members"));
            Assert.Equal(ChatWhoCanCreate.Board, ChatCustomChannelRules.ParseWho("Board"));
            Assert.Equal(ChatWhoCanCreate.Board, ChatCustomChannelRules.ParseWho(null));
            Assert.Equal(ChatWhoCanCreate.Board, ChatCustomChannelRules.ParseWho("alla"));
        }

        // ── Namn ──

        [Theory]
        [InlineData("Nybörjargrupp 2027", "Nybörjargrupp 2027")]
        [InlineData("  Fest   2027  ", "Fest 2027")]
        [InlineData("Veckolaget<RLO>", "Veckolaget")]                 // riktningstecken bort
        [InlineData("Ve\u0007ckolaget", "Ve ckolaget")]               // kontrolltecken blir blanksteg
        [InlineData("Två\nrader", "Två rader")]
        public void Namn_rensas(string raw, string expected)
        {
            Assert.Equal(ChatNameCheck.Ok, ChatCustomChannelRules.CheckName(Z(raw), out var clean));
            Assert.Equal(expected, clean);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("ab")]
        [InlineData(" a  ")]
        [InlineData("<RLO><RLO>")]
        public void Alltfor_kort_namn_nekas(string? raw)
        {
            Assert.Equal(ChatNameCheck.TooShort, ChatCustomChannelRules.CheckName(Z(raw), out _));
        }

        [Fact]
        public void Namn_hogst_60_tecken()
        {
            Assert.Equal(ChatNameCheck.Ok, ChatCustomChannelRules.CheckName(new string('a', 60), out _));
            Assert.Equal(ChatNameCheck.TooLong, ChatCustomChannelRules.CheckName(new string('a', 61), out _));
        }

        [Theory]
        [InlineData("Hela klubben")]
        [InlineData("hela KLUBBEN")]
        [InlineData("  Styrelsen ")]
        [InlineData("STYRELSEN")]
        [InlineData("Hela<LRM> klubben")]
        public void Reserverade_namn_nekas_oavsett_skiftlage_och_dolda_tecken(string raw)
        {
            Assert.Equal(ChatNameCheck.Reserved, ChatCustomChannelRules.CheckName(Z(raw), out _));
        }

        [Fact]
        public void Beskrivning_rensas_klipps_och_tom_blir_ingen()
        {
            Assert.Null(ChatCustomChannelRules.CleanDescription(null));
            Assert.Null(ChatCustomChannelRules.CleanDescription("  \n \n "));
            Assert.Equal("Rad ett\n\nRad två", ChatCustomChannelRules.CleanDescription("Rad  ett\n\n\n\nRad två"));   // högst en tom rad i följd
            Assert.Equal(300, ChatCustomChannelRules.CleanDescription(new string('x', 500))!.Length);
            Assert.Equal("Hej", ChatCustomChannelRules.CleanDescription(Z("H<RLO>ej")));
        }

        // ── Inbjudan ──

        [Fact]
        public void Ny_inbjudan_nar_ingen_rad_finns()
        {
            Assert.Equal(ChatInviteDecision.Invite, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.None, null, Now, 3, false));
        }

        [Fact]
        public void Redan_aktiv_eller_inbjuden_ger_inget_nytt()
        {
            Assert.Equal(ChatInviteDecision.AlreadyMember, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Active, null, Now, 3, false));
            Assert.Equal(ChatInviteDecision.AlreadyInvited, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Invited, null, Now, 3, false));
        }

        [Fact]
        public void Avbojd_inbjudan_kan_inte_upprepas_pa_30_dagar_sedan_gar_det()
        {
            var declined = Now.AddDays(-29);
            Assert.Equal(ChatInviteDecision.TooSoonAfterDecline, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Declined, declined, Now, 3, false));
            Assert.Equal(ChatInviteDecision.ReInvite, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Declined, Now.AddDays(-31), Now, 3, false));
            Assert.Equal(ChatInviteDecision.ReInvite, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Declined, Now.AddDays(-30), Now, 3, false));
        }

        [Fact]
        public void Lamnat_eller_borttagen_kan_bjudas_in_pa_nytt_direkt()
        {
            Assert.Equal(ChatInviteDecision.ReInvite, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Removed, Now.AddMinutes(-1), Now, 3, false));
        }

        [Fact]
        public void Taket_500_medlemmar_raknar_aktiva_och_inbjudna()
        {
            Assert.Equal(ChatInviteDecision.Invite, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.None, null, Now, 499, false));
            Assert.Equal(ChatInviteDecision.ChannelFull, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.None, null, Now, 500, false));
            Assert.Equal(ChatInviteDecision.ChannelFull, ChatCustomChannelRules.DecideInvite(ChatChannelMemberState.Removed, null, Now, 500, false));
        }

        [Fact]
        public void Stangd_kanal_tar_inga_inbjudningar_och_gar_fore_allt_annat()
        {
            foreach (var s in Enum.GetValues<ChatChannelMemberState>())
                Assert.Equal(ChatInviteDecision.ChannelClosed, ChatCustomChannelRules.DecideInvite(s, Now, Now, 0, true));
        }

        [Theory]
        [InlineData(true, false, ChatAgeStatus.Adult, true)]
        [InlineData(false, false, ChatAgeStatus.Adult, false)]
        [InlineData(true, true, ChatAgeStatus.Adult, false)]
        [InlineData(true, false, ChatAgeStatus.Minor, false)]
        [InlineData(true, false, ChatAgeStatus.Missing, false)]
        [InlineData(true, false, ChatAgeStatus.Invalid, false)]
        public void Bara_godkanda_ej_lasta_vuxna_kan_bjudas_in(bool approved, bool locked, ChatAgeStatus age, bool expected)
        {
            Assert.Equal(expected, ChatCustomChannelRules.CanBeInvited(approved, locked, age));
        }

        // ── Bjuda in, ta bort, lämna, stänga ──

        [Fact]
        public void Bara_ansvarig_medlem_bjuder_in_inte_styrelsen_inte_en_vanlig_medlem()
        {
            Assert.True(ChatCustomChannelRules.CanInvite(Custom(), Vw(member: true, responsible: true)));
            Assert.False(ChatCustomChannelRules.CanInvite(Custom(), Vw(member: true)));
            Assert.False(ChatCustomChannelRules.CanInvite(Custom(), Vw(board: true)));
            Assert.False(ChatCustomChannelRules.CanInvite(Custom(), Vw(admin: true, clubHasBoard: false)));
            Assert.False(ChatCustomChannelRules.CanInvite(Custom(closed: true), Vw(member: true, responsible: true)));
            Assert.False(ChatCustomChannelRules.CanInvite(new ChatChannelFacts(ChatChannelKind.Club, ChatWriteMode.All, true, false), Vw(board: true)));
        }

        [Fact]
        public void Ta_bort_en_medlem_ansvarig_ej_sig_sjalv_och_ej_den_ansvariga()
        {
            var me = Vw(member: true, responsible: true);
            Assert.True(ChatCustomChannelRules.CanRemoveMember(Custom(), me, targetIsSelf: false, targetIsResponsible: false));
            Assert.False(ChatCustomChannelRules.CanRemoveMember(Custom(), me, targetIsSelf: true, targetIsResponsible: false));
            Assert.False(ChatCustomChannelRules.CanRemoveMember(Custom(), me, targetIsSelf: false, targetIsResponsible: true));
            Assert.False(ChatCustomChannelRules.CanRemoveMember(Custom(), Vw(member: true), false, false));
            Assert.False(ChatCustomChannelRules.CanRemoveMember(Custom(), Vw(board: true), false, false));
            Assert.False(ChatCustomChannelRules.CanRemoveMember(Custom(closed: true), me, false, false));
        }

        [Fact]
        public void Lamna_gar_for_en_aktiv_medlem_men_inte_for_den_ansvariga()
        {
            Assert.True(ChatCustomChannelRules.CanLeave(Custom(), Vw(member: true)));
            Assert.False(ChatCustomChannelRules.CanLeave(Custom(), Vw(member: true, responsible: true)));
            Assert.False(ChatCustomChannelRules.CanLeave(Custom(), Vw()));
            Assert.False(ChatCustomChannelRules.CanLeave(Custom(closed: true), Vw(member: true)));
        }

        [Fact]
        public void Stanga_ansvarig_eller_styrelsen_men_inte_en_vanlig_medlem_och_inte_tva_ganger()
        {
            Assert.True(ChatCustomChannelRules.CanClose(Custom(), Vw(member: true, responsible: true)));
            Assert.True(ChatCustomChannelRules.CanClose(Custom(), Vw(board: true)));
            Assert.True(ChatCustomChannelRules.CanClose(Custom(), Vw(admin: true, clubHasBoard: false)));
            Assert.False(ChatCustomChannelRules.CanClose(Custom(), Vw(member: true)));
            Assert.False(ChatCustomChannelRules.CanClose(Custom(), Vw()));
            Assert.False(ChatCustomChannelRules.CanClose(Custom(closed: true), Vw(board: true)));
            Assert.False(ChatCustomChannelRules.CanClose(Custom(), Vw(ChatAccessDecision.Locked, board: true)));
        }

        [Fact]
        public void Inbjuden_svarar_bara_med_tillatet_konto_och_oppen_kanal()
        {
            Assert.True(ChatCustomChannelRules.CanRespondToInvite(Custom(), Vw(), ChatChannelMemberState.Invited));
            Assert.False(ChatCustomChannelRules.CanRespondToInvite(Custom(), Vw(), ChatChannelMemberState.None));
            Assert.False(ChatCustomChannelRules.CanRespondToInvite(Custom(), Vw(), ChatChannelMemberState.Active));
            Assert.False(ChatCustomChannelRules.CanRespondToInvite(Custom(), Vw(), ChatChannelMemberState.Declined));
            Assert.False(ChatCustomChannelRules.CanRespondToInvite(Custom(closed: true), Vw(), ChatChannelMemberState.Invited));
            Assert.False(ChatCustomChannelRules.CanRespondToInvite(Custom(), Vw(ChatAccessDecision.Minor), ChatChannelMemberState.Invited));
        }

        [Fact]
        public void Tillstandstext_tolkas_och_okant_blir_None()
        {
            Assert.Equal(ChatChannelMemberState.Invited, ChatCustomChannelRules.ParseState("Invited"));
            Assert.Equal(ChatChannelMemberState.Active, ChatCustomChannelRules.ParseState("Active"));
            Assert.Equal(ChatChannelMemberState.Declined, ChatCustomChannelRules.ParseState("Declined"));
            Assert.Equal(ChatChannelMemberState.Removed, ChatCustomChannelRules.ParseState("Removed"));
            Assert.Equal(ChatChannelMemberState.None, ChatCustomChannelRules.ParseState(null));
            Assert.Equal(ChatChannelMemberState.None, ChatCustomChannelRules.ParseState("x"));
        }
    }
}
