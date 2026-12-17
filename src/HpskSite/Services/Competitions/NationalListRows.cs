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
    /// Poängordning: poäng, därefter innertior (inbjudan 2026: "innertior avgör vid lika"); lika på båda delar samma placering.
    /// Tie-break efter innertior (SHB F.6.11.2.1) är ett öppet beslut och ingår inte.
    /// </summary>
    public static class NationalListRows
    {
        private sealed class EntryRow { public int CompetitionId { get; set; } public int MemberId { get; set; } public string ShootingClass { get; set; } = ""; public int SeriesNumber { get; set; } public string Shots { get; set; } = ""; }
        private sealed class CheckRow { public int HostCompetitionId { get; set; } public int MemberId { get; set; } public string CardClass { get; set; } = ""; public string Status { get; set; } = ""; public string ResultHash { get; set; } = ""; }
        private sealed class EntryClubRow { public int MemberId { get; set; } public int RepresentedClubId { get; set; } }

        /// <summary>
        /// "Publicerad" räknas ur datumet vid läsning (Expertgruppen K10), aldrig ur en flagga ett svep sätter: ett missat varv eller en nedtagen
        /// sajt får inte hålla tillbaka publiceringen. <paramref name="publishAt"/> saknas = aldrig publicerad. Gränsen är inklusive.
        /// </summary>
        public static bool IsPublished(DateTime? publishAt, DateTime now) => publishAt.HasValue && now >= publishAt.Value;

        /// <summary>Rena regler: rangordnar korten per klass. Samma poäng och samma innertior = samma placering (nästa placering hoppar över).</summary>
        public static List<NationalListRow> Rank(IEnumerable<NationalListRow> rows)
        {
            var result = new List<NationalListRow>();
            foreach (var group in rows.GroupBy(r => r.ClassId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var ordered = group.OrderByDescending(r => r.Total).ThenByDescending(r => r.Xs).ThenBy(r => r.MemberId).ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    var r = ordered[i];
                    var place = i > 0 && ordered[i - 1].Total == r.Total && ordered[i - 1].Xs == r.Xs ? result[^1].Place : i + 1;
                    result.Add(r with { Place = place });
                }
            }
            return result;
        }

        /// <summary>
        /// Alla godkända, oförändrade och kompletta kort (alla <paramref name="requiredSeries"/> serier) i året, rangordnade. Ett kort med klass som inte
        /// finns i registret hoppas över. Kontrollsumman räknas om här, så ett kort som ändrats efter godkännandet inte finns med.
        /// </summary>
        public static List<NationalListRow> Load(IDatabase db, int nationalId, int requiredSeries)
        {
            var entries = db.Fetch<EntryRow>(@"
SELECT e.CompetitionId, e.MemberId, e.ShootingClass, e.SeriesNumber, e.Shots
FROM dbo.PrecisionResultEntry e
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
                if (series.Count < requiredSeries) continue;
                if (NationalCardRows.StateOf(check.Status, check.ResultHash, NationalCardRows.Hash(series)) != NationalCardState.Approved) continue;
                var classId = g.First().ShootingClass;
                if (NationalClasses.GetById(classId) == null) continue;
                var scores = series.Select(s => NationalCardRows.SumOf(s.Shots)).ToList();
                rows.Add(new NationalListRow(g.Key.MemberId, classId, g.Key.CompetitionId, scores.Sum(), series.Sum(s => NationalCardRows.XOf(s.Shots)),
                    clubs.TryGetValue(g.Key.MemberId, out var club) ? club : 0, scores, 0));
            }
            return Rank(rows);
        }
    }
}
