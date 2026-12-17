using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Kontrollantens länk (steg 4, skiva 3): signerad, bär kontrollanten, och bara den valda kontrollanten får arbeta i kön.</summary>
    public class NationalCardLinkServiceTests
    {
        private static NationalCardLinkService Make() =>
            new(new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build());

        [Fact]
        public void Token_bar_vardtavling_och_kontrollant_och_manipulerad_eller_tom_token_avvisas()
        {
            var s = Make();
            Assert.Equal((77, 12), s.Parse(s.Token(77, 12)));
            Assert.Null(s.Parse(s.Token(77, 12) + "x"));
            Assert.Null(s.Parse(""));
            Assert.Null(s.Parse(null));
            Assert.Null(Make().Parse(s.Token(77, 12)));   // annan nyckelring = signerad av någon annan
        }

        [Theory]
        [InlineData(12, 12, true)]
        [InlineData(12, 13, false)]    // fel person
        [InlineData(0, 0, false)]      // ingen vald kontrollant, ingen inloggad
        [InlineData(0, 12, false)]     // kontrollanten är bytt bort/borttagen: en gammal länk gäller inte
        public void Bara_den_valda_kontrollanten_far_arbeta(int currentChecker, int acting, bool expected) =>
            Assert.Equal(expected, NationalCardLinkService.Authorize(currentChecker, acting));

        [Theory]
        [InlineData("X 10 9 9 8", 46, 1)]
        [InlineData("10 10 10 9 9", 48, 0)]
        [InlineData("x x X 9 9", 48, 3)]
        [InlineData("", 0, 0)]
        [InlineData(null, 0, 0)]
        public void Serien_summeras_med_X_som_tio(string? shots, int sum, int xs)
        {
            Assert.Equal(sum, NationalCardRows.SumOf(shots));
            Assert.Equal(xs, NationalCardRows.XOf(shots));
        }
    }
}
