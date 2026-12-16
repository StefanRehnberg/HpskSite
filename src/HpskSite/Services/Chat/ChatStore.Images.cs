using NPoco;

namespace HpskSite.Services.Chat
{
    [TableName("ClubChatImage")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatImageRow
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }
        public int? MessageId { get; set; }
        public string StoredName { get; set; } = "";
        public string ContentType { get; set; } = "";
        /// <summary>Bildens och miniatyrens byte tillsammans: det är vad klubbens kvot räknar.</summary>
        public long Size { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public byte[] ContentHash { get; set; } = Array.Empty<byte>();
        public int? UploadedByMemberId { get; set; }
        public DateTime UploadedDate { get; set; }
        public DateTime? DeletedDate { get; set; }
    }

    /// <summary>Raderar en bilds filer ur lagringen (bild och miniatyr). Returnerar true när filerna är borta (eller aldrig fanns).</summary>
    public delegate Task<bool> ChatImageFileDeleter(string storedName, string contentType);

    /// <summary>
    /// Chattbilder i databasen (1b-3). Bildraden skrivs FÖRE filen (en krasch lämnar en rad utan fil som städas, aldrig en fil utan rad) och raderas EFTER filen
    /// (<c>DeleteAsync</c> först, sedan raden). Kopplingen till meddelandet är en villkorad sats i samma transaktion som meddelandet, så en bild hamnar i högst ett
    /// meddelande och bara i uppladdarens egen kanal. Kvoten prövas under lås på klubbens inställningsrad (två samtidiga uppladdningar kan inte båda ta sista platsen).
    /// </summary>
    public partial class ChatStore
    {
        public sealed class ChatImageViewRow
        {
            public int Id { get; set; }
            public int ChannelId { get; set; }
            public int? MessageId { get; set; }
            public string StoredName { get; set; } = "";
            public string ContentType { get; set; } = "";
            public byte[] ContentHash { get; set; } = Array.Empty<byte>();
            public int? UploadedByMemberId { get; set; }
            public DateTime? MessageCreated { get; set; }
            public int MessageGone { get; set; }
        }

        public int? GetImageQuotaOverrideMb(int clubId)
        {
            using var db = _open();
            return db.FirstOrDefault<int?>("SELECT ImageQuotaMB FROM ClubChatSetting WHERE ClubId = @0", clubId);
        }

        public void SetImageQuota(int clubId, int? mb)
        {
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatSetting WITH (UPDLOCK, HOLDLOCK) WHERE ClubId = @0)
    UPDATE ClubChatSetting SET ImageQuotaMB = @1, UpdatedDate = SYSDATETIME() WHERE ClubId = @0;
ELSE
    INSERT INTO ClubChatSetting (ClubId, ImageQuotaMB) VALUES (@0, @1);
COMMIT TRANSACTION;", clubId, mb);
        }

