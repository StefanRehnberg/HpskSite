using HpskSite.Models;

namespace HpskSite.Services.Registrations
{
    /// <summary>
    /// Ren projektion av en rikstävlingsanmälans klasser till (vapengrupp, klass). En rad per vapengrupp: har anmälan två klasser
    /// i samma grupp gäller den första. Klasser som inte finns i rikstävlingens register (<see cref="NationalClasses"/>) hoppas över.
    /// </summary>
    internal static class NationalStartProjection
    {
        public static IReadOnlyList<(string WeaponGroup, string ClassKey)> Project(IEnumerable<string> classKeys)
        {
            var result = new List<(string, string)>();
            foreach (var key in classKeys)
            {
                var cls = NationalClasses.GetById(key);
                if (cls == null) continue;
                var group = cls.Weapon.ToString();
                if (result.Any(x => x.Item1 == group)) continue;
                result.Add((group, cls.Id));
            }
            return result;
        }
    }
}
