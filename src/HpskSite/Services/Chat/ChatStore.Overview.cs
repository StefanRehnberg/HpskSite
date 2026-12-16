namespace HpskSite.Services.Chat
{
    /// <summary>Sajtadmins översikt: vad chatten gör i varje klubb. Ren läsning, en rad per klubb som har något i chatten. Innehåll läses aldrig, bara antal.</summary>
    public partial class ChatStore
    {
        public class ChatClubOverviewRow
        {
            public int ClubId { get; set; }
            public bool ClubChannelOpened { get; set; }
            public bool BoardChannelOpened { get; set; }
            public int CustomOpen { get; set; }
            public int Messages30Days { get; set; }
            public int ReportsOpen { get; set; }
            public int ReportsEscalated { get; set; }
            public long ImageBytes { get; set; }
            public int RetentionMonths { get; set; } = 12;
            public int? ImageQuotaOverrideMb { get; set; }
        }

        private class ClubCount { public int ClubId { get; set; } public long N { get; set; } }
        private class ClubKindCounts { public int ClubId { get; set; } public int ClubKind { get; set; } public int BoardKind { get; set; } public int CustomOpen { get; set; } }
        private class ClubSettingRow { public int ClubId { get; set; } public int RetentionMonths { get; set; } public int? ImageQuotaMB { get; set; } }

        /// <summary>En rad per kanal i klubbens översikt (klubbadmin och styrelse): bara antal och namn, aldrig meddelandeinnehåll.</summary>
        public class ChatChannelOverviewRow
        {
            public int Id { get; set; }
            public string Kind { get; set; } = "";
            public string Name { get; set; } = "";
            public string WriteMode { get; set; } = "";
            public bool ShowReadCount { get; set; }
            public DateTime CreatedDate { get; set; }
            public DateTime? ClosedDate { get; set; }
            public int? MemberCount { get; set; }
            public int Invited { get; set; }
            public string? ResponsibleKind { get; set; }
            public int? ResponsibleMemberId { get; set; }
            public string? AcceptedByName { get; set; }
            public int Messages { get; set; }
            public int Messages30Days { get; set; }
            public DateTime? LastMessage { get; set; }
        }

        public List<ChatChannelOverviewRow> ChannelOverview(int clubId) => ChannelOverviewFor("Club", clubId);

        /// <summary>Kretsens kanaler i samma form som klubbens (kretsens adminflik Kretschatt). Id:t är kretsens nod-id, aldrig ett klubbid.</summary>
        public List<ChatChannelOverviewRow> ChannelOverviewRegion(int regionId) => ChannelOverviewFor("Region", regionId);

        private List<ChatChannelOverviewRow> ChannelOverviewFor(string ownerType, int ownerId)
        {
            using var db = _open();
            return db.Fetch<ChatChannelOverviewRow>(@"
SELECT c.Id, c.Kind, c.Name, c.WriteMode, c.ShowReadCount, c.CreatedDate, c.ClosedDate,
       CASE WHEN c.Kind = N'Custom' THEN (SELECT COUNT(*) FROM ClubChannelMember m WHERE m.ChannelId = c.Id AND m.State = N'Active') END AS MemberCount,
       (SELECT COUNT(*) FROM ClubChannelMember m WHERE m.ChannelId = c.Id AND m.State = N'Invited') AS Invited,
       r.ResponsibleKind, r.ResponsibleMemberId, r.AcceptedByName,
       (SELECT COUNT(*) FROM ClubChatMessage x WHERE x.ChannelId = c.Id AND x.Kind = N'User' AND x.DeletedDate IS NULL) AS Messages,
       (SELECT COUNT(*) FROM ClubChatMessage x WHERE x.ChannelId = c.Id AND x.Kind = N'User' AND x.DeletedDate IS NULL AND x.CreatedDate >= DATEADD(DAY, -30, SYSDATETIME())) AS Messages30Days,
       (SELECT MAX(x.CreatedDate) FROM ClubChatMessage x WHERE x.ChannelId = c.Id AND x.Kind = N'User' AND x.DeletedDate IS NULL) AS LastMessage
  FROM ClubChannel c LEFT JOIN ClubChannelResponsibility r ON r.ChannelId = c.Id AND r.EndedDate IS NULL
 WHERE c.OwnerType = @0 AND c.OwnerId = @1
 ORDER BY CASE c.Kind WHEN N'Club' THEN 0 WHEN N'Region' THEN 0 WHEN N'Board' THEN 1 WHEN N'RegionBoard' THEN 1 ELSE 2 END, c.Name", ownerType, ownerId);
        }

        public Dictionary<int, ChatClubOverviewRow> OverviewByClub()
        {
            using var db = _open();
            var rows = new Dictionary<int, ChatClubOverviewRow>();
            ChatClubOverviewRow Row(int clubId) { if (!rows.TryGetValue(clubId, out var r)) rows[clubId] = r = new ChatClubOverviewRow { ClubId = clubId }; return r; }

            foreach (var k in db.Fetch<ClubKindCounts>(@"
SELECT c.OwnerId AS ClubId,
       SUM(CASE WHEN c.Kind = N'Club' THEN 1 ELSE 0 END) AS ClubKind,
       SUM(CASE WHEN c.Kind = N'Board' THEN 1 ELSE 0 END) AS BoardKind,
       SUM(CASE WHEN c.Kind = N'Custom' AND c.ClosedDate IS NULL THEN 1 ELSE 0 END) AS CustomOpen
  FROM ClubChannel c WHERE c.OwnerType = N'Club' GROUP BY c.OwnerId"))
            { var r = Row(k.ClubId); r.ClubChannelOpened = k.ClubKind > 0; r.BoardChannelOpened = k.BoardKind > 0; r.CustomOpen = k.CustomOpen; }

            foreach (var m in db.Fetch<ClubCount>(@"
SELECT c.OwnerId AS ClubId, COUNT_BIG(*) AS N
  FROM ClubChatMessage m JOIN ClubChannel c ON c.Id = m.ChannelId
 WHERE c.OwnerType = N'Club' AND m.Kind = N'User' AND m.DeletedDate IS NULL AND m.CreatedDate >= DATEADD(DAY, -30, SYSDATETIME())
 GROUP BY c.OwnerId"))
                Row(m.ClubId).Messages30Days = (int)Math.Min(m.N, int.MaxValue);

            foreach (var m in db.Fetch<ClubCount>(@"
SELECT c.OwnerId AS ClubId, COUNT_BIG(*) AS N
  FROM ClubChatReport r JOIN ClubChannel c ON c.Id = r.ChannelId
 WHERE c.OwnerType = N'Club' AND r.State = N'Open' GROUP BY c.OwnerId"))
                Row(m.ClubId).ReportsOpen = (int)m.N;

            foreach (var m in db.Fetch<ClubCount>(@"
SELECT c.OwnerId AS ClubId, COUNT_BIG(*) AS N
  FROM ClubChatReport r JOIN ClubChannel c ON c.Id = r.ChannelId
 WHERE c.OwnerType = N'Club' AND r.State = N'Escalated' GROUP BY c.OwnerId"))
                Row(m.ClubId).ReportsEscalated = (int)m.N;

            foreach (var m in db.Fetch<ClubCount>(@"
SELECT c.OwnerId AS ClubId, ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) AS N
  FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
 WHERE c.OwnerType = N'Club' AND i.DeletedDate IS NULL GROUP BY c.OwnerId"))
                Row(m.ClubId).ImageBytes = m.N;

            foreach (var s in db.Fetch<ClubSettingRow>("SELECT ClubId, RetentionMonths, ImageQuotaMB FROM ClubChatSetting"))
            { var r = Row(s.ClubId); r.RetentionMonths = s.RetentionMonths; r.ImageQuotaOverrideMb = s.ImageQuotaMB; }

            return rows;
        }
    }
}
