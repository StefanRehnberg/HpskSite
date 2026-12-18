using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens, avgiften (steg 4): skytten betalar klubben, klubben betalar förbundet bara förbundets del.</summary>
    public class NationalFeeRulesTests
    {
        [Theory]
        [InlineData(100, 0, 100)]
        [InlineData(100, 30, 130)]
        [InlineData(0, 25, 25)]
        [InlineData(100, -5, 100)]   // ett negativt påslag räknas aldrig av
        public void Skytten_betalar_forbundets_avgift_plus_klubbens_paslag(int fee, int surcharge, int expected) =>
            Assert.Equal(expected, NationalFeeRules.ShooterFee(fee, surcharge));

        [Fact]
        public void Utan_forbundsavgift_finns_ingen_avgift_pa_vardtavlingen()
        {
            Assert.Null(NationalFeeRules.ShooterFee(null, 30));
            Assert.Null(NationalFeeRules.RegistrationFeeText(null, 30));
            Assert.Equal("130", NationalFeeRules.RegistrationFeeText(100, 30));
        }

        [Fact]
        public void Klubben_betalar_forbundet_bara_forbundets_del()
        {
            // 12 starter × 100 kr = 1 200 kr, oavsett klubbens påslag.
            Assert.Equal(1200, NationalFeeRules.PayableToFederation(12, 100));
            Assert.Equal(0, NationalFeeRules.PayableToFederation(0, 100));
            Assert.Equal(0, NationalFeeRules.PayableToFederation(5, 0));
            Assert.Null(NationalFeeRules.PayableToFederation(5, null));
        }

        [Theory]
        [InlineData(null, 0)]
        [InlineData("", 0)]
        [InlineData("  ", 0)]
        [InlineData("30", 30)]
        [InlineData(" 30 ", 30)]
        [InlineData("1000", 1000)]
        public void Paslag_lases_ur_formularet(string? raw, int expected) => Assert.Equal(expected, NationalFeeRules.ParseSurcharge(raw, out var e) ?? -1);

        [Theory]
        [InlineData("1001")]
        [InlineData("-5")]
        [InlineData("12,5")]
        [InlineData("abc")]
        public void Ett_orimligt_paslag_vagras_med_besked(string raw)
        {
            Assert.Null(NationalFeeRules.ParseSurcharge(raw, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void Beskedet_till_skytten_haller_forbundets_del_och_klubbens_paslag_isar()
        {
            Assert.Equal("Du betalar 100 kr per start till klubben (förbundets avgift).", NationalFeeRules.ShooterSummary(100, 0));
            var withSurcharge = NationalFeeRules.ShooterSummary(100, 30)!;
            Assert.Contains("130 kr", withSurcharge);
            Assert.Contains("förbundets avgift 100 kr", withSurcharge);
            Assert.Contains("klubbens påslag 30 kr", withSurcharge);
            Assert.Equal("Ingen avgift.", NationalFeeRules.ShooterSummary(0, 0));
            Assert.Null(NationalFeeRules.ShooterSummary(null, 30));
        }

        [Fact]
        public void Avgiftstexten_blir_rader()
        {
            Assert.Equal(new[] { "Per start: 100 kr", "Per lag: 70 kr" }, NationalFeeRules.FeeLines("Per start: 100 kr\r\n\r\n Per lag: 70 kr \n"));
            Assert.Empty(NationalFeeRules.FeeLines(null));
        }
    }
}
