using NPoco;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services.Chat
{
    [TableName("ClubChannel")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatChannelRow
    {
        public int Id { get; set; }
        public string OwnerType { get; set; } = "Club";
        public int OwnerId { get; set; }
        public string Kind { get; set; } = "Club";
        public int? SourceId { get; set; }
        public string Name { get; set; } = "";
        public string WriteMode { get; set; } = "All";
        public int LastMessageId { get; set; }
        public int PushedUpToId { get; set; }
        public DateTime CreatedDate { get; set; }
        public int? CreatedByMemberId { get; set; }
        public DateTime? ClosedDate { get; set; }
        /// <summary>Vilka som får vara med (Club/Region/Any, se <see cref="ChatMemberScopes"/>). Kolumnen kommer med alter-club-channel-region-kinds-and-member-scope.sql.</summary>
        public string MemberScope { get; set; } = "Club";
        // ⚠️ Inga beräknade egenskaper här: NPoco kan inte mappa en klass med dem. Se ChatChannelRowExtensions.
    }

    public static class ChatChannelRowExtensions
    {
        public static ChatChannelKind KindEnum(this ChatChannelRow c) => ChatChannelKinds.Parse(c.Kind);
        public static ChatWriteMode WriteModeEnum(this ChatChannelRow c) => c.WriteMode == "AdminOnly" ? ChatWriteMode.AdminOnly : ChatWriteMode.All;
    }

    [TableName("ClubChatMessage")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatMessageRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int? AuthorMemberId { get; set; }
        public string AuthorName { get; set; } = "";
        public string Body { get; set; } = "";
        public string Kind { get; set; } = "User";
        public string? SystemKey { get; set; }
        public int? ReplyToMessageId { get; set; }
        public string? ClientNonce { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime? HiddenDate { get; set; }
        public DateTime? DeletedDate { get; set; }
        public int? DeletedByMemberId { get; set; }
        public string? DeletedReason { get; set; }
        public DateTime? EditedDate { get; set; }
    }

    [TableName("ChannelReadMarker")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatMarkerRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int MemberId { get; set; }
        public int LastReadMessageId { get; set; }
        public bool Muted { get; set; }
        public DateTime? MutedUntil { get; set; }   // tystad på tid (1 timme … en vecka); Muted = tills vidare. Se ChatPushRules.IsMuted.
        public bool BandDismissed { get; set; }
        public int LastNotifiedMessageId { get; set; }
        public DateTime? LastPushAt { get; set; }
    }

    [TableName("ClubChatReport")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatReportRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int MessageId { get; set; }
        public int? ReporterMemberId { get; set; }
        public string Category { get; set; } = "";
        public string? Comment { get; set; }
        public string BodySnapshot { get; set; } = "";
        public int? AuthorMemberId { get; set; }
        public string AuthorName { get; set; } = "";
        public DateTime MessageCreatedDate { get; set; }
        /// <summary>Bilden i det anmälda meddelandet (beviset). Släpps tillsammans med texten 90 dagar efter hanterad.</summary>
        public int? ImageId { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime DueDate { get; set; }
        public string State { get; set; } = "Open";
        public string? Outcome { get; set; }
        public int? HandledByMemberId { get; set; }
        public DateTime? HandledDate { get; set; }
        public DateTime? EscalatedDate { get; set; }
    }

    [TableName("ClubChannelResponsibility")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatResponsibilityRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public string ResponsibleKind { get; set; } = "Board";
        public int? ResponsibleMemberId { get; set; }
        public int? AcceptedByMemberId { get; set; }
        public string? AcceptedByName { get; set; }
        public DateTime AcceptedDate { get; set; }
        public int TextVersion { get; set; }
        public DateTime? EndedDate { get; set; }
        public string? EndedReason { get; set; }
    }

    /// <summary>Resultat av ett inlägg: id, och om det var ett dubbelskick (samma nonce redan sparad).</summary>
    public readonly record struct ChatPostResult(int MessageId, bool Duplicate);

    /// <summary>
    /// All SQL för klubbchatten (1a). Inga regler här — de ligger i <see cref="ChatChannelRules"/>, <see cref="ChatMessageRules"/> och
    /// <see cref="ChatAccess"/>; anroparen prövar åtkomst per anrop FÖRE varje metod. Tid = svensk tid (SYSDATETIME). Sorterar och
    /// paginerar alltid på Id. ⚠️ Inget @@ROWCOUNT i NPoco-satser (läses som en parameter).
    /// </summary>
    public partial class ChatStore
    {
        public const int TextVersion = 1;
        public const int PageSize = 50;

        /// <summary>
        /// Flyttar kanalens <c>LastMessageId</c> till det just infogade meddelandet, men bara FRAMÅT. Utan villkoret kan två samtidiga inlägg skriva sina id i omvänd ordning
        /// (T1 infogar 10, T2 infogar 11 och uppdaterar, T1 skriver sedan 10) och olästa, läsmarkörens tak och pushvillkoret blir fel. Måste köras i samma transaktion som
        /// INSERT:en (SCOPE_IDENTITY). Parameter <c>@0</c> = kanalens id. Provas av <c>ChatLastMessageIdRaceTests</c>.
        /// </summary>
        public const string AdvanceLastMessageSql =
            "UPDATE ClubChannel SET LastMessageId = CASE WHEN LastMessageId < CAST(SCOPE_IDENTITY() AS INT) THEN CAST(SCOPE_IDENTITY() AS INT) ELSE LastMessageId END WHERE Id = @0;";

        private readonly Func<NPoco.IDatabase> _open;
        public ChatStore(IUmbracoDatabaseFactory factory) : this(() => factory.CreateDatabase()) { }

        /// <summary>Provbar form: en egen anslutning per anrop (testerna anropar de riktiga metoderna mot dev-databasen, utan Umbraco).</summary>
        public ChatStore(Func<NPoco.IDatabase> open) => _open = open;

        // ── Schemakontroll (startvakten) ──

        /// <summary>Tabellerna koden skriver mot. Hålls i takt med <c>create-club-chat-tables.sql</c> (<c>ChatGdprMapSchemaTests</c> vaktar tabellerna mot dev).</summary>
        public static readonly string[] RequiredTables =
        {
            "ClubChatSetting", "ClubChannel", "ClubChannelResponsibility", "ClubChannelMember", "ClubChannelDelegation",
            "ClubChatMessage", "ClubChatImage", "ChannelReadMarker", "ClubChatReport", "ClubChatRetentionRun", "ClubChannelAudience", "ClubChatReaction", "ClubChatAgeAttestation", "ClubChatOwnerSetting",
        };

        /// <summary>Kolumner som lades till efter första versionen: en tabell som finns men saknar dem är en halv migrering.</summary>
        public static readonly (string Table, string Column)[] RequiredColumns =
        {
            ("ClubChannel", "Description"), ("ClubChannel", "Rev"),
            ("ClubChannelMember", "EndedDate"), ("ClubChannelMember", "EndedByMemberId"), ("ClubChannelMember", "EndedReason"),
            ("ClubChatReport", "ImageId"), ("ClubChatMessage", "EditedDate"),
            ("ClubChatSetting", "PendingRetentionMonths"), ("ClubChatSetting", "PendingFromDate"), ("ClubChatSetting", "ImageQuotaMB"), ("ClubChannel", "MemberScope"),
        };

        /// <summary>Index som koden eller en spärr lutar sig mot (unika index är själva kapplöpningsskyddet).</summary>
        public static readonly string[] RequiredIndexes =
        {
            "UX_ClubChannel_OwnerKind", "UX_ClubChannel_CustomName", "UX_ClubChannelResponsibility_Current", "UX_ClubChannelMember_ChannelMember",
            "UX_ClubChannelDelegation_Pending", "UX_ClubChatMessage_Nonce", "UX_ClubChatImage_Message", "UX_ClubChatReport_MessageReporter", "UX_ClubChannelAudience", "UX_ClubChatReaction", "UX_ClubChatAgeAttestation",
        };

        /// <summary>Det som saknas i databasen (tom lista = allt finns). Kastar om frågan inte går att ställa — anroparen får inte tolka det som "saknas".</summary>
        public List<string> SchemaProblems()
        {
            using var db = _open();
            return SchemaProblemsIn(db);
        }

        /// <summary>Samma kontroll mot en given anslutning (testerna har ingen databasfabrik).</summary>
        public static List<string> SchemaProblemsIn(NPoco.IDatabase db)
        {
            var tables = db.Fetch<string>("SELECT name FROM sys.tables").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var columns = db.Fetch<string>(
                "SELECT t.name + N'.' + c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE t.name LIKE N'Club%' OR t.name = N'ChannelReadMarker'")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var indexes = db.Fetch<string>("SELECT name FROM sys.indexes WHERE name IS NOT NULL").ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = new List<string>();
            foreach (var t in RequiredTables) if (!tables.Contains(t)) missing.Add("tabell " + t);
            foreach (var (t, c) in RequiredColumns) if (tables.Contains(t) && !columns.Contains(t + "." + c)) missing.Add($"kolumn {t}.{c}");
            foreach (var i in RequiredIndexes) if (!indexes.Contains(i)) missing.Add("index " + i);
            return missing;
        }

        // ── Klubbens inställningar ──

        // ── Kanaler ──

        public ChatChannelRow? GetChannel(int channelId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatChannelRow>("SELECT * FROM ClubChannel WHERE Id = @0", channelId);
        }

        public List<ChatChannelRow> ChannelsForClub(int clubId)
        {
            using var db = _open();
            return db.Fetch<ChatChannelRow>("SELECT * FROM ClubChannel WHERE OwnerType = N'Club' AND OwnerId = @0 AND ClosedDate IS NULL ORDER BY CASE Kind WHEN N'Club' THEN 0 WHEN N'Board' THEN 1 ELSE 2 END, Name", clubId);
        }

        /// <summary>
        /// Allt gaten och State behöver veta om EN kanal sedd av EN medlem, ur samma rad (Expertgruppen 1b K4): kanalen, gällande ansvarsrad, medlemmens
        /// kanalmedlemskap (och när hen gick med = historikgolvet), om den ansvarige själv är aktiv kanalmedlem, och medlemmens läsmarkör.
        /// </summary>
        public sealed class ChatChannelViewRow
        {
            public int Id { get; set; }
            public int OwnerId { get; set; }
            /// <summary>Club eller Region (kolumnen OwnerType): avgör vilken betraktare och vilket medlemskap kanalens fakta räknas mot.</summary>
            public string OwnerType { get; set; } = "Club";
            public string Kind { get; set; } = "Club";
            public string Name { get; set; } = "";
            public string WriteMode { get; set; } = "All";
            public int LastMessageId { get; set; }
            public DateTime? ClosedDate { get; set; }
            public string? RespKind { get; set; }
            public int? RespMemberId { get; set; }
            public int IsActiveMember { get; set; }
            public DateTime? MyJoinedDate { get; set; }
            public int RespIsActiveMember { get; set; }
            public int? LastReadMessageId { get; set; }
            public bool? Muted { get; set; }
            public DateTime? MutedUntil { get; set; }
            public bool? BandDismissed { get; set; }
            // Egna kanaler (1b-1): beskrivning, ansvarigs namn, antal aktiva medlemmar (bara de som fortfarande är aktiva i klubben) och MITT medlemsrads tillstånd.
            public string? Description { get; set; }
            public string? RespName { get; set; }
            public int MemberCount { get; set; }
            public string? MyState { get; set; }
            public int? MyInvitedBy { get; set; }
            public DateTime? MyInvitedDate { get; set; }
            public DateTime CreatedDate { get; set; }
            /// <summary>Visar kanalen hur många som sett ett meddelande? Klubbadmin/styrelse väljer per kanal (förval av). Se ChatStore.Seen.cs.</summary>
            public bool ShowReadCount { get; set; }
            /// <summary>Kanalens medlemsomfång (kolumnen MemberScope); tolkas med <see cref="ChatMemberScopes.Parse"/>.</summary>
            public string MemberScope { get; set; } = "Club";
        }

        public const string ChannelViewSql = @"
SELECT c.Id, c.OwnerId, c.OwnerType, c.Kind, c.Name, c.WriteMode, c.LastMessageId, c.ClosedDate, c.Description, c.CreatedDate, c.ShowReadCount, c.MemberScope,
       r.ResponsibleKind AS RespKind, r.ResponsibleMemberId AS RespMemberId, r.AcceptedByName AS RespName,
       CASE WHEN mm.State = N'Active' THEN 1 ELSE 0 END AS IsActiveMember,
       CASE WHEN mm.State = N'Active' THEN mm.JoinedDate END AS MyJoinedDate,
       CASE WHEN rm.State = N'Active' THEN 1 ELSE 0 END AS RespIsActiveMember,
       k.LastReadMessageId, k.Muted, k.MutedUntil, k.BandDismissed,
       mm.State AS MyState, mm.InvitedByMemberId AS MyInvitedBy, mm.InvitedDate AS MyInvitedDate,
       CASE WHEN c.Kind = N'Custom' THEN
            (SELECT COUNT(*) FROM ClubChannelMember x
               JOIN ClubMembership cm ON cm.ClubId = c.OwnerId AND cm.MemberId = x.MemberId AND ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
              WHERE x.ChannelId = c.Id AND x.State = N'Active')
            ELSE 0 END AS MemberCount
  FROM ClubChannel c
  LEFT JOIN ClubChannelResponsibility r ON r.ChannelId = c.Id AND r.EndedDate IS NULL
  LEFT JOIN ClubChannelMember mm ON mm.ChannelId = c.Id AND mm.MemberId = @1
  LEFT JOIN ClubChannelMember rm ON rm.ChannelId = c.Id AND rm.MemberId = r.ResponsibleMemberId
  LEFT JOIN ChannelReadMarker k ON k.ChannelId = c.Id AND k.MemberId = @1
 WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND (@3 = 1 OR c.ClosedDate IS NULL) AND (@2 IS NULL OR c.Id = @2)";

        /// <summary>
        /// Samma rad för en krets kanaler (<c>OwnerType = 'Region'</c>). Skillnaden mot klubbens: antalet medlemmar räknas över kretsens klubbar
        /// (en medlem i två klubbar räknas en gång) i stället för <c>ClubMembership.ClubId = c.OwnerId</c>. Härleds ur klubbens fråga så att de två aldrig glider isär.
        /// </summary>
        public static readonly string RegionChannelViewSql = ChannelViewSql
            .Replace("SELECT COUNT(*) FROM ClubChannelMember x", "SELECT COUNT(DISTINCT x.MemberId) FROM ClubChannelMember x")
            .Replace("JOIN ClubMembership cm ON cm.ClubId = c.OwnerId AND cm.MemberId = x.MemberId",
                     "JOIN ClubMembership cm ON cm.MemberId = x.MemberId AND EXISTS (SELECT 1 FROM umbracoNode club JOIN umbracoNode hub ON hub.id = club.parentID WHERE club.id = cm.ClubId AND club.trashed = 0 AND hub.parentID = c.OwnerId)")
            .Replace("WHERE c.OwnerType = N'Club' AND c.OwnerId = @0", "WHERE c.OwnerType = N'Region' AND c.OwnerId = @0");

        /// <summary>Kretsens öppna kanaler sedda av medlemmen.</summary>
        public List<ChatChannelViewRow> ChannelViewsForRegion(int regionId, int memberId)
        {
            using var db = _open();
            return db.Fetch<ChatChannelViewRow>(RegionChannelViewSql + " ORDER BY CASE c.Kind WHEN N'Region' THEN 0 WHEN N'RegionBoard' THEN 1 ELSE 2 END, c.Name", regionId, memberId, (int?)null, 0);
        }

        /// <summary>Klubbens öppna kanaler sedda av medlemmen, i EN fråga (ersätter ChannelsForClub + ansvar + medlemskap + markör per kanal).</summary>
        public List<ChatChannelViewRow> ChannelViewsForClub(int clubId, int memberId)
        {
            using var db = _open();
            return db.Fetch<ChatChannelViewRow>(ChannelViewSql + " ORDER BY CASE c.Kind WHEN N'Club' THEN 0 WHEN N'Board' THEN 1 ELSE 2 END, c.Name", clubId, memberId, (int?)null, 0);
        }

        /// <summary>Samma rad för en kanal (gaten); en stängd kanal tas med.</summary>
        public ChatChannelViewRow? ChannelView(int clubId, int memberId, int channelId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatChannelViewRow>(ChannelViewSql, clubId, memberId, channelId, 1);
        }

        public ChatChannelRow? GetClubKindChannel(int clubId, string kind)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatChannelRow>("SELECT * FROM ClubChannel WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = @1", clubId, kind);
        }

        /// <summary>Skapar Hela klubben/Styrelsen om den saknas (unikt index gör det kapplöpningssäkert). Returnerar kanalen.</summary>
        public ChatChannelRow EnsureClubKindChannel(int clubId, string kind, string name, int createdByMemberId)
        {
            using var db = _open();
            db.Execute(@"
IF NOT EXISTS (SELECT 1 FROM ClubChannel WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = @1)
    INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name, CreatedByMemberId) VALUES (N'Club', @0, @1, @2, @3);",
                clubId, kind, name, createdByMemberId);
            return db.First<ChatChannelRow>("SELECT * FROM ClubChannel WHERE OwnerType = N'Club' AND OwnerId = @0 AND Kind = @1", clubId, kind);
        }

        /// <summary>Samma rad för en krets kanal (gaten); en stängd kanal tas med.</summary>
        public ChatChannelViewRow? ChannelViewRegion(int regionId, int memberId, int channelId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatChannelViewRow>(RegionChannelViewSql, regionId, memberId, channelId, 1);
        }

        public ChatChannelRow? GetRegionKindChannel(int regionId, string kind)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatChannelRow>("SELECT * FROM ClubChannel WHERE OwnerType = N'Region' AND OwnerId = @0 AND Kind = @1", regionId, kind);
        }

        /// <summary>Skapar Hela kretsen (Region) eller Kretsstyrelsen (RegionBoard) om den saknas. Medlemsomfånget är kretsen. Andra sorter vägras.</summary>
        public ChatChannelRow EnsureRegionKindChannel(int regionId, string kind, int createdByMemberId)
        {
            if (kind != "Region" && kind != "RegionBoard") throw new ArgumentException("Bara Region och RegionBoard skapas automatiskt.", nameof(kind));
            if (regionId <= 0) throw new ArgumentException("Okänd krets.", nameof(regionId));
            using var db = _open();
            db.Execute(@"
IF NOT EXISTS (SELECT 1 FROM ClubChannel WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Region' AND OwnerId = @0 AND Kind = @1)
    INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name, CreatedByMemberId, MemberScope) VALUES (N'Region', @0, @1, @2, @3, N'Region');",
                regionId, kind, kind == "RegionBoard" ? "Kretsstyrelsen" : "Hela kretsen", createdByMemberId);
            return db.First<ChatChannelRow>("SELECT * FROM ClubChannel WHERE OwnerType = N'Region' AND OwnerId = @0 AND Kind = @1", regionId, kind);
        }

        /// <summary>Kretsstyrelsens aktiva ledamöter (<c>BoardRoles OwnerType 1</c>).</summary>
        public List<int> RegionBoardMemberIds(int regionId)
        {
            using var db = _open();
            return db.Fetch<int>("SELECT DISTINCT MemberId FROM BoardRoles WHERE OwnerType = 1 AND OwnerId = @0 AND IsActive = 1 AND IsBoardMember = 1", regionId);
        }

        public void SetWriteMode(int channelId, ChatWriteMode mode)
        {
            using var db = _open();
            db.Execute("UPDATE ClubChannel SET WriteMode = @1 WHERE Id = @0", channelId, mode == ChatWriteMode.AdminOnly ? "AdminOnly" : "All");
        }

        // ── Ansvar ──

        public ChatResponsibilityRow? CurrentResponsibility(int channelId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatResponsibilityRow>("SELECT * FROM ClubChannelResponsibility WHERE ChannelId = @0 AND EndedDate IS NULL", channelId);
        }

        /// <summary>Är medlemmen en AKTIV medlem i den egna kanalen? (Underlag för den härledda ansvarsgiltigheten.)</summary>
        public bool IsActiveChannelMember(int channelId, int memberId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChannelMember WHERE ChannelId = @0 AND MemberId = @1 AND State = N'Active'", channelId, memberId) > 0;
        }

        /// <summary>
        /// Avslutar en eventuell gällande rad och lägger in den nya, i EN transaktion (unikt index: högst en gällande).
        /// <paramref name="endedReason"/> är skälet den gamla raden får (Replaced = ersatt av en ny; annars Delegated | Left | Closed enligt schemat).
        /// </summary>
        public void AcceptResponsibility(int channelId, string kind, int? responsibleMemberId, int acceptedByMemberId, string acceptedByName, string endedReason = "Replaced")
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
UPDATE ClubChannelResponsibility WITH (UPDLOCK, HOLDLOCK) SET EndedDate = SYSDATETIME(), EndedReason = @6 WHERE ChannelId = @0 AND EndedDate IS NULL;
INSERT INTO ClubChannelResponsibility (ChannelId, ResponsibleKind, ResponsibleMemberId, AcceptedByMemberId, AcceptedByName, TextVersion) VALUES (@0, @1, @2, @3, @4, @5);
COMMIT TRANSACTION;", channelId, kind, responsibleMemberId, acceptedByMemberId, acceptedByName, TextVersion, endedReason);
        }

        // ── Meddelanden ──

        /// <summary>
        /// Sparar ett meddelande och flyttar kanalens LastMessageId, i EN transaktion. Samma (kanal, författare, nonce) två gånger
        /// ger det första meddelandets id och <c>Duplicate = true</c> — ingen dubbelpost vid en dubbeltryckning eller ett omförsök.
        /// </summary>
        public ChatPostResult Post(int channelId, int authorMemberId, string authorName, string body, string? nonce, int? replyToMessageId = null)
        {
            using var db = _open();
            if (!string.IsNullOrEmpty(nonce))
            {
                var existing = db.FirstOrDefault<int?>("SELECT Id FROM ClubChatMessage WHERE ChannelId = @0 AND AuthorMemberId = @1 AND ClientNonce = @2", channelId, authorMemberId, nonce);
                if (existing.HasValue) return new ChatPostResult(existing.Value, true);
            }
            try
            {
                var id = db.ExecuteScalar<int>($@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, ClientNonce, ReplyToMessageId) VALUES (@0, @1, @2, @3, @4, @5);
{AdvanceLastMessageSql}
COMMIT TRANSACTION;
SELECT CAST(SCOPE_IDENTITY() AS INT);", channelId, authorMemberId, authorName, body, string.IsNullOrEmpty(nonce) ? null : nonce, replyToMessageId);
                return new ChatPostResult(id, false);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627 && !string.IsNullOrEmpty(nonce))
            {
                // Kapplöpning mot det unika nonce-indexet: det andra anropet får det första meddelandets id.
                var id = db.First<int>("SELECT Id FROM ClubChatMessage WHERE ChannelId = @0 AND AuthorMemberId = @1 AND ClientNonce = @2", channelId, authorMemberId, nonce);
                return new ChatPostResult(id, true);
            }
        }

        /// <summary>
        /// Meddelanden som andra svarar på, i EN fråga per kanal (aldrig ett id från en annan kanal). Tar med borttagna och dolda — det är anroparen
        /// (<see cref="ChatReplyRules.Resolve"/>) som avgör vad som lämnas ut. Bilden räknas med så att ett bildsvar kan visas som "Bild".
        /// </summary>
        public Dictionary<int, (ChatMessageRow Row, bool HasImage)> QuotedMessages(int channelId, IReadOnlyCollection<int> ids)
        {
            var result = new Dictionary<int, (ChatMessageRow, bool)>();
            if (ids.Count == 0) return result;
            using var db = _open();
            foreach (var chunk in ids.Distinct().Chunk(1000))
            {
                foreach (var r in db.Fetch<ChatMessageRow>("SELECT * FROM ClubChatMessage WHERE ChannelId = @0 AND Id IN (@1)", channelId, chunk))
                    result[r.Id] = (r, false);
                var withImage = db.Fetch<int>("SELECT MessageId FROM ClubChatImage WHERE ChannelId = @0 AND MessageId IN (@1) AND DeletedDate IS NULL", channelId, chunk);
                foreach (var m in withImage) if (result.TryGetValue(m, out var v)) result[m] = (v.Item1, true);
            }
            return result;
        }

        public ChatMessageRow? GetMessage(int messageId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatMessageRow>("SELECT * FROM ClubChatMessage WHERE Id = @0", messageId);
        }

        /// <summary>
        /// Synliga meddelanden (ej borttagna, ej dolda) från <paramref name="floor"/>. <paramref name="afterId"/> = nyare än (pollning),
        /// <paramref name="beforeId"/> = äldre än ("visa äldre"). Båda null = de senaste. Svaret är i stigande Id-ordning.
        /// </summary>
        public List<ChatMessageRow> ListMessages(int channelId, DateTime floor, int? afterId, int? beforeId, int take = PageSize)
        {
            take = Math.Clamp(take, 1, 100);
            using var db = _open();
            List<ChatMessageRow> rows;
            if (afterId.HasValue)
                rows = db.Fetch<ChatMessageRow>(
                    "SELECT TOP (@3) * FROM ClubChatMessage WHERE ChannelId = @0 AND Id > @1 AND CreatedDate >= @2 AND DeletedDate IS NULL AND HiddenDate IS NULL ORDER BY Id",
                    channelId, afterId.Value, floor, take);
            else
            {
                rows = db.Fetch<ChatMessageRow>(
                    "SELECT TOP (@3) * FROM ClubChatMessage WHERE ChannelId = @0 AND (@1 IS NULL OR Id < @1) AND CreatedDate >= @2 AND DeletedDate IS NULL AND HiddenDate IS NULL ORDER BY Id DESC",
                    channelId, beforeId, floor, take);
                rows.Reverse();
            }
            return rows;
        }

        /// <summary>Finns det äldre synliga meddelanden än <paramref name="oldestShownId"/>?</summary>
        public bool HasOlder(int channelId, DateTime floor, int oldestShownId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM ClubChatMessage WHERE ChannelId = @0 AND Id < @1 AND CreatedDate >= @2 AND DeletedDate IS NULL AND HiddenDate IS NULL) THEN 1 ELSE 0 END",
                channelId, oldestShownId, floor) == 1;
        }

        /// <summary>Tar bort (mjukt). Returnerar false när meddelandet redan var borttaget eller inte hör till kanalen.</summary>
        public bool SoftDelete(int channelId, int messageId, int byMemberId, string reason)
        {
            using var db = _open();
            return db.Execute(
                "UPDATE ClubChatMessage SET DeletedDate = SYSDATETIME(), DeletedByMemberId = @2, DeletedReason = @3, Body = N'' WHERE Id = @1 AND ChannelId = @0 AND DeletedDate IS NULL",
                channelId, messageId, byMemberId, reason) > 0;
        }

        // ── Läsmarkör ──

        public ChatMarkerRow? GetMarker(int channelId, int memberId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatMarkerRow>("SELECT * FROM ChannelReadMarker WHERE ChannelId = @0 AND MemberId = @1", channelId, memberId);
        }

        /// <summary>Flyttar läsmarkören bara framåt (en rad per kanal och medlem, skapas vid första läsningen).</summary>
        public void AdvanceMarker(int channelId, int memberId, int lastReadId)
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ChannelReadMarker WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @0 AND MemberId = @1)
    UPDATE ChannelReadMarker SET LastReadMessageId = @2, UpdatedDate = SYSDATETIME() WHERE ChannelId = @0 AND MemberId = @1 AND LastReadMessageId < @2;
