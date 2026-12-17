using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingen, tavla 4 och 9: klubbens tillfällen och datumvakten. Rena funktioner.</summary>
    public class NationalClubRulesTests
    {
        private static readonly DateTime From = new(2027, 4, 24);
        private static readonly DateTime To = new(2027, 6, 6);

        [Theory]
        [InlineData("2027-04-24", true)]
        [InlineData("2027-05-08", true)]
        [InlineData("2027-06-06", true)]
        [InlineData("2027-04-23", false)]
        [InlineData("2027-06-07", false)]
        public void Datum_inom_perioden_godkanns_och_utanfor_vagras(string date, bool allowed)
        {
            var refusal = NationalCompetitionRules.DateRefusal(DateTime.Parse(date), From, To);
            Assert.Equal(allowed, refusal == null);
            if (!allowed) Assert.Contains("utanför rikstävlingens period", refusal);
        }

        [Fact]
        public void Slutdagen_raknas_med_aven_med_klockslag()
        {
            Assert.Null(NationalCompetitionRules.DateRefusal(new DateTime(2027, 6, 6, 18, 0, 0), From, To));
        }

        [Fact]
        public void Tillfallets_namn_bar_nummer_fran_tva()
        {
            Assert.Equal("Rikstävlingen 2027 – Haaplinge PK", NationalHostService.OccasionName("Rikstävlingen 2027", "Haaplinge PK", 1));
            Assert.Equal("Rikstävlingen 2027 – Haaplinge PK (2)", NationalHostService.OccasionName("Rikstävlingen 2027", "Haaplinge PK", 2));
            Assert.Equal("Rikstävlingen 2027 (3)", NationalHostService.OccasionName("Rikstävlingen 2027", " ", 3));
        }
    }
}
