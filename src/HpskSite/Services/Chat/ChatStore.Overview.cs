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
