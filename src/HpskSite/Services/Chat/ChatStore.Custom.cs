using NPoco;

namespace HpskSite.Services.Chat
{
    [TableName("ClubChannelMember")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatMemberRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int MemberId { get; set; }
        public string State { get; set; } = "Invited";
        public int? InvitedByMemberId { get; set; }
        public DateTime InvitedDate { get; set; }
        public DateTime? JoinedDate { get; set; }
        public DateTime? EndedDate { get; set; }
        public int? EndedByMemberId { get; set; }
        public string? EndedReason { get; set; }
    }

    /// <summary>
    /// Egna kanaler (klubbchatten 1b-1): skapa, bjuda in, svara, lämna, ta bort, stänga, ta över. Inga regler här — de ligger i
    /// <see cref="ChatCustomChannelRules"/> och <see cref="ChatChannelRules"/>; anroparen prövar dem per anrop FÖRE varje metod. Varje tillståndsbyte är
    /// EN villkorad sats (radantal kontrolleras) så att två samtidiga anrop aldrig båda lyckas: svaret på en inbjudan, utträdet och borttagningen
    /// prövar själva raden de ändrar. ⚠️ Inget @@ROWCOUNT i NPoco-satser (läses som en parameter).
    /// </summary>
    public partial class ChatStore
    {
        // ── Klubbens inställningar för egna kanaler ──

        public sealed class ChatClubSettings
        {
            public string WhoCanCreate { get; set; } = "Board";
            public int RetentionMonths { get; set; } = 12;
        }

        /// <summary>Klubbens val (förval: bara styrelsen skapar, 12 månader). Saknas raden gäller förvalen.</summary>
        public ChatClubSettings GetClubSettings(int clubId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatClubSettings>("SELECT WhoCanCreate, RetentionMonths FROM ClubChatSetting WHERE ClubId = @0", clubId) ?? new ChatClubSettings();
        }

