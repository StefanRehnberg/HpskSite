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
