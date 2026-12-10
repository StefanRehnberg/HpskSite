using System.Security.Cryptography;
using HpskSite.Services.Chat;
using HpskSite.Services.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WebPush;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchattens push ska komma direkt: <c>Urgency: high</c> (annars skjuter Android upp en "normal" push i minuter när telefonen vilar), kort TTL, och en signal som slår ihop väckningar.
    /// Mätt 2026-12-10: pushen kom märkbart sent till en Samsung.
    /// </summary>
    public class ChatPushUrgencyTests
    {
        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static (WebPushService Service, PushSubscription Sub, VapidDetails Vapid) Arrange()
        {
            var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256).ExportParameters(false);
            var pub = new byte[65];
            pub[0] = 4;
            ec.Q.X!.CopyTo(pub, 1);
            ec.Q.Y!.CopyTo(pub, 33);
            var sub = new PushSubscription("https://fcm.googleapis.com/fcm/send/test", B64Url(pub), B64Url(RandomNumberGenerator.GetBytes(16)));
            var keys = VapidHelper.GenerateVapidKeys();
            var vapid = new VapidDetails("mailto:test@example.com", keys.PublicKey, keys.PrivateKey);
            var svc = new WebPushService(null!, new ConfigurationBuilder().Build(), NullLogger<WebPushService>.Instance);
            return (svc, sub, vapid);
        }

        [Fact]
        public void En_chattpush_bar_Urgency_high_och_en_kort_TTL()
        {
            var (svc, sub, vapid) = Arrange();
            using var req = svc.BuildUrgentRequest(sub, "{\"title\":\"t\"}", vapid);

            Assert.True(req.Headers.TryGetValues("Urgency", out var urgency));
            Assert.Equal(new[] { "high" }, urgency);
            Assert.True(req.Headers.TryGetValues("TTL", out var ttl));
            Assert.Equal(WebPushService.UrgentTtlSeconds.ToString(), ttl!.Single());
            Assert.True(WebPushService.UrgentTtlSeconds <= 24 * 60 * 60);
        }

        [Fact]
        public void En_chattpush_ar_fortfarande_VAPID_signerad()
        {
            var (svc, sub, vapid) = Arrange();
            using var req = svc.BuildUrgentRequest(sub, "{}", vapid);
            Assert.True(req.Headers.Contains("Authorization"));
        }

        [Fact]
        public void Spärren_ar_sekunder_inte_minuter()
        {
            Assert.True(ChatPushRules.MinGap <= TimeSpan.FromSeconds(10));
            Assert.True(ChatPushRules.MinGap > TimeSpan.Zero);
        }

        [Fact]
        public async Task Flera_vackningar_i_rad_blir_en()
        {
            var nudge = new ChatPushNudge();
            nudge.Poke(); nudge.Poke(); nudge.Poke();

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await nudge.WaitAsync(cts.Token);                                   // den första väcker
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nudge.WaitAsync(cts.Token));   // ingen andra väntar

            nudge.Poke();                                                        // en ny väckning efter att den förra tagits räknas igen
            using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await nudge.WaitAsync(cts2.Token);
        }
    }
}
