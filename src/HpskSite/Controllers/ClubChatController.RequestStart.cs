using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    public partial class ClubChatController
    {
        /// <summary>
        /// En medlem ber klubben starta klubbchatten ("Be klubben starta"). Mejlet går till dem som kan göra det och nämner aldrig vem som bad:
        /// klubbadmin när PUB-avtalet saknas (bara de kan godkänna det), annars styrelse och klubbadmin. Högst en gång per vecka och person och klubb.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem i klubben; en gång per vecka och person, mejlet nämner aldrig vem som bad")]
        public async Task<IActionResult> RequestStart(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            var who = await _actors.ResolveAsync(memberId, clubId);
            if (who == null || who.Access == ChatAccessDecision.NotMember) return Fail("Du är inte medlem i klubben.", "denied");
            var avail = await AvailabilityAsync(clubId);
            if (avail == ChatAvailability.Available && _store.GetClubKindChannel(clubId, "Club") != null) return Fail("Klubbchatten är redan startad.", "started");
            if (who.IsClubAdmin || (who.IsBoardMember && avail == ChatAvailability.Available))
                return Fail("Du kan starta chatten själv.", "self");
            if (Throttled($"chat-asktostart:{clubId}:{memberId}", 1, TimeSpan.FromDays(7)))
                return Fail("Du har redan bett klubben den här veckan.", "rate");

            var sent = await _alerts.StartRequestedAsync(clubId, ClubName(clubId), avail != ChatAvailability.Available, ChatUrl(clubId, "start"));
            return Json(new { success = true, sent });
        }
    }
}
