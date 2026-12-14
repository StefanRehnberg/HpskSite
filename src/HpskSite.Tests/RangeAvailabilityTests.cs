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
