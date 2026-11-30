namespace HpskSite.Shared.Models;

/// <summary>
/// En skyttes provserier jämförda med övriga serier i SAMMA pass. Jämförelsen görs inom passet
/// (samma dag, samma vapen, samma skytt) så att dagsform och vapen inte blandas in: ett pass räknas
/// bara när det har både minst en provserie och minst en serie som räknas.
/// </summary>
public static class TrialSeriesComparison
{
    /// <summary>Ett pass med både provserier och räknade serier.</summary>
    public sealed class SessionRow
    {
        public int Id { get; set; }
        public DateTime Date { get; set; }
        public int Year { get; set; }
        public string WeaponClass { get; set; } = "";
        public int TrialCount { get; set; }
        public int TrialTotal { get; set; }
        public int OtherCount { get; set; }
        public int OtherTotal { get; set; }
        public double TrialAverage { get; set; }
        public double OtherAverage { get; set; }
    }

    /// <summary>
    /// Bygger raden för ett pass, eller null när passet inte kan jämföras (ingen provserie,
    /// ingen räknad serie, eller inmatningen saknar seriepoäng — "Bara totalt").
    /// </summary>
    public static SessionRow? ForSession(int id, DateTime date, string weaponClass, IEnumerable<TrainingSeries>? series)
    {
        if (series == null) return null;

        int trialCount = 0, trialTotal = 0, otherCount = 0, otherTotal = 0;
        foreach (var s in series)
        {
            if (s.EntryMethod != "ShotByShot" && s.EntryMethod != "SeriesTotal") continue;
            s.CalculateScore();
            if (s.IsTrial) { trialCount++; trialTotal += s.Total; }
            else { otherCount++; otherTotal += s.Total; }
        }

        if (trialCount == 0 || otherCount == 0) return null;

        return new SessionRow
        {
            Id = id,
            Date = date,
            Year = date.Year,
            WeaponClass = weaponClass,
            TrialCount = trialCount,
            TrialTotal = trialTotal,
            OtherCount = otherCount,
            OtherTotal = otherTotal,
            TrialAverage = Math.Round((double)trialTotal / trialCount, 1),
            OtherAverage = Math.Round((double)otherTotal / otherCount, 1),
        };
    }
}
