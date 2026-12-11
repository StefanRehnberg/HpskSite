using System.Collections.Concurrent;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Vem som tittar på en kanal just nu. Klientens hämtning (<c>Messages</c>) säger "synlig" när fliken är framme, och då räknas medlemmen som närvarande i
    /// <see cref="Window"/>: pushutskicket hoppar över hen för just den kanalen, precis som Signal och WhatsApp inte pingar den som redan läser. Närvaron bär
    /// ingen text och sparas aldrig; den ligger i minnet på den instans som tog emot hämtningen (en server hos Simply idag). Missar en annan instans
    /// närvaron blir följden en notis för mycket, aldrig en förlorad: en push som hoppades över är fortfarande oläst i läsmarkören.
    /// </summary>
    public class ChatPresence
    {
        /// <summary>Lite längre än den synliga pollen (20 s), så ett missat varv inte släpper igenom en notis mitt i ett samtal.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(45);

        private readonly ConcurrentDictionary<(int MemberId, int ChannelId), DateTime> _seen = new();
        private int _touches;

        /// <summary>Medlemmen tittar på kanalen nu.</summary>
        public void Touch(int memberId, int channelId, DateTime now)
        {
            if (memberId <= 0 || channelId <= 0) return;
            _seen[(memberId, channelId)] = now;
            // Städa då och då så ordlistan inte växer med varje medlem som någonsin öppnat en kanal.
            if (Interlocked.Increment(ref _touches) % 500 == 0) Sweep(now);
        }

        /// <summary>Medlemmen har lämnat kanalen (stängt fliken eller bytt kanal): närvaron upphör direkt.</summary>
        public void Leave(int memberId, int channelId) => _seen.TryRemove((memberId, channelId), out _);

        public bool IsPresent(int memberId, int channelId, DateTime now)
            => _seen.TryGetValue((memberId, channelId), out var at) && now - at < Window && at <= now.AddSeconds(5);

        /// <summary>Alla som är närvarande i kanalen just nu.</summary>
        public HashSet<int> PresentIn(int channelId, DateTime now)
        {
            var result = new HashSet<int>();
            foreach (var kv in _seen)
                if (kv.Key.ChannelId == channelId && now - kv.Value < Window && kv.Value <= now.AddSeconds(5)) result.Add(kv.Key.MemberId);
            return result;
        }

        /// <summary>Hur många som tittar på någon kanal just nu (för <see cref="ChatMetrics"/>).</summary>
        public int ActiveCount(DateTime now)
            => _seen.Where(kv => now - kv.Value < Window && kv.Value <= now.AddSeconds(5)).Select(kv => kv.Key.MemberId).Distinct().Count();

        private void Sweep(DateTime now)
        {
            foreach (var kv in _seen)
                if (now - kv.Value >= Window) _seen.TryRemove(kv.Key, out _);
        }
    }
}
