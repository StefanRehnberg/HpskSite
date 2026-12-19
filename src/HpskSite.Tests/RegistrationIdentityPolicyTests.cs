using HpskSite.CompetitionTypes.Common;
using Xunit;
using static HpskSite.CompetitionTypes.Common.RegistrationIdentityPolicy;

namespace HpskSite.Tests
{
    /// <summary>Vad anmälan frågar efter om skytten: off / ask / require per tävling och fält (Stefan 2026-12-19).</summary>
    public class RegistrationIdentityPolicyTests
    {
        private static readonly DateTime Today = new(2026, 12, 19);
        private static string? Id(string s) => NormalizeShooterId(s);

        [Theory]
        [InlineData(null, false, "off")]
        [InlineData("", false, "off")]
        [InlineData(null, true, "ask")]
        [InlineData("require", true, "require")]
        [InlineData("off", true, "off")]
        [InlineData("ASK", false, "ask")]
        [InlineData("fel", true, "ask")]
        public void Det_som_galler_ar_det_lagrade_annars_forvalet(string? stored, bool host, string expected) =>
            Assert.Equal(expected, Effective(stored, host));

        [Fact]
        public void Okant_varde_fran_en_klient_blir_null_inte_ett_fel()
        {
            Assert.Null(Normalize("kanske"));
            Assert.Equal("require", Normalize(" Require "));
        }

        [Fact]
        public void Av_fragar_aldrig_och_sparar_aldrig()
        {
            var d = Evaluate(Off, hasStored: false, isSelf: true, typed: "12345", Id);
            Assert.Equal(Outcome.Fine, d.Outcome);
            Assert.Null(d.Save);
        }

        [Fact]
        public void Det_som_redan_star_pa_profilen_fragas_aldrig_om()
        {
            Assert.Equal(Outcome.Fine, Evaluate(Require, hasStored: true, isSelf: true, typed: "", Id).Outcome);
            Assert.Equal(Outcome.Fine, Evaluate(Require, hasStored: true, isSelf: false, typed: "", Id).Outcome);
        }

        [Fact]
        public void Valfritt_tomt_ar_godkant()
        {
            Assert.Equal(Outcome.Fine, Evaluate(Ask, false, true, "", Id).Outcome);
            Assert.Equal(Outcome.Fine, Evaluate(Ask, false, true, "   ", Id).Outcome);
            Assert.Equal(Outcome.Fine, Evaluate(Ask, false, false, null, Id).Outcome);
        }

        [Fact]
        public void Krav_utan_varde_stoppar_och_skiljer_pa_skytten_sjalv_och_nagon_annan()
        {
            Assert.Equal(Outcome.NeedsFromSelf, Evaluate(Require, false, true, "", Id).Outcome);
            Assert.Equal(Outcome.NeedsFromOther, Evaluate(Require, false, false, "", Id).Outcome);
        }

        [Fact]
        public void Ett_ifyllt_varde_sparas_bara_for_skytten_sjalv()
        {
            var self = Evaluate(Ask, false, true, "  AB-123 ", Id);
            Assert.Equal(Outcome.Save, self.Outcome);
            Assert.Equal("AB-123", self.Save);

            // Någon annan kan inte skriva in det åt skytten: krävs det stoppas anmälan, annars ignoreras det.
            Assert.Equal(Outcome.NeedsFromOther, Evaluate(Require, false, false, "AB-123", Id).Outcome);
            var ignored = Evaluate(Ask, false, false, "AB-123", Id);
            Assert.Equal(Outcome.Fine, ignored.Outcome);
            Assert.Null(ignored.Save);
        }

        [Fact]
        public void Ett_felskrivet_varde_avvisas_aven_nar_det_ar_valfritt()
        {
            Assert.Equal(Outcome.Invalid, Evaluate(Ask, false, true, "a", Id).Outcome);
            Assert.Equal(Outcome.Invalid, Evaluate(Require, false, true, "12<34", Id).Outcome);
        }

        [Fact]
        public void Pistolkortsnumret_godtar_bokstaver_siffror_bindestreck_och_mellanslag()
        {
            Assert.Equal("1234", NormalizeShooterId("1234"));
            Assert.Equal("AB 12-34", NormalizeShooterId(" AB 12-34 "));
            Assert.Null(NormalizeShooterId("ab"));
            Assert.Null(NormalizeShooterId(new string('1', 31)));
            Assert.Null(NormalizeShooterId("12;34"));
        }

        [Fact]
        public void Personnumret_maste_ha_ratt_kontrollsiffra_och_normaliseras()
        {
            Assert.Equal("19900101-0017", NormalizePersonNumber("199001010017", Today));
            Assert.Equal("19900101-0017", NormalizePersonNumber("19900101-0017", Today));
            Assert.Null(NormalizePersonNumber("19900101-0018", Today));
            Assert.Null(NormalizePersonNumber("900101-0017", Today));
            Assert.Null(NormalizePersonNumber("", Today));
            Assert.Null(NormalizePersonNumber(null, Today));
        }
    }
}
