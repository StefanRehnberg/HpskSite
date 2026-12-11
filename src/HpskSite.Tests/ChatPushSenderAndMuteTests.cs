using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Notistext med avsändare (aldrig meddelandetext) och tystning på tid (3a, 2026-12-11).</summary>
    public class ChatPushSenderAndMuteTests
    {
        private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);

        [Fact]
        public void Tystad_tills_vidare_eller_pa_tid_som_inte_gatt_ut_ar_tyst()
        {
            Assert.False(ChatPushRules.IsMuted(false, null, Now));
            Assert.True(ChatPushRules.IsMuted(true, null, Now));
            Assert.True(ChatPushRules.IsMuted(false, Now.AddMinutes(1), Now));
            Assert.False(ChatPushRules.IsMuted(false, Now, Now));                 // precis utgången = inte längre tyst
            Assert.False(ChatPushRules.IsMuted(false, Now.AddMinutes(-1), Now));
            Assert.True(ChatPushRules.IsMuted(true, Now.AddMinutes(-1), Now));    // tills vidare vinner över en gammal tidsgräns
        }

        [Fact]
        public void Texten_med_avsandare_bar_aldrig_meddelandet_och_namnger_inte_en_egen_kanal()
        {
            Assert.Equal("Per Holm skrev i Hela klubben", ChatPushRules.TextWithSender("Hela klubben", 1, "Per Holm", true));
            Assert.Equal("3 nya från Per Holm i Hela klubben", ChatPushRules.TextWithSender("Hela klubben", 3, "Per Holm", true));
            Assert.Equal("3 nya i Hela klubben, senast från Per Holm", ChatPushRules.TextWithSender("Hela klubben", 3, "Per Holm", false));
            Assert.Equal("Per Holm skrev i en av dina kanaler", ChatPushRules.TextWithSender(null, 1, "Per Holm", true));
            Assert.Equal("99+ nya från Per Holm i Hela klubben", ChatPushRules.TextWithSender("Hela klubben", 500, "Per Holm", true));
        }

        [Fact]
        public void Okand_avsandare_ger_den_vanliga_texten_utan_namn()
        {
            Assert.Equal(ChatPushRules.Text("Hela klubben", 3), ChatPushRules.TextWithSender("Hela klubben", 3, null, false));
            Assert.Equal(ChatPushRules.Text("Hela klubben", 1), ChatPushRules.TextWithSender("Hela klubben", 1, "  ", true));
        }

        [Fact]
        public void Avsandaren_ar_senaste_andras_meddelande_efter_det_mottagaren_sett()
        {
            var recent = new List<(int Id, int? AuthorMemberId, string? AuthorName)>
            {
                (10, 1, "Anna"), (11, 2, "Per Holm"), (12, null, "System"), (13, 7, "Jag själv"), (14, 2, "Per Holm"),
            };
            // Mottagare 7: ser Per (11, 14), inte sig själv, inte systemraden.
            var (sender, single) = ChatPushRules.SenderFor(7, 10, 0, recent);
            Assert.Equal("Per Holm", sender);
            Assert.True(single);
            // Från golv 0 är Anna också med: flera avsändare, senast Per.
            var (s2, one2) = ChatPushRules.SenderFor(7, 0, 0, recent);
            Assert.Equal("Per Holm", s2);
            Assert.False(one2);
            // Allt redan sett: ingen avsändare.
            Assert.Null(ChatPushRules.SenderFor(7, 14, 0, recent).Sender);
            // Det som redan aviserats räknas inte.
            Assert.Null(ChatPushRules.SenderFor(7, 0, 14, recent).Sender);
        }

        [Fact]
        public void Ett_nytt_amne_har_forval_pa_och_ar_kant()
        {
            Assert.True(HpskSite.Services.NotificationTopics.IsKnown(HpskSite.Services.NotificationTopics.ClubChatSender));
            Assert.True(HpskSite.Services.NotificationTopics.DefaultEnabled(HpskSite.Services.NotificationTopics.ClubChatSender));
        }
    }
}
