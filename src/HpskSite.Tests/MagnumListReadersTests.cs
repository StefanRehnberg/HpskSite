using HpskSite.Models;
using HpskSite.Services.Competitions;
using HpskSite.Services.Competitions.Export;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens Magnum: listan, kontrollantens kort och exporten läser M1–M9 (egen resultattabell), inte bara Precisions klasser.</summary>
    public class MagnumListReadersTests
    {
        [Fact]
        public void ClassIdOf_knows_magnum_and_precision_classes_and_nothing_else()
        {
            Assert.Equal("M3", NationalResultTables.ClassIdOf("M3"));
            Assert.Equal("M9", NationalResultTables.ClassIdOf(" m9 "));
            var precision = NationalClasses.Precision[0];
            Assert.Equal(precision.Id, NationalResultTables.ClassIdOf(precision.Id));
            Assert.Null(NationalResultTables.ClassIdOf("M10"));
            Assert.Null(NationalResultTables.ClassIdOf(""));
        }

        [Fact]
        public void Both_entry_tables_are_read_by_the_shared_source()
        {
            Assert.Contains("dbo.PrecisionResultEntry", NationalResultTables.AllEntries);
            Assert.Contains("dbo.MagnumPrecisionResultEntry", NationalResultTables.AllEntries);
        }

        [Fact]
        public void A_magnum_start_is_locked_only_for_its_own_class()
        {
            Assert.True(NationalEntryRows.LockedFor("M1", new[] { "M1" }));
            Assert.False(NationalEntryRows.LockedFor("M1", new[] { "M3" }));
            Assert.True(NationalEntryRows.LockedFor("M1", new[] { "ett okant namn" }));   // okänt låser grovt, som förut
        }

        [Fact]
        public void Export_labels_magnum_rows_and_orders_them_after_precision()
        {
            var p = NationalClasses.Precision[0];
            var rows = new[]
            {
                new NationalListRow(2, "M3", 10, 285, 4, 0, new[] { 95, 95, 95 }, 1),
                new NationalListRow(1, p.Id, 10, 250, 1, 0, new[] { 50 }, 1)
            };
            var model = ResultExportBuilder.Build(1, "Hemortens", 2027, "Magnumprecision", DateTime.Now, rows,
                new Dictionary<int, string> { [1] = "A", [2] = "B" }, new Dictionary<int, string>(), _ => "");
            Assert.Equal(new[] { p.Id, "M3" }, model.Shooters.Select(s => s.ClassId).ToArray());
            Assert.Equal(ShootingClasses.WeaponGroupLabel(WeaponClass.M), model.Shooters[1].WeaponGroup);
            Assert.NotEqual("", model.Shooters[1].ClassLabel);
        }
    }
}
