using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Klubbens val av gallringstid (1b-2): 3, 6 eller 12 månader för ALLA kanaler. En förlängning gäller direkt (inget försvinner); en förkortning visar först hur mycket
    /// som försvinner och träder i kraft efter 3 dagar, med möjlighet att ångra. Bara klubbens administratör (eller webbplatsens administratör) ändrar det.
    /// </summary>
    public partial class ClubChatController
    {
        private async Task<(IActionResult? Error, int MemberId)> RetentionAdminAsync(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return (Fail("Logga in.", "login"), 0);
            if (clubId <= 0) return (Fail("Okänd klubb."), 0);
            bool siteAdmin = await _admin.IsCurrentUserAdminAsync();
            if (!siteAdmin)
            {
                var v = await _actors.ResolveAsync(memberId, clubId);
                if (v == null || v.Access != ChatAccessDecision.Allowed || !v.IsClubAdmin) return (Fail("Bara klubbens administratör kan ändra gallringstiden.", "denied"), 0);
            }
            return (null, memberId);
        }

        private object RetentionJson(int clubId, int requested)
        {
            var current = _store.GetClubSettings(clubId).RetentionMonths;
            var change = ChatRetentionRules.Classify(current, requested);
            var (messages, images) = _store.CountExpired(clubId, requested);
            var pending = _store.GetPending(clubId);
            return new
            {
                success = true, current, requested, change = change.ToString(), messages, images,
                effectiveFrom = ChatRetentionRules.EffectiveFrom(change, DateTime.Now).ToString("yyyy-MM-dd"),
                graceDays = ChatRetentionRules.ShorteningGraceDays,
                pending = pending == null ? null : new { months = pending.Months, from = pending.FromDate.ToString("yyyy-MM-dd") },
            };
        }

        /// <summary>Vad en förkortning kostar: antal meddelanden och bilder som är äldre än den nya tiden och försvinner. Skriver inget.</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben i anropet (eller webbplatsens administratör); ChatAccess")]
        public async Task<IActionResult> RetentionPreview(int clubId, int months)
        {
            var (err, memberId) = await RetentionAdminAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-retention-preview:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            if (!ChatRetentionRules.IsValidMonths(months)) return Fail("Välj 3, 6 eller 12 månader.");
            return Json(RetentionJson(clubId, months));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben i anropet (eller webbplatsens administratör); en förkortning kräver bekräftelse och får 3 dagars karens")]
        public async Task<IActionResult> SetRetention(int clubId, int months, bool confirmed)
        {
            var (err, memberId) = await RetentionAdminAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-retention-set:{memberId}", 20, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            if (!ChatRetentionRules.IsValidMonths(months)) return Fail("Välj 3, 6 eller 12 månader.");

            var current = _store.GetClubSettings(clubId).RetentionMonths;
            var change = ChatRetentionRules.Classify(current, months);
            if (change == ChatRetentionChange.None)
            {
                _store.CancelPendingRetention(clubId);   // att välja det som redan gäller ångrar en väntande förkortning
                return Json(RetentionJson(clubId, months));
            }
            if (change == ChatRetentionChange.Lengthen)
            {
                _store.SetRetentionNow(clubId, months);
                return Json(RetentionJson(clubId, months));
            }
            // Förkortning: bara efter att antalet visats och klubben bekräftat. Raderingen är permanent.
            if (!confirmed) return Fail("Bekräfta förkortningen först.", "notconfirmed");
            _store.SchedulePendingRetention(clubId, months, ChatRetentionRules.EffectiveFrom(change, DateTime.Now));
            return Json(RetentionJson(clubId, months));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben i anropet (eller webbplatsens administratör)")]
        public async Task<IActionResult> CancelRetentionChange(int clubId)
        {
            var (err, _) = await RetentionAdminAsync(clubId);
            if (err != null) return err;
            return _store.CancelPendingRetention(clubId) ? Json(new { success = true }) : Fail("Det finns ingen väntande ändring att ångra.", "notfound");
        }
    }
}
