using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Åldersintyget (Stefan 2026-12-04): ett alternativ till personnumret som bara ersätter ett SAKNAT eller OLÄSLIGT personnummer. Ett giltigt personnummer gäller alltid före intyget,
    /// så ett intyg kan aldrig göra en minderårig till vuxen. Och personnumret som sparas från låskortet får profilens form.
    /// </summary>
    public class ChatAgeAttestationTests
    {
        private static readonly DateOnly Today = new(2026, 12, 4);

        private static string Pn(string nineDigits)
        {
            int sum = 0;
            for (int i = 0; i < 9; i++) { int d = nineDigits[i] - '0'; if (i % 2 == 0) { d *= 2; if (d > 9) d -= 9; } sum += d; }
            return nineDigits + ((10 - sum % 10) % 10);
        }

        [Fact]
        public void Intyg_ersatter_ett_saknat_eller_olasligt_personnummer()
        {
            Assert.Equal(ChatAgeStatus.Missing, ChatAge.Evaluate(null, Today, attestedAdult: false).Status);
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate(null, Today, attestedAdult: true).Status);
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate("   ", Today, attestedAdult: true).Status);
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate("abc", Today, attestedAdult: false).Status);
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate("abc", Today, attestedAdult: true).Status);
        }

        [Fact]
        public void Ett_giltigt_personnummer_som_visar_under_18_gar_alltid_fore_intyget()
        {
            var minor = Pn("120101123");   // född 2012
            Assert.Equal(ChatAgeStatus.Minor, ChatAge.Evaluate(minor, Today, attestedAdult: true).Status);
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate(Pn("750512123"), Today, attestedAdult: false).Status);
        }

        [Theory]
        [InlineData("750512123", "19750512")]     // tiosiffrigt: sekelsiffrorna ur födelsedatumet
        [InlineData("010203123", "20010203")]
        public void Normalize_ger_profilens_form_aaaammdd_nnnk(string nineDigits, string expectedPrefix)
        {
            var pn = Pn(nineDigits);
            Assert.Equal(expectedPrefix + "-" + pn.Substring(6, 4), ChatAge.Normalize(pn, Today));
            Assert.Equal(expectedPrefix + "-" + pn.Substring(6, 4), ChatAge.Normalize(pn.Substring(0, 6) + "-" + pn.Substring(6, 4), Today));
            Assert.Equal(expectedPrefix + "-" + pn.Substring(6, 4), ChatAge.Normalize(expectedPrefix + pn.Substring(6, 4), Today));   // tolvsiffrigt går lika bra
        }

        [Fact]
        public void Normalize_vagrar_det_som_inte_ar_ett_giltigt_personnummer_och_behaller_samordningsnummer()
        {
            Assert.Null(ChatAge.Normalize("", Today));
            Assert.Null(ChatAge.Normalize("hej", Today));
            var wrongCheck = Pn("750512123"); wrongCheck = wrongCheck[..^1] + (wrongCheck[^1] == '0' ? '1' : '0');
            Assert.Null(ChatAge.Normalize(wrongCheck, Today));
            var coord = Pn("750572123");   // samordningsnummer: dag 12 + 60
            Assert.Equal("19750572-" + coord.Substring(6, 4), ChatAge.Normalize(coord, Today));
        }
    }
}
