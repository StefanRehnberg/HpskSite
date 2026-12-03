using NPoco;

namespace HpskSite.Services.Chat
{
    [TableName("ClubChannelDelegation")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatDelegationRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int? FromMemberId { get; set; }
        public int ToMemberId { get; set; }
        public string State { get; set; } = "Pending";
        public DateTime ProposedDate { get; set; }
        public DateTime ExpiresDate { get; set; }
        public DateTime? DecidedDate { get; set; }
        public int? ResponsibilityId { get; set; }
    }

    /// <summary>
    /// Överlämning av ansvar i databasen (1b-4). Förslaget ändrar ingenting i ansvarsraderna; först godkännandet gör det, i EN transaktion som låser kanalraden FÖRST (samma
    /// ordning som <see cref="TakeOver"/>, så att ett godkännande och ett övertagande samtidigt serialiseras i stället för att fastna i varandra) och prövar allt på nytt.
    /// En väntande överlämning per kanal (unikt filtrerat index). Systemraden bär mottagarens id, aldrig ett namn i texten.
    /// </summary>
    public partial class ChatStore
    {
        public enum ProposeOutcome { Created, AlreadyPending, NotResponsible, NotActiveMember, Closed }

        public ProposeOutcome ProposeDelegation(int channelId, int fromMemberId, int toMemberId, DateTime expires)
        {
            using var db = _open();
            try
            {
                var code = db.ExecuteScalar<int>(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChannel WITH (UPDLOCK) WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL) BEGIN ROLLBACK TRANSACTION; SELECT 4; RETURN; END
IF NOT EXISTS (SELECT 1 FROM ClubChannelResponsibility WHERE ChannelId = @0 AND EndedDate IS NULL AND ResponsibleKind = N'Member' AND ResponsibleMemberId = @1) BEGIN ROLLBACK TRANSACTION; SELECT 2; RETURN; END
IF @1 = @2 OR NOT EXISTS (SELECT 1 FROM ClubChannelMember WHERE ChannelId = @0 AND MemberId = @2 AND State = N'Active') BEGIN ROLLBACK TRANSACTION; SELECT 3; RETURN; END
UPDATE ClubChannelDelegation SET State = N'Expired', DecidedDate = SYSDATETIME() WHERE ChannelId = @0 AND State = N'Pending' AND ExpiresDate <= SYSDATETIME();
IF EXISTS (SELECT 1 FROM ClubChannelDelegation WHERE ChannelId = @0 AND State = N'Pending') BEGIN ROLLBACK TRANSACTION; SELECT 1; RETURN; END
INSERT INTO ClubChannelDelegation (ChannelId, FromMemberId, ToMemberId, ExpiresDate) VALUES (@0, @1, @2, @3);
COMMIT TRANSACTION;
SELECT 0;", channelId, fromMemberId, toMemberId, expires);
                return code switch { 0 => ProposeOutcome.Created, 1 => ProposeOutcome.AlreadyPending, 2 => ProposeOutcome.NotResponsible, 3 => ProposeOutcome.NotActiveMember, _ => ProposeOutcome.Closed };
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627) { return ProposeOutcome.AlreadyPending; }
        }

        /// <summary>Kanalens obesvarade överlämning (även en vars frist just gått ut: anroparen läser <see cref="ChatDelegationRules.EffectiveState"/>).</summary>
        public ChatDelegationRow? PendingDelegation(int channelId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatDelegationRow>("SELECT TOP (1) * FROM ClubChannelDelegation WHERE ChannelId = @0 AND State = N'Pending' ORDER BY Id DESC", channelId);
        }

        public ChatDelegationRow? GetDelegation(int id)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatDelegationRow>("SELECT * FROM ClubChannelDelegation WHERE Id = @0", id);
        }

