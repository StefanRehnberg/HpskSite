using HpskSite.Services.ClubAdminRequests;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Läget per väntande medlem i sajtadmins ruta (Stefan 2026-12-16): röd när ingen aktiv klubb- eller kretsadmin finns, gul när
    /// bara kretsen är aktiv eller när klubbens admin inte släppt in personen på 1 dag, annars grön.
    /// </summary>
    public class PendingMemberCoverageRulesTests
    {
        [Fact]
        public void Gul_efter_ett_dygn_ar_gransen()
        {
            Assert.Equal(1, PendingMemberCoverageRules.SlowAfterDays);
        }

        [Theory]
        // (klubben har aktiv admin, kretsen har aktiv admin, väntat dagar) → läge
        [InlineData(true, false, 0.0, "club-ok")]
        [InlineData(true, true, 0.5, "club-ok")]
        [InlineData(true, false, 0.99, "club-ok")]
        [InlineData(true, false, 1.0, "club-slow")]    // ett dygn: gul även om klubbens admin är aktiv
        [InlineData(true, true, 9.0, "club-slow")]
        [InlineData(false, true, 0.0, "region")]       // klubben saknar aktiv admin, kretsen är aktiv
        [InlineData(false, true, 30.0, "region")]
        [InlineData(false, false, 0.0, "act")]         // ingen aktiv admin alls: röd direkt, ingen väntetid behövs
        [InlineData(false, false, 20.0, "act")]
        public void Laget_foljer_reglerna(bool clubActive, bool regionActive, double waited, string expected)
        {
            Assert.Equal(expected, PendingMemberCoverageRules.Level(clubActive, regionActive, waited));
        }

        [Fact]
        public void Det_som_kraver_sajtadmin_sorteras_forst()
        {
            var levels = new[] { "club-ok", "region", "act", "club-slow" };
            var sorted = levels.OrderBy(PendingMemberCoverageRules.Priority).ThenBy(l => l).ToList();
            Assert.Equal("act", sorted[0]);
            Assert.Equal("club-ok", sorted[^1]);
            Assert.True(PendingMemberCoverageRules.Priority("act") < PendingMemberCoverageRules.Priority("region"));
            Assert.True(PendingMemberCoverageRules.Priority("club-slow") < PendingMemberCoverageRules.Priority("club-ok"));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(23, 0)]      // 23 timmar är inte ett dygn
        [InlineData(24, 1)]
        [InlineData(49, 2)]
        public void Vantade_dagar_ar_hela_dygn(int hours, int expectedDays)
        {
            var now = new DateTime(2026, 12, 16, 12, 0, 0);
            Assert.Equal(expectedDays, PendingMemberCoverageRules.WaitedDays(now, now.AddHours(-hours)));
        }

        [Fact]
        public void En_registrering_i_framtiden_ger_noll_dagar()
        {
            var now = new DateTime(2026, 12, 16, 12, 0, 0);
            Assert.Equal(0, PendingMemberCoverageRules.WaitedDays(now, now.AddHours(3)));
        }
    }
}
