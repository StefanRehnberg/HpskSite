namespace HpskSite.Models
{
    /// <summary>
    /// Poänggränserna för att skicka in spegeln till förbundet (Precision). ⚠️ Gränserna finns bara i förbundets inbjudan, inte i SHB, så de bor HÄR
    /// per år och aldrig som tal i en vy eller tjänst. 2027 = 2026 tills inbjudan finns (Stefan 2026-12-18). Jämförelsen är "minst" (>=).
    /// Spegeln skickas in "utan anmodan" senast <see cref="Deadline"/> (22 juni, inbjudan 2026).
    /// </summary>
    public static class NationalMirrorLimits
    {
        /// <summary>Raderna i inbjudans tabell: kolumnerna är Klass 3, Klass 2, 1 silver, 1 brons, 1 utan märke, Vet Y, Vet Ä (null = klassen finns inte).</summary>
        private sealed record Row(string Label, int?[] Limits);

        private static readonly Row AmAg = new("AM, AG", new int?[] { 280, 278, 250, 250, 230, 277, 270 });
        private static readonly Row Ap = new("AP", new int?[] { 275, 270, 250, 240, 230, 272, 262 });
        private static readonly Row A = new("A, A Opt", new int?[] { 286, 283, 270, 267, 240, 283, 276 });
        private static readonly Row B = new("B", new int?[] { 291, 288, 278, 270, 255, 287, 284 });
        private static readonly Row C = new("C", new int?[] { 293, 291, 284, 281, 274, 289, 286 });
        private static readonly Row CDam = new("Dam C", new int?[] { 288, 285, 276, 275, 270, 278, 275 });
        private static readonly Row CJunior = new("Jun C", new int?[] { 282, 280, 272, 270, 268, null, null });

        /// <summary>Kolumnernas ordning, som i inbjudans tabell.</summary>
        public static readonly IReadOnlyList<NationalClassKind> Columns = new[]
        {
            NationalClassKind.Class3, NationalClassKind.Class2, NationalClassKind.Class1Silver, NationalClassKind.Class1Bronze,
            NationalClassKind.Class1NoBadge, NationalClassKind.VeteranYounger, NationalClassKind.VeteranOlder
        };

        /// <summary>Sista dag för insändning (inbjudan 2026: 22 juni) som månad och dag; året är tävlingsåret.</summary>
        public static DateTime Deadline(int year) => new(year, 6, 22);

        /// <summary>Gäller gränserna för det här året? Ett år utan regler har inga gränser (anroparen visar då ingenting).</summary>
        public static bool HasLimits(int year) => NationalRules.For(year) != null;

        private static Row? RowOf(NationalClass cls) => cls.Weapon switch
        {
            WeaponClass.A_M or WeaponClass.A_G => AmAg,
            WeaponClass.A_P => Ap,
            WeaponClass.A or WeaponClass.A_Opt => A,
            WeaponClass.B => B,
            WeaponClass.C => cls.Category switch
            {
                NationalCategory.Dam => CDam,
                NationalCategory.Junior => CJunior,
                _ => C
            },
            _ => null
        };

        /// <summary>Gränsen i poäng för en klass ("minst"), eller null när klassen saknar gräns (eller året saknar regler).</summary>
        public static int? For(int year, NationalClass cls)
        {
            if (!HasLimits(year)) return null;
            var col = Columns.ToList().IndexOf(cls.Kind);
            return col < 0 ? null : RowOf(cls)?.Limits[col];
        }

        /// <summary>Ska spegeln skickas in? Minst gränsen, inte över den.</summary>
        public static bool MustSend(int year, NationalClass cls, int total) => For(year, cls) is int limit && total >= limit;

        /// <summary>Tabellens rader för en vapengrupp i inbjudans ordning (för regler-sidan): etikett och gränserna per kolumn.</summary>
        public static IReadOnlyList<(string Label, int?[] Limits)> Table(int year) =>
            !HasLimits(year) ? Array.Empty<(string, int?[])>()
            : new[] { AmAg, Ap, A, B, C, CDam, CJunior }.Select(r => (r.Label, r.Limits)).ToList();

        public static string ColumnName(NationalClassKind kind) => kind switch
        {
            NationalClassKind.Class3 => "Klass 3",
            NationalClassKind.Class2 => "Klass 2",
            NationalClassKind.Class1Silver => "Klass 1 silver",
            NationalClassKind.Class1Bronze => "Klass 1 brons",
            NationalClassKind.Class1NoBadge => "Klass 1 utan märke",
            NationalClassKind.VeteranYounger => "Vet Y",
            _ => "Vet Ä"
        };
    }
}
