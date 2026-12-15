using System.Globalization;

namespace HpskSite.Models
{
    /// <summary>
    /// När en klubbs fasta tid på en bana gäller (<c>ClubRangeAllocation.ValidFrom/ValidTo</c>): hela året, eller bara mellan två
    /// datum — till exempel Grovskyttarna juni–augusti. Båda datumen räknas med. Kalendern respekterar redan intervallet
    /// (<c>RangeCalendarRules.Expand</c>); det här är den enda tolkningen av vad som skickas in. Ren funktion.
    /// </summary>
    public static class RangeAllocationValidity
    {
        public static (DateTime? From, DateTime? To, string? Error) Parse(string? from, string? to)
        {
            DateTime? f = null, t = null;
            if (!string.IsNullOrWhiteSpace(from))
            {
                if (!DateTime.TryParseExact(from.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fd))
                    return (null, null, "Datumet \"Gäller från\" går inte att läsa.");
                f = fd.Date;
            }
            if (!string.IsNullOrWhiteSpace(to))
            {
                if (!DateTime.TryParseExact(to.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var td))
                    return (null, null, "Datumet \"Gäller till\" går inte att läsa.");
                t = td.Date;
            }
            if (f != null && t != null && t < f) return (null, null, "\"Gäller till\" måste vara samma dag som \"Gäller från\" eller senare.");
            return (f, t, null);
        }
    }
}
