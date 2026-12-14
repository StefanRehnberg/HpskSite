using NPoco;

namespace HpskSite.Services
{
    /// <summary>
    /// Vilka vallar en träning eller händelse upptar (<c>dbo.RangeBookingSection</c>, 2026-12-14). EN läs- och skrivväg.
    ///
    /// <para>En rad per (bokning, vall); sorten följer id:t (<see cref="HpskSite.Models.RangeCalendarKind.Training"/> /
    /// <see cref="HpskSite.Models.RangeCalendarKind.Event"/>, id-lagen). <b>Ingen rad = hela skjutbanan</b>, som en post utan vall alltid varit.
    /// Tävlingen har sin egen lista (<c>Competition.RangeSectionIds</c>) och går inte hit.</para>
    ///
    /// <para>⚠️ <c>ClubTraining.RangeSectionId</c> och <c>ClubEventRange.RangeSectionId</c> finns kvar i databasen men läses och skrivs inte längre.
    /// Funktionerna tar en <see cref="IDatabase"/> så att de går att köra i anroparens transaktion.</para>
    /// </summary>
    public static class RangeBookingSections
    {
        /// <summary>Vallarna för flera bokningar av samma sort — EN fråga (i bitar). Bokningar utan vall saknas i svaret.</summary>
        public static Dictionary<int, List<int>> Load(IDatabase db, string kind, IEnumerable<int> bookingIds)
        {
            var result = new Dictionary<int, List<int>>();
            foreach (var chunk in bookingIds.Where(i => i > 0).Distinct().Chunk(1000)) // IN (@0) tar slut kring 2100 parametrar
                foreach (var r in db.Fetch<Row>("SELECT BookingId, RangeSectionId FROM dbo.RangeBookingSection WHERE BookingKind = @0 AND BookingId IN (@1) ORDER BY RangeSectionId", kind, chunk))
                {
                    if (!result.TryGetValue(r.BookingId, out var list)) result[r.BookingId] = list = new List<int>();
                    list.Add(r.RangeSectionId);
                }
            return result;
        }

        /// <summary>Ersätter bokningens vallar. Tom lista = hela skjutbanan. Anroparen har prövat att vallarna hör till bokningens skjutbana.</summary>
        public static void Replace(IDatabase db, string kind, int bookingId, IEnumerable<int> sectionIds)
        {
            if (bookingId <= 0) return;
            db.Execute("DELETE FROM dbo.RangeBookingSection WHERE BookingKind = @0 AND BookingId = @1", kind, bookingId);
            foreach (var s in sectionIds.Where(i => i > 0).Distinct())
                db.Execute("INSERT INTO dbo.RangeBookingSection (BookingKind, BookingId, RangeSectionId) VALUES (@0, @1, @2)", kind, bookingId, s);
        }

        /// <summary>En kopia (kopiera träning/händelse, "alla kommande") får samma vallar som förlagan.</summary>
        public static void Copy(IDatabase db, string kind, int fromId, int toId)
        {
            if (fromId <= 0 || toId <= 0) return;
            db.Execute("DELETE FROM dbo.RangeBookingSection WHERE BookingKind = @0 AND BookingId = @1", kind, toId);
            db.Execute(@"INSERT INTO dbo.RangeBookingSection (BookingKind, BookingId, RangeSectionId)
SELECT BookingKind, @2, RangeSectionId FROM dbo.RangeBookingSection WHERE BookingKind = @0 AND BookingId = @1", kind, fromId, toId);
        }

        /// <summary>En borttagen träning eller händelse ska inte lämna rader efter sig.</summary>
        public static void Delete(IDatabase db, string kind, int bookingId)
        {
            if (bookingId <= 0) return;
            db.Execute("DELETE FROM dbo.RangeBookingSection WHERE BookingKind = @0 AND BookingId = @1", kind, bookingId);
        }

        private sealed class Row { public int BookingId { get; set; } public int RangeSectionId { get; set; } }
    }
}
