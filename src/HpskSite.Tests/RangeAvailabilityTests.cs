using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>"Vall A: upptagen 18–20 · Vall B: ledig" — vallarnas läge vid en tid (Michael 2026-12-14: en ren kalender per vall).</summary>
    public class RangeAvailabilityTests
    {
        private static readonly (int, string)[] Sections = { (1, "Vall A"), (2, "Vall B"), (3, "Vall C") };

        private static RangeCalendarItem Item(int? section, string? start, string? end, string kind = RangeCalendarKind.Training, bool cancelled = false)
            => new() { Kind = kind, SectionId = section, Start = start, End = end, OwnerName = "Luleå PK", IsCancelled = cancelled, Date = "2026-12-20" };

        private static string Status(List<SectionAvailability> r, int id) => r.Single(a => a.SectionId == id).Status;

        [Fact]
        public void En_post_pa_vall_A_upptar_bara_vall_A()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(1, "18:00", "20:00") }, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Busy, Status(r, 1));
            Assert.Equal(SectionAvailability.Free, Status(r, 2));
            Assert.Equal(SectionAvailability.Free, Status(r, 3));
            Assert.Equal("18:00–20:00 (Luleå PK)", r.Single(a => a.SectionId == 1).By);
        }

        // ── Flera vallar per träning/händelse (V4, 2026-12-14): en post per vall ────────────────────────
        [Theory]
        [InlineData(new[] { 1, 2 }, 1, true)]   // en av mina vallar är den andras
        [InlineData(new[] { 1, 2 }, 3, false)]  // ingen av mina vallar
        [InlineData(new[] { 1, 2 }, null, true)] // den andra upptar hela skjutbanan
        public void SectionsCollideAny_krockar_nar_nagon_av_vallarna_krockar(int[] mine, int? other, bool expected)
            => Assert.Equal(expected, RangeCalendarRules.SectionsCollideAny(mine, other));

        [Fact]
        public void SectionsCollideAny_utan_vallar_ar_hela_skjutbanan_och_krockar_med_allt()
        {
            Assert.True(RangeCalendarRules.SectionsCollideAny(Array.Empty<int>(), 3));
            Assert.True(RangeCalendarRules.SectionsCollideAny(Array.Empty<int>(), null));
        }

        [Fact]
        public void En_traning_pa_tva_vallar_upptar_bada_men_inte_den_tredje()
        {
            // Kalendern ger en post per vall — tillgängligheten ska se båda upptagna och den tredje ledig.
            var items = new[] { Item(1, "18:00", "20:00"), Item(2, "18:00", "20:00") };
            var r = RangeCalendarRules.Availability(Sections, items, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Busy, Status(r, 1));
            Assert.Equal(SectionAvailability.Busy, Status(r, 2));
            Assert.Equal(SectionAvailability.Free, Status(r, 3));
        }

        [Fact]
        public void Incheckningen_ser_en_aktivitet_pa_flera_vallar_som_EN()
        {
            var now = new DateTime(2026, 12, 20, 18, 30, 0);
            var a = Item(1, "18:00", "20:00"); a.SourceId = 7; a.Date = "2026-12-20";
            var b = Item(2, "18:00", "20:00"); b.SourceId = 7; b.Date = "2026-12-20";
            Assert.Single(RangeCalendarRules.OngoingForCheckIn(new[] { a, b }, now));
        }

        [Fact]
        public void En_post_utan_vall_upptar_alla_vallar()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(null, "18:00", "20:00") }, "19:00", "21:00");
            Assert.All(r, a => Assert.Equal(SectionAvailability.Busy, a.Status));
        }

        [Fact]
        public void Kant_i_kant_ar_ingen_krock()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(1, "18:00", "20:00") }, "20:00", "22:00");
            Assert.Equal(SectionAvailability.Free, Status(r, 1));
        }

        [Fact]
        public void Saknas_klockslag_ar_det_oviss_aldrig_upptaget()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(2, null, null) }, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Maybe, Status(r, 2));
            Assert.Equal(SectionAvailability.Free, Status(r, 1));
        }

        [Fact]
        public void En_tavling_utan_klockslag_upptar_hela_dagen()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(2, null, null, RangeCalendarKind.Competition) }, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Busy, Status(r, 2));
        }

        [Fact]
        public void Installda_poster_raknas_inte()
        {
            var r = RangeCalendarRules.Availability(Sections, new[] { Item(1, "18:00", "20:00", cancelled: true) }, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Free, Status(r, 1));
        }

        [Fact]
        public void Upptaget_gar_fore_oviss()
        {
            var r = RangeCalendarRules.Availability(Sections,
                new[] { Item(1, null, null), Item(1, "18:00", "20:00") }, "19:00", "21:00");
            Assert.Equal(SectionAvailability.Busy, Status(r, 1));
        }
    }
}
