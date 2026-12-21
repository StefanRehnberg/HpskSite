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
            // Precisions klasser i registrets ordning, därefter Magnums M1–M9 (klassen är startplatsen, ingen vapengrupp i etiketten).
            var classOrder = NationalClasses.Precision.Select(c => c.Id)
                .Concat(ShootingClasses.All.Where(c => c.Weapon == WeaponClass.M).Select(c => c.Id))
                .Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            var shooters = rows
                .OrderBy(r => classOrder.GetValueOrDefault(r.ClassId, int.MaxValue)).ThenBy(r => r.Place)
                .ThenBy(r => names.GetValueOrDefault(r.MemberId, ""), StringComparer.CurrentCultureIgnoreCase)
                .Select(r =>
                {
                    var cls = NationalClasses.GetById(r.ClassId);
                    var magnum = cls == null ? ShootingClasses.All.FirstOrDefault(c => c.Weapon == WeaponClass.M && string.Equals(c.Id, r.ClassId, StringComparison.OrdinalIgnoreCase)) : null;
                    return new ResultExportShooter(r.Place, names.GetValueOrDefault(r.MemberId, ""), (shooterIds.GetValueOrDefault(r.MemberId, "") ?? "").Trim(),
                        r.RepresentedClubId > 0 ? clubName(r.RepresentedClubId) : "", r.RepresentedClubId, r.ClassId,
                        cls?.Label ?? magnum?.Name ?? r.ClassId,
                        cls != null ? ShootingClasses.WeaponGroupLabel(cls.Weapon) : magnum != null ? ShootingClasses.WeaponGroupLabel(WeaponClass.M) : "",
                        r.SeriesScores, r.Total, r.Xs);
                }).ToList();
            return new ResultExportModel(ResultExportModel.CurrentSchema, competitionId, competitionName, year, discipline, now, shooters);
        }
    }
}
