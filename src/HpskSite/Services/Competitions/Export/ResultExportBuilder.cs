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
            var classOrder = NationalClasses.Precision.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
            var shooters = rows
                .OrderBy(r => classOrder.GetValueOrDefault(r.ClassId, int.MaxValue)).ThenBy(r => r.Place)
                .ThenBy(r => names.GetValueOrDefault(r.MemberId, ""), StringComparer.CurrentCultureIgnoreCase)
                .Select(r =>
                {
                    var cls = NationalClasses.GetById(r.ClassId);
                    return new ResultExportShooter(r.Place, names.GetValueOrDefault(r.MemberId, ""), (shooterIds.GetValueOrDefault(r.MemberId, "") ?? "").Trim(),
                        r.RepresentedClubId > 0 ? clubName(r.RepresentedClubId) : "", r.RepresentedClubId, r.ClassId,
                        cls?.Label ?? r.ClassId, cls == null ? "" : ShootingClasses.WeaponGroupLabel(cls.Weapon), r.SeriesScores, r.Total, r.Xs);
                }).ToList();
            return new ResultExportModel(ResultExportModel.CurrentSchema, competitionId, competitionName, year, discipline, now, shooters);
        }
    }
}