ELSE
    INSERT INTO ChannelReadMarker (ChannelId, MemberId, LastReadMessageId) VALUES (@0, @1, @2);
COMMIT TRANSACTION;", channelId, memberId, lastReadId);
        }

        /// <summary>
        /// Tystar eller återställer en kanal för en medlem. <paramref name="muted"/> = tills vidare; <paramref name="until"/> = på tid (då är Muted av). Båda tomma = ljud på.
        /// Ett värde i taget gäller: att tysta tills vidare tar bort en tidsgräns och tvärtom.
        /// </summary>
        public void SetMuted(int channelId, int memberId, bool muted, DateTime? until = null)
        {
            if (muted) until = null;
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ChannelReadMarker WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @0 AND MemberId = @1)
    UPDATE ChannelReadMarker SET Muted = @2, MutedUntil = @3, UpdatedDate = SYSDATETIME() WHERE ChannelId = @0 AND MemberId = @1;
ELSE
    INSERT INTO ChannelReadMarker (ChannelId, MemberId, Muted, MutedUntil) VALUES (@0, @1, @2, @3);
COMMIT TRANSACTION;", channelId, memberId, muted, until);
        }

        public void DismissBand(int channelId, int memberId)
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ChannelReadMarker WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @0 AND MemberId = @1)
    UPDATE ChannelReadMarker SET BandDismissed = 1, UpdatedDate = SYSDATETIME() WHERE ChannelId = @0 AND MemberId = @1;
