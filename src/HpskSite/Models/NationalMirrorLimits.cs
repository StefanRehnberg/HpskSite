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
        public static bool HasLimits(int year) => NationalRules.For(year, "Precision") != null;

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

        /// <summary>
        /// Magnumprecision: en gräns per M-klass (M1–M9), inga märkesklasser. Siffrorna är 2026 års (förbundets inbjudan); 2027 = 2026 tills inbjudan finns,
        /// som Precision. ⚠️ Bor här och aldrig som tal i en vy.
        /// </summary>
        // Gränserna i klassregistrets ordning (M1..M9, ur registret så att inget klass-id skrivs som literal här): 280 280 280 285 290 280 280 280 280.
        private static readonly int[] MagnumLimitValues = { 280, 280, 280, 285, 290, 280, 280, 280, 280 };

        private static readonly IReadOnlyDictionary<string, int> MagnumLimits =
            ShootingClasses.All.Where(c => c.Weapon == WeaponClass.M).Select(c => c.Id)
                .Zip(MagnumLimitValues, (id, limit) => (id, limit))
                .ToDictionary(x => x.id, x => x.limit, StringComparer.OrdinalIgnoreCase);

        /// <summary>Magnums rader för regler-sidan: etikett (M1..M9) och gräns, i klassregistrets ordning. Tom när året saknar regler.</summary>
        public static IReadOnlyList<(string ClassId, int Limit)> MagnumTable(int year) =>
            !HasLimits(year) ? Array.Empty<(string, int)>() : MagnumLimits.Select(kv => (kv.Key, kv.Value)).ToList();

        /// <summary>
        /// Gränsen för en korts klass oavsett gren: Precisions klass (id eller namn) eller en Magnum-klass (M1–M9). Null när klassen saknar gräns, året saknar regler
        /// eller grenen är Militär snabbmatch (inga speglar skickas in). ⚠️ Grenen måste vara med: "C2" finns i både Precision och Militär snabbmatch.
        /// </summary>
        public static int? ForClassId(int year, string? classId, string? disciplineKey)
        {
            if (!HasLimits(year) || string.IsNullOrWhiteSpace(classId)) return null;
            if (string.Equals(disciplineKey, "MilSnabb", StringComparison.OrdinalIgnoreCase)) return null;
            if (MagnumLimits.TryGetValue(classId.Trim(), out var m)) return m;
            return NationalClasses.GetById(classId) is { } cls ? For(year, cls) : null;
        }

        /// <summary>Ska spegeln skickas in för ett kort i klassen <paramref name="classId"/>? Minst gränsen.</summary>
        public static bool MustSendClassId(int year, string? classId, int total, string? disciplineKey) => ForClassId(year, classId, disciplineKey) is int limit && total >= limit;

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
