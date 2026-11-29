using HpskSite.Models;
using HpskSite.Services.Registrations;

namespace HpskSite.Services.ClubStats
{
    /// <summary>Medlemsengagemangets fyra grupper — SAMMA gränser som sajtens Statistik (<c>AdminStatisticsController</c>).</summary>
    public enum EngagementBucket { Active, Occasional, Rare, Dormant }

    /// <summary>
    /// Reglerna bakom klubbens Statistik-flik, som rena funktioner (inga databasanrop) så att de går att testa.
    ///
    /// <para><b>Engagemanget</b> räknas på "senast inne" (webb eller app, <see cref="MemberLastSeen.Any"/>) — samma
    /// gränser som på sajtens egen statistik, så att klubbens och sajtadmins siffror aldrig säger emot varandra:
    /// Aktiv ≤ 30 dagar, Tillfällig 31–90, Sällan 91–365, Vilande över 365 dagar eller aldrig.</para>
    /// </summary>
    public static class ClubStatsRules
    {
        public static EngagementBucket BucketOf(DateTime? lastSeenUtc, DateTime nowUtc)
        {
            if (!lastSeenUtc.HasValue) return EngagementBucket.Dormant;
            var seen = lastSeenUtc.Value;
            if (seen >= nowUtc.AddDays(-30)) return EngagementBucket.Active;
            if (seen >= nowUtc.AddDays(-90)) return EngagementBucket.Occasional;
            if (seen >= nowUtc.AddDays(-365)) return EngagementBucket.Rare;
            return EngagementBucket.Dormant;
        }

        /// <summary>Nyckeln som listans adress (<c>bucket=</c>) och vyn använder. Byts aldrig.</summary>
        public static string KeyOf(EngagementBucket b) => b switch
        {
            EngagementBucket.Active => "active",
            EngagementBucket.Occasional => "occasional",
            EngagementBucket.Rare => "rare",
            _ => "dormant"
        };

        public static readonly string[] BucketKeys = { "active", "occasional", "rare", "dormant", "never", "newNotLoggedIn" };

        /// <summary>Medlemmen har aldrig varit inne (varken webb eller app).</summary>
        public static bool NeverLoggedIn(DateTime? lastSeenUtc) => !lastSeenUtc.HasValue;

        /// <summary>
        /// Ny medlem som aldrig varit inne: gick med inom <paramref name="days"/> dagar. (Medlemmar som aldrig
        /// loggat in och gick med för längre sedan ligger i "Aldrig inloggade".)
        /// </summary>
        public static bool NewAndNeverLoggedIn(DateTime? lastSeenUtc, DateTime createdLocal, DateTime nowLocal, int days = 30)
            => !lastSeenUtc.HasValue && createdLocal >= nowLocal.Date.AddDays(-days);

        /// <summary>"Senast inne" som en människa läser det. Båda tiderna i lokal (svensk) tid.</summary>
        public static string AgoText(DateTime? lastSeenLocal, DateTime nowLocal)
        {
            if (!lastSeenLocal.HasValue) return "Aldrig";
            var days = (nowLocal.Date - lastSeenLocal.Value.Date).Days;
            if (days <= 0) return "Idag";
            if (days == 1) return "Igår";
            if (days < 14) return $"{days} dagar sedan";
            if (days < 60) return $"{days / 7} veckor sedan";
            if (days < 365) return $"{days / 30} månader sedan";
            return "Över ett år sedan";
        }

        // ── Standardmedaljer ─────────────────────────────────────────────────────────────────

        /// <summary>En rad i medaljtabellen: verifierade medaljer och de som ännu bara är rapporterade, per typ.</summary>
        public sealed record MedalRow(string Discipline, string DisciplineName, int Brons, int BronsUnverified,
            int Silver, int SilverUnverified, int Members);

