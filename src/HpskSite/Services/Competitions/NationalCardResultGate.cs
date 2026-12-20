using HpskSite.CompetitionTypes.Precision.Models;
using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingens grind för resultatlistan (steg 4, skiva 4; Stefans beslut 2026-12-17): på en klubbs värdtävling får resultatlistan bara
    /// innehålla skjutkort som kontrollanten godkänt och som inte ändrats sedan dess. Inget "ej kontrollerat"-märke — ett okontrollerat kort
    /// finns inte i listan alls. På varje annan tävling gör den ingenting. Personalens egna vyer (inmatning, "Att rätta") läser fortfarande allt.
    /// </summary>
    public static class NationalCardResultGate
    {
        /// <summary>Rena regler: de rader vars kort (skytt + klass) står i den godkända mängden. Klassen jämförs som <see cref="NationalCardRows.Norm"/>.</summary>
        public static List<T> Filter<T>(IEnumerable<T> rows, IReadOnlySet<(int MemberId, string CardClass)> approved, Func<T, int> memberOf, Func<T, string?> classOf) =>
            rows.Where(r => approved.Contains((memberOf(r), NationalCardRows.Norm(classOf(r) ?? "")))).ToList();

        /// <summary>
        /// Deploy 0, EN definition av "kortet räknas" för alla läsare som summerar många tävlingar (märkessynk, märkesinsamling, omräknare):
        /// rader i en Hemortens-värdtävling (<c>NationalSeasonId &gt; 0</c>) behålls bara om kortet (skytt + klass) är kontrollantgodkänt och oförändrat;
        /// rader i alla andra tävlingar passerar orörda. Kastar vid databasfel — anroparen ska då behandla läsningen som "okänd", aldrig som "ej godkänd".
        /// </summary>
        public static List<T> OnlyCounted<T>(IDatabase db, IEnumerable<T> rows, Func<T, int> competitionOf, Func<T, int> memberOf, Func<T, string?> classOf)
        {
            var list = rows.ToList();
            var compIds = list.Select(competitionOf).Where(i => i > 0).Distinct().ToList();
            if (compIds.Count == 0) return list;
            var hosts = new HashSet<int>();
            for (var i = 0; i < compIds.Count; i += 1000)
                hosts.UnionWith(db.Fetch<int>("SELECT Id FROM dbo.Competition WHERE NationalSeasonId > 0 AND Id IN (@0)", compIds.Skip(i).Take(1000).ToList()));
            if (hosts.Count == 0) return list;
            var approved = hosts.ToDictionary(h => h, h => NationalCardRows.ApprovedCards(db, h));
            return list.Where(r => !approved.TryGetValue(competitionOf(r), out var set)
                                   || set.Contains((memberOf(r), NationalCardRows.Norm(classOf(r) ?? "")))).ToList();
        }

        /// <summary>Resultatraderna som får visas i listan. Utan att tävlingen är en rikstävlingsvärd: oförändrade.</summary>
        public static List<PrecisionResultEntry> OnlyApprovedIfNationalHost(IDatabase db, int competitionId, List<PrecisionResultEntry> results)
        {
            if (!NationalCardCheckerRows.IsNationalHost(db, competitionId)) return results;
            return Filter(results, NationalCardRows.ApprovedCards(db, competitionId), r => r.MemberId, r => r.ShootingClass);
        }
    }
}
