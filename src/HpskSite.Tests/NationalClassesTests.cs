using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// The Rikstävlingen's class registry against the facts in the 2026 invitation and result list
    /// (notes/kallor/rikstavling/, local only). The result list has headings for 58 of the 61 possible
    /// indelningar, so the check is "everything with results exists" (subset), never equality.
    /// </summary>
    public class NationalClassesTests
    {
        private const NationalClassKind U = NationalClassKind.Class1NoBadge;
        private const NationalClassKind B = NationalClassKind.Class1Bronze;
        private const NationalClassKind S = NationalClassKind.Class1Silver;
        private const NationalClassKind K2 = NationalClassKind.Class2;
        private const NationalClassKind K3 = NationalClassKind.Class3;
        private const NationalClassKind VY = NationalClassKind.VeteranYounger;
        private const NationalClassKind VA = NationalClassKind.VeteranOlder;

        /// <summary>Headings with results in "Rikstävlingen Precision 2026" (Resultatlista 2026-11-19), one line per group and category.</summary>
        private static readonly (WeaponClass Weapon, NationalCategory Category, NationalClassKind[] Kinds)[] Facit2026 =
        {
            (WeaponClass.A,     NationalCategory.Open,   new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.A_G,   NationalCategory.Open,   new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.A_M,   NationalCategory.Open,   new[] { B, S, K2, K3, VY, VA }),          // no starters in Klass 1 utan märke
            (WeaponClass.A_Opt, NationalCategory.Open,   new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.A_P,   NationalCategory.Open,   new[] { S, K2, K3, VY, VA }),             // no starters in Klass 1 utan märke / Bronsmärke
            (WeaponClass.B,     NationalCategory.Open,   new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.C,     NationalCategory.Open,   new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.C,     NationalCategory.Dam,    new[] { U, B, S, K2, K3, VY, VA }),
            (WeaponClass.C,     NationalCategory.Junior, new[] { U, B, S, K2, K3 }),
        };

        [Fact]
        public void There_are_61_indelningar_19_in_C_and_7_in_each_other_group()
        {
            Assert.Equal(61, NationalClasses.Precision.Count);
            Assert.Equal(19, NationalClasses.ForWeapon(WeaponClass.C).Count());
            foreach (var w in NationalClasses.PrecisionWeaponGroups.Where(w => w != WeaponClass.C))
                Assert.Equal(7, NationalClasses.ForWeapon(w).Count());
        }

        [Fact]
        public void Every_indelning_with_results_in_2026_exists_in_the_registry()
        {
            var missing = new List<string>();
            foreach (var (weapon, category, kinds) in Facit2026)
                foreach (var kind in kinds)
                    if (NationalClasses.Find(weapon, category, kind) == null)
                        missing.Add($"{weapon} {category} {kind}");
            Assert.True(missing.Count == 0, "Missing from NationalClasses: " + string.Join(", ", missing));
            Assert.Equal(58, Facit2026.Sum(f => f.Kinds.Length));
        }

        [Fact]
        public void The_facit_check_can_fail()
        {
            // A guard that cannot fail is worse than none: Junior has no veteran classes in the 2026 list.
            Assert.Null(NationalClasses.Find(WeaponClass.C, NationalCategory.Junior, VY));
            // Dam and Junior exist only in C.
            Assert.Null(NationalClasses.Find(WeaponClass.B, NationalCategory.Dam, K2));
            Assert.Null(NationalClasses.Find(WeaponClass.A, NationalCategory.Junior, K2));
        }

        [Fact]
        public void Veteran_exists_in_every_weapon_group_and_Dam_Veteran_in_C()
        {
            foreach (var w in NationalClasses.PrecisionWeaponGroups)
            {
                Assert.NotNull(NationalClasses.Find(w, NationalCategory.Open, VY));
                Assert.NotNull(NationalClasses.Find(w, NationalCategory.Open, VA));
            }
            Assert.NotNull(NationalClasses.Find(WeaponClass.C, NationalCategory.Dam, VY));
            Assert.NotNull(NationalClasses.Find(WeaponClass.C, NationalCategory.Dam, VA));
        }

        [Fact]
        public void Every_indelning_is_a_registry_class_with_the_same_weapon_group()
        {
            var ids = NationalClasses.Precision.Select(c => c.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var cls in NationalClasses.Precision)
            {
                Assert.DoesNotContain("RT_", cls.Id);
                var reg = ShootingClasses.GetById(cls.Id);
                Assert.NotNull(reg);
                Assert.Equal(cls.Weapon, reg!.Weapon);
                Assert.Same(cls, NationalClasses.GetById(cls.Id));
                // En klass är en Hemortens-klass bara när registret säger det; "C2" är ordinarie.
                Assert.Equal(cls.IsRiksOnly, reg.IsRiksClass);
            }
        }

        [Fact]
        public void Exactly_43_classes_are_new_and_the_other_18_are_ordinary_classes()
        {
            var riks = NationalClasses.Precision.Where(c => c.IsRiksOnly).ToList();
            Assert.Equal(43, riks.Count);
            Assert.Equal(18, NationalClasses.Precision.Count - riks.Count);
            Assert.Equal(43, ShootingClasses.RiksOnly.Count);
            // De återanvända är exakt de som Stefan pekade ut: Klass 2/3 i alla grupper, C Dam 2–3, C Vet Y/Ä.
            foreach (var c in NationalClasses.Precision.Where(c => !c.IsRiksOnly))
                Assert.True(c.Kind is K2 or K3 || (c.Weapon == WeaponClass.C && c.Category == NationalCategory.Open && c.IsVeteran), c.Id);
            // Klass 1 är alltid tre NYA klasser, aldrig registrets nivå 1.
            Assert.All(NationalClasses.Precision.Where(c => c.Kind is U or B or S), c => Assert.True(c.IsRiksOnly, c.Id));
        }

        [Fact]
        public void The_ordinary_lists_never_contain_a_riks_class_but_the_complete_lookups_do()
        {
            Assert.DoesNotContain(ShootingClasses.All, c => c.IsRiksClass);
            Assert.DoesNotContain(ShootingClasses.GetActive(), c => c.IsRiksClass);
            Assert.DoesNotContain(ShootingClasses.All, c => c.Id.StartsWith("RT_"));
            Assert.Equal(ShootingClasses.All.Count + 43, ShootingClasses.AllIncludingRiks.Count);
            var ids = ShootingClasses.AllIncludingRiks.Select(c => c.Id).ToList();
            var names = ShootingClasses.AllIncludingRiks.Select(c => c.Name).ToList();
            Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var c in ShootingClasses.RiksOnly)
            {
                Assert.NotNull(ShootingClasses.Resolve(c.Id));
                Assert.NotNull(ShootingClasses.Resolve(c.Name));
                Assert.Equal(c.Weapon, ShootingClasses.GetWeaponClass(c.Id));
                Assert.Equal(c.Name, ShootingClasses.ToCanonicalName(c.Id));
            }
            // No veteran class outside C and L among the ORDINARY classes, as before.
            Assert.DoesNotContain(ShootingClasses.All, c => c.IsVeteran && c.Weapon != WeaponClass.C && c.Weapon != WeaponClass.L);
        }

        [Fact]
        public void The_old_RT_ids_are_read_as_aliases_for_one_release_and_never_written()
        {
            Assert.Equal("C_Dam_1b", NationalClasses.GetById("RT_C_Dam_1b")!.Id);
            Assert.Equal("C2", NationalClasses.GetById("RT_C_2")!.Id);
            Assert.Equal("C2", ShootingClasses.ToCanonicalName("RT_C_2"));
            Assert.Equal("A_opt_VetY", NationalClasses.GetById("RT_A_Opt_VetY")!.Id);
            Assert.Null(NationalClasses.GetById("RT_X_Y"));
        }

        [Fact]
        public void A_result_row_stores_the_registry_name_and_it_finds_the_class_again()
        {
            // Resultatraden lagrar ToCanonicalName: ordinarie klass = "C2 Dam", ny klass = etiketten.
            var cDam2 = NationalClasses.Find(WeaponClass.C, NationalCategory.Dam, K2)!;
            Assert.Equal("C2 Dam", ShootingClasses.ToCanonicalName(cDam2.Id));
            Assert.Same(cDam2, NationalClasses.GetById("C2 Dam"));
            var bronze = NationalClasses.Find(WeaponClass.C, NationalCategory.Dam, B)!;
            Assert.Equal("C Dam Klass 1 Bronsmärke", ShootingClasses.ToCanonicalName(bronze.Id));
            Assert.Same(bronze, NationalClasses.GetById("C Dam Klass 1 Bronsmärke"));
        }

        [Theory]
        [InlineData(WeaponClass.C, NationalCategory.Open, NationalClassKind.Class1Bronze, "C Klass 1 Bronsmärke")]
        [InlineData(WeaponClass.C, NationalCategory.Dam, NationalClassKind.Class2, "C Dam Klass 2")]
        [InlineData(WeaponClass.C, NationalCategory.Junior, NationalClassKind.Class3, "C Junior Klass 3")]
        [InlineData(WeaponClass.A_Opt, NationalCategory.Open, NationalClassKind.VeteranOlder, "A Opt Veteran Äldre")]
        [InlineData(WeaponClass.A_M, NationalCategory.Open, NationalClassKind.Class1Silver, "AM Klass 1 Silvermärke")]
        public void Labels_are_what_a_person_reads(WeaponClass w, NationalCategory c, NationalClassKind k, string expected)
        {
            Assert.Equal(expected, NationalClasses.Find(w, c, k)!.Label);
        }

        // ---- year rules (invitation 2026) ----

        [Fact]
        public void Ages_follow_the_year_not_the_birthday()
        {
            var r = NationalRules.Y2026;
            Assert.True(r.IsJuniorAge(2006));    // turns 20 in 2026
            Assert.False(r.IsJuniorAge(2005));   // turns 21
            Assert.True(r.IsVeteranYoungerAge(1966));
            Assert.False(r.IsVeteranYoungerAge(1967));
            Assert.True(r.IsVeteranOlderAge(1956));
            Assert.False(r.IsVeteranOlderAge(1957));
        }

        [Fact]
        public void Support_hand_is_born_1956_or_earlier_in_2026_and_moves_with_the_year()
        {
            var a = NationalClasses.Find(WeaponClass.A, NationalCategory.Open, K2)!;
            Assert.True(NationalRules.Y2026.MaySupportHand(a, 1956));
            Assert.False(NationalRules.Y2026.MaySupportHand(a, 1957));
            // ⚠️ not a hardcoded 1956: in 2027 the line is 1957.
            Assert.True(NationalRules.Y2027.MaySupportHand(a, 1957));
            Assert.False(NationalRules.Y2027.MaySupportHand(a, 1958));
        }

        [Fact]
        public void Support_hand_in_C_only_for_Veteran_Aldre()
        {
            var c2 = NationalClasses.Find(WeaponClass.C, NationalCategory.Open, K2)!;
            var cVetA = NationalClasses.Find(WeaponClass.C, NationalCategory.Open, VA)!;
            var cDamVetA = NationalClasses.Find(WeaponClass.C, NationalCategory.Dam, VA)!;
            Assert.False(NationalRules.Y2026.MaySupportHand(c2, 1950));
            Assert.True(NationalRules.Y2026.MaySupportHand(cVetA, 1950));
            Assert.True(NationalRules.Y2026.MaySupportHand(cDamVetA, 1950));
        }

        [Fact]
        public void A_season_without_rules_returns_null_instead_of_guessing()
        {
            Assert.NotNull(NationalRules.For(2026));
            Assert.NotNull(NationalRules.For(2027));
            Assert.Null(NationalRules.For(2028));
            Assert.Equal(300, NationalRules.Y2026.MaxPoints);
        }
    }
}
