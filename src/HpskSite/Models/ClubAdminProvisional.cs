using NPoco;

namespace HpskSite.Models
{
    /// <summary>Läget för en tillfällig klubbadmin. Lagrade strängar (CHECK-regeln i databasen) — byt aldrig en befintlig.</summary>
    public static class ClubAdminProvisionalStatus
    {
        public const string Open = "Open";
        /// <summary>Personen tryckte "Jag fortsätter som admin" — rollen är bestående.</summary>
        public const string Confirmed = "Confirmed";
        /// <summary>Fristen löpte ut obekräftad och rollen togs bort (klubben hade en annan admin).</summary>
        public const string Expired = "Expired";
        /// <summary>Rollen försvann på annat sätt (en admin tog bort den) innan fristen.</summary>
        public const string Cancelled = "Cancelled";
    }

    /// <summary>
    /// En tillfällig klubbadmin: sajtadmin gjorde klubbens första medlem till admin, och rollen gäller i 30 dagar tills personen själv bekräftar.
    /// Raden bär ingen rättighet — rätten är <c>ClubAdmin_{ClubId}</c>-gruppen. <c>MemberId</c> hör i <c>MemberDataPurgeService.SubjectTables</c>.
    /// Tiderna är svensk tid.
    /// </summary>
    [TableName("ClubAdminProvisional")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ClubAdminProvisional
    {
        public int Id { get; set; }
        public int ClubId { get; set; }
        public int MemberId { get; set; }
        public string Status { get; set; } = ClubAdminProvisionalStatus.Open;
        public DateTime GrantedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? ReminderSentAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }
}
