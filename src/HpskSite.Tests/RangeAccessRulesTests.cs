using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HpskSite.Models;
using HpskSite.Services;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Skjutbana/vallar (Expertgruppen 2026-12-14): förvaltarskap tas inte över av en klubbadmin, en vall rörs bara genom sin
    /// egen bana, och vallens plats följer skjutbanans sekretess.
    /// </summary>
    public class RangeAccessRulesTests
    {
        // ── K2: förvaltarskap ────────────────────────────────────────────────────────────────
        [Theory]
        [InlineData(0, false, true)]    // ingen förvaltare: en klubbadmin får ta över
        [InlineData(1, false, false)]   // redan förvaltad: nej
        [InlineData(3, false, false)]
        [InlineData(1, true, true)]     // sajtadmin alltid
        [InlineData(0, true, true)]
        public void Claim_kraver_att_banan_saknar_forvaltare_utom_for_sajtadmin(int stewards, bool siteAdmin, bool expected)
            => Assert.Equal(expected, RangeAccessRules.CanClaim(stewards, siteAdmin));

        // ── K1: en vall hör till sin bana ────────────────────────────────────────────────────
        [Fact]
        public void En_vall_pa_en_annan_bana_ar_inte_banans()
        {
            var section = new RangeSection { Id = 7, RangeId = 80 };
            Assert.True(RangeAccessRules.SectionBelongsToRange(section, 80));
            Assert.False(RangeAccessRules.SectionBelongsToRange(section, 1068));
            Assert.False(RangeAccessRules.SectionBelongsToRange(null, 80));
            Assert.False(RangeAccessRules.SectionBelongsToRange(section, 0));
        }

        [Fact]
        public void Vallen_kan_inte_tas_bort_utan_sin_bana_i_signaturen()
        {
            // Förut: DeleteSectionAsync(int sectionId) — behörigheten prövades mot ett annat id än det som raderades.
            var methods = typeof(ShootingRangeService).GetMethods().Where(m => m.Name == "DeleteSectionAsync").ToList();
            var m1 = Assert.Single(methods);
            var names = m1.GetParameters().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "rangeId", "sectionId", "force" }, names);
        }

        // ── Vallens plats ────────────────────────────────────────────────────────────────────
        [Theory]
        [InlineData(null, null, true)]
        [InlineData(65.6, 22.2, true)]
        [InlineData(65.6, null, false)]
        [InlineData(null, 22.2, false)]
        [InlineData(91.0, 22.2, false)]
        [InlineData(65.6, 181.0, false)]
        [InlineData(double.NaN, 22.2, false)]
        public void Plats_ar_bada_eller_ingen_inom_jordens_granser(double? lat, double? lng, bool valid)
            => Assert.Equal(valid, RangeSectionRules.IsValidPosition(lat, lng));

        [Fact]
        public void Restricted_dolj_vallens_plats_for_den_som_inte_forvaltar()
        {
            var s = new RangeSection { Latitude = 65.6, Longitude = 22.2 };
            Assert.Equal((null, null), RangeSectionRules.VisiblePosition(s, RangeConstants.SensRestricted, canManage: false));
            Assert.Equal((65.6, 22.2), RangeSectionRules.VisiblePosition(s, RangeConstants.SensRestricted, canManage: true));
            Assert.Equal((65.6, 22.2), RangeSectionRules.VisiblePosition(s, RangeConstants.SensMembers, canManage: false));
        }

        // ── Spärr: ingen yta bygger en egen projektion av en vall (då glöms sekretessen) ─────
        private static string ControllersRoot([CallerFilePath] string here = "")
            => Path.Combine(Path.GetDirectoryName(here)!, "..", "HpskSite", "Controllers");

        [Fact]
        public void Ingen_controller_projicerar_en_vall_pa_egen_hand_utan_sekretessregeln()
        {
            // Vallar lämnas ut genom RangeSectionRules.View (eller en projektion som ändå går genom VisiblePosition).
            var offenders = new List<string>();
            var selectSection = new Regex(@"sections?\s*\.\s*Select\(\s*s\s*=>\s*new\b", RegexOptions.IgnoreCase);
            foreach (var f in Directory.EnumerateFiles(ControllersRoot(), "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(f);
                if (!text.Contains("RangeSection")) continue;
                foreach (Match m in selectSection.Matches(text))
                {
                    var tail = text.Substring(m.Index, Math.Min(900, text.Length - m.Index));
                    if (!tail.Contains("VisiblePosition")) offenders.Add($"{Path.GetFileName(f)}: {m.Value}");
                }
            }
            Assert.True(offenders.Count == 0, "En vall ska lämnas ut genom RangeSectionRules.View/VisiblePosition:\n" + string.Join("\n", offenders));
        }
    }
}
