using HpskSite.Models;

namespace HpskSite.Services.Competitions
{
    /// <summary>En startklass i en av Hemortens grenar: klass-id, vapengrupp (enum-namnet) och startplats (<c>NationalStart.StartSlot</c>).</summary>
    public sealed record NationalStartClass(string Id, string WeaponGroup, string StartSlot);

    /// <summary>
    /// Vilka klasser man kan starta i per gren, och vilken start en klass är. EN plats, så att anmälan, flytt, listor och lag inte kan bli oense.
    /// <list type="bullet">
    /// <item><b>Precision:</b> rikstävlingens register (<see cref="NationalClasses"/>); en start per vapengrupp.</item>
    /// <item><b>Magnumprecision:</b> registrets M1–M9; klassen är startplatsen.</item>
    /// <item><b>Militär snabbmatch:</b> registrets egna klasser i A, A Opt, B, C och R; en start per vapengrupp.</item>
    /// </list>
    /// ⚠️ Flera klass-id finns i både Precisions register och ShootingClasses ("A2", "C2", "C Vet Y"). Fråga alltid med grenen.
    /// </summary>
    public static class NationalStartClasses
    {
        public static readonly IReadOnlyList<WeaponClass> MilsnabbGroups = new[]
        {
            WeaponClass.A, WeaponClass.A_Opt, WeaponClass.B, WeaponClass.C, WeaponClass.R
        };

        /// <summary>Militär snabbmatchs klasser, i klassregistrets ordning inom vapengrupperna ovan.</summary>
        public static IReadOnlyList<ShootingClass> Milsnabb { get; } =
            ShootingClasses.All.Where(c => MilsnabbGroups.Contains(c.Weapon)).ToList();

        /// <summary>Klassen i grenen, eller null när grenen inte har den. Tar id eller registrets namn (det som står på en resultatrad).</summary>
        public static NationalStartClass? Resolve(string? disciplineKey, string? classKey)
        {
            if (string.IsNullOrWhiteSpace(classKey)) return null;
            var key = classKey.Trim();
            var discipline = NationalDisciplines.ByKey(disciplineKey) ?? NationalDisciplines.Precision;

            if (discipline == NationalDisciplines.Precision)
                return NationalClasses.GetById(key) is { } p ? new NationalStartClass(p.Id, p.Weapon.ToString(), p.Weapon.ToString()) : null;

            var normalized = ShootingClasses.NormalizeKey(key);
            if (discipline == NationalDisciplines.Magnum)
            {
                var m = ShootingClasses.All.FirstOrDefault(c => c.Weapon == WeaponClass.M && Matches(c, key, normalized));
                return m == null ? null : new NationalStartClass(m.Id, m.Weapon.ToString(), m.Id);
            }

            var s = Milsnabb.FirstOrDefault(c => Matches(c, key, normalized));
            return s == null ? null : new NationalStartClass(s.Id, s.Weapon.ToString(), s.Weapon.ToString());
        }

        private static bool Matches(ShootingClass c, string key, string normalized) =>
            c.Id.Equals(key, StringComparison.OrdinalIgnoreCase)
            || ShootingClasses.NormalizeKey(c.Id) == normalized
            || ShootingClasses.NormalizeKey(c.Name) == normalized;
    }
}