ELSE
    INSERT INTO ChannelReadMarker (ChannelId, MemberId, BandDismissed) VALUES (@0, @1, 1);
COMMIT TRANSACTION;", channelId, memberId);
        }

        /// <summary>Olästa (egna meddelanden räknas inte) från golvet, räknat över högst 100 rader ("99+").</summary>
        public int Unread(int channelId, int memberId, DateTime floor, int lastReadId)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(@"
SELECT COUNT(*) FROM (SELECT TOP (100) Id FROM ClubChatMessage
 WHERE ChannelId = @0 AND Id > @1 AND CreatedDate >= @2 AND DeletedDate IS NULL AND HiddenDate IS NULL
   AND (AuthorMemberId IS NULL OR AuthorMemberId <> @3) ORDER BY Id) t", channelId, lastReadId, floor, memberId);
        }

        /// <summary>
        /// Finns minst ett oläst, synligt meddelande från någon annan som nämner mig (<c>@[m:id]</c>)? Samma urval som <see cref="Unread"/>.
        /// Mönstret byggs här och skickas som parameter: "[" är jokertecken i LIKE och måste skrivas "[[]".
        /// </summary>
        public bool HasUnreadMention(int channelId, int memberId, DateTime floor, int lastReadId)
        {
            using var db = _open();
            var pattern = "%@[[]m:" + memberId + "]%";
            return db.ExecuteScalar<int>(@"
SELECT CASE WHEN EXISTS (SELECT 1 FROM ClubChatMessage
 WHERE ChannelId = @0 AND Id > @1 AND CreatedDate >= @2 AND DeletedDate IS NULL AND HiddenDate IS NULL
   AND (AuthorMemberId IS NULL OR AuthorMemberId <> @3) AND Body LIKE @4) THEN 1 ELSE 0 END", channelId, lastReadId, floor, memberId, pattern) == 1;
        }

        /// <summary>
        /// Av <paramref name="candidateIds"/> (aktiva medlemmar, redan prövade) de som har minst ett OLÄST synligt meddelande i klubbkanalen:
        /// efter läsmarkören, inte eget, inte borttaget/dolt, och inte före historikgolvet (senaste av <c>MemberSince</c> och radens skapande,
        /// samma regel som <see cref="ChatChannelRules.HistoryFloor"/>). Kanalen tystad av medlemmen räknas inte. För "Påminn dem som inte läst".
        /// </summary>
        public List<int> UnreadMemberIds(int channelId, int clubId, IReadOnlyCollection<int> candidateIds)
        {
            var result = new List<int>();
            if (candidateIds.Count == 0) return result;
            using var db = _open();
            foreach (var chunk in candidateIds.Chunk(1000))
                result.AddRange(db.Fetch<int>(@"
SELECT m.MemberId FROM ClubMembership m
  LEFT JOIN ChannelReadMarker r ON r.ChannelId = @0 AND r.MemberId = m.MemberId
 WHERE m.ClubId = @1 AND m.MemberId IN (@2) AND ISNULL(r.Muted, 0) = 0 AND (r.MutedUntil IS NULL OR r.MutedUntil <= SYSDATETIME())
   AND EXISTS (SELECT 1 FROM ClubChatMessage c
                WHERE c.ChannelId = @0 AND c.Id > ISNULL(r.LastReadMessageId, 0) AND c.DeletedDate IS NULL AND c.HiddenDate IS NULL
                  AND (c.AuthorMemberId IS NULL OR c.AuthorMemberId <> m.MemberId)
                  AND c.CreatedDate >= (CASE WHEN m.MemberSince IS NOT NULL AND m.MemberSince > m.CreatedDate THEN m.MemberSince ELSE m.CreatedDate END))",
                    channelId, clubId, chunk));
            return result;
        }

        // ── Push (tillståndsbaserad: markörerna bär vad som är aviserat) ──

        public sealed class ChatRecentRow
        {
            public int Id { get; set; }
            public int? AuthorMemberId { get; set; }
            public string? AuthorName { get; set; }
        }

        public List<ChatChannelRow> ChannelsNeedingPush()
        {
            using var db = _open();
            // Äldst ej aviserade först: bryter MaxPerRound ett varv får kanalerna som väntat längst sin tur nästa gång (annars svälter de sista).
            return db.Fetch<ChatChannelRow>("SELECT * FROM ClubChannel WHERE ClosedDate IS NULL AND LastMessageId > PushedUpToId ORDER BY PushedUpToId, Id");
        }

        /// <summary>När ett meddelande postades (för mätningen post→push). Null om det saknas.</summary>
        public DateTime? MessageCreated(int messageId)
        {
            using var db = _open();
            return db.ExecuteScalar<DateTime?>("SELECT CreatedDate FROM ClubChatMessage WHERE Id = @0", messageId);
        }

        public List<ChatMarkerRow> Markers(int channelId, IReadOnlyCollection<int> memberIds)
        {
            var rows = new List<ChatMarkerRow>();
            using var db = _open();
            foreach (var chunk in memberIds.Chunk(1000))
                rows.AddRange(db.Fetch<ChatMarkerRow>("SELECT * FROM ChannelReadMarker WHERE ChannelId = @0 AND MemberId IN (@1)", channelId, chunk));
            return rows;
        }

        /// <summary>De senaste (högst 150) synliga meddelandena efter <paramref name="sinceId"/>: id + författare, för att räkna nya per mottagare.</summary>
        public List<ChatRecentRow> RecentAuthors(int channelId, int sinceId)
        {
            using var db = _open();
            return db.Fetch<ChatRecentRow>(
                "SELECT TOP (150) Id, AuthorMemberId, AuthorName FROM ClubChatMessage WHERE ChannelId = @0 AND Id > @1 AND DeletedDate IS NULL AND HiddenDate IS NULL ORDER BY Id DESC", channelId, sinceId);
        }

        public void MarkNotified(int channelId, int memberId, int lastMessageId)
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ChannelReadMarker WITH (UPDLOCK, HOLDLOCK) WHERE ChannelId = @0 AND MemberId = @1)
    UPDATE ChannelReadMarker SET LastNotifiedMessageId = @2, LastPushAt = SYSDATETIME(), UpdatedDate = SYSDATETIME() WHERE ChannelId = @0 AND MemberId = @1;
