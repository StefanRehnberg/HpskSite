using System.Text.Json.Serialization;
using HpskSite.Shared.Services;

namespace HpskSite.Shared.Models
{
    /// <summary>
    /// Represents an emoji reaction to a target photo
    /// </summary>
    public class PhotoReaction
    {
        /// <summary>
        /// Member ID of the person who reacted
        /// </summary>
        [JsonPropertyName("memberId")]
        public int MemberId { get; set; }

        /// <summary>
        /// First name of the person who reacted (for display)
        /// </summary>
        [JsonPropertyName("firstName")]
        public string? FirstName { get; set; }

        /// <summary>
        /// The emoji used for the reaction
        /// </summary>
        [JsonPropertyName("emoji")]
        public string Emoji { get; set; } = string.Empty;
    }

    /// <summary>
    /// Represents a single shooting series in a training session
    /// </summary>
    public class TrainingSeries : ISeriesScore
    {
        /// <summary>
        /// Series number within the training session (1, 2, 3, etc.)
        /// </summary>
        [JsonPropertyName("seriesNumber")]
        public int SeriesNumber { get; set; }

        /// <summary>
        /// Individual shot values (0-10 or "X"). Null for simplified entry methods.
        /// </summary>
        [JsonPropertyName("shots")]
        public List<string>? Shots { get; set; }

        /// <summary>
        /// Total points for this series
        /// </summary>
        [JsonPropertyName("total")]
        public int Total { get; set; }

        /// <summary>
        /// Number of X shots (10.9 in precision scoring). 0 if unknown.
        /// </summary>
        [JsonPropertyName("xCount")]
        public int XCount { get; set; }

        /// <summary>
        /// Entry method used: "ShotByShot", "SeriesTotal", or "TotalOnly"
        /// </summary>
        [JsonPropertyName("entryMethod")]
        public string EntryMethod { get; set; } = "ShotByShot";

        /// <summary>
        /// Number of series (only used for TotalOnly method)
        /// </summary>
        [JsonPropertyName("seriesCount")]
        public int? SeriesCount { get; set; }

        /// <summary>
        /// Provserie (trial/sighting series). Stored and shown, but it does NOT count towards the
        /// session's total, X-count, series count or average — see <see cref="TrainingScoreEntry"/>.
        /// Kept as a flag on the series (not a separate list) so the series keep their position.
        /// Omitted from the JSON when false, so every existing row is byte-for-byte unchanged.
        /// Only valid for ShotByShot and SeriesTotal.
        /// </summary>
        [JsonPropertyName("isTrial")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsTrial { get; set; }

        /// <summary>
        /// Number of shots in this group. Only used for the "Practice" entry method
        /// (non-scoring training log — vittavla / fri övning). Null otherwise.
        /// </summary>
        [JsonPropertyName("shotCount")]
        public int? ShotCount { get; set; }

        /// <summary>
        /// Optional measured group size in millimetres for a "Practice" group
        /// (white-target trigger drill). Null when the shooter didn't measure.
        /// </summary>
        [JsonPropertyName("groupSizeMm")]
        public int? GroupSizeMm { get; set; }

        /// <summary>
        /// URL to the target photo for this series (optional).
        /// Relative URL format: /media/target-photos/{filename}
        /// </summary>
        [JsonPropertyName("targetPhotoUrl")]
        public string? TargetPhotoUrl { get; set; }

        /// <summary>
        /// Emoji reactions to the target photo from other participants.
        /// </summary>
        [JsonPropertyName("reactions")]
        public List<PhotoReaction>? Reactions { get; set; }

        /// <summary>
        /// The number of series that COUNT — provserier excluded. Use this (or the SQL twin
        /// <see cref="CountedSeriesSqlFilter"/>) wherever a stored series array is counted;
        /// counting the array length directly gives a wrong average as soon as a trial series exists.
        /// </summary>
        public static int CountedCount(IEnumerable<TrainingSeries>? series)
            => series == null ? 0 : series.Count(s => !s.IsTrial);

        /// <summary>
        /// Appended to <c>FROM OPENJSON(x.SeriesScores)</c> when counting series in SQL.
        /// </summary>
        public const string CountedSeriesSqlFilter = "WHERE ISNULL(JSON_VALUE([value], '$.isTrial'), 'false') <> 'true'";

        /// <summary>
        /// Calculate total and X-count from shots array (only for ShotByShot method)
        /// Uses centralized ResultCalculator for consistent behavior across platforms.
        /// </summary>
        public void CalculateScore()
        {
            // Only calculate from shots if using ShotByShot method
            if (Shots == null || Shots.Count == 0)
                return;

            var (total, xCount) = ResultCalculator.CalculateShotsTotal(Shots);
            Total = total;
            XCount = xCount;
        }

        /// <summary>
        /// Validate series based on entry method
        /// </summary>
        public bool IsValid()
        {
            // Default to ShotByShot for backward compatibility
            if (string.IsNullOrEmpty(EntryMethod))
                EntryMethod = "ShotByShot";

            // A trial series only makes sense where every series is its own row.
            if (IsTrial && EntryMethod != "ShotByShot" && EntryMethod != "SeriesTotal")
                return false;

            return EntryMethod switch
            {
                "ShotByShot" => ValidateShotByShot(),
                "SeriesTotal" => ValidateSeriesTotal(),
                "TotalOnly" => ValidateTotalOnly(),
                "Practice" => ValidatePractice(),
                _ => false
            };
        }

        /// <summary>
        /// Validate a non-scoring practice group (vittavla / fri övning): requires a
        /// positive shot count, no score, and an optional sane group size (1–1000 mm).
        /// </summary>
        private bool ValidatePractice()
        {
            if (ShotCount is null || ShotCount <= 0) return false;
            if (GroupSizeMm is not null && (GroupSizeMm <= 0 || GroupSizeMm > 1000)) return false;
            return true;
        }

        /// <summary>
        /// Validate shot-by-shot entry (requires exactly 5 shots)
        /// </summary>
        private bool ValidateShotByShot()
        {
            return Shots != null && Shots.Count == 5 && Shots.All(s => IsValidShot(s));
        }

        /// <summary>
        /// Validate series-total entry (requires total, shots must be null)
        /// </summary>
        private bool ValidateSeriesTotal()
        {
            return Shots == null && Total > 0 && Total <= 50 && XCount >= 0 && XCount <= 5;
        }

        /// <summary>
        /// Validate total-only entry (requires total, shots must be null)
        /// </summary>
        private bool ValidateTotalOnly()
        {
            return Shots == null && Total > 0 && XCount >= 0;
        }

        /// <summary>
        /// Validate a single shot value
        /// </summary>
        private bool IsValidShot(string shot)
        {
            if (string.IsNullOrWhiteSpace(shot))
                return false;

            var shotValue = shot.Trim().ToUpper();

            if (shotValue == "X")
                return true;

            if (int.TryParse(shotValue, out int value))
            {
                return value >= 0 && value <= 10;
            }

            return false;
        }
    }
}
