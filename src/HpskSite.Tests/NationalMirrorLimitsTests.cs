using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Spegelgränserna (inbjudan Precision 2026, bekräftade cell för cell): rätt rad och kolumn per klass, och jämförelsen är "minst".</summary>
    public class NationalMirrorLimitsTests
    {
        private static NationalClass Cls(WeaponClass w, NationalCategory c, NationalClassKind k) => NationalClasses.Find(w, c, k)!;

        [Theory]
        [InlineData(WeaponClass.A_M, NationalCategory.Open, NationalClassKind.Class3, 280)]
        [InlineData(WeaponClass.A_G, NationalCategory.Open, NationalClassKind.VeteranOlder, 270)]
        [InlineData(WeaponClass.A_P, NationalCategory.Open, NationalClassKind.Class1Bronze, 240)]
        [InlineData(WeaponClass.A, NationalCategory.Open, NationalClassKind.Class2, 283)]
        [InlineData(WeaponClass.A_Opt, NationalCategory.Open, NationalClassKind.Class2, 283)]
        [InlineData(WeaponClass.B, NationalCategory.Open, NationalClassKind.Class1NoBadge, 255)]
        [InlineData(WeaponClass.C, NationalCategory.Open, NationalClassKind.Class3, 293)]
        [InlineData(WeaponClass.C, NationalCategory.Open, NationalClassKind.VeteranYounger, 289)]
        [InlineData(WeaponClass.C, NationalCategory.Dam, NationalClassKind.Class1Silver, 276)]
        [InlineData(WeaponClass.C, NationalCategory.Dam, NationalClassKind.VeteranOlder, 275)]
        [InlineData(WeaponClass.C, NationalCategory.Junior, NationalClassKind.Class1NoBadge, 268)]
        public void Gransen_ar_inbjudans_cell(WeaponClass w, NationalCategory cat, NationalClassKind k, int expected) =>
            Assert.Equal(expected, NationalMirrorLimits.For(2026, Cls(w, cat, k)));

        [Fact]
        public void Junior_har_ingen_veterangrans() =>
            Assert.Null(NationalMirrorLimits.For(2026, Cls(WeaponClass.C, NationalCategory.Junior, NationalClassKind.Class1Bronze) with { Kind = NationalClassKind.VeteranYounger }));

        [Fact]
        public void Varje_klass_i_registret_har_en_grans_utom_juniorernas_veteraner()
        {
            foreach (var c in NationalClasses.Precision)
                Assert.True(NationalMirrorLimits.For(2026, c) != null, c.Label);
        }

        [Fact]
        public void Jamforelsen_ar_minst_inte_over()
        {
            var c = Cls(WeaponClass.C, NationalCategory.Open, NationalClassKind.Class3);
            Assert.True(NationalMirrorLimits.MustSend(2026, c, 293));
            Assert.False(NationalMirrorLimits.MustSend(2026, c, 292));
        }

        [Fact]
        public void Ar_utan_regler_har_inga_granser()
        {
            var c = Cls(WeaponClass.C, NationalCategory.Open, NationalClassKind.Class3);
            Assert.Null(NationalMirrorLimits.For(2099, c));
            Assert.Empty(NationalMirrorLimits.Table(2099));
            Assert.Equal(NationalMirrorLimits.For(2026, c), NationalMirrorLimits.For(2027, c));
        }
    }
}