        /// <summary>De överlämningar som väntar på medlemmens svar i klubbens öppna kanaler, med frist kvar.</summary>
        public List<ChatDelegationRow> PendingDelegationsTo(int memberId, int clubId)
        {
            using var db = _open();
            return db.Fetch<ChatDelegationRow>(@"
SELECT d.* FROM ClubChannelDelegation d JOIN ClubChannel c ON c.Id = d.ChannelId
 WHERE d.ToMemberId = @0 AND d.State = N'Pending' AND d.ExpiresDate > SYSDATETIME() AND c.OwnerType = N'Club' AND c.OwnerId = @1 AND c.ClosedDate IS NULL
 ORDER BY d.Id", memberId, clubId);
        }

        private sealed class AcceptFacts
        {
            public int ChannelId { get; set; }
            public int? FromMemberId { get; set; }
            public int ToMemberId { get; set; }
            public string State { get; set; } = "";
            public int NotExpired { get; set; }
            public int ChannelOpen { get; set; }
            public int SenderResponsible { get; set; }
            public int RecipientActive { get; set; }
        }

        /// <summary>
        /// Mottagaren godkänner. Förutsättningarna läses först (för ett begripligt svar) och prövas sedan IGEN i transaktionen som byter ansvaret, så att inget kan ha hunnit ändras
        /// emellan. <paramref name="recipientCanUseChat"/> kommer från <see cref="ChatAccess"/> (godkänd, ej låst, aktivt medlemskap, vuxen), som databasen inte känner till.
        /// </summary>
        public ChatDelegationAccept AcceptDelegation(int delegationId, int toMemberId, string toName, bool recipientCanUseChat = true)
        {
            using var db = _open();
            // ⚠️ Förkontrollen läser UTAN lås (NOLOCK): med läslås höll den kanalraden medan den väntade på ansvarsraden, och ett samtidigt TakeOver (som håller ansvarsraden och
            // vill skriva kanalraden) gav ett deadlock (grafen 2026-12-03). Allt den läser prövas om i transaktionen nedan under UPDLOCK, så ett något gammalt svar här kan bara ge ett
            // Conflict, aldrig ett fel resultat.
            var f = db.FirstOrDefault<AcceptFacts>(@"
SELECT d.ChannelId, d.FromMemberId, d.ToMemberId, d.State,
       CASE WHEN d.ExpiresDate > SYSDATETIME() THEN 1 ELSE 0 END AS NotExpired,
       CASE WHEN c.Id IS NOT NULL AND c.Kind = N'Custom' AND c.ClosedDate IS NULL THEN 1 ELSE 0 END AS ChannelOpen,
       CASE WHEN EXISTS (SELECT 1 FROM ClubChannelResponsibility r WITH (NOLOCK) WHERE r.ChannelId = d.ChannelId AND r.EndedDate IS NULL AND r.ResponsibleKind = N'Member' AND r.ResponsibleMemberId = d.FromMemberId) THEN 1 ELSE 0 END AS SenderResponsible,
       CASE WHEN EXISTS (SELECT 1 FROM ClubChannelMember m WITH (NOLOCK) WHERE m.ChannelId = d.ChannelId AND m.MemberId = d.ToMemberId AND m.State = N'Active') THEN 1 ELSE 0 END AS RecipientActive
  FROM ClubChannelDelegation d WITH (NOLOCK) LEFT JOIN ClubChannel c WITH (NOLOCK) ON c.Id = d.ChannelId WHERE d.Id = @0", delegationId);
            if (f == null || f.State != "Pending" || f.ToMemberId != toMemberId) return ChatDelegationAccept.Conflict;
            var check = ChatDelegationRules.CheckAccept(f.SenderResponsible == 1, f.RecipientActive == 1, recipientCanUseChat, f.ChannelOpen == 1, f.NotExpired == 1);
            if (check != ChatDelegationAccept.Ok) return check;

            var ok = db.ExecuteScalar<int>($@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChannel WITH (UPDLOCK) WHERE Id = @2 AND Kind = N'Custom' AND ClosedDate IS NULL) BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END
IF NOT EXISTS (SELECT 1 FROM ClubChannelDelegation WITH (UPDLOCK, HOLDLOCK) WHERE Id = @0 AND State = N'Pending' AND ToMemberId = @1 AND ExpiresDate > SYSDATETIME()) BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END
IF NOT EXISTS (SELECT 1 FROM ClubChannelResponsibility WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @2 AND EndedDate IS NULL AND ResponsibleKind = N'Member' AND ResponsibleMemberId = @3) BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END
IF NOT EXISTS (SELECT 1 FROM ClubChannelMember WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @2 AND MemberId = @1 AND State = N'Active') BEGIN ROLLBACK TRANSACTION; SELECT 0; RETURN; END
UPDATE ClubChannelResponsibility SET EndedDate = SYSDATETIME(), EndedReason = N'Delegated' WHERE ChannelId = @2 AND EndedDate IS NULL;
INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, AcceptedByMemberId, AcceptedByName, TextVersion) VALUES (@2, N'Member', @1, @1, @4, @5);
DECLARE @@rid INT = CAST(SCOPE_IDENTITY() AS INT);
UPDATE ClubChannelDelegation SET State = N'Accepted', DecidedDate = SYSDATETIME(), ResponsibilityId = @@rid WHERE Id = @0;
INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, Kind, SystemKey) VALUES (@2, @1, @4, N'', N'System', @6);
{AdvanceLastMessageSql.Replace("@0", "@2")}
COMMIT TRANSACTION;
SELECT 1;", delegationId, toMemberId, f.ChannelId, f.FromMemberId, toName, TextVersion, ChatDelegationRules.SystemKey);
            return ok == 1 ? ChatDelegationAccept.Ok : ChatDelegationAccept.Conflict;
        }

        public bool DeclineDelegation(int delegationId, int toMemberId)
        {
            using var db = _open();
            return db.Execute("UPDATE ClubChannelDelegation SET State = N'Declined', DecidedDate = SYSDATETIME() WHERE Id = @0 AND State = N'Pending' AND ToMemberId = @1", delegationId, toMemberId) > 0;
        }

        /// <summary>Den som lämnar över drar tillbaka förslaget så länge det är obesvarat.</summary>
        public bool CancelDelegation(int channelId, int fromMemberId)
        {
            using var db = _open();
            return db.Execute("UPDATE ClubChannelDelegation SET State = N'Cancelled', DecidedDate = SYSDATETIME() WHERE ChannelId = @0 AND State = N'Pending' AND FromMemberId = @1", channelId, fromMemberId) > 0;
        }

        /// <summary>
        /// Markerar obesvarade överlämningar vars frist gått ut som Expired och returnerar dem (så att den som lämnade över kan få veta). Varje rad byts med ett villkorat UPDATE,
        /// så en rad som hunnit godkännas under tiden kommer aldrig med.
        /// </summary>
        public List<ChatDelegationRow> ExpireDueDelegations()
        {
            using var db = _open();
            var due = db.Fetch<ChatDelegationRow>("SELECT * FROM ClubChannelDelegation WHERE State = N'Pending' AND ExpiresDate <= SYSDATETIME()");
            var expired = new List<ChatDelegationRow>();
            foreach (var d in due)
                if (db.Execute("UPDATE ClubChannelDelegation SET State = N'Expired', DecidedDate = SYSDATETIME() WHERE Id = @0 AND State = N'Pending' AND ExpiresDate <= SYSDATETIME()", d.Id) > 0)
                    expired.Add(d);
            return expired;
        }
    }
}
