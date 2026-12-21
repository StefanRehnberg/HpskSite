using HpskSite.Services;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>K6: en skyttes rader i en tävling delas per vapengrupp, så en Hemortens-skytt med flera starter inte får dem ihopsummerade.</summary>
    public class MarkenSplitByStartTests
    {
        private record Row(int Comp, string? Class);

        [Fact]
        public void Two_weapon_groups_in_one_competition_are_two_starts()
        {
            var rows = new[] { new Row(1, "A1"), new Row(1, "A1"), new Row(1, "C2"), new Row(2, "C2") };
            var starts = MarkenCompetitionService.SplitByStart(rows, r => r.Comp, r => r.Class);
            Assert.Equal(3, starts.Count);
            Assert.Equal(2, starts.Single(s => s.CompetitionId == 1 && s.Group == "A").Rows.Count);
            Assert.Single(starts.Single(s => s.CompetitionId == 1 && s.Group == "C").Rows);
        }

        [Fact]
        public void Rows_without_a_weapon_group_are_dropped()
        {
            var rows = new[] { new Row(1, null), new Row(1, "okänd klass") };
            Assert.Empty(MarkenCompetitionService.SplitByStart(rows, r => r.Comp, r => r.Class));
        }
    }
}
