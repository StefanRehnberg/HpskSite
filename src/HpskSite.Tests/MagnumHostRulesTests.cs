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
            var starts = NationalStartProjection.Project(new[] { "M1", "M3", "M1", "A1" }, "Magnumprecision");
            Assert.Equal(new[] { "M1", "M3" }, starts.Select(s => s.StartSlot).ToArray());
            Assert.All(starts, s => Assert.Equal("M", s.WeaponGroup));
            Assert.Equal(starts.Select(s => s.StartSlot), starts.Select(s => s.ClassKey));
        }

        [Theory]
        [InlineData("M1", 280)] [InlineData("M4", 285)] [InlineData("M5", 290)] [InlineData("M9", 280)]
        public void Mirror_limit_per_M_class_comes_from_one_table(string cls, int limit)
        {
            Assert.Equal(limit, NationalMirrorLimits.ForClassId(2027, cls, "Magnumprecision"));
            Assert.True(NationalMirrorLimits.MustSendClassId(2027, cls, limit, "Magnumprecision"));       // minst gränsen
            Assert.False(NationalMirrorLimits.MustSendClassId(2027, cls, limit - 1, "Magnumprecision"));
        }

        [Fact]
        public void Mirror_limit_for_other_classes_and_years_is_unchanged()
        {
            Assert.Equal(NationalMirrorLimits.For(2026, NationalClasses.GetById("C2")!), NationalMirrorLimits.ForClassId(2026, "C2", "Precision"));
            Assert.Null(NationalMirrorLimits.ForClassId(2031, "M1", "Magnumprecision"));   // året saknar regler
            Assert.Null(NationalMirrorLimits.ForClassId(2027, null, "Magnumprecision"));
            Assert.Equal(9, NationalMirrorLimits.MagnumTable(2027).Count);
            Assert.Empty(NationalMirrorLimits.MagnumTable(2031));
        }

        [Fact]
        public void Team_competitions_follow_the_discipline()
        {
            Assert.Equal(new[] { "A", "B", "C", "CDam" }, NationalTeamRules.KindsFor("Precision").Select(k => k.Key).ToArray());
            Assert.Equal(Enumerable.Range(1, 9).Select(i => "M" + i), NationalTeamRules.KindsFor("Magnumprecision").Select(k => k.Key));
            Assert.Equal("Lag M3", NationalTeamRules.Kind("Magnumprecision", "m3")!.Label);   // nyckeln slås upp i alla grenar, utan skiftläge
            Assert.Equal("Lag A", NationalTeamRules.Kind("Precision", "A")!.Label);
        }

        [Fact]
        public void Magnum_team_needs_a_start_in_that_M_class_not_just_any_M_class()
        {
            var m3 = NationalTeamRules.Kind("Magnumprecision", "M3")!;
            Assert.Equal("M3", m3.StartSlot);
            Assert.Equal("M", m3.WeaponGroup);
            Assert.Equal("A", NationalTeamRules.Kind("Precision", "A")!.StartSlot);   // Precision: startplatsen är vapengruppen

            var ok = new Dictionary<int, NationalTeamRules.Candidate> { [1] = new(1, true, true, null) };
            Assert.Null(NationalTeamRules.Validate(m3, new[] { 1 }, new HashSet<int>(), ok));
            var noStart = new Dictionary<int, NationalTeamRules.Candidate> { [1] = new(1, true, false, null) };
            Assert.Contains("M3", NationalTeamRules.Validate(m3, new[] { 1 }, new HashSet<int>(), noStart));
        }

        [Fact]
        public void Team_result_slot_is_the_weapon_group_for_precision_and_the_class_for_magnum()
        {
            Assert.Equal("M4", NationalTeamResultRows.SlotOf("M4"));
            Assert.Equal("C", NationalTeamResultRows.SlotOf("C2"));
            Assert.Equal("", NationalTeamResultRows.SlotOf("okänd"));
            Assert.Equal("", NationalTeamResultRows.SlotOf(null));
        }

        [Fact]
        public void Precision_start_slot_is_still_the_weapon_group()
        {
            var starts = NationalStartProjection.Project(new[] { "C2", "A2" }, "Precision");
            Assert.All(starts, s => Assert.Equal(s.WeaponGroup, s.StartSlot));
            Assert.Equal(2, starts.Count);
        }
    }
}
