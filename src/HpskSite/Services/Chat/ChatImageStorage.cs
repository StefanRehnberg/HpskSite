using HpskSite.Services.Storage;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Chattbildernas filer i det privata området <see cref="FileStoreAreas.ClubChatImages"/> (<see cref="IFileStore"/>: disk eller blobb, aldrig en egen sökväg).
    /// Filnamnet är en slumpad hex-sträng ur bildraden, aldrig något klienten bestämt. En bild har en huvudfil och, när den är större än miniatyren, en liten
    /// förhandsbild (<c>_s</c>) som görs vid uppladdningen så att den inte behöver avkodas igen vid varje visning.
    /// </summary>
    public class ChatImageStorage
    {
        private readonly IFileStore _files;
        public ChatImageStorage(IFileStore files) => _files = files;

        /// <summary>Bildens och miniatyrens byte tillsammans: det är vad klubbens kvot räknar.</summary>
        public static long StoredBytes(ChatImageProcessed img) => img.Main.Length + (ReferenceEquals(img.Main, img.Thumb) ? 0 : img.Thumb.Length);

        public async Task SaveAsync(string storedName, ChatImageProcessed img, CancellationToken ct = default)
        {
            if (!ChatImageRules.IsValidStoredName(storedName)) throw new ArgumentException("Ogiltigt lagringsnamn.", nameof(storedName));
            await _files.SaveAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, img.ContentType), new MemoryStream(img.Main), ct);
            if (!ReferenceEquals(img.Main, img.Thumb))
                await _files.SaveAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, img.ContentType, thumb: true), new MemoryStream(img.Thumb), ct);
        }

        /// <summary>Öppnar bilden (eller miniatyren, som faller tillbaka på huvudfilen när ingen finns). Null = filen saknas.</summary>
        public async Task<Stream?> OpenAsync(string storedName, string contentType, bool thumb, CancellationToken ct = default)
        {
            if (!ChatImageRules.IsValidStoredName(storedName)) return null;
            if (thumb)
            {
                var s = await _files.OpenReadAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, contentType, thumb: true), ct);
                if (s != null) return s;
            }
            return await _files.OpenReadAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, contentType), ct);
        }

        /// <summary>Raderar båda filerna. Fel (utom "fanns inte") kastas: anroparen får inte markera bilden som borta om filen finns kvar.</summary>
        public async Task<bool> DeleteAsync(string storedName, string contentType)
        {
            if (!ChatImageRules.IsValidStoredName(storedName)) return true;   // ett namn som aldrig kunde ha skrivits har ingen fil
            await _files.DeleteAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, contentType, thumb: true));
            await _files.DeleteAsync(FileStoreAreas.ClubChatImages, ChatImageRules.StoredFile(storedName, contentType));
            return true;
        }

        public ChatImageFileDeleter Deleter => DeleteAsync;
    }
}
