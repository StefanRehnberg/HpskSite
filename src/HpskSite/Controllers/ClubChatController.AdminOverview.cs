using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    public partial class ClubChatController
    {
        /// <summary>
        /// Fliken Klubbchatt på /admin-page (bara sajtadmin): EN rad per klubb med chattens läge, och rapporterna som gått vidare till pistol.nu.
        /// Aldrig något meddelandeinnehåll, bara antal; innehåll läses först i stödläge (<c>AdminReview</c>, med orsak, loggat).
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync); bara antal, aldrig innehåll")]
        public async Task<IActionResult> AdminOverview()
        {
            var (err, _) = await SiteAdminAsync();
            if (err != null) return err;

            var overview = _store.OverviewByClub();
            var dpa = await _dpa.GetAllStatusesAsync();
            var defaultQuotaMb = _config.GetValue("ChatImages:DefaultClubQuotaMB", ChatImageRules.DefaultClubQuotaMB);

            var clubs = _clubs.GetAllClubs().Where(c => c.IsActive).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c =>
            {
                overview.TryGetValue(c.Id, out var o);
                o ??= new ChatStore.ChatClubOverviewRow { ClubId = c.Id };
                var accepted = dpa.TryGetValue(c.Id, out var d) && d.Accepted;
                var quotaMb = ChatImageRules.QuotaBytes(o.ImageQuotaOverrideMb, defaultQuotaMb) / 1048576;
                // Läge i ett ord: Avtal saknas (chatten kan inte öppnas) · Ej öppnad (avtal finns, ingen kanal) · Öppen.
                var state = !accepted ? "NoDpa" : o.ClubChannelOpened ? "Open" : "NotOpened";
                return new
                {
                    id = c.Id, name = c.Name, state,
                    dpaAccepted = accepted,
                    clubChannelOpened = o.ClubChannelOpened, boardChannelOpened = o.BoardChannelOpened,
                    customChannels = o.CustomOpen, messages30Days = o.Messages30Days,
                    reportsOpen = o.ReportsOpen, reportsEscalated = o.ReportsEscalated,
                    retentionMonths = o.RetentionMonths,
                    imageUsedMb = Math.Round(o.ImageBytes / 1048576.0, 1), imageLimitMb = quotaMb, imageQuotaIsOverride = o.ImageQuotaOverrideMb != null,
                };
            }).ToList();

            var escalated = _store.EscalatedReports().Select(r =>
            {
                var clubId = _store.GetChannel(r.ChannelId)?.OwnerId ?? 0;
                return new { id = r.Id, category = r.Category, clubId, clubName = clubId > 0 ? ClubName(clubId) : "", reportedDate = r.CreatedDate.ToString("yyyy-MM-dd HH:mm") };
            }).ToList();

            var run = _store.LastRun();
            return Json(new
            {
                success = true, clubs, escalated,
                defaultQuotaMb,
                lastRetention = run == null ? null : new { started = run.StartedDate.ToString("yyyy-MM-dd HH:mm"), stoppedBy = run.StoppedBy },
                totals = new
                {
                    clubs = clubs.Count, open = clubs.Count(c => c.state == "Open"), noDpa = clubs.Count(c => c.state == "NoDpa"),
                    reportsOpen = clubs.Sum(c => c.reportsOpen), reportsEscalated = escalated.Count,
                },
            });
        }
    }
}
