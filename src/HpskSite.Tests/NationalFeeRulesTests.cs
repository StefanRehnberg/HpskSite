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

        [Fact]
        public void Lagstarter_laggs_till_forbundets_skuld_och_lagpaslag_finns_inte()
        {
            // 41 starter × 100 kr + 3 lagstarter × 70 kr = 4 310 kr (tavla 11, "Att betala till förbundet").
            Assert.Equal(4310, NationalFeeRules.PayableToFederation(41, 100, 3, 70));
            Assert.Equal(210, NationalFeeRules.PayableToFederation(0, 100, 3, 70));     // bara lag
            Assert.Equal(4100, NationalFeeRules.PayableToFederation(41, 100, 0, 70));   // inga lag
            Assert.Equal(4100, NationalFeeRules.PayableToFederation(41, 100, 3, null)); // lagavgift saknas: lagen bidrar inte
            Assert.Equal(210, NationalFeeRules.PayableToFederation(41, null, 3, 70));   // individuell avgift saknas
            Assert.Null(NationalFeeRules.PayableToFederation(41, null, 3, null));
            Assert.Null(NationalFeeRules.PayableToFederation(41, null, 0, 70));         // bara lagavgift satt och inga lag: ingen skuld att visa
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
            Assert.Equal("Du betalar 100 kr per start (förbundets avgift).", NationalFeeRules.ShooterSummary(100, 0));
            var withSurcharge = NationalFeeRules.ShooterSummary(100, 30)!;
            Assert.Contains("130 kr", withSurcharge);
            Assert.Equal("Du betalar 130 kr per start: förbundets 100 kr + klubben 30 kr.", withSurcharge);
            Assert.Equal("Ingen avgift.", NationalFeeRules.ShooterSummary(0, 0));
            Assert.Null(NationalFeeRules.ShooterSummary(null, 30));
        }
    }
}
