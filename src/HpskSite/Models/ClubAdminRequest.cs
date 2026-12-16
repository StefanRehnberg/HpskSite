using NPoco;

namespace HpskSite.Models
{
    /// <summary>Läget för en förfrågan om klubbadmin. Lagrade strängar (CHECK-regeln i databasen) — byt aldrig en befintlig.</summary>
    public static class ClubAdminRequestStatus
    {
        public const string Open = "Open";
        public const string Approved = "Approved";
        public const string Rejected = "Rejected";
        public const string Withdrawn = "Withdrawn";
    }

    /// <summary>
    /// En medlems förfrågan om att bli klubbadmin, ställd när klubben inte har någon aktiv admin att fråga.
    /// Rätten ges först när någon godkänt (<c>ClubAdmin_{ClubId}</c>) — raden bär ingen rättighet.
    /// <c>MemberId</c> hör i <c>MemberDataPurgeService.SubjectTables</c>, <c>DecidedByMemberId</c> i <c>AssignmentColumns</c>.
    /// Tiderna är svensk tid.
    /// </summary>
    [TableName("ClubAdminRequest")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ClubAdminRequest
    {
        public int Id { get; set; }
        public int ClubId { get; set; }
        public int MemberId { get; set; }
        public string? Message { get; set; }
        public string Status { get; set; } = ClubAdminRequestStatus.Open;
        public DateTime CreatedAt { get; set; }
        public DateTime? DecidedAt { get; set; }
        public int? DecidedByMemberId { get; set; }
        public string? DecidedByName { get; set; }
        public string? DecisionNote { get; set; }
    }
}
