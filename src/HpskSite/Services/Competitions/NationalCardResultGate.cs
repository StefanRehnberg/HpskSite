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

        /// <summary>Resultatraderna som får visas i listan. Utan att tävlingen är en rikstävlingsvärd: oförändrade.</summary>
        public static List<PrecisionResultEntry> OnlyApprovedIfNationalHost(IDatabase db, int competitionId, List<PrecisionResultEntry> results)
        {
            if (!NationalCardCheckerRows.IsNationalHost(db, competitionId)) return results;
            return Filter(results, NationalCardRows.ApprovedCards(db, competitionId), r => r.MemberId, r => r.ShootingClass);
        }
    }
}
