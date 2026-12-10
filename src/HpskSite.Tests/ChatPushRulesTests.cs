using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatPushRulesTests
    {
        private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0);

        [Fact]
        public void Inget_nytt_ger_inget_push_oavsett_allt_annat()
        {
            Assert.Equal(ChatPushDecision.NothingNew, ChatPushRules.Decide(false, true, true, 0, null, Now));
        }

        [Fact]
        public void Tyst_kanal_amnet_av_och_utan_prenumeration_stoppar_push_i_den_ordningen()
        {
            Assert.Equal(ChatPushDecision.Muted, ChatPushRules.Decide(true, false, false, 3, null, Now));
            Assert.Equal(ChatPushDecision.TopicOff, ChatPushRules.Decide(false, false, false, 3, null, Now));
            Assert.Equal(ChatPushDecision.NoSubscription, ChatPushRules.Decide(false, true, false, 3, null, Now));
        }

        [Fact]
        public void Ledande_kant_forsta_nya_efter_tystnad_gar_direkt()
        {
            Assert.Equal(ChatPushDecision.Send, ChatPushRules.Decide(false, true, true, 1, null, Now));
            Assert.Equal(ChatPushDecision.Send, ChatPushRules.Decide(false, true, true, 1, Now.AddMinutes(-11), Now));
        }

        [Fact]
        public void Slapande_kant_inom_spärren_vantar()
        {
            Assert.Equal(ChatPushDecision.Throttled, ChatPushRules.Decide(false, true, true, 4, Now.AddSeconds(-1), Now));
            Assert.Equal(ChatPushDecision.Send, ChatPushRules.Decide(false, true, true, 4, Now - ChatPushRules.MinGap, Now));
        }

        [Theory]
        [InlineData(1, "1 nytt i Hela klubben")]
        [InlineData(3, "3 nya i Hela klubben")]
        [InlineData(100, "99+ nya i Hela klubben")]
        public void Texten_ar_samlad_och_bar_aldrig_meddelandet(int n, string expected)
        {
            Assert.Equal(expected, ChatPushRules.Text("Hela klubben", n));
        }

        [Theory]
        [InlineData(1, "Nytt i en av dina kanaler")]
        [InlineData(3, "3 nya i dina kanaler")]
        [InlineData(100, "99+ nya i dina kanaler")]
        public void En_egen_kanals_namn_star_aldrig_i_notisen(int n, string expected)
        {
            // Tavla 7: "I notiser och push står inget kanalnamn för en egen kanal."
            var text = ChatPushRules.Text(null, n);
            Assert.Equal(expected, text);
            Assert.DoesNotContain("Nybörjargrupp", text);
        }

        [Fact]
        public void Taggen_ar_en_per_kanal()
        {
            Assert.Equal("chat:7", ChatPushRules.Tag(7));
            Assert.NotEqual(ChatPushRules.Tag(7), ChatPushRules.Tag(8));
        }

        [Fact]
        public void Nya_raknar_bara_andras_efter_lasmarkor_och_senast_aviserade()
        {
            var recent = new (int, int?)[] { (5, 1), (6, 2), (7, 2), (8, null), (9, 1) };
            // Medlem 1, läst t.o.m. 4: 5 och 9 är egna → 6,7,8 räknas.
            Assert.Equal(3, ChatPushRules.NewFor(1, 4, 0, recent));
            // Redan aviserad t.o.m. 6: bara 7,8.
            Assert.Equal(2, ChatPushRules.NewFor(1, 4, 6, recent));
            // Läst t.o.m. 9: inget.
            Assert.Equal(0, ChatPushRules.NewFor(1, 9, 0, recent));
        }

        [Fact]
        public void Kanalen_markeras_aviserad_bara_om_ingen_vantar_pa_sparren()
        {
            Assert.True(ChatPushRules.CanAdvancePushedUpTo(new[] { ChatPushDecision.Send, ChatPushDecision.Muted, ChatPushDecision.NoSubscription }));
            Assert.False(ChatPushRules.CanAdvancePushedUpTo(new[] { ChatPushDecision.Send, ChatPushDecision.Throttled }));
            Assert.True(ChatPushRules.CanAdvancePushedUpTo(Array.Empty<ChatPushDecision>()));
        }
    }
}
