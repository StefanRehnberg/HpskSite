using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Redigera ett meddelande: rena regler (författaren, 24 timmar, inte rapporterat, inte borttaget, inte ett systemmeddelande).</summary>
    public class ChatEditTests
    {
        private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

        [Fact]
        public void Forfattaren_far_andra_sitt_nyss_skickade_meddelande()
            => Assert.True(ChatMessageRules.CanEdit(7, 7, "User", Now.AddMinutes(-5), Now, false, false));

        [Fact]
        public void Ingen_annan_far_andra_det_inte_ens_den_som_modererar()
            => Assert.False(ChatMessageRules.CanEdit(8, 7, "User", Now.AddMinutes(-5), Now, false, false));

        [Fact]
        public void Fonstret_ar_24_timmar_pa_sekunden()
        {
            Assert.True(ChatMessageRules.CanEdit(7, 7, "User", Now - ChatMessageRules.EditWindow, Now, false, false));
            Assert.False(ChatMessageRules.CanEdit(7, 7, "User", Now - ChatMessageRules.EditWindow - TimeSpan.FromSeconds(1), Now, false, false));
            Assert.Equal(TimeSpan.FromHours(24), ChatMessageRules.EditWindow);
        }

        [Fact]
        public void Rapporterat_borttaget_och_systemmeddelanden_kan_inte_andras()
        {
            Assert.False(ChatMessageRules.CanEdit(7, 7, "User", Now.AddMinutes(-5), Now, false, reported: true));
            Assert.False(ChatMessageRules.CanEdit(7, 7, "User", Now.AddMinutes(-5), Now, deleted: true, reported: false));
            Assert.False(ChatMessageRules.CanEdit(7, 7, "System", Now.AddMinutes(-5), Now, false, false));
            Assert.False(ChatMessageRules.CanEdit(7, null, "User", Now.AddMinutes(-5), Now, false, false));   // borttagen medlem
        }

        [Fact]
        public void Ett_meddelande_fran_framtiden_ar_inte_redigerbart()   // klockskev: inget fönster som aldrig stänger
            => Assert.False(ChatMessageRules.CanEdit(7, 7, "User", Now.AddMinutes(5), Now, false, false));
    }
}
