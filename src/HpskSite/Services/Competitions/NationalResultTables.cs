namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Hemortens resultatrader ligger i EN tabell per gren: Precision i <c>PrecisionResultEntry</c>, Magnum i <c>MagnumPrecisionResultEntry</c> (samma kolumner).
    /// Ett tävlings-id finns bara i en av dem, så läsarna som tar ett värd-id eller ett nationellt id läser båda: ingen läsare gissar gren.
    /// </summary>
    public static class NationalResultTables
    {
        /// <summary>SQL-källa med resultatrader från båda grenarnas tabeller (kolumnerna läsarna behöver). Ge den ett alias.</summary>
        public const string AllEntries = @"(SELECT CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots FROM dbo.PrecisionResultEntry
 UNION ALL SELECT CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots FROM dbo.MagnumPrecisionResultEntry)";

        /// <summary>Klassens id ur resultatradens namn: Precisions klass ur registret, annars en Magnum-klass (M1–M9). Null = okänd klass.</summary>
        public static string? ClassIdOf(string? shootingClass)
        {
            if (string.IsNullOrWhiteSpace(shootingClass)) return null;
            if (HpskSite.Models.NationalClasses.GetById(shootingClass) is { } p) return p.Id;
            var key = HpskSite.Models.ShootingClasses.NormalizeKey(shootingClass);
            return HpskSite.Models.ShootingClasses.All
                .FirstOrDefault(c => c.Weapon == HpskSite.Models.WeaponClass.M && HpskSite.Models.ShootingClasses.NormalizeKey(c.Id) == key)?.Id;
        }

        /// <summary>Etiketten för ett klass-id oavsett gren ("A 2" för Precision, "M3" för Magnum).</summary>
        public static string LabelOf(string classId) =>
            HpskSite.Models.NationalClasses.GetById(classId)?.Label
            ?? HpskSite.Models.ShootingClasses.All.FirstOrDefault(c => string.Equals(c.Id, classId, StringComparison.OrdinalIgnoreCase))?.Name
            ?? classId;
    }
}
