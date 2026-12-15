using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Tiden en tävling upptar banan: tom = hela dagen, annars två klockslag där slutet ligger efter början.</summary>
    public class CompetitionRangeTimesTests
    {
        [Theory]
        [InlineData(null, null)]
        [InlineData("", "")]
        [InlineData("  ", null)]
        [InlineData("08:00", "16:00")]
        [InlineData("8", "16")]
        [InlineData("07.30", "12:15")]
        public void Giltiga_former_godkanns(string? start, string? end)
            => Assert.Null(CompetitionRangeTimes.Validate(start, end));

        [Theory]
        [InlineData("08:00", null)]
        [InlineData(null, "16:00")]
        [InlineData("08:00", "")]
        public void Bara_en_tidpunkt_vagras(string? start, string? end)
            => Assert.NotNull(CompetitionRangeTimes.Validate(start, end));

        [Theory]
        [InlineData("16:00", "08:00")]
        [InlineData("08:00", "08:00")]
        [InlineData("abc", "16:00")]
        [InlineData("08:00", "25:99")]
        public void Slutet_maste_ligga_efter_borjan_och_tiden_vara_lasbar(string start, string end)
            => Assert.NotNull(CompetitionRangeTimes.Validate(start, end));

        [Fact]
        public void Window_ger_normaliserade_tider_eller_hela_dagen()
        {
            Assert.Equal(("08:00", "16:00"), CompetitionRangeTimes.Window("8", "16"));
            Assert.Equal((null, null), CompetitionRangeTimes.Window(null, null));
            // En trasig eller halv rad ger aldrig en halv krock: den räknas som hela dagen.
            Assert.Equal((null, null), CompetitionRangeTimes.Window("08:00", null));
            Assert.Equal((null, null), CompetitionRangeTimes.Window("16:00", "08:00"));
        }
    }
}
