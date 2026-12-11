using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Chattens pushmätning för /health/chat (steg 1, 2026-12-11): percentiler, WARN-gränser, fönster och tak.</summary>
    public class ChatMetricsTests
    {
        private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);

        private static ChatMetricsSnapshot Snap(int samples, int delivered, int failed, int expired, double? p95)
            => new(samples, delivered, failed, expired, 1, p95, 0);

        [Fact]
        public void Percentilen_ar_narmaste_rang_och_tom_lista_ger_null()
        {
            Assert.Null(ChatMetricsRules.Percentile(new List<double>(), 0.95));
            var v = Enumerable.Range(1, 100).Select(i => (double)i).ToList();
            Assert.Equal(50, ChatMetricsRules.Percentile(v, 0.50));
            Assert.Equal(95, ChatMetricsRules.Percentile(v, 0.95));
            Assert.Equal(7, ChatMetricsRules.Percentile(new List<double> { 7 }, 0.95));
        }

        [Fact]
        public void Inga_prov_ar_NoData_aldrig_Warn()
            => Assert.Equal(ChatMetricsHealth.NoData, ChatMetricsRules.Health(Snap(0, 0, 0, 0, null)));

        [Fact]
        public void Seg_push_ger_Warn_men_bara_med_tillrackligt_manga_prov()
        {
            Assert.Equal(ChatMetricsHealth.Warn, ChatMetricsRules.Health(Snap(20, 20, 0, 0, 15.1)));
            Assert.Equal(ChatMetricsHealth.Ok, ChatMetricsRules.Health(Snap(20, 20, 0, 0, 15.0)));          // exakt gränsen är ok
            Assert.Equal(ChatMetricsHealth.Ok, ChatMetricsRules.Health(Snap(4, 4, 0, 0, 90)));              // ett par prov är brus
        }

        [Fact]
        public void Manga_borttagna_enheter_ger_Warn_men_inte_av_ett_fatal_forsok()
        {
            Assert.Equal(ChatMetricsHealth.Warn, ChatMetricsRules.Health(Snap(10, 7, 0, 3, 1)));            // 3/10 = 30 %
            Assert.Equal(ChatMetricsHealth.Ok, ChatMetricsRules.Health(Snap(10, 8, 0, 2, 1)));              // exakt 20 % är ok
            Assert.Equal(ChatMetricsHealth.Ok, ChatMetricsRules.Health(Snap(3, 0, 0, 3, 1)));               // 3 försök räcker inte för en andel
        }

        [Fact]
        public void Snapshot_raknar_bara_dygnet_och_tar_med_latens_endast_for_nadda()
        {
            var m = new ChatMetrics();
            m.Record(new ChatPushSample(Now.AddHours(-25), 5, 0, 0, 99));          // för gammal
            m.Record(new ChatPushSample(Now.AddMinutes(-5), 2, 1, 0, 2.0));
            m.Record(new ChatPushSample(Now.AddMinutes(-4), 0, 0, 1, null));
            var s = m.Snapshot(Now, 3);
            Assert.Equal(2, s.Samples);
            Assert.Equal(2, s.Delivered);
            Assert.Equal(1, s.Failed);
            Assert.Equal(1, s.Expired);
            Assert.Equal(2.0, s.P95Seconds);
            Assert.Equal(3, s.Present);
        }

        [Fact]
        public void Minnet_har_tak()
        {
            var m = new ChatMetrics();
            for (int i = 0; i < ChatMetrics.MaxSamples + 100; i++) m.Record(new ChatPushSample(Now, 1, 0, 0, 1));
            Assert.Equal(ChatMetrics.MaxSamples, m.Snapshot(Now, 0).Samples);
        }

        [Fact]
        public void Beskrivningen_bar_inga_namn_eller_text()
        {
            var text = ChatMetricsRules.Describe(Snap(1, 2, 3, 4, 5));
            Assert.Contains("2 nådda", text);
            Assert.Contains("4 borttagna", text);
        }

        [Fact]
        public void Presence_raknar_unika_medlemmar_som_tittar_nu()
        {
            var p = new ChatPresence();
            p.Touch(1, 10, Now); p.Touch(1, 11, Now); p.Touch(2, 10, Now);
            p.Touch(3, 10, Now.AddMinutes(-5));
            Assert.Equal(2, p.ActiveCount(Now));
        }
    }
}
