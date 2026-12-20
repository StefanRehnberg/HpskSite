namespace HpskSite.Models
{
    /// <summary>Which of the three groups of classes a national class belongs to. Dam and Junior exist only in weapon group C.</summary>
    public enum NationalCategory
    {
        Open,
        Dam,
        Junior
    }

    /// <summary>
    /// The class within a category, as the Rikstävlingen på hemortens banor names them. ⚠️ Klass 1 is
    /// THREE classes (no badge / bronze / silver) — it is not the registry's competence level 1.
    /// </summary>
    public enum NationalClassKind
    {
        Class1NoBadge,
        Class1Bronze,
        Class1Silver,
        Class2,
        Class3,
        VeteranYounger,
        VeteranOlder
    }

    /// <summary>One indelning: a weapon group × category × class, e.g. "C Dam Klass 2".</summary>
    public sealed record NationalClass(string Id, WeaponClass Weapon, NationalCategory Category, NationalClassKind Kind)
    {
        /// <summary>What a person reads, without the weapon group: "Klass 1 Bronsmärke", "Dam Klass 2", "Junior Klass 3".</summary>
        public string Name => (Category switch
        {
            NationalCategory.Dam => "Dam ",
            NationalCategory.Junior => "Junior ",
            _ => ""
        }) + NationalClasses.KindName(Kind);

        /// <summary>Weapon group and class: "C Dam Klass 2", "A Opt Veteran Äldre".</summary>
        public string Label => ShootingClasses.WeaponGroupLabel(Weapon) + " " + Name;

        public bool IsVeteran => Kind is NationalClassKind.VeteranYounger or NationalClassKind.VeteranOlder;
    }

    /// <summary>
    /// ⚠️⚠️ THE ONE PLACE THE RIKSTÄVLINGEN'S CLASSES ARE DEFINED (Stefan 2026-12-16: new class ids apply
    /// ONLY to the rikstävling and must never reach an ordinary competition).
    ///
    /// They are therefore NOT in <see cref="ShootingClasses.All"/>: every class picker, rule and grouping
    /// in the site reads that list, and a Veteran class in weapon group A or a "Klass 1 Bronsmärke" would
    /// show up in all of them. A competition that belongs to the rikstävling reads this registry instead.
    ///
    /// Source: Inbjudan Rikstävlingen Precision 2026 s.2–3 and the 2026 result list (all 58 headings with
    /// results are among the 61 here; AM Klass 1 utan märke and AP Klass 1 utan märke/Bronsmärke had no
    /// starters). Precision only — Magnumprecision and Militär snabbmatch come later.
    /// Ids are prefixed "RT_" so they can never be mistaken for, or collide with, a registry id.
    /// </summary>
    public static class NationalClasses
    {
        /// <summary>The seven weapon groups of the Precision rikstävling, in the invitation's order.</summary>
        public static readonly IReadOnlyList<WeaponClass> PrecisionWeaponGroups = new[]
        {
            WeaponClass.A_M, WeaponClass.A_P, WeaponClass.A_G, WeaponClass.A, WeaponClass.A_Opt, WeaponClass.B, WeaponClass.C
        };

        private static readonly NationalClassKind[] AllKinds =
        {
            NationalClassKind.Class1NoBadge, NationalClassKind.Class1Bronze, NationalClassKind.Class1Silver,
            NationalClassKind.Class2, NationalClassKind.Class3,
            NationalClassKind.VeteranYounger, NationalClassKind.VeteranOlder
        };

        // Junior has no veteran classes (a junior is at most 20 years old).
        private static readonly NationalClassKind[] JuniorKinds =
        {
            NationalClassKind.Class1NoBadge, NationalClassKind.Class1Bronze, NationalClassKind.Class1Silver,
            NationalClassKind.Class2, NationalClassKind.Class3
        };

        /// <summary>All 61 Precision indelningar: per group Open, then (C only) Dam and Junior.</summary>
        public static readonly IReadOnlyList<NationalClass> Precision = Build();

        private static List<NationalClass> Build()
        {
            var list = new List<NationalClass>();
            foreach (var weapon in PrecisionWeaponGroups)
            {
                list.AddRange(AllKinds.Select(k => Make(weapon, NationalCategory.Open, k)));
                if (weapon != WeaponClass.C) continue;
                list.AddRange(AllKinds.Select(k => Make(weapon, NationalCategory.Dam, k)));
                list.AddRange(JuniorKinds.Select(k => Make(weapon, NationalCategory.Junior, k)));
            }
            return list;
        }

        private static NationalClass Make(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            new(IdOf(weapon, category, kind), weapon, category, kind);

        /// <summary>"RT_C_Dam_1b", "RT_A_Opt_VetY" — built, never parsed.</summary>
        private static string IdOf(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            "RT_" + weapon + (category == NationalCategory.Open ? "" : "_" + category) + "_" + kind switch
            {
                NationalClassKind.Class1NoBadge => "1u",
                NationalClassKind.Class1Bronze => "1b",
                NationalClassKind.Class1Silver => "1s",
                NationalClassKind.Class2 => "2",
                NationalClassKind.Class3 => "3",
                NationalClassKind.VeteranYounger => "VetY",
                _ => "VetA"
            };

        public static string KindName(NationalClassKind kind) => kind switch
        {
            NationalClassKind.Class1NoBadge => "Klass 1 utan märke",
            NationalClassKind.Class1Bronze => "Klass 1 Bronsmärke",
            NationalClassKind.Class1Silver => "Klass 1 Silvermärke",
            NationalClassKind.Class2 => "Klass 2",
            NationalClassKind.Class3 => "Klass 3",
            NationalClassKind.VeteranYounger => "Veteran Yngre",
            _ => "Veteran Äldre"
        };

        public static NationalClass? GetById(string? id) =>
            string.IsNullOrWhiteSpace(id) ? null : Precision.FirstOrDefault(c => c.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Id ("RT_C_Dam_2") ELLER etikett ("C Dam Klass 2") → klassen, annars null. Etiketten är unik över alla grupper; <see cref="NationalClass.Name"/> är det inte
        /// ("Klass 2" finns i sju grupper) och slås därför aldrig upp.
        /// </summary>
        public static NationalClass? FindByIdOrLabel(string? idOrLabel)
        {
            if (string.IsNullOrWhiteSpace(idOrLabel)) return null;
            var key = idOrLabel.Trim();
            return Precision.FirstOrDefault(c => c.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? Precision.FirstOrDefault(c => c.Label.Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        public static NationalClass? Find(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            Precision.FirstOrDefault(c => c.Weapon == weapon && c.Category == category && c.Kind == kind);

        /// <summary>The classes a shooter can choose between in one weapon group, in registry order.</summary>
        public static IEnumerable<NationalClass> ForWeapon(WeaponClass weapon) => Precision.Where(c => c.Weapon == weapon);
    }
}
