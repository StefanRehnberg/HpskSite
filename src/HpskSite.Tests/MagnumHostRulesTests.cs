using HpskSite.Models;
using HpskSite.Models.Competitions;
using HpskSite.Services.Competitions;
using HpskSite.Services.Registrations;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens Magnumprecision: M1–M9 är nio starter, en skytt kan stå i alla. Vanliga Magnum-tävlingar och Precision rörs inte.</summary>
    public class MagnumHostRulesTests
    {
        private static CompetitionInfo MagnumHost() => new() { NationalSeasonId = 1, NationalOccasionNo = 1, CompetitionType = "MagnumPrecision" };

        [Fact]
        public void Magnum_host_is_recognised_only_with_national_season_and_exact_type_id()
        {
            Assert.True(NationalDisciplines.IsMagnumHost(1, "MagnumPrecision"));
            Assert.False(NationalDisciplines.IsMagnumHost(0, "MagnumPrecision"));   // vanlig Magnum-tävling
            Assert.False(NationalDisciplines.IsMagnumHost(1, "Precision"));
            Assert.False(NationalDisciplines.IsMagnumHost(1, "magnumprecision"));   // läsarna jämför exakt skiftläge
            Assert.False(NationalDisciplines.IsMagnumHost(1, null));
        }

        [Fact]
        public void Class_rule_allows_all_nine_M_classes_on_a_magnum_host_but_not_elsewhere()
        {
            var nine = new[] { "M1", "M2", "M3", "M4", "M5", "M6", "M7", "M8", "M9" };
            Assert.Null(ClassRegistrationRule.Conflict(nine, allowDualC: false, allowAllMagnum: true));
            Assert.NotNull(ClassRegistrationRule.Conflict(new[] { "M1", "M3" }, allowDualC: false));   // vanlig tävling: en klass per vapengrupp
            Assert.NotNull(ClassRegistrationRule.Conflict(new[] { "M1", "M1" }, allowDualC: false, allowAllMagnum: true));   // samma start två gånger är fortfarande fel
        }

        [Fact]
        public void Class_rule_flag_does_not_loosen_other_weapon_groups()
        {
            Assert.NotNull(ClassRegistrationRule.Conflict(new[] { "A1", "A2" }, allowDualC: false, allowAllMagnum: true));
        }

        [Fact]
        public void Menu_accepts_any_subset_of_M1_to_M9_on_a_magnum_host()
        {
            Assert.Null(CompetitionClassMenu.Refusal(MagnumHost(), new[] { "M1", "M3", "M9" }));
            Assert.NotNull(CompetitionClassMenu.Refusal(MagnumHost(), new[] { "M2", "M2" }));
            Assert.NotNull(CompetitionClassMenu.Refusal(MagnumHost(), new[] { "M2", "A1" }));   // en A-klass hör inte hemma i Magnum
            Assert.NotNull(CompetitionClassMenu.Refusal(MagnumHost(), new[] { "C2" }));
        }

        [Fact]
        public void Magnum_start_slot_is_the_class_so_one_shooter_gets_one_start_per_M_class()
        {
            var starts = NationalStartProjection.Project(new[] { "M1", "M3", "M1", "A1" }, magnum: true);
            Assert.Equal(new[] { "M1", "M3" }, starts.Select(s => s.StartSlot).ToArray());
            Assert.All(starts, s => Assert.Equal("M", s.WeaponGroup));
            Assert.Equal(starts.Select(s => s.StartSlot), starts.Select(s => s.ClassKey));
        }

        [Fact]
        public void Precision_start_slot_is_still_the_weapon_group()
        {
            var starts = NationalStartProjection.Project(new[] { "C2", "A2" }, magnum: false);
            Assert.All(starts, s => Assert.Equal(s.WeaponGroup, s.StartSlot));
            Assert.Equal(2, starts.Count);
        }
    }
}
