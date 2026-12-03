using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Överlämning av ansvar (klubbchatten 1b-4) som rena funktioner. Ansvaret ligger kvar hos den som lämnar över tills mottagaren själv godkänt, så kanalen blir aldrig
    /// skrivskyddad av en obesvarad överlämning. En obesvarad överlämning förfaller efter 14 dagar.
    /// </summary>
    public class ChatDelegationRulesTests
    {
        private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

        private static ChatChannelFacts Custom(bool closed = false, bool resp = true) => new(ChatChannelKind.Custom, ChatWriteMode.All, resp, closed);
        private static ChatViewerFacts Vw(ChatAccessDecision access = ChatAccessDecision.Allowed, bool board = false, bool admin = false, bool member = false, bool responsible = false)
            => new(access, board, admin, member, responsible, true);

        [Fact]
        public void Bara_den_ansvariga_medlemmen_lamnar_over_i_en_oppen_egen_kanal()
        {
            Assert.True(ChatDelegationRules.CanPropose(Custom(), Vw(member: true, responsible: true)));
            Assert.False(ChatDelegationRules.CanPropose(Custom(), Vw(member: true)));
            Assert.False(ChatDelegationRules.CanPropose(Custom(), Vw(board: true)));
            Assert.False(ChatDelegationRules.CanPropose(Custom(closed: true), Vw(member: true, responsible: true)));
            Assert.False(ChatDelegationRules.CanPropose(Custom(), Vw(ChatAccessDecision.Locked, member: true, responsible: true)));
            Assert.False(ChatDelegationRules.CanPropose(new ChatChannelFacts(ChatChannelKind.Club, ChatWriteMode.All, true, false), Vw(board: true, member: true, responsible: true)));
        }

        [Theory]
        [InlineData(true, true, false, false, ChatDelegationTarget.Ok)]
        [InlineData(false, true, false, false, ChatDelegationTarget.NotActiveMember)]
        [InlineData(true, false, false, false, ChatDelegationTarget.CannotUseChat)]
        [InlineData(true, true, true, false, ChatDelegationTarget.Self)]
        [InlineData(true, true, false, true, ChatDelegationTarget.AlreadyResponsible)]
        public void Mottagaren_ska_vara_en_annan_aktiv_medlem_som_far_anvanda_chatten(bool activeMember, bool hasAccess, bool isSelf, bool alreadyResponsible, ChatDelegationTarget expected)
            => Assert.Equal(expected, ChatDelegationRules.CheckTarget(activeMember, hasAccess, isSelf, alreadyResponsible));

        [Fact]
        public void Forfallodatumet_ar_14_dagar_efter_forslaget()
        {
            Assert.Equal(14, ChatDelegationRules.ExpiryDays);
            Assert.Equal(Now.AddDays(14), ChatDelegationRules.ExpiresAt(Now));
        }

        [Theory]
        [InlineData("Pending", false, ChatDelegationState.Pending)]
        [InlineData("Pending", true, ChatDelegationState.Expired)]
        [InlineData("Accepted", false, ChatDelegationState.Accepted)]
        [InlineData("Accepted", true, ChatDelegationState.Accepted)]
        [InlineData("Declined", true, ChatDelegationState.Declined)]
        [InlineData("Cancelled", false, ChatDelegationState.Cancelled)]
        [InlineData("Expired", false, ChatDelegationState.Expired)]
        [InlineData("x", false, ChatDelegationState.Unknown)]
        public void Tillstandet_ar_det_lagrade_men_en_obesvarad_forfallen_ar_Expired(string stored, bool pastExpiry, ChatDelegationState expected)
            => Assert.Equal(expected, ChatDelegationRules.EffectiveState(stored, pastExpiry));

        [Fact]
        public void Mottagaren_svarar_bara_pa_sin_egen_obesvarade_overlamning_med_tillatet_konto()
        {
            Assert.True(ChatDelegationRules.CanRespond(ChatDelegationState.Pending, viewerIsRecipient: true, Vw(member: true)));
            Assert.False(ChatDelegationRules.CanRespond(ChatDelegationState.Pending, viewerIsRecipient: false, Vw(member: true)));
            Assert.False(ChatDelegationRules.CanRespond(ChatDelegationState.Expired, true, Vw(member: true)));
            Assert.False(ChatDelegationRules.CanRespond(ChatDelegationState.Accepted, true, Vw(member: true)));
            Assert.False(ChatDelegationRules.CanRespond(ChatDelegationState.Pending, true, Vw(ChatAccessDecision.Minor, member: true)));
            Assert.False(ChatDelegationRules.CanRespond(ChatDelegationState.Pending, true, Vw(member: false)));
        }

        [Fact]
        public void Den_som_lamnar_over_kan_dra_tillbaka_sa_lange_den_ar_obesvarad()
        {
            Assert.True(ChatDelegationRules.CanCancel(ChatDelegationState.Pending, viewerIsProposer: true));
            Assert.False(ChatDelegationRules.CanCancel(ChatDelegationState.Pending, viewerIsProposer: false));
            Assert.False(ChatDelegationRules.CanCancel(ChatDelegationState.Accepted, viewerIsProposer: true));
            Assert.False(ChatDelegationRules.CanCancel(ChatDelegationState.Expired, viewerIsProposer: true));
        }

        [Fact]
        public void Vid_godkannandet_prövas_allt_pa_nytt()
        {
            // Ett godkännande är en transaktion: avsändaren måste fortfarande vara den ansvariga, mottagaren fortfarande aktiv, kanalen öppen, och fristen inte passerad.
            Assert.Equal(ChatDelegationAccept.Ok, ChatDelegationRules.CheckAccept(true, true, true, true, true));
            Assert.Equal(ChatDelegationAccept.SenderNoLongerResponsible, ChatDelegationRules.CheckAccept(false, true, true, true, true));
            Assert.Equal(ChatDelegationAccept.RecipientNotMember, ChatDelegationRules.CheckAccept(true, false, true, true, true));
            Assert.Equal(ChatDelegationAccept.RecipientCannotUseChat, ChatDelegationRules.CheckAccept(true, true, false, true, true));
            Assert.Equal(ChatDelegationAccept.ChannelClosed, ChatDelegationRules.CheckAccept(true, true, true, false, true));
            Assert.Equal(ChatDelegationAccept.Expired, ChatDelegationRules.CheckAccept(true, true, true, true, false));
        }

        [Fact]
        public void Systemraden_efter_en_overlamning_har_sin_egen_nyckel()
        {
            Assert.Equal("delegated", ChatDelegationRules.SystemKey);
        }
    }
}
