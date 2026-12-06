using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Vad ett chattutskick betyder. Förut räknades ett utskick där ingen enhet nåddes som klart (meddelandet markerades aviserat och försöktes aldrig mer), så en push kunde försvinna tyst.
    /// Nu: minst en enhet nådd = klart; ingen nådd men ett fel och försök kvar = försök igen; annars ge upp (så samma meddelande inte försöks för evigt).
    /// </summary>
    public class ChatPushJudgementTests
    {
        private static ChatPushRules.SendJudgement J(int delivered, int failed, int attempt) => ChatPushRules.Judge(delivered, failed, attempt);

        [Fact]
        public void Minst_en_enhet_nadd_ar_klart_aven_om_en_annan_misslyckades()
        {
            Assert.Equal(ChatPushRules.SendJudgement.Delivered, J(1, 0, 1));
            Assert.Equal(ChatPushRules.SendJudgement.Delivered, J(1, 1, 1));
            Assert.Equal(ChatPushRules.SendJudgement.Delivered, J(1, 1, ChatPushRules.MaxAttempts));
        }

        [Fact]
        public void Ingen_enhet_nadd_men_ett_fel_far_nytt_forsok_tills_forsoken_ar_slut()
        {
            Assert.Equal(ChatPushRules.SendJudgement.Retry, J(0, 1, 1));
            Assert.Equal(ChatPushRules.SendJudgement.Retry, J(0, 2, ChatPushRules.MaxAttempts - 1));
            Assert.Equal(ChatPushRules.SendJudgement.GiveUp, J(0, 1, ChatPushRules.MaxAttempts));
        }

        [Fact]
        public void Enheter_som_Google_sagt_ar_borttagna_ger_inget_nytt_forsok()
        {
            // Alla enheter 404/410: prenumerationerna är raderade och det finns inget att försöka mot.
            Assert.Equal(ChatPushRules.SendJudgement.GiveUp, J(0, 0, 1));
        }
    }
}
