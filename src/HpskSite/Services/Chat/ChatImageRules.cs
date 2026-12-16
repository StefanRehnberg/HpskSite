namespace HpskSite.Services.Chat
{
    public enum ChatImageFailure { None, Empty, NotAnImage, BadFormat, TooLarge, TooManyPixels, Busy, QuotaFull }

    /// <summary>
    /// Bildreglerna för klubbchatten (1b-3) som rena funktioner. Stefans beslut 2026-12-02: bara JPEG, PNG och WebP (ingen GIF), en bild per meddelande, text valfri,
    /// längsta sida 1600 px, egen kvot per klubb (förval 100 MB). Taken för uppladdningen är medvetet lägre än sajtens övriga bildflöden: produktionen är win-x86 och
    /// chattens bilder kommer från många medlemmars mobiler samtidigt (Expertgruppen 1b K5).
    /// </summary>
    public static class ChatImageRules
    {
        public const long MaxUploadBytes = 10L * 1024 * 1024;
        public const long MaxPixels = 25_000_000;
        public const int MaxSide = 1600;
        public const int ThumbWidth = 640;
        public const int DefaultClubQuotaMB = 100;
        /// <summary>Kretsens förval: det dubbla mot en klubb, som dokumentarkivet (DocumentArchive:DefaultRegionStorageLimitMB är 200 mot klubbens 100). Sajtadmin kan ändra den per krets.</summary>
        public const int DefaultRegionQuotaMB = 200;
        public const int MaxPerMemberPerHour = 20;
        public const int MaxPerClubPerHour = 200;
        /// <summary>En uppladdad bild som aldrig kopplades till ett meddelande (krasch mitt i en sändning) städas efter så här lång tid.</summary>
        public const int UnsentMaxAgeHours = 1;

        public static readonly string[] AllowedContentTypes = { "image/jpeg", "image/png", "image/webp" };
        private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png", ".webp" };

        public static bool IsAllowedExtension(string? fileName)
            => AllowedExtensions.Contains(Path.GetExtension(fileName ?? "").ToLowerInvariant());

        /// <summary>Formatet avgörs av innehållet, aldrig av ändelsen: bara de tre tillåtna formaten släpps igenom.</summary>
        public static string? ContentTypeForFormat(string? decodedFormatName) => decodedFormatName?.ToUpperInvariant() switch
        {
            "JPEG" => "image/jpeg",
            "PNG" => "image/png",
            "WEBP" => "image/webp",   // ImageSharp skriver namnet "WEBP"/"Webp" beroende på version: skiftläget ska aldrig avgöra
            _ => null,
        };

        public static string ExtensionFor(string contentType) => contentType switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            _ => ".bin",
        };

        /// <summary>Filnamnet i lagringen: <c>{storedName}.jpg</c>, och miniatyren <c>{storedName}_s.jpg</c>. Namnet är en slumpad hex-sträng, aldrig något klienten bestämt.</summary>
        public static string StoredFile(string storedName, string contentType, bool thumb = false)
            => storedName + (thumb ? "_s" : "") + ExtensionFor(contentType);

        public static string NewStoredName() => Guid.NewGuid().ToString("N");

        public static bool IsValidStoredName(string? name)
            => name is { Length: 32 } && name.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

        /// <summary>Klubbens kvot i byte: klubbens eget värde (satt av sajtadmin) eller förvalet. 0 stänger bilderna för klubben.</summary>
        public static long QuotaBytes(int? clubOverrideMb, int defaultMb)
            => (long)Math.Max(0, clubOverrideMb ?? defaultMb) * 1024 * 1024;

        /// <summary>Ryms bilden? <paramref name="usedBytes"/> = det klubbens levande bilder (och miniatyrer) tar.</summary>
        public static bool QuotaAllows(long usedBytes, long newBytes, long limitBytes) => usedBytes + newBytes <= limitBytes;

        /// <summary>
        /// Får betraktaren se bilden? Läsrätt i kanalen prövas först (orakelordningen): en bild i ett skickat meddelande ses bara om meddelandet är synligt (inte
        /// borttaget eller dolt) och ligger efter betraktarens historikgolv; en bild som inte skickats ännu ses bara av den som laddade upp den.
        /// </summary>
        public static bool CanView(bool canRead, bool attachedToMessage, bool viewerIsUploader, bool messageGone, bool afterFloor)
        {
            if (!canRead) return false;
            return attachedToMessage ? !messageGone && afterFloor : viewerIsUploader;
        }

        public static string Message(ChatImageFailure f) => f switch
        {
            ChatImageFailure.Empty => "Bilden är tom. Välj en annan.",
            ChatImageFailure.TooLarge => $"Bilden är för stor (högst {MaxUploadBytes / 1024 / 1024} MB). Förminska den och försök igen.",
            ChatImageFailure.TooManyPixels => "Bilden har för många pixlar. Förminska den och försök igen.",
            ChatImageFailure.BadFormat => "Bara JPEG, PNG och WebP går att skicka. GIF och andra format stöds inte.",
            ChatImageFailure.Busy => "Servern bearbetar många bilder just nu. Försök igen om en liten stund.",
            ChatImageFailure.QuotaFull => "Klubbens utrymme för bilder är fullt. Utrymme frigörs när meddelanden gallras eller tas bort. Behöver klubben mer utrymme kan pistol.nu höja gränsen.",
            _ => "Filen är ingen bild som sajten kan läsa.",
        };
    }
}
