using System.Collections.Concurrent;
using HpskSite.Services;
using HpskSite.Services.Chat;
using HpskSite.Services.Security;
using HpskSite.Services.SitePages;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Bilder i klubbchatten (1b-3). Uppladdningen är ETT anrop (<see cref="SendImage"/>: bild + valfri text): bilden avkodas och skrivs om, kvoten prövas under lås, bildraden
    /// skrivs före filen och meddelandet och kopplingen sparas i en transaktion. Serveringen (<see cref="Image"/>) går genom kanalens gate PER ANROP, aldrig en publik adress:
    /// medlemskap och läsrätt först (en kanal man inte får läsa svarar "finns inte"), sedan historikgolvet och att meddelandet är synligt. Allt som inte får ses är 404.
    /// </summary>
    public partial class ClubChatController
    {
        private static readonly ConcurrentDictionary<int, byte> UploadsInFlight = new();

        private long ClubQuotaBytes(int clubId)
            => ChatImageRules.QuotaBytes(_store.GetImageQuotaOverrideMb(clubId), _config.GetValue("ChatImages:DefaultClubQuotaMB", ChatImageRules.DefaultClubQuotaMB));

        /// <summary>Kretsens bildkvot: kretsens egen inställning (sajtadmin), annars kretsens förval (<c>ChatImages:DefaultRegionQuotaMB</c>, 200 MB: det dubbla mot en klubb, som dokumentarkivet).</summary>
        private long RegionQuotaBytes(int regionId)
            => ChatImageRules.QuotaBytes(_store.GetRegionImageQuotaMb(ChatOwner.Region(regionId)), RegionDefaultQuotaMb());

        private int RegionDefaultQuotaMb() => _config.GetValue("ChatImages:DefaultRegionQuotaMB", ChatImageRules.DefaultRegionQuotaMB);

        private long OwnerQuotaBytes(ChatChannelRow ch) => ch.OwnerType == "Region" ? RegionQuotaBytes(ch.OwnerId) : ClubQuotaBytes(ch.OwnerId);

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(12_000_000)]
        [RequestFormLimits(MultipartBodyLengthLimit = 12_000_000)]
        [InCodeAuth("inloggad; kanalens gate: ChatAccess + CanWrite per anrop; bilden avkodas och skrivs om (JPEG, PNG, WebP), kvot per klubb under lås, takt per medlem och klubb")]
        public async Task<IActionResult> SendImage(int channelId, string? body, string? nonce, IFormFile? image)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            var refused = WriteRefusal(g);
            if (refused != null) return refused;
            if (image == null || image.Length == 0) return Fail(ChatImageRules.Message(ChatImageFailure.Empty), "image");

            // Ägaren är en klubb ELLER en krets (id-lagen: aldrig ett kretsid där ett klubbid väntas). Kvoten, låset och takten per ägare följer ägarens sort.
            var clubId = g.Channel!.OwnerId;
            bool region = g.Channel.OwnerType == "Region";
            var quotaBytes = OwnerQuotaBytes(g.Channel);
            // Takt FÖRE avkodningen: det är avkodningen som kostar. Per medlem och per ägare och timme, och en uppladdning i taget per medlem.
            if (Throttled($"chat-send:{g.MemberId}", 20, TimeSpan.FromMinutes(1)) || Throttled($"chat-send-day:{g.MemberId}", 500, TimeSpan.FromDays(1))
                || Throttled($"chat-img:{g.MemberId}", ChatImageRules.MaxPerMemberPerHour, TimeSpan.FromHours(1)) || Throttled(region ? $"chat-img-region:{clubId}" : $"chat-img-club:{clubId}", ChatImageRules.MaxPerClubPerHour, TimeSpan.FromHours(1)))
                return Fail("Du skickar för många bilder just nu. Försök igen om en stund.", "rate");

            // Texten är valfri när en bild följer med.
            var text = "";
            if (!string.IsNullOrWhiteSpace(body))
            {
                var (clean, err) = SiteCommentRules.Validate(body);
                if (err != null || clean == null) return Fail(err ?? "Texten kunde inte skickas.");
                var check = ChatMessageRules.CheckBody(clean, out text);
                if (check != ChatBodyCheck.Ok) return Fail(check == ChatBodyCheck.Empty ? "Skriv något först." : "Meddelandet är för långt (högst 2000 tecken).");
            }
            if (nonce != null && nonce.Length > 40) nonce = nonce[..40];
            text = ChatMentionRules.Sanitize(text, MentionableIds(g.Channel!));   // samma sanering som Send: ingen token för någon utanför kanalen

            if (!UploadsInFlight.TryAdd(g.MemberId, 0)) return Fail("Du laddar redan upp en bild. Vänta tills den är klar.", "busy");
            try
            {
                ChatImageProcessed processed;
                await using (var stream = image.OpenReadStream())
                {
                    var (img, failure) = await ChatImageProcessor.ProcessAsync(stream, image.FileName, image.Length, HttpContext.RequestAborted);
                    if (img == null) return Fail(ChatImageRules.Message(failure), failure == ChatImageFailure.Busy ? "busy" : "image");
                    processed = img;
                }

                var storedName = ChatImageRules.NewStoredName();
                var size = ChatImageStorage.StoredBytes(processed);
                var imageId = region
                    ? _store.InsertImageRegion(clubId, channelId, g.MemberId, quotaBytes, storedName, processed.ContentType, size, processed.Width, processed.Height, processed.Hash)
                    : _store.InsertImage(clubId, channelId, g.MemberId, quotaBytes, storedName, processed.ContentType, size, processed.Width, processed.Height, processed.Hash);
                if (imageId < 0) return Fail(region ? "Kretsens utrymme för bilder är fullt. Utrymme frigörs när meddelanden gallras eller tas bort. Behöver kretsen mer utrymme kan pistol.nu höja gränsen." : ChatImageRules.Message(ChatImageFailure.QuotaFull), "quota");

                try { await _images.SaveAsync(storedName, processed); }
                catch (Exception ex)
                {
                    // Raden skrevs före filen: vid fel tas båda bort så att kvoten inte hålls av en bild som aldrig fanns.
                    _store.DeleteUnsentImageRow(imageId);
                    try { await _images.DeleteAsync(storedName, processed.ContentType); } catch { /* städas av gallringen */ }
                    _logger.LogError(ex, "Chattbilden kunde inte sparas i lagringen (kanal {ChannelId}).", channelId);
                    return Fail("Bilden kunde inte sparas. Försök igen om en stund.", "store");
                }

                var res = _store.PostWithImage(channelId, g.MemberId, g.Viewer!.DisplayName, text, nonce, imageId);
                if (!res.Linked || res.Duplicate)
                {
                    // Dubbelskick (samma nonce) eller en bild som inte gick att koppla: den nyss uppladdade bilden tas bort, FILEN FÖRST.
                    try { await _images.DeleteAsync(storedName, processed.ContentType); _store.DeleteUnsentImageRow(imageId); } catch { /* städas av gallringen */ }
                    if (!res.Linked) return Fail("Bilden kunde inte skickas. Försök igen.", "image");
                }
                _store.AdvanceMarker(channelId, g.MemberId, res.MessageId);
                if (!res.Duplicate) _pushNudge.Poke();   // pushen går inom sekunder, inte vid nästa minutvarv
                var row = _store.GetMessage(res.MessageId);
                if (row == null) return Fail("Meddelandet kunde inte sparas.");
                var images = _store.ImagesFor(channelId, new[] { res.MessageId });
                return Json(new { success = true, duplicate = res.Duplicate, message = Dto(row, g, new HashSet<int>(), images.TryGetValue(res.MessageId, out var im) ? im : null, PicturesOf(new[] { g.MemberId }), null, null, null, MentionNames(g.Channel!, new[] { row.Body })) });
            }
            finally { UploadsInFlight.TryRemove(g.MemberId, out _); }
        }

        /// <summary>Strömmar en bild. Anroparen har redan prövat åtkomsten. Typen kommer ur raden (omkodad av oss), aldrig ur klienten.</summary>
        private async Task<IActionResult> ServeImageAsync(ChatStore.ChatImageViewRow row, bool thumb, string cache)
        {
            var etag = "\"" + Convert.ToHexString(row.ContentHash).ToLowerInvariant() + (thumb ? "-s" : "") + "\"";
            if (Request.Headers.IfNoneMatch.ToString() == etag)
            {
                Response.Headers["ETag"] = etag; Response.Headers["Cache-Control"] = cache; Response.Headers["Vary"] = "Cookie";
                return StatusCode(StatusCodes.Status304NotModified);
            }
            var stream = await _images.OpenAsync(row.StoredName.Trim(), row.ContentType, thumb);
            if (stream == null) { _logger.LogWarning("Chattbildens fil {Id} saknas i lagringen.", row.Id); return NotFound(); }
            UploadedContent.AddHardeningHeaders(Response.Headers);
            Response.Headers["Content-Disposition"] = "inline";
            Response.Headers["ETag"] = etag;
            Response.Headers["Cache-Control"] = cache;
            Response.Headers["Vary"] = "Cookie";
            Response.Headers["X-Robots-Tag"] = "noindex";
            return File(stream, row.ContentType);
        }

        /// <summary>
        /// Bilden i ett meddelande. Ordningen är orakelordningen: inloggad → bildraden → kanalens gate (medlemskap och läsrätt FÖRE allt annat) → historikgolvet → meddelandet synligt
        /// (inte borttaget eller dolt); en ej skickad bild bara för uppladdaren. Allt som inte får ses svarar 404, lika för "finns inte" och "får inte se". Webbläsaren får
        /// behålla bilden i fem minuter (privat cache, ETag på innehållet); en dold bild kan alltså ligga kvar i webbläsaren högst så länge, som en skärmdump.
        /// </summary>
        [HttpGet]
        [InCodeAuth("inloggad; kanalens gate (CanRead) + historikgolv + meddelandet synligt (ej borttaget/dolt); en ej skickad bild bara för uppladdaren; allt annat 404")]
        public async Task<IActionResult> Image(int id, int t = 0)
        {
            try
            {
                var memberId = await CurrentMemberIdAsync();
                if (memberId == 0 || id <= 0) return NotFound();
                if (Throttled($"chat-img-get:{memberId}", 600, TimeSpan.FromMinutes(1))) return StatusCode(StatusCodes.Status429TooManyRequests);
                var row = _store.ImageView(id);
                if (row == null) return NotFound();
                var g = await ChannelGateAsync(row.ChannelId, allowRegion: true);
                if (g.Error != null) return NotFound();
                var floor = FloorFor(g.Viewer!, g.View!);
                bool attached = row.MessageId.HasValue;
                bool afterFloor = attached && row.MessageCreated.HasValue && row.MessageCreated.Value >= floor;
                if (!ChatImageRules.CanView(true, attached, row.UploadedByMemberId == g.MemberId, row.MessageGone == 1, afterFloor)) return NotFound();
                return await ServeImageAsync(row, t == 1, "private, max-age=300");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Chat/Image {Id} kunde inte prövas — svarar 404", id);
                return NotFound();
            }
        }

        /// <summary>Den anmälda bilden för klubbens ansvariga (styrelsen, reserv klubbadmin): beviset i rapporten, även när meddelandet tagits bort. Aldrig cachad.</summary>
        [HttpGet]
        [InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i rapportens klubb, eller kretsstyrelse/kretsens egen admin för en kretskanal; ChatAccess; bara rapportens egen bild")]
        public async Task<IActionResult> ReportImage(int reportId, int t = 0)
        {
            try
            {
                var report = _store.GetReport(reportId);
                var ch = report == null ? null : _store.GetChannel(report.ChannelId);
                if (report?.ImageId == null || ch == null) return NotFound();
                var (err, _, _) = ch.OwnerType == "Region" ? await RegionModeratorAsync(ch.OwnerId) : await ClubModeratorAsync(ch.OwnerId);
                if (err != null) return NotFound();
                return await ServeReportImageAsync(report.ImageId.Value, t == 1);
            }
            catch (Exception ex) { _logger.LogError(ex, "Chat/ReportImage {Id} kunde inte prövas — svarar 404", reportId); return NotFound(); }
        }

        /// <summary>Den anmälda bilden för sajtadmin: varje visning loggas i SiteAudit (stödläge), och bilden visas först efter ett klick i klienten.</summary>
        [HttpGet]
        [InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync); varje visning loggas i SiteAudit; bara rapportens egen bild")]
        public async Task<IActionResult> AdminReportImage(int reportId, int t = 0)
        {
            try
            {
                var (err, memberId) = await SiteAdminAsync();
                if (err != null) return NotFound();
                var report = _store.GetReport(reportId);
                var ch = report == null ? null : _store.GetChannel(report.ChannelId);
                if (report?.ImageId == null || ch == null) return NotFound();
                _store.AuditSupportRead(ch.OwnerId, memberId, reportId, ch.OwnerType);
                return await ServeReportImageAsync(report.ImageId.Value, t == 1);
            }
            catch (Exception ex) { _logger.LogError(ex, "Chat/AdminReportImage {Id} kunde inte prövas — svarar 404", reportId); return NotFound(); }
        }

        private async Task<IActionResult> ServeReportImageAsync(int imageId, bool thumb)
        {
            var img = _store.GetImage(imageId);
            if (img == null || img.DeletedDate != null) return NotFound();
            var view = new ChatStore.ChatImageViewRow { Id = img.Id, ChannelId = img.ChannelId, MessageId = img.MessageId, StoredName = img.StoredName, ContentType = img.ContentType, ContentHash = img.ContentHash };
            return await ServeImageAsync(view, thumb, "private, no-store");
        }

        /// <summary>Sajtadmin höjer (eller nollställer) en klubbs bildkvot. Tom = förvalet, 0 stänger bilderna för klubben.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync)")]
        public async Task<IActionResult> SetImageQuota(int clubId, string? megabytes)
        {
            var (err, _) = await SiteAdminAsync();
            if (err != null) return err;
            if (clubId <= 0) return Fail("Okänd klubb.");
            int? mb = null;
            if (!string.IsNullOrWhiteSpace(megabytes))
            {
                if (!int.TryParse(megabytes.Trim(), out var parsed) || parsed < 0 || parsed > 100000) return Fail("Ange ett antal MB mellan 0 och 100 000, eller lämna tomt för förvalet.");
                mb = parsed;
            }
            _store.SetImageQuota(clubId, mb);
            return Json(new { success = true, limitMb = ClubQuotaBytes(clubId) / 1024 / 1024, usedMb = _store.ImageUsageBytes(clubId) / 1024 / 1024 });
        }

        /// <summary>Sajtadmin höjer (eller nollställer) en KRETSS bildkvot, som <see cref="SetImageQuota"/> gör för en klubb. Tom = kretsens förval, 0 stänger bilderna för kretsen.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync); kretsen ska finnas")]
        public async Task<IActionResult> SetRegionImageQuota(int regionId, string? megabytes)
        {
            var (err, _) = await SiteAdminAsync();
            if (err != null) return err;
            if (regionId <= 0 || string.IsNullOrEmpty(_regions.CodeOf(regionId))) return Fail("Okänd krets.");
            int? mb = null;
            if (!string.IsNullOrWhiteSpace(megabytes))
            {
                if (!int.TryParse(megabytes.Trim(), out var parsed) || parsed < 0 || parsed > 100000) return Fail("Ange ett antal MB mellan 0 och 100 000, eller lämna tomt för förvalet.");
                mb = parsed;
            }
            _store.SetRegionImageQuota(ChatOwner.Region(regionId), mb);
            return Json(new { success = true, limitMb = RegionQuotaBytes(regionId) / 1024 / 1024, usedMb = _store.ImageUsageBytesRegion(regionId) / 1024 / 1024 });
        }
    }
}