        /// <summary>Det klubbens levande bilder (och miniatyrer) tar, i byte.</summary>
        public long ImageUsageBytes(int clubId)
        {
            using var db = _open();
            return db.ExecuteScalar<long>(@"
SELECT ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
 WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND i.DeletedDate IS NULL", clubId);
        }

        /// <summary>
        /// Skriver bildraden (ännu inte kopplad till något meddelande) om klubbens kvot räcker. Prövningen och raden sker under lås på klubbens inställningsrad.
        /// Returnerar bildens id, eller -1 när kvoten är full.
        /// </summary>
        public int InsertImage(int clubId, int channelId, int uploaderId, long quotaBytes, string storedName, string contentType, long size, int width, int height, byte[] hash)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChatSetting WITH (UPDLOCK, HOLDLOCK) WHERE ClubId = @0) INSERT INTO ClubChatSetting (ClubId) VALUES (@0);
DECLARE @@used BIGINT = (SELECT ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
                          WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND i.DeletedDate IS NULL);
IF @@used + @1 > @2 BEGIN ROLLBACK TRANSACTION; SELECT -1; RETURN; END
INSERT INTO ClubChatImage (ChannelId, StoredName, ContentType, Size, Width, Height, ContentHash, UploadedByMemberId) VALUES (@3, @4, @5, @1, @6, @7, @8, @9);
DECLARE @@id INT = CAST(SCOPE_IDENTITY() AS INT);
COMMIT TRANSACTION;
SELECT @@id;", clubId, size, quotaBytes, channelId, storedName, contentType, width, height, hash, uploaderId);
        }

        /// <summary>Det kretsens levande bilder (och miniatyrer) tar, i byte. Kretsens id, aldrig ett klubbid.</summary>
        public long ImageUsageBytesRegion(int regionId)
        {
            using var db = _open();
            return db.ExecuteScalar<long>(@"
SELECT ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
 WHERE c.OwnerType = N'Region' AND c.OwnerId = @0 AND i.DeletedDate IS NULL", regionId);
        }

        /// <summary>
        /// Som <see cref="InsertImage"/> men för en kretskanal: kvoten prövas under lås på KRETSENS inställningsrad (<c>ClubChatOwnerSetting</c>), aldrig på en klubbrad.
        /// Returnerar bildens id, eller -1 när kretsens kvot är full.
        /// </summary>
        public int InsertImageRegion(int regionId, int channelId, int uploaderId, long quotaBytes, string storedName, string contentType, long size, int width, int height, byte[] hash)
        {
            using var db = _open();
            return db.ExecuteScalar<int>(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChatOwnerSetting WITH (UPDLOCK, HOLDLOCK) WHERE OwnerType = N'Region' AND OwnerId = @0) INSERT INTO ClubChatOwnerSetting (OwnerType, OwnerId) VALUES (N'Region', @0);
DECLARE @@used BIGINT = (SELECT ISNULL(SUM(CAST(i.Size AS BIGINT)), 0) FROM ClubChatImage i JOIN ClubChannel c ON c.Id = i.ChannelId
                          WHERE c.OwnerType = N'Region' AND c.OwnerId = @0 AND i.DeletedDate IS NULL);
IF @@used + @1 > @2 BEGIN ROLLBACK TRANSACTION; SELECT -1; RETURN; END
INSERT INTO ClubChatImage (ChannelId, StoredName, ContentType, Size, Width, Height, ContentHash, UploadedByMemberId) VALUES (@3, @4, @5, @1, @6, @7, @8, @9);
DECLARE @@id INT = CAST(SCOPE_IDENTITY() AS INT);
COMMIT TRANSACTION;
SELECT @@id;", regionId, size, quotaBytes, channelId, storedName, contentType, width, height, hash, uploaderId);
        }

        /// <summary>Tar bort en bildrad som aldrig kopplades till ett meddelande (filen är redan borta eller skrevs aldrig).</summary>
        public bool DeleteUnsentImageRow(int imageId)
        {
            using var db = _open();
            return db.Execute("DELETE FROM ClubChatImage WHERE Id = @0 AND MessageId IS NULL", imageId) > 0;
        }

        public ChatImageRow? GetImage(int imageId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatImageRow>("SELECT * FROM ClubChatImage WHERE Id = @0", imageId);
        }

        /// <summary>
        /// Allt serveringen behöver i EN rad: bildens kanal, om den är skickad och när meddelandet skrevs, och om meddelandet är borttaget eller dolt. En bild vars fil
        /// är borta (<c>DeletedDate</c>) serveras aldrig.
        /// </summary>
        public ChatImageViewRow? ImageView(int imageId)
        {
            using var db = _open();
            return db.FirstOrDefault<ChatImageViewRow>(@"
SELECT i.Id, i.ChannelId, i.MessageId, i.StoredName, i.ContentType, i.ContentHash, i.UploadedByMemberId, m.CreatedDate AS MessageCreated,
       CASE WHEN m.Id IS NOT NULL AND (m.DeletedDate IS NOT NULL OR m.HiddenDate IS NOT NULL) THEN 1 ELSE 0 END AS MessageGone
  FROM ClubChatImage i LEFT JOIN ClubChatMessage m ON m.ChannelId = i.ChannelId AND m.Id = i.MessageId
 WHERE i.Id = @0 AND i.DeletedDate IS NULL", imageId);
        }

        public sealed class ChatMessageImageRow
        {
            public int MessageId { get; set; }
            public int ImageId { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
        }

        /// <summary>Bilderna (id och mått, aldrig filnamn) för en sida meddelanden i en kanal.</summary>
        public Dictionary<int, ChatMessageImageRow> ImagesFor(int channelId, IReadOnlyCollection<int> messageIds)
        {
            var result = new Dictionary<int, ChatMessageImageRow>();
            if (messageIds.Count == 0) return result;
            using var db = _open();
            foreach (var chunk in messageIds.Chunk(1000))
                foreach (var r in db.Fetch<ChatMessageImageRow>(
                    "SELECT MessageId, Id AS ImageId, Width, Height FROM ClubChatImage WHERE ChannelId = @0 AND MessageId IN (@1) AND DeletedDate IS NULL", channelId, chunk))
                    result[r.MessageId] = r;
            return result;
        }

        /// <summary>
        /// Sparar meddelandet och kopplar den uppladdade bilden till det, i EN transaktion, och flyttar kanalens <c>LastMessageId</c> framåt. Kopplingen prövar att bilden
        /// är uppladdarens egen, ligger i samma kanal, inte är skickad förut och inte är borttagen; annars rullas allt tillbaka (<c>Linked = false</c>). Samma
        /// (kanal, författare, nonce) två gånger ger det första meddelandets id och <c>Duplicate = true</c>: då ska anroparen ta bort den nyss uppladdade bilden.
        /// </summary>
        public (int MessageId, bool Duplicate, bool Linked) PostWithImage(int channelId, int authorMemberId, string authorName, string body, string? nonce, int imageId)
        {
            using var db = _open();
            if (!string.IsNullOrEmpty(nonce))
            {
                var existing = db.FirstOrDefault<int?>("SELECT Id FROM ClubChatMessage WHERE ChannelId = @0 AND AuthorMemberId = @1 AND ClientNonce = @2", channelId, authorMemberId, nonce);
                if (existing.HasValue) return (existing.Value, true, true);
            }
            try
            {
                var id = db.ExecuteScalar<int>($@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM ClubChatImage WITH (UPDLOCK, HOLDLOCK) WHERE Id = @5 AND ChannelId = @0 AND UploadedByMemberId = @1 AND MessageId IS NULL AND DeletedDate IS NULL)
BEGIN ROLLBACK TRANSACTION; SELECT -1; RETURN; END
INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, ClientNonce) VALUES (@0, @1, @2, @3, @4);
DECLARE @@mid INT = CAST(SCOPE_IDENTITY() AS INT);
UPDATE ClubChatImage SET MessageId = @@mid WHERE Id = @5;
{AdvanceLastMessageSql.Replace("SCOPE_IDENTITY()", "@@mid")}
COMMIT TRANSACTION;
SELECT @@mid;", channelId, authorMemberId, authorName, body, string.IsNullOrEmpty(nonce) ? null : nonce, imageId);
                return id < 0 ? (0, false, false) : (id, false, true);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627 && !string.IsNullOrEmpty(nonce))
            {
                var id = db.First<int>("SELECT Id FROM ClubChatMessage WHERE ChannelId = @0 AND AuthorMemberId = @1 AND ClientNonce = @2", channelId, authorMemberId, nonce);
                return (id, true, true);
            }
        }

        /// <summary>Bilder som kan dö nu: borttagna meddelandens bilder och bilder som aldrig skickades (äldre än <see cref="ChatImageRules.UnsentMaxAgeHours"/>), utom de en rapport pekar på.</summary>
        private List<ChatImageRow> DeadImages(NPoco.IDatabase db, int take)
            => db.Fetch<ChatImageRow>($@"
SELECT TOP ({take}) i.* FROM ClubChatImage i
 WHERE i.DeletedDate IS NULL
   AND ((i.MessageId IS NULL AND i.UploadedDate < DATEADD(HOUR, -@0, SYSDATETIME()))
        OR EXISTS (SELECT 1 FROM ClubChatMessage m WHERE m.ChannelId = i.ChannelId AND m.Id = i.MessageId AND m.DeletedDate IS NOT NULL))
   AND NOT EXISTS (SELECT 1 FROM ClubChatReport r WHERE r.ImageId = i.Id)
 ORDER BY i.Id", ChatImageRules.UnsentMaxAgeHours);
    }
}