        public void SetWhoCanCreate(int clubId, ChatWhoCanCreate who)
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatSetting WITH (UPDLOCK, HOLDLOCK) WHERE ClubId = @0)
    UPDATE ClubChatSetting SET WhoCanCreate = @1, UpdatedDate = SYSDATETIME() WHERE ClubId = @0;
ELSE
    INSERT INTO ClubChatSetting (ClubId, WhoCanCreate) VALUES (@0, @1);
COMMIT TRANSACTION;", clubId, who == ChatWhoCanCreate.Members ? "Members" : "Board");
        }

        // ── Skapa ──

        public enum CreateOutcome { Created, NameTaken, ClubFull }

        /// <summary>Klubbens öppna egna kanaler.</summary>
        public int OpenCustomCount(int clubId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChannel WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = N'Custom' AND ClosedDate IS NULL", clubId);
        }

        /// <summary>Egna kanaler medlemmen skapat i klubben de senaste 24 timmarna (underlag för "3 nya per dygn", härlett ur kanalerna, ingen räknare).</summary>
        public int CustomCreatedByMemberLast24h(int clubId, int memberId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM ClubChannel WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = N'Custom' AND CreatedByMemberId = @1 AND CreatedDate > DATEADD(HOUR, -24, SYSDATETIME())",
                clubId, memberId);
        }

        /// <summary>
        /// Skapar kanalen, ansvarsraden (skaparen, med ansvarsförbindelsen godkänd) och skaparens medlemsrad i EN transaktion. Klubbtaket prövas i satsen under lås
        /// (en kapplöpning kan inte ge 26). Samma namn bland klubbens öppna egna kanaler stoppas av det unika indexet.
        /// </summary>
        public (CreateOutcome Outcome, int ChannelId) CreateCustomChannel(int clubId, string name, string? description, int creatorId, string creatorName)
        {
            using var db = _open();
            try
            {
                var id = db.ExecuteScalar<int>(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
DECLARE @@open INT = (SELECT COUNT(*) FROM ClubChannel WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = N'Custom' AND ClosedDate IS NULL);
IF @@open >= @1 BEGIN ROLLBACK TRANSACTION; SELECT -1; RETURN; END
INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name, Description, CreatedByMemberId) VALUES (N'Club', @0, N'Custom', @2, @3, @4);
DECLARE @@id INT = CAST(SCOPE_IDENTITY() AS INT);
INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, AcceptedByMemberId, AcceptedByName, TextVersion) VALUES (@@id, N'Member', @4, @4, @5, @6);
INSERT INTO ClubChannelMember (ChannelId, MemberId, State, InvitedByMemberId, JoinedDate) VALUES (@@id, @4, N'Active', @4, SYSDATETIME());
COMMIT TRANSACTION;
SELECT @@id;", clubId, ChatCustomChannelRules.MaxOpenChannelsPerClub, name, description, creatorId, creatorName, TextVersion);
                return id < 0 ? (CreateOutcome.ClubFull, 0) : (CreateOutcome.Created, id);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
            {
                return (CreateOutcome.NameTaken, 0);
            }
        }

        // ── Kretsens egna kanaler (kretschatten K1a): samma form som klubbens, ägaren är kretsen och medlemsomfånget Region ──

        /// <summary>Kretsens öppna egna kanaler.</summary>
        public int OpenCustomCountRegion(int regionId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChannel WHERE OwnerType = N'Region' AND OwnerId = @0 AND Kind = N'Custom' AND ClosedDate IS NULL", regionId);
        }

        /// <summary>Skapar kretsens egna kanal, ansvarsraden och skaparens medlemsrad i EN transaktion. Taket prövas under lås, som för klubben.</summary>
        public (CreateOutcome Outcome, int ChannelId) CreateCustomChannelRegion(int regionId, string name, string? description, int creatorId, string creatorName)
        {
            using var db = _open();
            try
            {
                var id = db.ExecuteScalar<int>(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
DECLARE @@open INT = (SELECT COUNT(*) FROM ClubChannel WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Region' AND OwnerId = @0 AND Kind = N'Custom' AND ClosedDate IS NULL);
IF @@open >= @1 BEGIN ROLLBACK TRANSACTION; SELECT -1; RETURN; END
INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name, Description, CreatedByMemberId, MemberScope) VALUES (N'Region', @0, N'Custom', @2, @3, @4, N'Region');
DECLARE @@id INT = CAST(SCOPE_IDENTITY() AS INT);
INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, AcceptedByMemberId, AcceptedByName, TextVersion) VALUES (@@id, N'Member', @4, @4, @5, @6);
INSERT INTO ClubChannelMember (ChannelId, MemberId, State, InvitedByMemberId, JoinedDate) VALUES (@@id, @4, N'Active', @4, SYSDATETIME());
COMMIT TRANSACTION;
SELECT @@id;", regionId, ChatCustomChannelRules.MaxOpenChannelsPerClub, name, description, creatorId, creatorName, TextVersion);
                return id < 0 ? (CreateOutcome.ClubFull, 0) : (CreateOutcome.Created, id);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
            {
                return (CreateOutcome.NameTaken, 0);
            }
        }

        /// <summary>Samma lista som <see cref="ChannelMembers"/> men medlemskapet räknas i NÅGON av kretsens klubbar (samma uppslag som <see cref="RegionChannelViewSql"/>).</summary>
        public List<ChatMemberListRow> ChannelMembersRegion(int channelId, int regionId)
        {
            using var db = _open();
            return db.Fetch<ChatMemberListRow>(@"
SELECT m.MemberId, m.State, MIN(m.JoinedDate) AS JoinedDate, MIN(m.InvitedDate) AS InvitedDate,
       MAX(CASE WHEN r.Id IS NULL THEN 0 ELSE 1 END) AS IsResponsible
  FROM ClubChannelMember m
  LEFT JOIN ClubChannelResponsibility r ON r.ChannelId = m.ChannelId AND r.EndedDate IS NULL AND r.ResponsibleKind = N'Member' AND r.ResponsibleMemberId = m.MemberId
 WHERE m.ChannelId = @0 AND m.State IN (N'Active', N'Invited')
   AND EXISTS (SELECT 1 FROM ClubMembership cm
                WHERE cm.MemberId = m.MemberId AND ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
                  AND EXISTS (SELECT 1 FROM umbracoNode club JOIN umbracoNode hub ON hub.id = club.parentID WHERE club.id = cm.ClubId AND club.trashed = 0 AND hub.parentID = @1))
 GROUP BY m.MemberId, m.State
 ORDER BY MAX(CASE WHEN r.Id IS NULL THEN 0 ELSE 1 END) DESC, CASE m.State WHEN N'Active' THEN 0 ELSE 1 END, ISNULL(MIN(m.JoinedDate), MIN(m.InvitedDate)), m.MemberId", channelId, regionId);
        }

        // ── Medlemsrader ──

        public ChatMemberRow? GetMember(int channelId, int memberId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatMemberRow>("SELECT * FROM ClubChannelMember WHERE ChannelId = @0 AND MemberId = @1", channelId, memberId);
        }

        /// <summary>Aktiva + inbjudna i kanalen (underlag för medlemstaket).</summary>
        public int CountActiveAndInvited(int channelId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChannelMember WHERE ChannelId = @0 AND State IN (N'Active', N'Invited')", channelId);
        }

        /// <summary>
        /// Skickar (eller skickar om) en inbjudan. Beslutet har anroparen tagit med <see cref="ChatCustomChannelRules.DecideInvite"/>; satsen prövar OM raden fortfarande har det
        /// tillstånd beslutet byggde på (annars har någon annan hunnit före), och att kanalen är öppen. En ny inbjudan skriver om raden: historiken börjar den dag
        /// hen går med, aldrig tidigare. Returnerar false när satsen inte ändrade något.
        /// </summary>
        public bool SendInvite(int channelId, int targetMemberId, int byMemberId, ChatInviteDecision decision)
        {
            using var db = _open();
            if (decision == ChatInviteDecision.Invite)
            {
                try
                {
                    return db.Execute(@"
INSERT INTO ClubChannelMember (ChannelId, MemberId, State, InvitedByMemberId)
SELECT @0, @1, N'Invited', @2 WHERE EXISTS (SELECT 1 FROM ClubChannel WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL);", channelId, targetMemberId, byMemberId) > 0;
                }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627) { return false; }
            }
            if (decision != ChatInviteDecision.ReInvite) return false;
            return db.Execute(@"
UPDATE ClubChannelMember SET State = N'Invited', InvitedByMemberId = @2, InvitedDate = SYSDATETIME(), JoinedDate = NULL, EndedDate = NULL, EndedByMemberId = NULL, EndedReason = NULL
 WHERE ChannelId = @0 AND MemberId = @1 AND State IN (N'Declined', N'Removed')
   AND EXISTS (SELECT 1 FROM ClubChannel WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL);", channelId, targetMemberId, byMemberId) > 0;
        }

        /// <summary>Den inbjudna går med: historiken börjar nu. Bara en inbjudan i en öppen kanal.</summary>
        public bool AcceptInvite(int channelId, int memberId)
        {
            using var db = _open();
            return db.Execute(@"
UPDATE ClubChannelMember SET State = N'Active', JoinedDate = SYSDATETIME(), EndedDate = NULL, EndedByMemberId = NULL, EndedReason = NULL
 WHERE ChannelId = @0 AND MemberId = @1 AND State = N'Invited'
   AND EXISTS (SELECT 1 FROM ClubChannel WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL);", channelId, memberId) > 0;
        }

        /// <summary>Den inbjudna avböjer. Kan inte bjudas in igen på 30 dagar (regeln prövas vid nästa inbjudan mot <c>EndedDate</c>).</summary>
        public bool DeclineInvite(int channelId, int memberId)
        {
            using var db = _open();
            return db.Execute(@"
UPDATE ClubChannelMember SET State = N'Declined', EndedDate = SYSDATETIME(), EndedByMemberId = @1, EndedReason = N'Declined'
 WHERE ChannelId = @0 AND MemberId = @1 AND State = N'Invited';", channelId, memberId) > 0;
        }

        /// <summary>
        /// En aktiv medlem lämnar. Den som är ansvarig kan inte lämna (satsen vägrar, samma regel som <see cref="ChatCustomChannelRules.CanLeave"/> men prövad i raden):
        /// kanalen får aldrig stå utan någon som kan agera.
        /// </summary>
        public bool Leave(int channelId, int memberId)
        {
            using var db = _open();
            return db.Execute(@"
UPDATE ClubChannelMember SET State = N'Removed', EndedDate = SYSDATETIME(), EndedByMemberId = @1, EndedReason = N'Left'
 WHERE ChannelId = @0 AND MemberId = @1 AND State = N'Active'
   AND NOT EXISTS (SELECT 1 FROM ClubChannelResponsibility WHERE ChannelId = @0 AND EndedDate IS NULL AND ResponsibleKind = N'Member' AND ResponsibleMemberId = @1);", channelId, memberId) > 0;
        }

        /// <summary>Ansvarig tar bort en medlem eller drar tillbaka en inbjudan. Aldrig den som är ansvarig.</summary>
        public bool RemoveMember(int channelId, int targetMemberId, int byMemberId)
        {
            using var db = _open();
            return db.Execute(@"
UPDATE ClubChannelMember SET State = N'Removed', EndedDate = SYSDATETIME(), EndedByMemberId = @2, EndedReason = N'Removed'
 WHERE ChannelId = @0 AND MemberId = @1 AND State IN (N'Active', N'Invited')
   AND NOT EXISTS (SELECT 1 FROM ClubChannelResponsibility WHERE ChannelId = @0 AND EndedDate IS NULL AND ResponsibleKind = N'Member' AND ResponsibleMemberId = @1);",
                channelId, targetMemberId, byMemberId) > 0;
        }

        /// <summary>
        /// Medlemmar som inte längre är aktiva i klubben (Utträdd/Avliden, eller ingen medlemsrad) lämnar alla egna kanaler: raden blir <c>Removed</c> med
        /// <c>LeftClub</c>, och en ansvarsrad de bar avslutas (<c>Left</c>). Återinträde kräver därmed en NY inbjudan och historiken börjar om. Körs av chattens
        /// bakgrundsvarv — aldrig från medlemssparningens notis (egen anslutning i någon annans scope låser). Returnerar antal rader.
        /// </summary>
        public int RemoveFormerMembers()
        {
            using var db = _open();
            var n = db.Execute(@"
UPDATE m SET State = N'Removed', EndedDate = SYSDATETIME(), EndedReason = N'LeftClub'
  FROM ClubChannelMember m
  JOIN ClubChannel c ON c.Id = m.ChannelId AND c.OwnerType = N'Club'
  LEFT JOIN ClubMembership cm ON cm.ClubId = c.OwnerId AND cm.MemberId = m.MemberId
 WHERE m.State IN (N'Active', N'Invited') AND (cm.Id IS NULL OR ISNULL(cm.MembershipStatus, N'') IN (N'Utträdd', N'Avliden'));");
            db.Execute(@"
UPDATE r SET EndedDate = SYSDATETIME(), EndedReason = N'Left'
  FROM ClubChannelResponsibility r
  JOIN ClubChannel c ON c.Id = r.ChannelId AND c.OwnerType = N'Club'
  JOIN ClubChannelMember m ON m.ChannelId = r.ChannelId AND m.MemberId = r.ResponsibleMemberId
 WHERE r.EndedDate IS NULL AND r.ResponsibleKind = N'Member' AND m.State = N'Removed' AND m.EndedReason = N'LeftClub';");
            return n;
        }

        public sealed class RegionChannelMemberRow
        {
            public int ChannelId { get; set; }
            public int RegionId { get; set; }
            public int MemberId { get; set; }
        }

        /// <summary>Aktiva och inbjudna i kretsens egna kanaler (Custom, ej stängda). Underlag för <see cref="RemoveFormerRegionMembers"/>: kretsens klubbar ligger i innehållsträdet, inte i SQL.</summary>
        public List<RegionChannelMemberRow> RegionCustomMemberRows()
        {
            using var db = _open();
            return db.Fetch<RegionChannelMemberRow>(@"
SELECT m.ChannelId, c.OwnerId AS RegionId, m.MemberId FROM ClubChannelMember m
  JOIN ClubChannel c ON c.Id = m.ChannelId AND c.OwnerType = N'Region' AND c.Kind = N'Custom' AND c.ClosedDate IS NULL
 WHERE m.State IN (N'Active', N'Invited')");
        }

        /// <summary>Som <see cref="RemoveFormerMembers"/>, för kretsens egna kanaler: rader för medlemmar som inte längre är aktiva i kretsen avslutas (<c>LeftClub</c>) och en ansvarsrad de bar avslutas (<c>Left</c>).</summary>
        public int RemoveFormerRegionMembers(IEnumerable<(int ChannelId, int MemberId)> rows)
        {
            int n = 0;
            using var db = _open();
            foreach (var (channelId, memberId) in rows)
            {
                n += db.Execute(@"
UPDATE ClubChannelMember SET State = N'Removed', EndedDate = SYSDATETIME(), EndedReason = N'LeftClub'
 WHERE ChannelId = @0 AND MemberId = @1 AND State IN (N'Active', N'Invited');
UPDATE ClubChannelResponsibility SET EndedDate = SYSDATETIME(), EndedReason = N'Left'
 WHERE ChannelId = @0 AND ResponsibleMemberId = @1 AND EndedDate IS NULL AND ResponsibleKind = N'Member';", channelId, memberId) > 0 ? 1 : 0;
            }
            return n;
        }

        // ── Stänga ──

        /// <summary>Stänger kanalen (den kan bara stängas, aldrig raderas) och avslutar ansvaret. Returnerar false när den redan var stängd.</summary>
        public bool CloseChannel(int channelId)
        {
            using var db = _open();
            var closed = db.Execute("UPDATE ClubChannel SET ClosedDate = SYSDATETIME(), Rev = Rev + 1 WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL", channelId) > 0;
            if (closed)
                db.Execute("UPDATE ClubChannelResponsibility SET EndedDate = SYSDATETIME(), EndedReason = N'Closed' WHERE ChannelId = @0 AND EndedDate IS NULL", channelId);
            return closed;
        }

        // ── Ta över ──

        /// <summary>
        /// Styrelsen tar över ansvaret: ledamoten blir aktiv medlem (historiken börjar nu, aldrig tidigare), den gamla ansvarsraden avslutas (<c>Replaced</c>), en ny
        /// läggs in med ansvarsförbindelsen godkänd, och en systemrad berättar för alla i kanalen vad som hänt. Allt i EN transaktion. Systemraden bär ledamotens id
        /// (så att namnet kan bytas mot "Tidigare medlem" vid läsning och GDPR-kartan når raden), aldrig namnet i texten. Returnerar false för en stängd/okänd kanal.
        /// </summary>
        public bool TakeOver(int channelId, int memberId, string memberName, string systemKey)
        {
            using var db = _open();
            return db.ExecuteScalar<int>($@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChannel WITH (UPDLOCK) WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL) BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END
IF EXISTS (SELECT 1 FROM ClubChannelMember WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @0 AND MemberId = @1)
    UPDATE ClubChannelMember SET JoinedDate = CASE WHEN State = N'Active' THEN JoinedDate ELSE SYSDATETIME() END, State = N'Active', EndedDate = NULL, EndedByMemberId = NULL, EndedReason = NULL
     WHERE ChannelId = @0 AND MemberId = @1;
ELSE
    INSERT INTO ClubChannelMember (ChannelId, MemberId, State, InvitedByMemberId, JoinedDate) VALUES (@0, @1, N'Active', @1, SYSDATETIME());
UPDATE ClubChannelResponsibility WITH (UPDLOCK, HOLDLOCK) SET EndedDate = SYSDATETIME(), EndedReason = N'Replaced' WHERE ChannelId = @0 AND EndedDate IS NULL;
INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, AcceptedByMemberId, AcceptedByName, TextVersion) VALUES (@0, N'Member', @1, @1, @2, @3);
INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, Kind, SystemKey) VALUES (@0, @1, @2, N'', N'System', @4);
{AdvanceLastMessageSql}
COMMIT TRANSACTION;
SELECT 1;", channelId, memberId, memberName, TextVersion, systemKey) == 1;
        }

        // ── Läsa medlemmar ──

        public sealed class ChatMemberListRow
        {
            public int MemberId { get; set; }
            public string State { get; set; } = "";
            public DateTime? JoinedDate { get; set; }
            public DateTime InvitedDate { get; set; }
            public int IsResponsible { get; set; }
        }

        /// <summary>
        /// Kanalens medlemmar att visa för dem som är med: aktiva (som fortfarande är aktiva i klubben) och inbjudna. Ansvarig först, sedan i den ordning de gick med.
        /// Namnen slår anroparen upp (medlemsregistret); den som tackat nej eller lämnat listas aldrig.
        /// </summary>
        public List<ChatMemberListRow> ChannelMembers(int channelId, int clubId)
        {
            using var db = _open();
            return db.Fetch<ChatMemberListRow>(@"
SELECT m.MemberId, m.State, m.JoinedDate, m.InvitedDate,
       CASE WHEN r.Id IS NULL THEN 0 ELSE 1 END AS IsResponsible
  FROM ClubChannelMember m
  JOIN ClubMembership cm ON cm.ClubId = @1 AND cm.MemberId = m.MemberId AND ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
  LEFT JOIN ClubChannelResponsibility r ON r.ChannelId = m.ChannelId AND r.EndedDate IS NULL AND r.ResponsibleKind = N'Member' AND r.ResponsibleMemberId = m.MemberId
 WHERE m.ChannelId = @0 AND m.State IN (N'Active', N'Invited')
 ORDER BY CASE WHEN r.Id IS NULL THEN 1 ELSE 0 END, CASE m.State WHEN N'Active' THEN 0 ELSE 1 END, ISNULL(m.JoinedDate, m.InvitedDate), m.MemberId", channelId, clubId);
        }

        public sealed class ChatDeclinedRow
        {
            public int MemberId { get; set; }
            public DateTime EndedDate { get; set; }
        }

        /// <summary>De som tackat nej till en inbjudan (och inte bjudits in igen sedan): ansvarig ser svaret, men får ingen tjatknapp.</summary>
        public List<ChatDeclinedRow> DeclinedInvites(int channelId)
        {
            using var db = _open();
            return db.Fetch<ChatDeclinedRow>(
                "SELECT MemberId, EndedDate FROM ClubChannelMember WHERE ChannelId = @0 AND State = N'Declined' AND EndedDate IS NOT NULL ORDER BY EndedDate DESC", channelId);
        }

        /// <summary>Medlemmens inbjudningar i klubben (öppna kanaler, tillstånd Invited). Räknaren i menyn och raden på Min sida.</summary>
        public int PendingInviteCount(int clubId, int memberId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(@"
SELECT COUNT(*) FROM ClubChannelMember m JOIN ClubChannel c ON c.Id = m.ChannelId
 WHERE m.MemberId = @1 AND m.State = N'Invited' AND c.OwnerType = N'Club' AND c.OwnerId = @0 AND c.ClosedDate IS NULL", clubId, memberId);
        }

        /// <summary>Kanalens aktiva medlemmar utan prövning mot ägaren. Kretsens egna kanaler skär detta mot kretsens aktiva (<see cref="ClubRosterService.ActiveInClubs"/>).</summary>
        public List<int> ActiveChannelMemberIds(int channelId)
        {
            using var db = _open();
            return db.Fetch<int>("SELECT MemberId FROM ClubChannelMember WHERE ChannelId = @0 AND State = N'Active'", channelId);
        }

        /// <summary>De aktiva medlemmarna i en egen kanal som fortfarande är aktiva i klubben: pushens mottagare (annars pushas en utträdd med kvarvarande rad).</summary>
        public List<int> CustomPushCandidates(int channelId, int clubId)
        {
            using var db = _open();
            return db.Fetch<int>(@"
SELECT m.MemberId FROM ClubChannelMember m
  JOIN ClubMembership cm ON cm.ClubId = @1 AND cm.MemberId = m.MemberId AND ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
 WHERE m.ChannelId = @0 AND m.State = N'Active'", channelId, clubId);
        }
    }
}
