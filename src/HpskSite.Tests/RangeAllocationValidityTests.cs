using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>"Gäller från/till" på en fast tid: tomt = hela året, annars två datum där slutet inte ligger före början.</summary>
    public class RangeAllocationValidityTests
    {
        [Fact]
        public void Tomma_datum_ger_hela_aret()
        {
            Assert.Equal((null, null, null), RangeAllocationValidity.Parse(null, null));
            Assert.Equal((null, null, null), RangeAllocationValidity.Parse("", "  "));
        }

        [Fact]
        public void Period_och_enbart_ena_gransen_godkanns()
        {
            Assert.Equal((new DateTime(2027, 6, 1), new DateTime(2027, 8, 31), (string?)null), RangeAllocationValidity.Parse("2027-06-01", "2027-08-31"));
            Assert.Equal((new DateTime(2027, 6, 1), (DateTime?)null, (string?)null), RangeAllocationValidity.Parse("2027-06-01", null));
            Assert.Equal(((DateTime?)null, new DateTime(2027, 8, 31), (string?)null), RangeAllocationValidity.Parse(null, "2027-08-31"));
            // En enda dag är en giltig period.
            Assert.Null(RangeAllocationValidity.Parse("2027-06-01", "2027-06-01").Error);
        }

        [Theory]
        [InlineData("2027-08-31", "2027-06-01")]
        [InlineData("1 juni", null)]
        [InlineData(null, "31/8")]
        public void Slut_fore_borjan_och_oklara_datum_vagras(string? from, string? to)
            => Assert.NotNull(RangeAllocationValidity.Parse(from, to).Error);

        [Fact]
        public void Kalendern_lagger_ut_tiden_bara_inom_perioden()
        {
            var slot = new ClubRangeAllocation { DayOfWeek = 1, ValidFrom = new DateTime(2027, 6, 1), ValidTo = new DateTime(2027, 8, 31) };
            // Måndagar: 31 maj (före), 7 juni (inne), 30 aug (inne), 6 sep (efter).
            var days = RangeCalendarRules.Expand(new[] { slot }, new DateTime(2027, 5, 31), new DateTime(2027, 9, 6)).Select(x => x.Date).ToList();
            Assert.DoesNotContain(new DateTime(2027, 5, 31), days);
            Assert.Contains(new DateTime(2027, 6, 7), days);
            Assert.Contains(new DateTime(2027, 8, 30), days);
            Assert.DoesNotContain(new DateTime(2027, 9, 6), days);
            // Båda gränsdagarna räknas med.
            var edge = new ClubRangeAllocation { DayOfWeek = 2, ValidFrom = new DateTime(2027, 6, 1), ValidTo = new DateTime(2027, 6, 1) };
            Assert.Single(RangeCalendarRules.Expand(new[] { edge }, new DateTime(2027, 5, 25), new DateTime(2027, 6, 10)));
        }
    }
}
