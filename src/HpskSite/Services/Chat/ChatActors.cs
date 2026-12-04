using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services.Chat
{
    /// <summary>Allt chattreglerna behöver veta om en medlem i en klubb, läst färskt vid VARJE anrop (aldrig cachat).</summary>
    public class ChatViewer
    {
        public int MemberId { get; init; }
        public int ClubId { get; init; }
        public string DisplayName { get; init; } = "";
        public ChatMemberFacts Facts { get; init; }
        public ChatAccessDecision Access => ChatAccess.Decide(Facts);
        public bool IsBoardMember { get; init; }
        public bool IsClubAdmin { get; init; }
        public bool ClubHasBoard { get; init; }
        public DateTime? MemberSince { get; init; }
        public DateTime? MembershipRowCreated { get; init; }
        public DateTime? BoardRoleAssigned { get; init; }

        public ChatViewerFacts ForChannel(bool isActiveChannelMember, bool isResponsibleMember)
            => new(Access, IsBoardMember, IsClubAdmin, isActiveChannelMember, isResponsibleMember, ClubHasBoard);
    }

    /// <summary>
    /// Bygger <see cref="ChatViewer"/> ur databasen: godkänd, låst, aktivt <c>ClubMembership</c> i just den klubben, ålder ur personnumret,
    /// styrelse (<c>BoardRoles.IsBoardMember</c>) och klubbadmin (den egna klubbens, inte sajt-/kretsadmin). Inget går via
    /// <c>ClubRosterService.Active</c> (den pivoterar medlemsegenskaper och räknar även ej godkända).
    /// </summary>
    public class ChatActors
    {
        private readonly IUmbracoDatabaseFactory _factory;
        private readonly MemberPropertyReader _props;
        private readonly AdminAuthorizationService _admin;

        public ChatActors(IUmbracoDatabaseFactory factory, MemberPropertyReader props, AdminAuthorizationService admin)
        {
            _factory = factory;
            _props = props;
            _admin = admin;
        }

        private sealed class MembershipFacts
        {
            public string? MembershipStatus { get; set; }
            public DateTime? MemberSince { get; set; }
            public DateTime? CreatedDate { get; set; }
        }

        private sealed class BoardFacts
        {
            public int Holders { get; set; }
            public int MineCount { get; set; }
            public DateTime? MineAssigned { get; set; }
        }

        /// <summary>
        /// Bulk: de av <paramref name="memberIds"/> som är godkända, ej låsta och vuxna enligt personnumret (för pushutskick). Medlemskapet
        /// har anroparen redan prövat (<c>ClubRosterService.ActiveMemberIds</c>). Samma regler som <see cref="ChatAccess"/>, utan klubbadminfrågan.
        /// </summary>
        public HashSet<int> EligibleAdults(IReadOnlyCollection<int> memberIds)
        {
            var ok = new HashSet<int>();
            if (memberIds.Count == 0) return ok;
            var locked = new HashSet<int>();
            HashSet<int> attested;
            using (var db = _factory.CreateDatabase())
            {
                foreach (var chunk in memberIds.Chunk(1000))
                    foreach (var id in db.Fetch<int>("SELECT nodeId FROM cmsMember WHERE nodeId IN (@0) AND isLockedOut = 1", chunk)) locked.Add(id);
                attested = ChatStore.AttestedIn(db, memberIds);
            }
            var today = DateOnly.FromDateTime(DateTime.Now);
            foreach (var row in _props.Read(new[] { "personNumber" }, memberIds, approvedOnly: true))
                if (!locked.Contains(row.Id) && ChatAge.Evaluate(row.Get("personNumber"), today, attested.Contains(row.Id)).Status == ChatAgeStatus.Adult) ok.Add(row.Id);
            return ok;
        }

        public sealed record ReachFact(int MemberId, string Name, bool Approved, bool Locked, ChatAgeStatus Age);

        /// <summary>
        /// Bulk för räckviddskortet: godkänd/låst/ålder per medlem (medlemskapet har anroparen redan prövat). Samma åldersfunktion som
        /// <see cref="ChatAccess"/>; personnumret lämnar aldrig den här klassen — bara statusen och namnet.
        /// </summary>
        public List<ReachFact> ReachFacts(IReadOnlyCollection<int> memberIds)
        {
            var result = new List<ReachFact>();
            if (memberIds.Count == 0) return result;
            var locked = new HashSet<int>();
            HashSet<int> attested;
            using (var db = _factory.CreateDatabase())
            {
                foreach (var chunk in memberIds.Chunk(1000))
                    foreach (var id in db.Fetch<int>("SELECT nodeId FROM cmsMember WHERE nodeId IN (@0) AND isLockedOut = 1", chunk)) locked.Add(id);
                attested = ChatStore.AttestedIn(db, memberIds);
            }
            var today = DateOnly.FromDateTime(DateTime.Now);
            foreach (var row in _props.Read(new[] { "personNumber" }, memberIds))
                result.Add(new ReachFact(row.Id, row.Name, row.IsApproved, locked.Contains(row.Id), ChatAge.Evaluate(row.Get("personNumber"), today, attested.Contains(row.Id)).Status));
            return result;
        }

        public async Task<ChatViewer?> ResolveAsync(int memberId, int clubId)
        {
            if (memberId <= 0 || clubId <= 0) return null;
            var row = _props.Read(new[] { "personNumber" }, new[] { memberId }).FirstOrDefault();
            if (row == null) return null;

            bool locked, active, attested;
            MembershipFacts? ms;
            BoardFacts board;
            using (var db = _factory.CreateDatabase())
            {
                locked = db.ExecuteScalar<int?>("SELECT CASE WHEN isLockedOut = 1 THEN 1 ELSE 0 END FROM cmsMember WHERE nodeId = @0", memberId) != 0;
                attested = ChatStore.AttestedIn(db, new[] { memberId }).Contains(memberId);
                // Okänd medlem (ingen cmsMember-rad) behandlas som låst: fail closed.
                ms = db.FirstOrDefault<MembershipFacts>("SELECT MembershipStatus, MemberSince, CreatedDate FROM ClubMembership WHERE MemberId = @0 AND ClubId = @1", memberId, clubId);
                active = ms != null && ms.MembershipStatus != "Utträdd" && ms.MembershipStatus != "Avliden";
                board = db.First<BoardFacts>(@"
SELECT COUNT(DISTINCT MemberId) AS Holders,
       SUM(CASE WHEN MemberId = @1 THEN 1 ELSE 0 END) AS MineCount,
       MAX(CASE WHEN MemberId = @1 THEN AssignedDate END) AS MineAssigned
  FROM BoardRoles WHERE OwnerType = 0 AND OwnerId = @0 AND IsActive = 1 AND IsBoardMember = 1", clubId, memberId);
            }

            var age = ChatAge.Evaluate(row.Get("personNumber"), DateOnly.FromDateTime(DateTime.Now), attested);
            var facts = new ChatMemberFacts(row.IsApproved, locked, active, age);
            bool isClubAdmin = await _admin.IsOwnClubAdmin(clubId);

            return new ChatViewer
            {
                MemberId = memberId,
                ClubId = clubId,
                DisplayName = row.DisplayName,
                Facts = facts,
                IsBoardMember = board.MineCount > 0,
                IsClubAdmin = isClubAdmin,
                ClubHasBoard = board.Holders > 0,
                MemberSince = ms?.MemberSince,
                MembershipRowCreated = ms?.CreatedDate,
                BoardRoleAssigned = board.MineAssigned,
            };
        }
    }
}
