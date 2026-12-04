namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Urval vid skapandet av en egen kanal: vilka som hör till ett urval, direkt tillägg (utan inbjudan) och de urval som följer med. Reglerna ligger i
    /// <see cref="ChatAudienceRules"/>; åldern/godkänd/låst prövas av anroparen (<see cref="ChatActors.EligibleAdults"/>). Alla urval avgränsas till AKTIVA
    /// medlemmar i klubben. ⚠️ Inget @@ROWCOUNT i NPoco-satser (läses som en parameter).
    /// </summary>
    public partial class ChatStore
    {
        private const string ActiveInClubSql = "ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')";

        public sealed class ChatTrainingGroupRow
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public List<int> MemberIds { get; set; } = new();
        }

        /// <summary>Aktiva medlemmar i klubben (underlag för "Hela klubben" och för räkningen per urval).</summary>
        public List<int> ActiveClubMemberIds(int clubId)
        {
            using var db = _open();
            return db.Fetch<int>($"SELECT cm.MemberId FROM ClubMembership cm WHERE cm.ClubId = @0 AND {ActiveInClubSql}", clubId);
        }

        /// <summary>Medlemmarna i ett urval (aktiva i klubben, ännu inte prövade mot godkänd/låst/18 år).</summary>
        public List<int> ResolveAudience(int clubId, ChatAudienceKind kind, int refId, string? refText)
        {
            using var db = _open();
            switch (kind)
            {
                case ChatAudienceKind.Club:
                    return db.Fetch<int>($"SELECT cm.MemberId FROM ClubMembership cm WHERE cm.ClubId = @0 AND {ActiveInClubSql}", clubId);
                case ChatAudienceKind.Board:
                    return db.Fetch<int>($@"SELECT DISTINCT b.MemberId FROM BoardRoles b JOIN ClubMembership cm ON cm.ClubId = @0 AND cm.MemberId = b.MemberId
 WHERE b.OwnerType = 0 AND b.OwnerId = @0 AND b.IsActive = 1 AND b.IsBoardMember = 1 AND {ActiveInClubSql}", clubId);
                case ChatAudienceKind.TrainingGroup:
                    return db.Fetch<int>($@"SELECT DISTINCT gm.MemberId FROM TrainingGroupMembers gm JOIN TrainingGroups g ON g.Id = gm.TrainingGroupId
 JOIN ClubMembership cm ON cm.ClubId = @0 AND cm.MemberId = gm.MemberId
 WHERE g.ClubId = @0 AND g.Id = @1 AND g.IsActive = 1 AND gm.IsActive = 1 AND {ActiveInClubSql}", clubId, refId);
                case ChatAudienceKind.MembershipType:
                    return db.Fetch<int>($"SELECT cm.MemberId FROM ClubMembership cm WHERE cm.ClubId = @0 AND cm.MembershipType = @1 AND {ActiveInClubSql}", clubId, refText ?? "");
                case ChatAudienceKind.NewMembers:
                    return db.Fetch<int>($"SELECT cm.MemberId FROM ClubMembership cm WHERE cm.ClubId = @0 AND cm.MemberSince >= DATEADD(MONTH, -@1, SYSDATETIME()) AND {ActiveInClubSql}", clubId, ChatAudienceRules.NewMemberMonths);
                default:
                    return new List<int>();
            }
        }

        /// <summary>Klubbens aktiva träningsgrupper med sina medlemmar (alla roller), för urvalslistan.</summary>
        public List<ChatTrainingGroupRow> TrainingGroupsOf(int clubId)
        {
            using var db = _open();
            var groups = db.Fetch<ChatTrainingGroupRow>("SELECT Id, Name FROM TrainingGroups WHERE ClubId = @0 AND IsActive = 1 ORDER BY Name", clubId);
            foreach (var g in groups) g.MemberIds = ResolveAudience(clubId, ChatAudienceKind.TrainingGroup, g.Id, null);
            return groups;
        }

        /// <summary>Medlemstyperna som används i klubben, med medlemmarna (aktiva), för urvalslistan.</summary>
        public Dictionary<string, List<int>> MembershipTypesOf(int clubId)
        {
            using var db = _open();
            return db.Fetch<(string T, int M)>($"SELECT cm.MembershipType, cm.MemberId FROM ClubMembership cm WHERE cm.ClubId = @0 AND cm.MembershipType IS NOT NULL AND cm.MembershipType <> N'' AND {ActiveInClubSql}", clubId)
                .GroupBy(x => x.T).ToDictionary(g => g.Key, g => g.Select(x => x.M).ToList());
        }

        /// <summary>
        /// Lägger till medlemmar DIREKT (utan inbjudan): rad Active med historik från nu. Den som lämnat eller tagits bort ur kanalen läggs aldrig till igen här
        /// (bara den som tidigare följt med ur klubben, <c>LeftClub</c>, och kommit tillbaka). Taket (500) prövas i satsen under lås på kanalraden. En systemrad berättar
        /// för kanalen hur många som lades till (<paramref name="announceKey"/>). Returnerar de som lades till.
        /// </summary>
        public List<int> AddMembersDirect(int channelId, IReadOnlyCollection<int> candidateIds, int byMemberId, string byName, string? announceKey)
        {
            using var db = _open();
            var existing = db.Fetch<ChatMemberRow>("SELECT * FROM ClubChannelMember WHERE ChannelId = @0", channelId).ToDictionary(r => r.MemberId);
            int occupied = existing.Values.Count(r => r.State is "Active" or "Invited");
            var addable = candidateIds.Distinct().Where(id => !existing.TryGetValue(id, out var r) || (r.State == "Removed" && r.EndedReason == "LeftClub")).ToList();
            var (take, _) = ChatAudienceRules.Fit(addable, ChatCustomChannelRules.MaxMembersPerChannel - occupied);
            if (take.Count == 0) return take;
            try
            {
                db.BeginTransaction();
                if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChannel WITH (UPDLOCK) WHERE Id = @0 AND Kind = N'Custom' AND ClosedDate IS NULL", channelId) == 0)
                {
                    db.AbortTransaction();
                    return new List<int>();
                }
                foreach (var id in take)
                {
                    db.Execute(@"
IF (SELECT COUNT(*) FROM ClubChannelMember WHERE ChannelId = @0 AND State IN (N'Active', N'Invited')) < @1
BEGIN
    IF EXISTS (SELECT 1 FROM ClubChannelMember WHERE ChannelId = @0 AND MemberId = @2)
        UPDATE ClubChannelMember SET State = N'Active', InvitedByMemberId = @3, InvitedDate = SYSDATETIME(), JoinedDate = SYSDATETIME(), EndedDate = NULL, EndedByMemberId = NULL, EndedReason = NULL
         WHERE ChannelId = @0 AND MemberId = @2 AND State = N'Removed' AND EndedReason = N'LeftClub';
    ELSE
        INSERT INTO ClubChannelMember (ChannelId, MemberId, State, InvitedByMemberId, JoinedDate) VALUES (@0, @2, N'Active', @3, SYSDATETIME());
END", channelId, ChatCustomChannelRules.MaxMembersPerChannel, id, byMemberId);
                }
                if (announceKey != null)
                {
                    db.Execute("INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, Kind, SystemKey) VALUES (@0, @1, @2, @3, N'System', @4);" + AdvanceLastMessageSql,
                        channelId, byMemberId, byName, take.Count.ToString(), announceKey);
                }
                db.CompleteTransaction();
                return take;
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
            {
                db.AbortTransaction();
                return new List<int>();   // en samtidig inbjudan hann före; nästa varv tar resten
            }
        }

        /// <summary>Sparar de urval som följer med (Hela klubben, träningsgrupper). Ett urval sparas en gång per kanal.</summary>
        public void SaveFollowedAudiences(int channelId, IEnumerable<(ChatAudienceKind Kind, int RefId)> audiences, int byMemberId)
        {
            using var db = _open();
            foreach (var (kind, refId) in audiences.Where(a => ChatAudienceRules.Follows(a.Kind)).Distinct())
            {
                db.Execute(@"
INSERT INTO ClubChannelAudience (ChannelId, Kind, RefId, AddedByMemberId)
SELECT @0, @1, @2, @3 WHERE NOT EXISTS (SELECT 1 FROM ClubChannelAudience WHERE ChannelId = @0 AND Kind = @1 AND RefId = @2);",
                    channelId, ChatAudienceRules.StoredKind(kind), kind == ChatAudienceKind.Club ? 0 : refId, byMemberId);
            }
        }

        public sealed class ChatFollowedAudience
        {
            public int ChannelId { get; set; }
            public int ClubId { get; set; }
            public string Kind { get; set; } = "";
            public int RefId { get; set; }
            public int? AddedByMemberId { get; set; }
        }

        /// <summary>Urvalen som följer med, för kanaler som fortfarande är öppna.</summary>
        public List<ChatFollowedAudience> FollowedAudiences()
        {
            using var db = _open();
            return db.Fetch<ChatFollowedAudience>(@"
SELECT a.ChannelId, c.OwnerId AS ClubId, a.Kind, a.RefId, a.AddedByMemberId
  FROM ClubChannelAudience a JOIN ClubChannel c ON c.Id = a.ChannelId
 WHERE c.OwnerType = N'Club' AND c.Kind = N'Custom' AND c.ClosedDate IS NULL");
        }
    }
}
