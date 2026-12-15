namespace HpskSite.Models
{
    /// <summary>
    /// Tiden en tävling upptar banan (<c>Competition.RangeStartTime</c>/<c>RangeEndTime</c>, "HH:mm"). Båda tomma = hela dagen,
    /// som förut. Det är INTE tävlingens första starttid: banan behövs före första start (uppsättning) och efter sista
    /// skytt (nedmontering), och sluttiden går inte att härleda ur startlistan. Gäller varje dag tävlingen pågår.
    /// Ren funktion så att formulären, servern och banans kalender läser tiden på ett enda sätt.
    /// </summary>
    public static class CompetitionRangeTimes
    {
        /// <summary>Null = giltigt (båda tomma, eller två läsbara klockslag där slutet ligger efter början). Annars en text till användaren.</summary>
        public static string? Validate(string? start, string? end)
        {
            var s = (start ?? "").Trim();
            var e = (end ?? "").Trim();
            if (s.Length == 0 && e.Length == 0) return null;
            if (s.Length == 0 || e.Length == 0) return "Ange både från- och tilltid för när banan behövs, eller välj Hela dagen.";
            if (!ClockTime.TryNormalize(s, out var s2) || !ClockTime.TryNormalize(e, out var e2) || s2 == null || e2 == null)
                return "Klockslaget för banan går inte att läsa. Skriv till exempel 08:00.";
            if (string.CompareOrdinal(s2, e2) >= 0) return "Banan måste släppas senare än den börjar användas.";
            return null;
        }

        /// <summary>Tiden som "HH:mm". Ogiltigt eller ofullständigt = (null, null) = hela dagen, så en trasig rad aldrig ger en halv krock.</summary>
        public static (string? Start, string? End) Window(string? start, string? end)
        {
            if (Validate(start, end) != null) return (null, null);
            ClockTime.TryNormalize(start, out var s);
            ClockTime.TryNormalize(end, out var e);
            return s == null || e == null ? (null, null) : (s, e);
        }
    }
}
