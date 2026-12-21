using HpskSite.CompetitionTypes.Common;
using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Var en tävling VISAS avgörs av tävlingsnivån, inte av arrangörsklubb eller krets (Stefan 2026-12-21):
    /// ett SM som en enda klubb arrangerar ska synas i hela landet, så klubben kan väljas som arrangör (skjutledare, Swish).
    /// </summary>
    public class CompetitionReachTests
    {
        private static readonly (string Code, string? Area)[] Regions =
        {
            ("SK", "Syd"), ("HK", "Syd"), ("NK", "Nord"), ("MK", null)
        };

        [Theory]
        [InlineData("Nationell")]
        [InlineData("Riks")]
        public void Nationell_och_rikstavling_nar_hela_landet_aven_med_en_klubb_som_arrangor(string level)
        {
            var reach = CompetitionReach.ReachOf(CompetitionReach.LevelOf(level, "", false, hasClub: true, hasRegion: true), "SK", Regions);
            Assert.Equal(CompetitionReach.Nationwide, reach);
            Assert.True(CompetitionReach.Reaches(reach, "NK"));
        }

        [Fact]
        public void Ett_SM_utan_sparad_niva_foreslas_som_rikstavling_och_nar_hela_landet()
        {
            var level = CompetitionReach.LevelOf("", HpskSite.CompetitionTypes.Common.Utilities.CompetitionScopeHelper.SvensktMasterskap, false, hasClub: true, hasRegion: true);
            Assert.Equal(CompetitionReach.Nationwide, CompetitionReach.ReachOf(level, "SK", Regions));
        }

        [Fact]
        public void Tavling_utan_klubb_krets_eller_niva_nar_hela_landet()
        {
            var level = CompetitionReach.LevelOf("", "", false, hasClub: false, hasRegion: false);
            Assert.Equal(CompetitionReach.Nationwide, CompetitionReach.ReachOf(level, "", Regions));
        }

        [Theory]
        [InlineData("Forening")]
        [InlineData("Krets")]
        public void Forenings_och_kretstavling_nar_bara_vardens_krets_aven_om_den_ar_ett_SM_i_texten(string level)
        {
            var reach = CompetitionReach.ReachOf(level, "SK", Regions);
            Assert.Equal("SK", reach);
            Assert.True(CompetitionReach.Reaches(reach, "sk"));
            Assert.False(CompetitionReach.Reaches(reach, "HK"));
        }

        [Fact]
        public void Landsdelstavling_nar_hela_vardens_landsdel_men_inte_andra()
        {
            var reach = CompetitionReach.ReachOf("Landsdel", "SK", Regions);
            Assert.True(CompetitionReach.Reaches(reach, "SK"));
            Assert.True(CompetitionReach.Reaches(reach, "HK"));
            Assert.False(CompetitionReach.Reaches(reach, "NK"));
        }

        [Fact]
        public void Landsdelstavling_i_en_krets_utan_landsdel_nar_bara_den_kretsen()
            => Assert.Equal("MK", CompetitionReach.ReachOf("Landsdel", "MK", Regions));

        [Fact]
        public void Kretstavling_utan_vardkrets_nar_ingen()
            => Assert.False(CompetitionReach.Reaches(CompetitionReach.ReachOf("Krets", "", Regions), "SK"));

        [Fact]
        public void Bekraftad_niva_vinner_over_forslaget()
        {
            // Ett SM som sparats som kretstävling visas som kretstävling.
            var level = CompetitionReach.LevelOf("Krets", "SvensktMasterskap", false, true, true);
            Assert.Equal("SK", CompetitionReach.ReachOf(level, "SK", Regions));
        }

        [Fact]
        public void Flodesraden_foljer_nivan_och_andra_kallor_foljer_kretsen()
        {
            var comp = new FeedItem { RegionCode = "SK", Reach = CompetitionReach.Nationwide };
            Assert.True(comp.ReachesRegion("NK"));

            var other = new FeedItem { RegionCode = "SK" };   // träningsmatch, händelse: ingen Reach
            Assert.True(other.ReachesRegion("sk"));
            Assert.False(other.ReachesRegion("NK"));
        }
    }
}
