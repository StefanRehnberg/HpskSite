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

        /// <summary>
        /// True för de ca 43 klasser som bara finns i Hemortens (Klass 1 i tre märkesnivåer, Veteran i A/B, Dam Veteran, Junior 2–3 …).
        /// False när Hemortens-klassen ÄR en ordinarie klass (A2, C2, C2 Dam, C Vet Y …): samma klass, räknas i märken och guldserier.
        /// </summary>
        public bool IsRiksOnly => NationalClasses.ReusedId(Weapon, Category, Kind) == null;

        /// <summary>Id-formen före Deploy 1 ("RT_C_Dam_1b"). Bara för aliasläsning och omskrivningsskriptet — aldrig något som lagras.</summary>
        public string LegacyId => NationalClasses.LegacyIdOf(Weapon, Category, Kind);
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

        /// <summary>Registrets prefix per vapengrupp, så att ett nytt id ser ut som de ordinarie: "A_opt_1u", "A_m_VetY".</summary>
        private static string Prefix(WeaponClass weapon) => weapon switch
        {
            WeaponClass.A_Opt => "A_opt",
            WeaponClass.A_M => "A_m",
            WeaponClass.A_P => "A_p",
            WeaponClass.A_G => "A_g",
            _ => weapon.ToString()
        };

        private static string KindCode(NationalClassKind kind) => kind switch
        {
            NationalClassKind.Class1NoBadge => "1u",
            NationalClassKind.Class1Bronze => "1b",
            NationalClassKind.Class1Silver => "1s",
            NationalClassKind.Class2 => "2",
            NationalClassKind.Class3 => "3",
            NationalClassKind.VeteranYounger => "VetY",
            _ => "VetA"
        };

        /// <summary>
        /// Registrets id när Hemortens-klassen ÄR en ordinarie klass, annars null. Klass 2 och 3 i alla grupper, C Dam 2–3 samt C Vet Y/Ä är samma klass som de
        /// ordinarie (Stefan 2026-12-20) och räknas i märken och guldserier. Allt annat är nytt. Klass 1 är tre nya klasser (utan märke / brons / silver).
        /// </summary>
        internal static string? ReusedId(WeaponClass weapon, NationalCategory category, NationalClassKind kind)
        {
            if (category == NationalCategory.Open && kind is NationalClassKind.Class2 or NationalClassKind.Class3)
            {
                var level = kind == NationalClassKind.Class2 ? "2" : "3";
                // A, B och C heter "A2"; de övriga grupperna "A_opt_2", "A_m_2".
                return weapon is WeaponClass.A or WeaponClass.B or WeaponClass.C ? weapon + level : Prefix(weapon) + "_" + level;
            }
            // class-literal-ok: DEN här platsen avgör vilka Hemortens-klasser som är ordinarie; NationalClassesTests prövar att varje id finns i registret med rätt grupp och kategori.
            if (weapon == WeaponClass.C && category == NationalCategory.Dam && kind == NationalClassKind.Class2) return "C2_Dam"; // class-literal-ok: se ovan
            if (weapon == WeaponClass.C && category == NationalCategory.Dam && kind == NationalClassKind.Class3) return "C3_Dam"; // class-literal-ok: se ovan
            if (weapon == WeaponClass.C && category == NationalCategory.Open && kind == NationalClassKind.VeteranYounger) return "C_Vet_Y"; // class-literal-ok: se ovan
            if (weapon == WeaponClass.C && category == NationalCategory.Open && kind == NationalClassKind.VeteranOlder) return "C_Vet_A"; // class-literal-ok: se ovan
            return null;
        }

        /// <summary>"C2", "A_opt_3" (ordinarie, återanvänd) eller "C_Dam_1b", "A_opt_VetY" (ny) — built, never parsed.</summary>
        private static string IdOf(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            ReusedId(weapon, category, kind)
            ?? Prefix(weapon) + (category == NationalCategory.Open ? "" : "_" + category) + "_" + KindCode(kind);

        /// <summary>Id-formen före Deploy 1 ("RT_C_Dam_1b"). Bara ett alias som läses en release; skrivs aldrig.</summary>
        internal static string LegacyIdOf(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            "RT_" + weapon + (category == NationalCategory.Open ? "" : "_" + category) + "_" + KindCode(kind);

        private static readonly Lazy<IReadOnlyDictionary<string, NationalClass>> LegacyAliases = new(() =>
            Precision.ToDictionary(c => LegacyIdOf(c.Weapon, c.Category, c.Kind), c => c, StringComparer.OrdinalIgnoreCase));

        /// <summary>De klasser som bara finns i Hemortens, i listans ordning. Registret lägger dem i <see cref="ShootingClasses.AllIncludingRiks"/>.</summary>
        public static IEnumerable<NationalClass> RiksOnly => Precision.Where(c => c.IsRiksOnly);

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

        /// <summary>
        /// Registrets id ("C2", "C_Dam_1b"), registrets namn ("C2 Dam", som lagras på en resultatrad) eller det gamla "RT_"-id:t (alias en release) → klassen.
        /// ⚠️ "C2" är också en ordinarie klass: en ordinarie tävling får inte tolka ett träffat id som "hör till Hemortens" — fråga <see cref="NationalClass.IsRiksOnly"/>.
        /// </summary>
        public static NationalClass? GetById(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var key = id.Trim();
            var hit = Precision.FirstOrDefault(c => c.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            if (LegacyAliases.Value.TryGetValue(key, out var legacy)) return legacy;
            var byName = ShootingClasses.GetByName(key);
            return byName == null ? null : Precision.FirstOrDefault(c => c.Id.Equals(byName.Id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Id eller registernamn ELLER etikett ("C Dam Klass 2") → klassen, annars null. Etiketten är unik över alla grupper; <see cref="NationalClass.Name"/> är det inte
        /// ("Klass 2" finns i sju grupper) och slås därför aldrig upp.
        /// </summary>
        public static NationalClass? FindByIdOrLabel(string? idOrLabel)
        {
            if (string.IsNullOrWhiteSpace(idOrLabel)) return null;
            var key = idOrLabel.Trim();
            return GetById(key) ?? Precision.FirstOrDefault(c => c.Label.Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        public static NationalClass? Find(WeaponClass weapon, NationalCategory category, NationalClassKind kind) =>
            Precision.FirstOrDefault(c => c.Weapon == weapon && c.Category == category && c.Kind == kind);

        /// <summary>The classes a shooter can choose between in one weapon group, in registry order.</summary>
        public static IEnumerable<NationalClass> ForWeapon(WeaponClass weapon) => Precision.Where(c => c.Weapon == weapon);
    }
}
