using System.Collections.Concurrent;

namespace HpskSite.Services.Chat
{
    /// <summary>Ett avslutat pushutskick till en mottagare: utfallet per enhet och tiden från att meddelandet postades till att utskicket gjordes.</summary>
    public readonly record struct ChatPushSample(DateTime At, int Delivered, int Failed, int Expired, double? LatencySeconds);

    public sealed record ChatMetricsSnapshot(int Samples, int Delivered, int Failed, int Expired, double? P50Seconds, double? P95Seconds, int Present);

    public enum ChatMetricsHealth { NoData, Ok, Warn }

    /// <summary>
    /// Mätning av chattens push för <c>/health/chat</c>: hur många enheter som nåtts, misslyckats eller var borta (404/410) och hur lång tid det tog från
    /// att ett meddelande postades till att pushen gick iväg (p50/p95). Ligger i minnet på instansen (en omstart nollställer den; mätningen är till för att
    /// se läget just nu, inte att bokföra). Aldrig meddelandetext, aldrig namn. Larmar bara som <c>WARN</c>, aldrig <c>FAIL</c>: en seg pushtjänst hos Google är inte vårt driftavbrott.
    /// </summary>
    public class ChatMetrics
    {
        public static readonly TimeSpan Window = TimeSpan.FromHours(24);
        public const int MaxSamples = 5000;
        /// <summary>WARN när p95 överstiger så här många sekunder.</summary>
        public const double SlowP95Seconds = 15;
        /// <summary>WARN när andelen borttagna enheter (404/410) av alla försök överstiger detta. Kräver <see cref="MinAttemptsForExpiredShare"/> för att undvika brus.</summary>
        public const double ExpiredShareLimit = 0.20;
        public const int MinAttemptsForExpiredShare = 10;
        /// <summary>Färre prov än så här ger ingen p95 att lita på.</summary>
        public const int MinSamplesForLatency = 5;

        private readonly ConcurrentQueue<ChatPushSample> _samples = new();

        public void Record(ChatPushSample s)
        {
            _samples.Enqueue(s);
            while (_samples.Count > MaxSamples && _samples.TryDequeue(out _)) { }
        }

        public ChatMetricsSnapshot Snapshot(DateTime now, int present)
        {
            var live = _samples.Where(s => now - s.At < Window).ToList();
            var lat = live.Where(s => s.LatencySeconds.HasValue).Select(s => s.LatencySeconds!.Value).ToList();
            return new ChatMetricsSnapshot(live.Count, live.Sum(s => s.Delivered), live.Sum(s => s.Failed), live.Sum(s => s.Expired),
                ChatMetricsRules.Percentile(lat, 0.50), ChatMetricsRules.Percentile(lat, 0.95), present);
        }
    }

    public static class ChatMetricsRules
    {
        /// <summary>Närmaste-rang-percentil. Tom lista → null.</summary>
        public static double? Percentile(IReadOnlyList<double> values, double p)
        {
            if (values.Count == 0) return null;
            var sorted = values.OrderBy(v => v).ToList();
            var rank = (int)Math.Ceiling(p * sorted.Count);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
        }

        public static ChatMetricsHealth Health(ChatMetricsSnapshot s)
        {
            if (s.Samples == 0) return ChatMetricsHealth.NoData;
            if (s.Samples >= ChatMetrics.MinSamplesForLatency && s.P95Seconds is double p95 && p95 > ChatMetrics.SlowP95Seconds) return ChatMetricsHealth.Warn;
            var attempts = s.Delivered + s.Failed + s.Expired;
            if (attempts >= ChatMetrics.MinAttemptsForExpiredShare && (double)s.Expired / attempts > ChatMetrics.ExpiredShareLimit) return ChatMetricsHealth.Warn;
            return ChatMetricsHealth.Ok;
        }

        public static string Describe(ChatMetricsSnapshot s)
        {
            string sec(double? v) => v.HasValue ? $"{v.Value:0.#} s" : "–";
            return $"push senaste dygnet: {s.Delivered} nådda, {s.Failed} misslyckade, {s.Expired} borttagna enheter, post→push p50 {sec(s.P50Seconds)} / p95 {sec(s.P95Seconds)}, {s.Present} läser just nu";
        }
    }
}
