using NPoco;

namespace HpskSite.Models
{
    /// <summary>
    /// En krets godkännande av Personuppgiftsbiträdesavtalet (samma avtal och version som klubbarna).
    /// <c>RegionId</c> är kretsnodens id — aldrig ett klubb-id (id-lagen), därför en egen tabell.
    /// </summary>
    [TableName("RegionDpaAcceptance")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class RegionDpaAcceptance
    {
        public int Id { get; set; }
        public int RegionId { get; set; }
        public string DpaVersion { get; set; } = "";
        public int AcceptedByMemberId { get; set; }
        public string? AcceptedByName { get; set; }
        public DateTime AcceptedDate { get; set; } = DateTime.Now;
        public string? IpAddress { get; set; }
    }
}
