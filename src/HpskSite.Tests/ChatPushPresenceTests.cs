using HpskSite.Services.Chat;
using HpskSite.Services.Notifications;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Närvaro (ingen notis till den som tittar på kanalen), pushutfallet "Present" och reglerna för prenumerationsadresser.</summary>
    public class ChatPushPresenceTests
    {
        private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0);

        [Fact]
        public void Den_som_tittar_pa_kanalen_far_ingen_notis_om_nytt_dar()
        {
            Assert.Equal(ChatPushDecision.Present, ChatPushRules.Decide(false, true, true, 3, null, Now, present: true));
            Assert.Equal(ChatPushDecision.Send, ChatPushRules.Decide(false, true, true, 3, null, Now, present: false));
        }

        [Fact]
        public void Narvaro_stoppar_inte_att_kanalen_markeras_som_avklarad()
        {
            // Throttled väntar på att spärren ska gå ut; Present gör det inte (meddelandet ligger kvar som oläst i läsmarkören om hen lämnar innan det hunnit markeras).
            Assert.True(ChatPushRules.CanAdvancePushedUpTo(new[] { ChatPushDecision.Present, ChatPushDecision.Send }));
            Assert.False(ChatPushRules.CanAdvancePushedUpTo(new[] { ChatPushDecision.Present, ChatPushDecision.Throttled }));
        }

        [Fact]
        public void Narvaro_galler_bara_nar_det_finns_nytt_att_avisera()
        {
            Assert.Equal(ChatPushDecision.NothingNew, ChatPushRules.Decide(false, true, true, 0, null, Now, present: true));
        }

        [Fact]
        public void Narvaro_loper_ut_efter_fonstret_och_galler_bara_den_kanalen()
        {
            var p = new ChatPresence();
            p.Touch(7, 100, Now);
            Assert.True(p.IsPresent(7, 100, Now.AddSeconds(30)));
            Assert.False(p.IsPresent(7, 101, Now.AddSeconds(30)));   // en annan kanal
            Assert.False(p.IsPresent(8, 100, Now.AddSeconds(30)));   // en annan medlem
            Assert.False(p.IsPresent(7, 100, Now + ChatPresence.Window));   // fönstret har gått ut
        }

        [Fact]
        public void Narvaro_upphor_direkt_nar_medlemmen_lamnar_kanalen()
        {
            var p = new ChatPresence();
            p.Touch(7, 100, Now);
            p.Leave(7, 100);
            Assert.False(p.IsPresent(7, 100, Now.AddSeconds(1)));
        }

        [Fact]
        public void Alla_narvarande_i_en_kanal_listas_utan_de_utgangna()
        {
            var p = new ChatPresence();
            p.Touch(1, 100, Now.AddSeconds(-60));   // utgången
            p.Touch(2, 100, Now.AddSeconds(-10));
            p.Touch(3, 100, Now);
            p.Touch(4, 200, Now);                   // annan kanal
            Assert.Equal(new[] { 2, 3 }, p.PresentIn(100, Now).OrderBy(x => x));
        }

        [Fact]
        public void Ogiltiga_id_noteras_inte()
        {
            var p = new ChatPresence();
            p.Touch(0, 100, Now);
            p.Touch(5, 0, Now);
            Assert.Empty(p.PresentIn(100, Now));
        }

        [Theory]
        [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
        [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
        [InlineData("https://web.push.apple.com/QGx", true)]
        [InlineData("https://wns2-par02p.notify.windows.com/w/?token=abc", true)]
        [InlineData("https://eu.push.services.mozilla.com/x", true)]
        public void Kanda_pushtjanster_ar_tillatna(string endpoint, bool expected) => Assert.Equal(expected, PushEndpointRules.IsAllowed(endpoint));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("http://fcm.googleapis.com/fcm/send/abc")]           // inte https
        [InlineData("https://127.0.0.1/x")]                              // IP-adress
        [InlineData("https://10.0.0.5/x")]
        [InlineData("https://localhost/x")]
        [InlineData("https://intern.example.com/x")]
        [InlineData("https://fcm.googleapis.com.evil.example/x")]        // liknande namn
        [InlineData("https://evilfcm.googleapis.com.example/x")]
        [InlineData("https://fcm.googleapis.com@evil.example/x")]        // användarinfo
        [InlineData("https://fcm.googleapis.com:8443/x")]                // annan port
        [InlineData("https://notify.windows.com/x")]                     // själva domänen utan underdomän
        [InlineData("not a url")]
        public void Allt_annat_stoppas(string? endpoint) => Assert.False(PushEndpointRules.IsAllowed(endpoint));
    }
}
