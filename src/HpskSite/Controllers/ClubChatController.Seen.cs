using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    /// <summary>
    /// "Sett av": antalet ser alla som läser en kanal som har det påslaget (kommer med Messages). Namnen ser bara skribenten, kanalens ansvariga (moderatorn) och sajtadmin,
    /// och hämtas här på begäran, aldrig med flödet. Klubbens admin slår på det per kanal under Klubbchatt → Åtgärder.
    /// </summary>
    public partial class ClubChatController
    {
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); kanalen har Sett av påslaget; bara meddelandets skribent, kanalens moderator eller webbplatsens administratör ser namnen")]
        public async Task<IActionResult> SeenBy(int channelId, int messageId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-seenby:{g.MemberId}", 60, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            if (!g.View!.ShowReadCount) return Fail("Kanalen visar inte vem som sett meddelanden.", "notfound");

            var msg = messageId > 0 ? _store.GetMessage(messageId) : null;
            var floor = FloorFor(g.Viewer!, g.View);
            // Meddelandet ska höra till kanalen, vara en vanlig, synlig text och finnas inom betraktarens historik (annars kan ett id ur en annan kanal eller före golvet pröva sig fram).
            if (msg == null || msg.ChannelId != channelId || msg.Kind == "System" || msg.DeletedDate != null || msg.HiddenDate != null || msg.CreatedDate < floor)
                return Fail("Meddelandet finns inte.", "notfound");
            bool mayName = msg.AuthorMemberId == g.MemberId || g.Moderator || await _admin.IsCurrentUserAdminAsync();
            if (!mayName) return Fail("Bara den som skrev meddelandet och kanalens ansvariga ser vilka som sett det.", "denied");

            var ids = _store.SeenByMemberIds(channelId, g.Channel!.OwnerType, g.Channel.OwnerId, g.Channel.Kind, messageId);
            var names = ids.Count == 0
                ? new List<string>()
                : _props.Read(new[] { "firstName", "lastName" }, ids).Select(r => r.DisplayName).Where(n => !string.IsNullOrWhiteSpace(n)).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            return Json(new { success = true, count = ids.Count, names });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben i anropet (eller webbplatsens administratör); kanalen ska höra till klubben")]
        public async Task<IActionResult> SetShowReadCount(int clubId, int channelId, bool show)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            bool siteAdmin = await _admin.IsCurrentUserAdminAsync();
            if (!siteAdmin)
            {
                var v = await _actors.ResolveAsync(memberId, clubId);
                if (v == null || v.Access != ChatAccessDecision.Allowed || !v.IsClubAdmin) return Fail("Bara klubbens administratör kan ändra det.", "denied");
            }
            if (Throttled($"chat-showread:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var ch = _store.GetChannel(channelId);
            if (ch == null || ch.OwnerType != "Club" || ch.OwnerId != clubId) return NotFoundJson();
            if (ch.ClosedDate != null) return Fail("Kanalen är stängd.");
            _store.SetShowReadCount(channelId, show);
            return Json(new { success = true, show });
        }

        /// <summary>
        /// Samma inställning för en KRETSKANAL (fliken Kretschatt i kretsens adminpanel). Kretsens EGEN administratör, eller webbplatsens, och kanalen ska höra till kretsen i anropet.
        /// Kretsen prövas mot id:t i anropet: den som inte får ändra får samma svar som när kretsen eller kanalen inte finns.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kretsens egen administratör med chattillgång mot kretsen i anropet (eller webbplatsens administratör); kanalen ska höra till kretsen")]
        public async Task<IActionResult> SetRegionShowReadCount(int regionId, int channelId, bool show)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            const string denied = "Bara kretsens administratör kan ändra det.";
            if (regionId <= 0) return Fail(denied, "denied");
            bool siteAdmin = await _admin.IsCurrentUserAdminAsync();
            if (!siteAdmin)
            {
                var v = await _actors.ResolveAsync(memberId, ChatOwner.Region(regionId));
                if (v == null || v.Access != ChatAccessDecision.Allowed || !v.IsClubAdmin) return Fail(denied, "denied");
            }
            if (Throttled($"chat-showread:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var ch = _store.GetChannel(channelId);
            if (ch == null || ch.OwnerType != "Region" || ch.OwnerId != regionId) return NotFoundJson();
            if (ch.ClosedDate != null) return Fail("Kanalen är stängd.");
            _store.SetShowReadCount(channelId, show);
            return Json(new { success = true, show });
        }
    }
}
