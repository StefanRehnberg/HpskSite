using HpskSite.Models;

namespace HpskSite.Services.Registrations
{
    /// <summary>
    /// Ren projektion av en rikstävlingsanmälans klasser till starter: (vapengrupp, startplats, klass). Klasser som inte finns i grenens register hoppas över.
    /// <list type="bullet">
    /// <item><b>Precision</b> (rikstävlingens register, <see cref="NationalClasses"/>): en start per vapengrupp, startplatsen är vapengruppen. Har anmälan två klasser
    /// i samma grupp gäller den första.</item>
    /// <item><b>Magnumprecision</b>: M1–M9 är var sin start. Alla har vapengruppen M, så startplatsen är klassen själv (M1..M9); utan den kunde en skytt inte stå i två.</item>
    /// </list>
    /// </summary>
    internal static class NationalStartProjection
    {
        public static IReadOnlyList<(string WeaponGroup, string ClassKey)> Project(IEnumerable<string> classKeys) =>
            Project(classKeys, magnum: false).Select(x => (x.WeaponGroup, x.ClassKey)).ToList();

        public static IReadOnlyList<(string WeaponGroup, string StartSlot, string ClassKey)> Project(IEnumerable<string> classKeys, bool magnum)
        {
            var result = new List<(string, string, string)>();
            foreach (var key in classKeys)
            {
                if (magnum)
                {
                    var m = ShootingClasses.GetById(key);
                    if (m is not { Weapon: WeaponClass.M }) continue;
                    if (result.Any(x => x.Item2 == m.Id)) continue;
                    result.Add((m.Weapon.ToString(), m.Id, m.Id));
                    continue;
                }
                var cls = NationalClasses.GetById(key);
                if (cls == null) continue;
                var group = cls.Weapon.ToString();
                if (result.Any(x => x.Item1 == group)) continue;
                result.Add((group, group, cls.Id));
            }
            return result;
        }
    }
}