ELSE
    INSERT INTO ChannelReadMarker (ChannelId, MemberId, LastNotifiedMessageId, LastPushAt) VALUES (@0, @1, @2, SYSDATETIME());
COMMIT TRANSACTION;", channelId, memberId, lastMessageId);
        }

        public void SetPushedUpTo(int channelId, int messageId)
        {
            using var db = _open();
            db.Execute("UPDATE ClubChannel SET PushedUpToId = @1 WHERE Id = @0 AND PushedUpToId < @1", channelId, messageId);
        }

        public List<int> BoardMemberIds(int clubId)
        {
            using var db = _open();
            return db.Fetch<int>("SELECT DISTINCT MemberId FROM BoardRoles WHERE OwnerType = 0 AND OwnerId = @0 AND IsActive = 1 AND IsBoardMember = 1", clubId);
        }

        // ── Rapporter ──

        public enum ReportOutcome { Created, AlreadyReported, NotFound }

        /// <summary>
        /// Rapporterar ett meddelande: ögonblicksbild av beviset i samma transaktion; en allvarlig rapport döljer meddelandet för alla direkt.
        /// En rapport per (meddelande, rapportör). Meddelandet måste höra till kanalen och vara synligt.
        /// </summary>
        public ReportOutcome Report(int channelId, int messageId, int reporterMemberId, string category, string? comment, DateTime now)
        {
            using var db = _open();
            var msg = db.FirstOrDefault<ChatMessageRow>("SELECT * FROM ClubChatMessage WHERE Id = @0 AND ChannelId = @1 AND DeletedDate IS NULL", messageId, channelId);
            if (msg == null) return ReportOutcome.NotFound;
            var due = ChatMessageRules.DueDate(now);
            try
            {
                db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
INSERT INTO ClubChatReport (ChannelId, MessageId, ReporterMemberId, Category, Comment, BodySnapshot, AuthorMemberId, AuthorName, MessageCreatedDate, DueDate, State, EscalatedDate, ImageId)
VALUES (@0, @1, @2, @3, @4, @5, @6, @7, @8, @9, CASE WHEN @3 = N'Serious' THEN N'Escalated' ELSE N'Open' END, CASE WHEN @3 = N'Serious' THEN SYSDATETIME() END,
        (SELECT TOP (1) Id FROM ClubChatImage WHERE ChannelId = @0 AND MessageId = @1 AND DeletedDate IS NULL));   -- bilden är beviset: den gallras inte medan rapporten finns
IF @3 = N'Serious' UPDATE ClubChatMessage SET HiddenDate = SYSDATETIME() WHERE Id = @1 AND HiddenDate IS NULL;
COMMIT TRANSACTION;",
                    channelId, messageId, reporterMemberId, category, string.IsNullOrWhiteSpace(comment) ? null : comment!.Trim(),
                    msg.Body, msg.AuthorMemberId, msg.AuthorName, msg.CreatedDate, due);
                return ReportOutcome.Created;
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
            {
                return ReportOutcome.AlreadyReported;
            }
        }

        /// <summary>Öppna rapporter för en klubbs kanaler (styrelsens kö).</summary>
        public List<ChatReportRow> OpenReportsForClub(int clubId)
        {
            using var db = _open();
            return db.Fetch<ChatReportRow>(@"
SELECT r.* FROM ClubChatReport r JOIN ClubChannel c ON c.Id = r.ChannelId
 WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND r.State = N'Open' ORDER BY r.Id", clubId);
        }

        /// <summary>Öppna rapporter för en krets kanaler (kretsstyrelsens kö).</summary>
        public List<ChatReportRow> OpenReportsForRegion(int regionId)
        {
            using var db = _open();
            return db.Fetch<ChatReportRow>(@"
SELECT r.* FROM ClubChatReport r JOIN ClubChannel c ON c.Id = r.ChannelId
 WHERE c.OwnerType = N'Region' AND c.OwnerId = @0 AND r.State = N'Open' ORDER BY r.Id", regionId);
        }

        public ChatReportRow? GetReport(int reportId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatReportRow>("SELECT * FROM ClubChatReport WHERE Id = @0", reportId);
        }

        /// <summary>Styrelsens beslut. Removed tar bort meddelandet; Kept visar ett dolt meddelande igen. Bara en öppen rapport kan behandlas.</summary>
        public bool HandleReport(int reportId, int byMemberId, bool remove)
        {
            using var db = _open();
            var r = db.FirstOrDefault<ChatReportRow>("SELECT * FROM ClubChatReport WHERE Id = @0 AND State IN (N'Open', N'Escalated')", reportId);
            if (r == null) return false;
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
UPDATE ClubChatReport SET State = N'Handled', Outcome = @1, HandledByMemberId = @2, HandledDate = SYSDATETIME() WHERE Id = @0 AND State IN (N'Open', N'Escalated');
IF @1 = N'Removed' UPDATE ClubChatMessage SET DeletedDate = SYSDATETIME(), DeletedByMemberId = @2, DeletedReason = N'Report', Body = N'' WHERE Id = @3 AND DeletedDate IS NULL;
ELSE UPDATE ClubChatMessage SET HiddenDate = NULL WHERE Id = @3;
COMMIT TRANSACTION;", reportId, remove ? "Removed" : "Kept", byMemberId, r.MessageId);
            return true;
        }

        /// <summary>Öppna vanliga rapporter vars frist gått ut går vidare till sajtadmin. Returnerar de som eskalerades.</summary>
        public List<ChatReportRow> EscalateDue(DateTime now)
        {
            using var db = _open();
            // ⚠️ Inte "UPDATE … OUTPUT inserted.*" via Fetch: NPoco lägger ett eget SELECT framför en sats som inte börjar med SELECT, och då kördes aldrig UPDATE:n
            // (eskaleringen till sajtadmin efter sju dagar fungerade aldrig i 1a). Först SELECT, sedan ett villkorat UPDATE per rad.
            var due = db.Fetch<ChatReportRow>("SELECT * FROM ClubChatReport WHERE State = N'Open' AND Category <> N'Serious' AND DueDate <= @0 ORDER BY Id", now);
            var escalated = new List<ChatReportRow>();
            foreach (var r in due)
                if (db.Execute("UPDATE ClubChatReport SET State = N'Escalated', EscalatedDate = SYSDATETIME() WHERE Id = @0 AND State = N'Open'", r.Id) > 0)
                {
                    r.State = "Escalated";
                    escalated.Add(r);
                }
            return escalated;
        }

        /// <summary>Sajtadmins läsning av en rapport loggas i SiteAudit (append-only, bär aldrig text) som stödläge: ActedAsSupport = 1.</summary>
        public void AuditSupportRead(int ownerId, int actorMemberId, int reportId, string ownerType = "Club")
        {
            using var db = _open();
            db.Execute("INSERT INTO dbo.SiteAudit (OwnerType, OwnerId, ActorMemberId, ActedAsSupport, ObjectKind, ObjectId, Action, CreatedDate) VALUES (@3, @0, @1, 1, N'chat-report', @2, N'chat-report-read', SYSDATETIME())",
                ownerId, actorMemberId, reportId, ownerType);
        }

        /// <summary>Allvarliga/eskalerade rapporter som väntar på sajtadmin (inget är behandlat än).</summary>
        public List<ChatReportRow> EscalatedReports()
        {
            using var db = _open();
            return db.Fetch<ChatReportRow>("SELECT * FROM ClubChatReport WHERE State = N'Escalated' ORDER BY Id");
        }
    }
}
