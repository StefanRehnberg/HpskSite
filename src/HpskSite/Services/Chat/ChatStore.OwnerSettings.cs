namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Kretsens chattinställningar (K1a), tabellen <c>ClubChatOwnerSetting</c>. Klubbens ligger kvar i <c>ClubChatSetting</c> (en sanning per ägare):
    /// metoderna här vägrar allt utom en krets, så att en klubb aldrig av misstag får en rad som ingen läser.
    /// </summary>
    public partial class ChatStore
    {
        private static void RequireRegion(ChatOwner owner)
        {
            if (owner.Type != ChatOwnerType.Region || owner.Id <= 0)
                throw new ArgumentException("Bara en krets har sina inställningar i ClubChatOwnerSetting.", nameof(owner));
        }

        /// <summary>Kretsens val; saknas raden gäller förvalen (bara styrelsen skapar, 12 månader).</summary>
        public ChatClubSettings GetRegionSettings(ChatOwner owner)
        {
            RequireRegion(owner);
            using var db = _open();
            return db.FirstOrDefault<ChatClubSettings>("SELECT WhoCanCreate, RetentionMonths FROM ClubChatOwnerSetting WHERE OwnerType = N'Region' AND OwnerId = @0", owner.Id)
                   ?? new ChatClubSettings();
        }

        public void SetRegionWhoCanCreate(ChatOwner owner, ChatWhoCanCreate who)
        {
            RequireRegion(owner);
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatOwnerSetting WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Region' AND OwnerId = @0)
    UPDATE ClubChatOwnerSetting SET WhoCanCreate = @1, UpdatedDate = SYSDATETIME() WHERE OwnerType = N'Region' AND OwnerId = @0;
ELSE
    INSERT INTO ClubChatOwnerSetting (OwnerType, OwnerId, WhoCanCreate) VALUES (N'Region', @0, @1);
COMMIT TRANSACTION;", owner.Id, who == ChatWhoCanCreate.Members ? "Members" : "Board");
        }

        /// <summary>Kretsens bildkvot i MB, eller null = förvalet.</summary>
        public int? GetRegionImageQuotaMb(ChatOwner owner)
        {
            RequireRegion(owner);
            using var db = _open();
            return db.FirstOrDefault<int?>("SELECT ImageQuotaMB FROM ClubChatOwnerSetting WHERE OwnerType = N'Region' AND OwnerId = @0", owner.Id);
        }

        public sealed class ChatRegionOverviewRow
        {
            public int RegionId { get; set; }
            public int ChannelsOpen { get; set; }
            public long ImageBytes { get; set; }
            public int? ImageQuotaOverrideMb { get; set; }
        }

        private sealed class RegionCountRow { public int RegionId { get; set; } public long N { get; set; } }
        private sealed class RegionQuotaRow { public int RegionId { get; set; } public int? ImageQuotaMB { get; set; } }

        /// <summary>Sajtadmins översikt över kretsarnas chatt: öppna kanaler, bilder och eventuell egen kvot, i tre frågor för ALLA kretsar. Bara antal, aldrig innehåll.</summary>
        public Dictionary<int, ChatRegionOverviewRow> OverviewByRegion()
        {
            using var db = _open();
            var rows = new Dictionary<int, ChatRegionOverviewRow>();
            ChatRegionOverviewRow Row(int id) { if (!rows.TryGetValue(id, out var r)) rows[id] = r = new ChatRegionOverviewRow { RegionId = id }; return r; }
            foreach (var k in db.Fetch<RegionCountRow>("SELECT c.OwnerId AS RegionId, COUNT_BIG(*) AS N FROM ClubChannel c WHERE c.OwnerType = N'Region' AND c.Kind = N'Custom' AND c.ClosedDate IS NULL GROUP BY c.OwnerId"))
                Row(k.RegionId).ChannelsOpen = (int)k.N;
            foreach (var k in db.Fetch<RegionCountRow>(@"
SELECT c.OwnerId AS RegionId, ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) AS N
  FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
 WHERE c.OwnerType = N'Region' AND i.DeletedDate IS NULL GROUP BY c.OwnerId"))
                Row(k.RegionId).ImageBytes = k.N;
            foreach (var q in db.Fetch<RegionQuotaRow>("SELECT OwnerId AS RegionId, ImageQuotaMB FROM ClubChatOwnerSetting WHERE OwnerType = N'Region'"))
                Row(q.RegionId).ImageQuotaOverrideMb = q.ImageQuotaMB;
            return rows;
        }

        public void SetRegionImageQuota(ChatOwner owner, int? mb)
        {
            RequireRegion(owner);
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatOwnerSetting WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Region' AND OwnerId = @0)
    UPDATE ClubChatOwnerSetting SET ImageQuotaMB = @1, UpdatedDate = SYSDATETIME() WHERE OwnerType = N'Region' AND OwnerId = @0;
ELSE
    INSERT INTO ClubChatOwnerSetting (OwnerType, OwnerId, ImageQuotaMB) VALUES (N'Region', @0, @1);
COMMIT TRANSACTION;", owner.Id, mb);
        }
    }
}