        /// <summary>
        /// Klubbens medlemmars standardmedaljer per disciplin. <b>Avvisade medaljer räknas aldrig</b> (de syns inte heller på Min
        /// sida). "Verifierad" = <see cref="StandardMedals.StatusVerified"/>, allt annat som inte är avvisat är rapporterat
        /// men ännu inte kontrollerat. Disciplinerna sorteras med flest medaljer först, sedan på namn.
        /// </summary>
        public static List<MedalRow> MedalsByDiscipline(IEnumerable<StandardMedalAward> awards, ISet<int> clubMemberIds,
            Func<string, string> displayName)
        {
            var rows = new List<MedalRow>();
            var mine = awards
                .Where(a => clubMemberIds.Contains(a.MemberId) && a.Status != StandardMedals.StatusRejected)
                .ToList();
            foreach (var g in mine.GroupBy(a => a.Discipline ?? ""))
            {
                bool Verified(StandardMedalAward a) => a.Status == StandardMedals.StatusVerified;
                rows.Add(new MedalRow(
                    g.Key,
                    displayName(g.Key),
                    g.Count(a => a.MedalType == StandardMedals.Brons && Verified(a)),
                    g.Count(a => a.MedalType == StandardMedals.Brons && !Verified(a)),
                    g.Count(a => a.MedalType == StandardMedals.Silver && Verified(a)),
                    g.Count(a => a.MedalType == StandardMedals.Silver && !Verified(a)),
                    g.Select(a => a.MemberId).Distinct().Count()));
            }
            return rows
                .OrderByDescending(r => r.Brons + r.BronsUnverified + r.Silver + r.SilverUnverified)
                .ThenBy(r => r.DisciplineName, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false))
                .ToList();
        }

        /// <summary>Poäng (brons 1, silver 2) — verifierade respektive ännu inte verifierade.</summary>
        public static (int Verified, int Unverified) Points(IEnumerable<MedalRow> rows)
        {
            var list = rows.ToList();
            return (list.Sum(r => r.Brons * StandardMedals.BronsPoints + r.Silver * StandardMedals.SilverPoints),
                    list.Sum(r => r.BronsUnverified * StandardMedals.BronsPoints + r.SilverUnverified * StandardMedals.SilverPoints));
        }

        // ── Tävlingar: klubbens skyttar ──────────────────────────────────────────────────────

        /// <summary>
        /// Anmälningar där medlemmen tävlar FÖR klubben: anmälans "tävlar för" är klubben, eller ej satt (0) — då gäller medlemmens
        /// huvudklubb, och alla som skickas hit har klubben som huvudklubb. En medlem som tävlar för en ANNAN klubb på just den
        /// anmälan räknas inte här (hen räknas hos den klubben).
        /// </summary>
        public static IEnumerable<MemberStart> StartsForClub(IEnumerable<MemberStart> starts, int clubId)
            => starts.Where(s => s.ClubId == 0 || s.ClubId == clubId);

        /// <summary>
        /// Medlemmar vars allra första anmälan är en tävling under året (<paramref name="yearStart"/> eller senare) — "tävlar för
        /// första gången". Tävlingar utan känt datum räknas inte som tidigare starter; en anmälan till en tävling som inte finns
        /// längre (<paramref name="dateOf"/> ger null) räknas inte heller.
        /// </summary>
        public static int FirstTimers(IEnumerable<MemberStart> clubStarts, Func<int, DateTime?> dateOf, DateTime yearStart, DateTime today)
        {
            var count = 0;
            foreach (var g in clubStarts.GroupBy(s => s.MemberId))
            {
                var dates = g.Select(s => dateOf(s.CompetitionId)).Where(d => d.HasValue).Select(d => d!.Value).ToList();
                if (dates.Count == 0) continue;
                var inYearHeld = dates.Any(d => d >= yearStart && d.Date <= today.Date);
                var before = dates.Any(d => d < yearStart);
                if (inYearHeld && !before) count++;
            }
            return count;
        }

        // ── Att göra och beröm ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Veckans högsta antal tränande medlemmar jämfört med de föregående veckornas bästa — underlaget till beröm-raden.
        /// <paramref name="weekly"/> är antal unika tränande per vecka, äldst först; sista posten är senaste HELA veckan.
        /// Beröm visas bara när veckan slår alla tidigare och minst <paramref name="minMembers"/> tränade.
        /// </summary>
        public static (bool Praise, int Last, int PreviousBest) TrainingPraise(IReadOnlyList<int> weekly, int minMembers = 5)
        {
            if (weekly.Count < 3) return (false, weekly.Count > 0 ? weekly[^1] : 0, 0);
            var last = weekly[^1];
            var best = weekly.Take(weekly.Count - 1).Max();
            return (last >= minMembers && last > best, last, best);
        }
    }
}
