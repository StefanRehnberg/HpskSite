using HpskSite.Models.Competitions;
using HpskSite.Services.Competitions;
using HpskSite.Services.Registrations;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens: klubbens sista anmälningsdag (Stefan 2026-12-18). Skytten kan inte anmäla sig, ändra eller avanmäla sig efter den; klubben väljer själv, aldrig efter förbundets.</summary>
    public class NationalRegistrationClosingTests
    {
        private static CompetitionInfo Host(DateTime? close, int national = 1) => new()
        {
            NationalSeasonId = national, NationalOccasionNo = national > 0 ? 1 : 0, RegistrationCloseDate = close,
            CompetitionDate = new DateTime(2027, 4, 24)
        };

        [Fact]
        public void Anmalan_ar_oppen_hela_sista_dagen_och_stangd_dagen_efter()
        {
            var host = Host(new DateTime(2027, 4, 12));
            Assert.Null(NationalRegistrationClosing.SelfServiceRefusal(host, new DateTime(2027, 4, 12, 23, 59, 0)));
            var refusal = NationalRegistrationClosing.SelfServiceRefusal(host, new DateTime(2027, 4, 13, 0, 0, 1));
            Assert.NotNull(refusal);
            Assert.Contains("Kontakta din klubb", refusal);
            Assert.Contains("12 april", refusal);
        }

        [Fact]
        public void En_vanlig_tavling_och_en_host_utan_dag_rors_aldrig()
        {
            Assert.Null(NationalRegistrationClosing.SelfServiceRefusal(Host(new DateTime(2020, 1, 1), national: 0), DateTime.Now));   // vanlig tävling
            Assert.Null(NationalRegistrationClosing.SelfServiceRefusal(Host(null), DateTime.Now));                                       // ingen dag satt
        }

        [Fact]
        public void Avanmalan_vagras_efter_stangning_men_inte_dessforinnan()
        {
            var host = Host(new DateTime(2027, 4, 12));
            Assert.True(RegistrationWithdrawalService.CanWithdraw(host, new DateTime(2027, 4, 10)).Allowed);
            var (allowed, reason) = RegistrationWithdrawalService.CanWithdraw(host, new DateTime(2027, 4, 13));
            Assert.False(allowed);
            Assert.Contains("Kontakta din klubb", reason);
            // en vanlig tävling med samma datum är oförändrad: avanmälan går fram till tävlingens start
            var ordinary = Host(new DateTime(2027, 4, 12), national: 0);
            Assert.True(RegistrationWithdrawalService.CanWithdraw(ordinary, new DateTime(2027, 4, 13)).Allowed);
        }

        [Fact]
        public void Klubbens_dag_far_inte_saknas_eller_ligga_efter_forbundets()
        {
            var national = new DateTime(2027, 4, 15, 23, 59, 59);
            Assert.Null(NationalRegistrationClosing.CloseDateRefusal(new DateTime(2027, 4, 12), national));
            Assert.Null(NationalRegistrationClosing.CloseDateRefusal(new DateTime(2027, 4, 15), national));   // samma dag går
            Assert.NotNull(NationalRegistrationClosing.CloseDateRefusal(new DateTime(2027, 4, 16), national));
            Assert.NotNull(NationalRegistrationClosing.CloseDateRefusal(null, national));
            Assert.Null(NationalRegistrationClosing.CloseDateRefusal(new DateTime(2030, 1, 1), null));          // förbundets dag saknas: ingen gräns
        }

        [Fact]
        public void Forvalet_ligger_tre_dagar_fore_forbundets_dag()
        {
            Assert.Equal(new DateTime(2027, 4, 12), NationalRegistrationClosing.DefaultClubCloseDate(new DateTime(2027, 4, 15, 23, 59, 59)));
            Assert.Null(NationalRegistrationClosing.DefaultClubCloseDate(null));
        }

        [Fact]
        public void Klubben_far_andra_sin_dag_i_Redigera_tavlingen()
        {
            Assert.Contains("registrationCloseDate", NationalCompetitionRules.HostFormFields);
            var fields = new Dictionary<string, object> { ["registrationCloseDate"] = "2027-04-12", ["registrationFee"] = 500, ["competitionName"] = "x" };
            var removed = NationalCompetitionRules.RestrictFormFields(fields);
            Assert.Contains("registrationFee", removed);          // avgiften styrs av förbundet, inte av klubben
            Assert.Contains("registrationCloseDate", fields.Keys);
        }
    }
}
