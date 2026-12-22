using HpskSite.Services.Competitions;

namespace HpskSite.Services.Registrations
{
    /// <summary>
    /// Ren projektion av en rikstävlingsanmälans klasser till starter: (vapengrupp, startplats, klass). Klasser som inte finns i grenen hoppas över
    /// (<see cref="NationalStartClasses"/>). Precision och Militär snabbmatch: en start per vapengrupp (har anmälan två klasser i samma grupp gäller den första).
    /// Magnumprecision: M1–M9 är var sin start, så startplatsen är klassen själv.
    /// </summary>
    internal static class NationalStartProjection
    {
        /// <summary>Precisions form utan startplats (den är vapengruppen).</summary>
        public static IReadOnlyList<(string WeaponGroup, string ClassKey)> Project(IEnumerable<string> classKeys) =>
            Project(classKeys, NationalDisciplines.Precision.Key).Select(x => (x.WeaponGroup, x.ClassKey)).ToList();

        public static IReadOnlyList<(string WeaponGroup, string StartSlot, string ClassKey)> Project(IEnumerable<string> classKeys, string? disciplineKey)
        {
            var result = new List<(string, string, string)>();
            foreach (var key in classKeys)
            {
                if (NationalStartClasses.Resolve(disciplineKey, key) is not { } start) continue;
                if (result.Any(x => x.Item2 == start.StartSlot)) continue;
                result.Add((start.WeaponGroup, start.StartSlot, start.Id));
            }
            return result;
        }
    }
}
