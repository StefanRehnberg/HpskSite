using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests.Services
{
    /// <summary>Deploy 0 (F1): Hemortens-klassernas "RT_"-id börjar på R men är aldrig revolvergrupp R.</summary>
    public class MarkenWeaponGroupNationalTests
    {
        [Fact]
        public void Varje_Hemortensklass_ger_A_B_eller_C_aldrig_R()
        {
            foreach (var c in NationalClasses.Precision)
            {
                var g = Marken.WeaponGroup(c.Id);
                Assert.Contains(g, new[] { "A", "B", "C" });
                var expected = c.Weapon switch
                {
                    WeaponClass.B => "B",
                    WeaponClass.C => "C",
                    _ => "A"
                };
                Assert.Equal(expected, g);
            }
        }

        [Fact]
        public void Okand_RT_klass_ger_null_inte_R()
        {
            Assert.Null(Marken.WeaponGroup("RT_Z_9"));
        }

        [Theory]
        [InlineData("A1", "A")]
        [InlineData("B2", "B")]
        [InlineData("C3", "C")]
        [InlineData("R1", "R")]
        [InlineData("A_Opt", "A")]
        [InlineData("P1", null)]
        [InlineData("", null)]
        public void Vanliga_klasser_ar_oforandrade(string cls, string? expected) =>
            Assert.Equal(expected, Marken.WeaponGroup(cls));
    }
}
