namespace HpskSite.Services.Competitions
{
    /// <summary>En gren i Hemortens Banor. <see cref="Key"/> är värdet i <c>NationalCompetition.Discipline</c> och byts aldrig; <see cref="Slug"/> står i adressen.</summary>
    /// <param name="TypeId">Tävlingstypens id i <c>CompetitionTypes</c> (skiftläget räknas: "Milsnabb", "MagnumPrecision"). Det är det som skrivs till värdtävlingens <c>CompetitionType</c>;
    /// <see cref="Key"/> får inte skrivas dit, läsarna jämför exakt skiftläge.</param>
    public sealed record NationalDiscipline(string Slug, string Key, string Name, bool Supported, string TypeId);

    /// <summary>
    /// Hemortens Banor har tre grenar (Stefan 2026-12-18): Precision, Magnumprecision och Militär snabbmatch. <c>/hemortens/{år}/</c> är en
    /// landningssida för alla; varje gren har egna sidor under <c>/hemortens/{år}/{gren}/</c>. Bara Precision är byggd (anmälan, klasser, listor);
    /// de andra visas som "Kommer" tills förbundets inbjudan finns och deras regler är inlagda.
    /// </summary>
    public static class NationalDisciplines
    {
        public static readonly IReadOnlyList<NationalDiscipline> All = new[]
        {
            new NationalDiscipline("precision", "Precision", "Precision", true, "Precision"),
            new NationalDiscipline("magnum", "Magnumprecision", "Magnumprecision", false, "MagnumPrecision"),
            new NationalDiscipline("milsnabb", "MilSnabb", "Militär snabbmatch", false, "Milsnabb"),
        };

        /// <summary>Värdet för <c>Competition.CompetitionType</c> hos en värdtävling i grenen <paramref name="key"/>. Okänd gren kastar: en tyst fallback hamnar på Precisions tabell.</summary>
        public static string TypeIdFor(string? key) =>
            ByKey(key)?.TypeId ?? throw new ArgumentException($"Okänd Hemortens-gren: '{key}'.", nameof(key));

        public static NationalDiscipline Precision => All[0];

        public static NationalDiscipline Magnum => All[1];

        /// <summary>
        /// En värdtävling i Hemortens Magnumprecision: kopplad till en nationell tävling och med grenens typ-id. Typ-id:t skrivs vid skapandet
        /// (<see cref="TypeIdFor"/>), så det är det som skiljer grenarna åt på tävlingen. Jämförelsen är exakt: läsarna jämför skiftläge.
        /// </summary>
        public static bool IsMagnumHost(int nationalSeasonId, string? competitionType) =>
            nationalSeasonId > 0 && string.Equals(competitionType, Magnum.TypeId, StringComparison.Ordinal);

        public static NationalDiscipline? BySlug(string? slug) =>
            string.IsNullOrWhiteSpace(slug) ? null : All.FirstOrDefault(d => d.Slug.Equals(slug.Trim(), StringComparison.OrdinalIgnoreCase));

        public static NationalDiscipline? ByKey(string? key) =>
            string.IsNullOrWhiteSpace(key) ? null : All.FirstOrDefault(d => d.Key.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Adressen till en gren eller en av dess delsidor: <c>/hemortens/2027/precision/</c>, <c>/hemortens/2027/precision/regler/</c>.</summary>
        public static string Path(int year, NationalDiscipline d, string? sub = null) =>
            $"/hemortens/{year}/{d.Slug}/" + (string.IsNullOrEmpty(sub) ? "" : sub + "/");

        /// <summary>Adressen till grenen för en rad ur <c>NationalCompetition</c> (okänd gren faller tillbaka på landningssidan).</summary>
        public static string PathFor(NationalCompetitionInfo n, string? sub = null) =>
            ByKey(n.Discipline) is { } d ? Path(n.SeasonYear, d, sub) : $"/hemortens/{n.SeasonYear}/";
    }
}
