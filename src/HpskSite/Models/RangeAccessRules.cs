namespace HpskSite.Models
{
    /// <summary>Vad som pekar på en vall (så att en borttagning inte tyst gör bokningar till "hela banan").</summary>
    public class RangeSectionUsage
    {
        public int Allocations { get; set; }
        public int Trainings { get; set; }
        public int Events { get; set; }
        public int ExternalBookings { get; set; }
        public int Sessions { get; set; }
        public List<int> CompetitionIds { get; set; } = new();

        public int Total => Allocations + Trainings + Events + ExternalBookings + Sessions + CompetitionIds.Count;

        /// <summary>"3 träningar, 1 tävling" — det som visas i frågan innan vallen tas bort. Tom när inget pekar på den.</summary>
        public string Describe()
        {
            var parts = new List<string>();
            void Add(int n, string one, string many) { if (n > 0) parts.Add($"{n} {(n == 1 ? one : many)}"); }
            Add(Trainings, "träning", "träningar");
            Add(Events, "händelse", "händelser");
            Add(CompetitionIds.Count, "tävling", "tävlingar");
            Add(Allocations, "fast tid", "fasta tider");
            Add(ExternalBookings, "extern bokning", "externa bokningar");
            Add(Sessions, "incheckning", "incheckningar");
            return string.Join(", ", parts);
        }
    }

    /// <summary>Vallens regler som rena funktioner.</summary>
    public static class RangeSectionRules
    {
        /// <summary>Ett giltigt läge: båda eller ingen, inom jordens gränser.</summary>
        public static bool IsValidPosition(double? latitude, double? longitude)
        {
            if (latitude == null && longitude == null) return true;
            if (latitude == null || longitude == null) return false;
            return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
                   && !double.IsNaN(latitude.Value) && !double.IsNaN(longitude.Value);
        }

        /// <summary>Skjutbanans plats som den får visas för den som frågar (samma regel som vallens).</summary>
        public static (double? Latitude, double? Longitude) VisibleRangePosition(ShootingRange range, bool canManage)
        {
            bool hidden = range.LocationSensitivity == RangeConstants.SensRestricted && !canManage;
            return hidden ? (null, null) : (range.Latitude, range.Longitude);
        }

        /// <summary>
        /// EN form för en vall i alla väljare och kalendern (id, namn, typ, avstånd, plats) — plats efter sekretessen.
        /// Skriv ingen egen projektion av en vall: då glöms sekretessen i nästa yta.
        /// </summary>
        public static object View(RangeSection s, ShootingRange range, bool canManage)
        {
            var pos = VisiblePosition(s, range.LocationSensitivity, canManage);
            return new
            {
                id = s.Id, label = s.Label, banaType = s.BanaType, distanceMeters = s.DistanceMeters,
                latitude = pos.Latitude, longitude = pos.Longitude
            };
        }

        /// <summary>
        /// Vallens plats som den får visas för den som frågar — samma regel som skjutbanans (<c>Restricted</c> + inte förvaltare
        /// = inget läge). Alla vägar som lämnar ut en vall går genom den här funktionen.
        /// </summary>
        public static (double? Latitude, double? Longitude) VisiblePosition(RangeSection section, string rangeLocationSensitivity, bool canManage)
        {
            bool hidden = rangeLocationSensitivity == RangeConstants.SensRestricted && !canManage;
            return hidden ? (null, null) : (section.Latitude, section.Longitude);
        }
    }

    public class SectionDeleteResult
    {
        public bool Deleted { get; set; }
        /// <summary>Vallen finns inte på den banan.</summary>
        public bool NotFound { get; set; }
        public RangeSectionUsage Usage { get; set; } = new();
    }

    /// <summary>
    /// Skjutbanans behörighetsregler som rena funktioner (Expertgruppen 2026-12-14, K1–K2).
    ///
    /// <para><b>Förvaltare är inte en spärr man får köpa:</b> förut gjorde <c>ClaimAsync</c> vilken klubbadmin som helst till
    /// förvaltare av en bana som redan hade en, och förvaltarskap ger rätt till tillstånd, dokument och skottliggare. Nu får
    /// bara en bana UTAN förvaltare tas över av en klubbadmin; sajtadmin får alltid.</para>
    /// </summary>
    public static class RangeAccessRules
    {
        /// <summary>
        /// Får den som frågar ta över banan som förvaltare? Sajtadmin alltid; annars bara när banan saknar förvaltare.
        /// (Status avgör inte — en bana som mist alla förvaltare ska gå att ta över, och en <c>UnclaimedSeed</c> har inga.)
        /// </summary>
        public static bool CanClaim(int stewardCount, bool isSiteAdmin)
            => isSiteAdmin || stewardCount <= 0;

        /// <summary>Hör vallen till banan? En vall får bara röras genom sin egen bana (IDOR-skydd).</summary>
        public static bool SectionBelongsToRange(RangeSection? section, int rangeId)
            => section != null && rangeId > 0 && section.RangeId == rangeId;
    }
}
