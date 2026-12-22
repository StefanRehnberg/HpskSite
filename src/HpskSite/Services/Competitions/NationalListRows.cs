using HpskSite.Models;
using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>En rad i rikstävlingens nationella lista: ett godkänt skjutkort (skytt + klass) med placering.</summary>
    public sealed record NationalListRow(int MemberId, string ClassId, int HostCompetitionId, int Total, int Xs, int RepresentedClubId,
        IReadOnlyList<int> SeriesScores, int Place);

    /// <summary>
    /// Rikstävlingens nationella lista (steg 5): alla GODKÄNDA och oförändrade skjutkort över klubbarnas värdtävlingar, rangordnade per klass.
    /// Beräknas vid läsning ur <c>PrecisionResultEntry</c> + <c>NationalCardCheck</c> (två frågor för hela året, ingen fråga per klubb).
    /// Poängordning som vanliga precisionstävlingar (Stefan 2026-12-17): poäng, innertior, därefter återräkning från sista serien bakåt
    /// (<see cref="CountBack"/>); lika på allt detta delar placering.
    /// </summary>
    public static class NationalListRows
    {
        private sealed class EntryRow { public int CompetitionId { get; set; } public int MemberId { get; set; } public string ShootingClass { get; set; } = ""; public int SeriesNumber { get; set; } public string Shots { get; set; } = ""; }
        private sealed class CheckRow { public int HostCompetitionId { get; set; } public int MemberId { get; set; } public string CardClass { get; set; } = ""; public string Status { get; set; } = ""; public string ResultHash { get; set; } = ""; }
        private sealed class EntryClubRow { public int MemberId { get; set; } public int RepresentedClubId { get; set; } }

        /// <summary>
        /// Resultaten är publika när tävlingsperioden är över: dagen efter periodens sista dag (Stefan 2026-12-19: "efter sista tävlingsdagen är
        /// resultaten publika"). Bara godkända kort ingår i listan, så det finns inget publiceringssteg att komma ihåg. Räknas ur datumet vid läsning,
        /// aldrig ur en flagga ett svep sätter. Ett år i utkast, eller utan satt periodslut, är aldrig publikt. Läget Publicerad (äldre rader) räknas som publikt.
        /// </summary>
        public static bool IsPublished(NationalCompetitionInfo n, DateTime now) =>
            n.Status == NationalSeasonRules.Published
            || (n.Status != NationalSeasonRules.Draft && n.PeriodEnd is DateTime end && now.Date > end.Date);

        /// <summary>
        /// Vid lika poäng och lika innertior: återräkning från sista serien till första (som <c>SeriesCountBackComparer</c> i vanliga
        /// precisionstävlingar; Stefan 2026-12-17: "normal precisionstävlings regler"). Positivt = <paramref name="x"/> är bättre.
        /// </summary>
        public static int CountBack(IReadOnlyList<int> x, IReadOnlyList<int> y) => CountBack(x, y, 1);

        /// <summary>
        /// Återräkning i block om <paramref name="block"/> serier från slutet. Militär snabbmatch (SHB J.6.11.2.1) räknar tio skott = två serier i taget
        /// (<see cref="HpskSite.Models.NationalRulesYear.CountBackSeries"/>), Precision och Magnum en serie.
        /// </summary>
        public static int CountBack(IReadOnlyList<int> x, IReadOnlyList<int> y, int block)
        {
            var count = Math.Max(x.Count, y.Count);
            for (var end = count; end > 0; end -= block)
            {
                int a = 0, b = 0;
                for (var i = Math.Max(0, end - block); i < end; i++)
                {
                    a += i < x.Count ? x[i] : 0;
                    b += i < y.Count ? y[i] : 0;
                }
                if (a != b) return a.CompareTo(b);
            }
            return 0;
        }

        /// <summary>
        /// Rena regler: rangordnar korten per klass: poäng, innertior, återräkning från sista serien. Lika på allt detta = samma placering
        /// (nästa placering hoppar över).
        /// </summary>
        public static List<NationalListRow> Rank(IEnumerable<NationalListRow> rows, int countBackSeries = 1)
        {
            var result = new List<NationalListRow>();
            var cmp = Comparer<NationalListRow>.Create((a, b) =>
            {
                if (a.Total != b.Total) return b.Total.CompareTo(a.Total);
                if (a.Xs != b.Xs) return b.Xs.CompareTo(a.Xs);
                var cb = CountBack(a.SeriesScores, b.SeriesScores, countBackSeries);
                return cb != 0 ? -cb : a.MemberId.CompareTo(b.MemberId);
            });
            foreach (var group in rows.GroupBy(r => r.ClassId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var ordered = group.ToList();
                ordered.Sort(cmp);
                for (var i = 0; i < ordered.Count; i++)
                {
                    var r = ordered[i];
                    var prev = i > 0 ? ordered[i - 1] : null;
                    var place = prev != null && prev.Total == r.Total && prev.Xs == r.Xs && CountBack(prev.SeriesScores, r.SeriesScores, countBackSeries) == 0
                        ? result[^1].Place : i + 1;
                    result.Add(r with { Place = place });
                }
            }
            return result;
        }

        /// <summary>
        /// Alla godkända, oförändrade och kompletta kort (alla grenens serier) i året, rangordnade. Ett kort med klass som inte
        /// finns i registret hoppas över. Kontrollsumman räknas om här, så ett kort som ändrats efter godkännandet inte finns med.
        /// </summary>
        public static List<NationalListRow> Load(IDatabase db, int nationalId, HpskSite.Models.NationalRulesYear rules)
        {
            var entries = db.Fetch<EntryRow>(@"
SELECT e.CompetitionId, e.MemberId, e.ShootingClass, e.SeriesNumber, e.Shots
FROM " + NationalResultTables.AllEntries + @" e
JOIN dbo.Competition c ON c.Id = e.CompetitionId
WHERE c.NationalSeasonId = @0", nationalId);
            var checks = db.Fetch<CheckRow>(@"
SELECT k.HostCompetitionId, k.MemberId, k.CardClass, k.Status, k.ResultHash
FROM dbo.NationalCardCheck k
JOIN dbo.Competition c ON c.Id = k.HostCompetitionId
WHERE c.NationalSeasonId = @0 AND k.Status = 'Approved'", nationalId)
                .ToDictionary(k => (k.HostCompetitionId, k.MemberId, NationalCardRows.Norm(k.CardClass)));
            var clubs = db.Fetch<EntryClubRow>("SELECT MemberId, RepresentedClubId FROM dbo.NationalEntry WHERE NationalId = @0", nationalId)
                .GroupBy(x => x.MemberId).ToDictionary(g => g.Key, g => g.First().RepresentedClubId);

            var rows = new List<NationalListRow>();
            foreach (var g in entries.GroupBy(e => (e.CompetitionId, e.MemberId, Class: NationalCardRows.Norm(e.ShootingClass))))
            {
                if (!checks.TryGetValue((g.Key.CompetitionId, g.Key.MemberId, g.Key.Class), out var check)) continue;
                var series = g.OrderBy(e => e.SeriesNumber).Select(e => (e.SeriesNumber, e.Shots)).ToList();
                if (series.Count < rules.Series) continue;
                if (NationalCardRows.StateOf(check.Status, check.ResultHash, NationalCardRows.Hash(series)) != NationalCardState.Approved) continue;
                // Resultatraden bär registrets namn; listan, exporten och sidorna arbetar med klassens id.
                var classId = NationalResultTables.ClassIdOf(g.First().ShootingClass);
                if (classId == null) continue;
                var scores = series.Select(s => NationalCardRows.SumOf(s.Shots)).ToList();
                rows.Add(new NationalListRow(g.Key.MemberId, classId, g.Key.CompetitionId, scores.Sum(), series.Sum(s => NationalCardRows.XOf(s.Shots)),
                    clubs.TryGetValue(g.Key.MemberId, out var club) ? club : 0, scores, 0));
            }
            return Rank(rows, rules.CountBackSeries);
        }
    }
}
