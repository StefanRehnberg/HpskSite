using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    public class NationalCardStatusRowsTests
    {
        private static NationalCardRows.Card Card(NationalCardState s, DateTime? decidedAt = null, string? reason = null) =>
            new() { MemberId = 1, CardClass = "RT_C_1u", State = s, DecidedAt = decidedAt, Reason = reason };

        [Fact]
        public void Godkant_kort_ger_ingen_rad() => Assert.Null(NationalCardStatusRows.Describe(Card(NationalCardState.Approved, DateTime.Now)));

        [Fact]
        public void Kort_utan_beslut_vantar_pa_kontrollant()
        {
            var d = NationalCardStatusRows.Describe(Card(NationalCardState.Pending))!.Value;
            Assert.Equal(NationalCardStatusRows.Pending, d.State);
            Assert.Contains("väntar på kontrollant", d.Text);
        }

        [Fact]
        public void Kort_med_beslut_men_andrad_hash_sags_vara_andrat()
        {
            var d = NationalCardStatusRows.Describe(Card(NationalCardState.Pending, DateTime.Now))!.Value;
            Assert.Equal(NationalCardStatusRows.Changed, d.State);
            Assert.Contains("ändrats", d.Text);
        }

        [Fact]
        public void Avvisat_kort_visar_orsaken_och_nampar_aldrig_forbundet()
        {
            var d = NationalCardStatusRows.Describe(Card(NationalCardState.Rejected, DateTime.Now, "Serie 2 stämmer inte"))!.Value;
            Assert.Equal(NationalCardStatusRows.Rejected, d.State);
            Assert.Contains("Serie 2 stämmer inte", d.Text);
            Assert.DoesNotContain("förbundet", d.Text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
