using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using HpskSite.Shared.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Provserier (trial series) are stored on the series (isTrial) but must never count: not in the
    /// total, X-count, series count or average. The series count is derived in several places (the
    /// shared model, three C# readers and the statistics SQL), so a guard fails the build when a place
    /// counts a stored series array without leaving trial series out.
    /// </summary>
    public class TrainingTrialSeriesTests
    {
        private static TrainingSeries Shots(bool trial, params string[] shots) => new()
        {
            EntryMethod = "ShotByShot",
            Shots = shots.ToList(),
            IsTrial = trial
        };

        private static TrainingScoreEntry Session(params TrainingSeries[] series)
        {
            var e = new TrainingScoreEntry
            {
                MemberId = 1,
                WeaponClass = "C",
                TrainingDate = DateTime.Now.AddDays(-1),
                Series = series.Select((s, i) => { s.SeriesNumber = i + 1; return s; }).ToList()
            };
            return e;
        }

        [Fact]
        public void Trial_series_is_left_out_of_total_xcount_seriescount_and_average()
        {
            var e = Session(
                Shots(true, "5", "5", "5", "5", "5"),         // prov: 25, never counted
                Shots(false, "10", "10", "10", "10", "10"),   // 50
                Shots(false, "9", "9", "9", "9", "X"));       // 46, one X

            e.CalculateTotals();

            Assert.Equal(96, e.TotalScore);
            Assert.Equal(1, e.XCount);
            Assert.Equal(2, e.SeriesCount);
            Assert.Equal(48.0, e.AverageScore);
            Assert.Equal(25, e.TrialSeries.Single().Total); // the trial series keeps its own total
        }

        [Fact]
        public void Series_total_entry_leaves_trial_out_too()
        {
            var e = Session(
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 40, IsTrial = true },
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 45, XCount = 1 },
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 47, XCount = 2 });

            e.CalculateTotals();

            Assert.Equal(92, e.TotalScore);
            Assert.Equal(3, e.XCount);
            Assert.Equal(2, e.SeriesCount);
        }

        [Fact]
        public void A_session_of_only_trial_series_is_refused()
        {
            var e = Session(Shots(true, "5", "5", "5", "5", "5"));
            Assert.False(e.IsValid(out var message));
            Assert.Contains("counted series", message);
        }

        [Fact]
        public void Trial_is_only_allowed_for_shot_by_shot_and_series_total()
        {
            var total = new TrainingSeries { EntryMethod = "TotalOnly", Total = 250, SeriesCount = 6, IsTrial = true };
            Assert.False(total.IsValid());

            var practice = new TrainingSeries { EntryMethod = "Practice", ShotCount = 5, IsTrial = true };
            Assert.False(practice.IsValid());
        }

        [Fact]
        public void The_flag_is_omitted_from_json_when_false_and_round_trips_when_true()
        {
            var json = JsonSerializer.Serialize(new List<TrainingSeries>
            {
                Shots(false, "10", "10", "10", "10", "10"),
                Shots(true, "5", "5", "5", "5", "5")
            });

            // Existing rows must stay byte-for-byte what they were: no isTrial on a normal series.
            var first = json.Substring(0, json.IndexOf("},{", StringComparison.Ordinal));
            Assert.DoesNotContain("isTrial", first);

            var back = JsonSerializer.Deserialize<List<TrainingSeries>>(json)!;
            Assert.False(back[0].IsTrial);
            Assert.True(back[1].IsTrial);
        }

        [Fact]
        public void An_old_row_without_the_flag_reads_as_a_normal_series()
        {
            var back = JsonSerializer.Deserialize<List<TrainingSeries>>(
                "[{\"seriesNumber\":1,\"shots\":[\"10\",\"9\",\"9\",\"8\",\"X\"],\"total\":46,\"xCount\":1,\"entryMethod\":\"ShotByShot\"}]")!;
            Assert.False(back[0].IsTrial);
            Assert.Equal(1, TrainingSeries.CountedCount(back));
        }

        // ── The guard ─────────────────────────────────────────────────────────────────────

        private static readonly Regex SqlCount = new(
            @"COUNT\(\*\)\s+FROM\s+OPENJSON\(\s*\w+\.SeriesScores\s*\)(?<tail>[^)]{0,120})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        [Fact]
        public void Every_sql_that_counts_stored_series_leaves_trial_series_out()
        {
            var root = SiteRoot();
            var bad = new List<string>();
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file);
                if (rel.StartsWith("bin") || rel.StartsWith("obj") || rel.StartsWith("Migrations")) continue;
                var text = File.ReadAllText(file);
                foreach (Match m in SqlCount.Matches(text))
                {
                    if (!m.Groups["tail"].Value.Contains("$.isTrial"))
                    {
                        var line = text.Substring(0, m.Index).Count(c => c == '\n') + 1;
                        bad.Add($"{rel}:{line}");
                    }
                }
            }

            Assert.True(bad.Count == 0,
                "SQL counts stored series without leaving provserier out (add WHERE ISNULL(JSON_VALUE([value], '$.isTrial'), 'false') <> 'true', "
                + "see TrainingSeries.CountedSeriesSqlFilter): " + string.Join(", ", bad));
        }

        [Fact]
        public void Statistics_service_counts_series_in_sql_with_the_trial_filter()
        {
            // Mutation anchor: proves the guard above actually looks at the statistics SQL.
            var text = File.ReadAllText(Path.Combine(SiteRoot(), "Services", "ShooterStatisticsService.cs"));
            Assert.True(SqlCount.Matches(text).Count >= 4, "the statistics SQL should contain its four series counts");
        }

        [Fact]
        public void Comparison_averages_trial_and_other_series_separately_within_the_session()
        {
            var series = new[]
            {
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 40, IsTrial = true },
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 44 },
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 47 },
                new TrainingSeries { EntryMethod = "SeriesTotal", Total = 45 }
            };

            var row = TrialSeriesComparison.ForSession(7, new DateTime(2026, 5, 2), "C", series);

            Assert.NotNull(row);
            Assert.Equal(1, row!.TrialCount);
            Assert.Equal(3, row.OtherCount);
            Assert.Equal(40.0, row.TrialAverage);
            Assert.Equal(45.3, row.OtherAverage);
            Assert.Equal(136, row.OtherTotal);
            Assert.Equal(2026, row.Year);
        }

        [Fact]
        public void Comparison_reads_shot_by_shot_scores_from_the_shots()
        {
            var row = TrialSeriesComparison.ForSession(1, DateTime.Today, "B", new[]
            {
                Shots(true, "10", "10", "10", "10", "10"),
                Shots(false, "9", "9", "9", "9", "9")
            });

            Assert.NotNull(row);
            Assert.Equal(50.0, row!.TrialAverage);
            Assert.Equal(45.0, row.OtherAverage);
        }

        [Fact]
        public void Comparison_skips_sessions_that_cannot_be_compared()
        {
            var trial = new TrainingSeries { EntryMethod = "SeriesTotal", Total = 40, IsTrial = true };
            var normal = new TrainingSeries { EntryMethod = "SeriesTotal", Total = 45 };

            Assert.Null(TrialSeriesComparison.ForSession(1, DateTime.Today, "C", new[] { normal, normal }));   // no trial
            Assert.Null(TrialSeriesComparison.ForSession(1, DateTime.Today, "C", new[] { trial }));            // nothing to compare with
            Assert.Null(TrialSeriesComparison.ForSession(1, DateTime.Today, "C", null));
            Assert.Null(TrialSeriesComparison.ForSession(1, DateTime.Today, "C", new[]
            {
                new TrainingSeries { EntryMethod = "TotalOnly", Total = 200, SeriesCount = 4 }, trial          // "Bara totalt" has no per-series scores
            }));
        }

        private static string SiteRoot([CallerFilePath] string thisFile = "")
        {
            var src = Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!;
            var site = Path.Combine(src, "HpskSite");
            Assert.True(Directory.Exists(site), $"Site source not found at {site}");
            return site;
        }
    }
}
