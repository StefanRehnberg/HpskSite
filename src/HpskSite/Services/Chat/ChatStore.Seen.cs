namespace HpskSite.Services.Chat
{
    /// <summary>
    /// "Sett av": hur många (och vilka) som sett ett meddelande. Allt härleds ur läsmarkören (<c>ChannelReadMarker.LastReadMessageId</c>), som redan flyttas fram när
    /// kanalen är öppen och synlig, så ingenting nytt lagras per läsning. En medlem räknas bara om hen KUNDE se meddelandet: aktiv i klubben, och för
    /// meddelandet inte före historikgolvet (samma regler som <see cref="ChatChannelRules.HistoryFloor"/>: klubbens golv, i en egen kanal dagen man gick med, i
    /// styrelsekanalen också dagen man blev ledamot) och, för Styrelsen/en egen kanal, fortfarande med där. Författaren räknas aldrig.
    /// ⚠️ Markören flyttas till kanalens SENASTE meddelande när någon öppnar den, även för äldre meddelanden hen inte får se; därför prövas golvet här.
    /// </summary>
    public partial class ChatStore
    {
        private const string ClubFloorSql = "(CASE WHEN cm.MemberSince IS NOT NULL AND cm.MemberSince > cm.CreatedDate THEN cm.MemberSince ELSE cm.CreatedDate END)";

        /// <summary>FROM + WHERE som båda frågorna delar. @0 = kanal, @1 = klubb, @2 = kanalens sort (Club|Board|Custom), @3 = meddelande-id:n.</summary>
        private const string SeenFromWhereSql = @"
  FROM ClubChatMessage m
  JOIN ChannelReadMarker k ON k.ChannelId = m.ChannelId AND k.LastReadMessageId >= m.Id AND (m.AuthorMemberId IS NULL OR k.MemberId <> m.AuthorMemberId)
  JOIN ClubMembership cm ON cm.ClubId = @1 AND cm.MemberId = k.MemberId AND ISNULL(cm.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
  LEFT JOIN ClubChannelMember x ON x.ChannelId = m.ChannelId AND x.MemberId = k.MemberId AND x.State = N'Active'
 WHERE m.ChannelId = @0 AND m.Id IN (@3) AND m.Kind <> N'System' AND m.DeletedDate IS NULL AND m.HiddenDate IS NULL
   AND (
        (@2 = N'Custom' AND x.Id IS NOT NULL AND x.JoinedDate IS NOT NULL AND m.CreatedDate >= x.JoinedDate)
     OR (@2 = N'Club' AND m.CreatedDate >= " + ClubFloorSql + @")
     OR (@2 = N'Board' AND m.CreatedDate >= " + ClubFloorSql + @"
         AND EXISTS (SELECT 1 FROM BoardRoles b WHERE b.OwnerType = 0 AND b.OwnerId = @1 AND b.MemberId = k.MemberId AND b.IsActive = 1 AND b.IsBoardMember = 1)
         AND m.CreatedDate >= ISNULL((SELECT MAX(b.AssignedDate) FROM BoardRoles b WHERE b.OwnerType = 0 AND b.OwnerId = @1 AND b.MemberId = k.MemberId AND b.IsActive = 1 AND b.IsBoardMember = 1), '19000101'))
   )";

        /// <summary>
        /// Samma fråga för en KRETS kanaler. @1 = kretsens id (aldrig ett klubbid). Medlemmen räknas bara om hen har ett aktivt medlemskap i NÅGON av kretsens klubbar
        /// (samma regel och samma val av medlemskapsrad som <c>ChatActors.ResolveRegionAsync</c>: den med äldst MemberSince), och golvet följer kanalens sort:
        /// Hela kretsen = medlemskapets golv, Kretsstyrelsen = också dagen hen blev ledamot (<c>BoardRoles OwnerType 1</c>), en egen kanal = dagen hen gick med.
        /// </summary>
        private const string SeenRegionFromWhereSql = @"
  FROM ClubChatMessage m
  JOIN ChannelReadMarker k ON k.ChannelId = m.ChannelId AND k.LastReadMessageId >= m.Id AND (m.AuthorMemberId IS NULL OR k.MemberId <> m.AuthorMemberId)
  CROSS APPLY (SELECT TOP 1 c2.MemberSince, c2.CreatedDate FROM ClubMembership c2
                WHERE c2.MemberId = k.MemberId AND ISNULL(c2.MembershipStatus, N'') NOT IN (N'Utträdd', N'Avliden')
                  AND EXISTS (SELECT 1 FROM umbracoNode club JOIN umbracoNode hub ON hub.id = club.parentID WHERE club.id = c2.ClubId AND club.trashed = 0 AND hub.parentID = @1)
                ORDER BY c2.MemberSince) cm
  LEFT JOIN ClubChannelMember x ON x.ChannelId = m.ChannelId AND x.MemberId = k.MemberId AND x.State = N'Active'
 WHERE m.ChannelId = @0 AND m.Id IN (@3) AND m.Kind <> N'System' AND m.DeletedDate IS NULL AND m.HiddenDate IS NULL
   AND (
        (@2 = N'Custom' AND x.Id IS NOT NULL AND x.JoinedDate IS NOT NULL AND m.CreatedDate >= x.JoinedDate)
     OR (@2 = N'Region' AND m.CreatedDate >= " + ClubFloorSql + @")
     OR (@2 = N'RegionBoard' AND m.CreatedDate >= " + ClubFloorSql + @"
         AND EXISTS (SELECT 1 FROM BoardRoles b WHERE b.OwnerType = 1 AND b.OwnerId = @1 AND b.MemberId = k.MemberId AND b.IsActive = 1 AND b.IsBoardMember = 1)
         AND m.CreatedDate >= ISNULL((SELECT MAX(b.AssignedDate) FROM BoardRoles b WHERE b.OwnerType = 1 AND b.OwnerId = @1 AND b.MemberId = k.MemberId AND b.IsActive = 1 AND b.IsBoardMember = 1), '19000101'))
   )";

        private sealed class SeenCountRow { public int MessageId { get; set; } public int N { get; set; } }

        /// <summary>Vilken fråga och vilka sorter som gäller för kanalens ägare. Null = ägaren/sorten har ingen "sett av".</summary>
        private static string? SeenSqlFor(string ownerType, string kind)
            => ownerType == "Region" ? (kind is "Region" or "RegionBoard" or "Custom" ? SeenRegionFromWhereSql : null)
             : ownerType == "Club" ? (kind is "Club" or "Board" or "Custom" ? SeenFromWhereSql : null)
             : null;

        /// <summary>Antal som sett varje meddelande, i EN fråga per sida. Meddelanden som ingen sett saknas i svaret (= 0). Bara antal, aldrig namn. <paramref name="ownerId"/> är klubbens ELLER kretsens id, efter <paramref name="ownerType"/>.</summary>
        public Dictionary<int, int> SeenCounts(int channelId, string ownerType, int ownerId, string kind, IReadOnlyCollection<int> messageIds)
        {
            var result = new Dictionary<int, int>();
            var sql = SeenSqlFor(ownerType, kind);
            if (messageIds.Count == 0 || sql == null) return result;
            using var db = _open();
            foreach (var chunk in messageIds.Chunk(1000))
                foreach (var r in db.Fetch<SeenCountRow>("SELECT m.Id AS MessageId, COUNT(*) AS N" + sql + " GROUP BY m.Id", channelId, ownerId, kind, chunk))
                    result[r.MessageId] = r.N;
            return result;
        }

        /// <summary>Vilka som sett ett meddelande (medlems-id:n). Anroparen har prövat att betraktaren får se namnen.</summary>
        public List<int> SeenByMemberIds(int channelId, string ownerType, int ownerId, string kind, int messageId)
        {
            var sql = SeenSqlFor(ownerType, kind);
            if (sql == null) return new List<int>();
            using var db = _open();
            return db.Fetch<int>("SELECT k.MemberId" + sql, channelId, ownerId, kind, new[] { messageId });
        }

        /// <summary>Slår på eller av "Sett av" för en kanal.</summary>
        public void SetShowReadCount(int channelId, bool show)
        {
            using var db = _open();
            db.Execute("UPDATE ClubChannel SET ShowReadCount = @1 WHERE Id = @0", channelId, show);
        }
    }
}
