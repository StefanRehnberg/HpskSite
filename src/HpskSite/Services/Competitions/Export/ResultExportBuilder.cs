using HpskSite.Models;

namespace HpskSite.Services.Competitions.Export
{
    /// <summary>Bygger exportmodellen ur den nationella listan. Ren funktion: namn, pistolkortsnummer och klubbnamn kommer in som uppslag.</summary>
    public static class ResultExportBuilder
    {
        public static ResultExportModel Build(int competitionId, string competitionName, int year, string discipline, DateTime now,
            IEnumerable<NationalListRow> rows, IReadOnlyDictionary<int, string> names, IReadOnlyDictionary<int, string> shooterIds,
            Func<int, string> clubName)
        {
            // Militär snabbmatch har egna klasser och etiketter ("C2" heter olika i Precision och snabbmatchen). Annars: Precisions klasser i
            // registrets ordning, därefter Magnums M1–M9 (klassen är startplatsen).
            var milsnabb = discipline == NationalDisciplines.Milsnabb.Name;
            var labels = milsnabb ? NationalDisciplines.Milsnabb.Key : NationalDisciplines.Precision.Key;
            var order = milsnabb
                ? CompetitionClassMenu.Groups(NationalDisciplines.Milsnabb)
                : CompetitionClassMenu.Groups(NationalDisciplines.Precision).Concat(CompetitionClassMenu.Groups(NationalDisciplines.Magnum));
            var classOrder = order.SelectMany(g => g.Classes).Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
            var shooters = rows
                .OrderBy(r => classOrder.GetValueOrDefault(r.ClassId, int.MaxValue)).ThenBy(r => r.Place)
                .ThenBy(r => names.GetValueOrDefault(r.MemberId, ""), StringComparer.CurrentCultureIgnoreCase)
                .Select(r =>
                {
                    var start = NationalStartClasses.Resolve(labels, r.ClassId)
                        ?? (milsnabb ? null : NationalStartClasses.Resolve(NationalDisciplines.Magnum.Key, r.ClassId));
                    return new ResultExportShooter(r.Place, names.GetValueOrDefault(r.MemberId, ""), (shooterIds.GetValueOrDefault(r.MemberId, "") ?? "").Trim(),
                        r.RepresentedClubId > 0 ? clubName(r.RepresentedClubId) : "", r.RepresentedClubId, r.ClassId,
                        NationalResultTables.LabelOf(r.ClassId, labels),
                        start != null ? ShootingClasses.WeaponGroupLabel(Enum.Parse<WeaponClass>(start.WeaponGroup)) : "",
                        r.SeriesScores, r.Total, r.Xs);
                }).ToList();
            return new ResultExportModel(ResultExportModel.CurrentSchema, competitionId, competitionName, year, discipline, now, shooters);
        }
    }
}
