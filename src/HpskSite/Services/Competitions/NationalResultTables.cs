namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Hemortens resultatrader ligger i EN tabell per gren: Precision i <c>PrecisionResultEntry</c>, Magnum i <c>MagnumPrecisionResultEntry</c>, Militär snabbmatch i
    /// <c>MilsnabbResultEntry</c> (samma kolumner).
    /// Ett tävlings-id finns bara i en av dem, så läsarna som tar ett värd-id eller ett nationellt id läser alla: ingen läsare gissar gren.
    /// </summary>
    public static class NationalResultTables
    {
        /// <summary>SQL-källa med resultatrader från alla grenarnas tabeller (kolumnerna läsarna behöver). Ge den ett alias.</summary>
        public const string AllEntries = @"(SELECT CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots FROM dbo.PrecisionResultEntry
 UNION ALL SELECT CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots FROM dbo.MagnumPrecisionResultEntry
 UNION ALL SELECT CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots FROM dbo.MilsnabbResultEntry)";

        /// <summary>
        /// Klassens id ur resultatradens namn: Precisions klass, annars en Magnum-klass (M1–M9) eller en Militär snabbmatch-klass ur registret. Null = okänd klass.
        /// Klasser som finns i båda har samma id.
        /// </summary>
        public static string? ClassIdOf(string? shootingClass)
        {
            if (string.IsNullOrWhiteSpace(shootingClass)) return null;
            return NationalStartClasses.Resolve(NationalDisciplines.Precision.Key, shootingClass)?.Id
                ?? NationalStartClasses.Resolve(NationalDisciplines.Magnum.Key, shootingClass)?.Id
                ?? NationalStartClasses.Resolve(NationalDisciplines.Milsnabb.Key, shootingClass)?.Id;
        }

        /// <summary>
        /// Etiketten för ett klass-id i grenen: Precisions "A Klass 2", annars registrets namn ("M3", "C2 Dam"). ⚠️ Grenen måste vara med: "C2" finns i både
        /// Precision och Militär snabbmatch och heter olika.
        /// </summary>
        public static string LabelOf(string classId, string? disciplineKey) =>
            (NationalDisciplines.ByKey(disciplineKey) is null or { Key: "Precision" } ? HpskSite.Models.NationalClasses.GetById(classId)?.Label : null)
            ?? HpskSite.Models.ShootingClasses.All.FirstOrDefault(c => string.Equals(c.Id, classId, StringComparison.OrdinalIgnoreCase))?.Name
            ?? classId;
    }
}
