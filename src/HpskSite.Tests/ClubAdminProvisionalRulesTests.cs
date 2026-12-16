using HpskSite.Services.ClubAdminRequests;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Den tillfälliga första klubbadmin (Stefan 2026-12-16): tillfällig bara när SAJTADMIN utser och klubben saknar admin; 30 dagar;
    /// påminnelse tio dagar före; rollen tas bort efter fristen BARA om klubben då har en annan bestående admin.
    /// </summary>
    public class ClubAdminProvisionalRulesTests
    {
        private static readonly DateTime Granted = new(2026, 12, 16, 9, 0, 0);
        private static readonly DateTime Expires = ClubAdminProvisionalRules.ExpiresAt(Granted);

        [Fact]
        public void Fristen_ar_30_dagar_och_paminnelsen_tio_dagar_fore()
        {
            Assert.Equal(30, ClubAdminProvisionalRules.Days);
            Assert.Equal(10, ClubAdminProvisionalRules.ReminderDaysBefore);
            Assert.Equal(Granted.AddDays(30), Expires);
        }

        [Theory]
        [InlineData(true, 0, true)]     // sajtadmin gör klubbens första admin → tillfällig
        [InlineData(true, 1, false)]    // klubben har redan en admin → bestående
        [InlineData(false, 0, false)]   // klubbens egen admin eller kretsadmin utser → bestående
        [InlineData(false, 3, false)]
        public void Tillfallig_bara_nar_sajtadmin_utser_klubbens_forsta(bool bySiteAdmin, int adminsBefore, bool expected)
        {
            Assert.Equal(expected, ClubAdminProvisionalRules.ShouldBeProvisional(bySiteAdmin, adminsBefore));
        }

        [Fact]
        public void Mitt_i_fristen_hander_ingenting()
        {
            Assert.Equal(ProvisionalAction.None, ClubAdminProvisionalRules.ActionFor(Granted.AddDays(5), Expires, null, true, 1));
        }

        [Fact]
        public void Tio_dagar_fore_fristen_paminns_en_gang()
        {
            var tenBefore = Expires.AddDays(-10);
            Assert.Equal(ProvisionalAction.None, ClubAdminProvisionalRules.ActionFor(tenBefore.AddMinutes(-1), Expires, null, true, 1));
            Assert.Equal(ProvisionalAction.Remind, ClubAdminProvisionalRules.ActionFor(tenBefore, Expires, null, true, 1));
            // Redan påmind: inget andra mejl.
            Assert.Equal(ProvisionalAction.None, ClubAdminProvisionalRules.ActionFor(tenBefore.AddDays(3), Expires, tenBefore, true, 1));
        }

        [Fact]
        public void Efter_fristen_tas_rollen_bort_om_en_annan_bestaende_admin_finns()
        {
            Assert.Equal(ProvisionalAction.Remove, ClubAdminProvisionalRules.ActionFor(Expires, Expires, null, true, 1));
            Assert.Equal(ProvisionalAction.Remove, ClubAdminProvisionalRules.ActionFor(Expires.AddDays(40), Expires, Expires.AddDays(-10), true, 2));
        }

        [Fact]
        public void Klubben_blir_aldrig_tom_pa_grund_av_svepet()
        {
            // Personen är klubbens enda (bestående) admin: rollen ligger kvar, och prövas igen nästa dygn.
            Assert.Equal(ProvisionalAction.None, ClubAdminProvisionalRules.ActionFor(Expires.AddDays(5), Expires, null, true, 0));
        }

        [Fact]
        public void En_person_som_inte_langre_ar_admin_avslutas()
        {
            Assert.Equal(ProvisionalAction.Cancel, ClubAdminProvisionalRules.ActionFor(Granted.AddDays(2), Expires, null, false, 1));
            Assert.Equal(ProvisionalAction.Cancel, ClubAdminProvisionalRules.ActionFor(Expires.AddDays(2), Expires, null, false, 0));
        }

        [Theory]
        [InlineData(0, 30)]
        [InlineData(29, 1)]
        [InlineData(29.5, 1)]
        [InlineData(30, 0)]
        [InlineData(45, 0)]
        public void Dagar_kvar_rundas_uppat_och_gar_aldrig_under_noll(double daysIn, int expected)
        {
            Assert.Equal(expected, ClubAdminProvisionalRules.DaysLeft(Granted.AddDays(daysIn), Expires));
        }
    }
}
