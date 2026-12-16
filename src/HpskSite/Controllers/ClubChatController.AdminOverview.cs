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

            // Kretsarna som har något i chatten (en kanal eller en egen kvot). Namnet ur kretsträdet; bildkvoten som klubbens, med kretsens eget förval.
            var defaultRegionQuotaMb = RegionDefaultQuotaMb();
            var regions = _store.OverviewByRegion().Values
                .Select(o => new
                {
                    id = o.RegionId, name = _regions.NameOf(o.RegionId) ?? ("Krets " + o.RegionId), customChannels = o.ChannelsOpen,
                    imageUsedMb = Math.Round(o.ImageBytes / 1048576.0, 1), imageLimitMb = ChatImageRules.QuotaBytes(o.ImageQuotaOverrideMb, defaultRegionQuotaMb) / 1048576,
                    imageQuotaIsOverride = o.ImageQuotaOverrideMb != null,
                })
                .OrderBy(r => r.name, StringComparer.CurrentCultureIgnoreCase).ToList();

            var escalated = _store.EscalatedReports().Select(r =>
            {
                var och = _store.GetChannel(r.ChannelId);
                var clubId = och != null && och.OwnerType == "Club" ? och.OwnerId : 0;
                // En kretskanals rapport har inget klubbid: namnet är kretsens.
                var label = clubId > 0 ? ClubName(clubId) : och != null && och.OwnerType == "Region" ? (_regions.NameOf(och.OwnerId) ?? "") + " (krets)" : "";
                return new { id = r.Id, category = r.Category, clubId, clubName = label, reportedDate = r.CreatedDate.ToString("yyyy-MM-dd HH:mm") };
            }).ToList();

            var run = _store.LastRun();
            return Json(new
            {
                success = true, clubs, escalated, regions,
                defaultQuotaMb, defaultRegionQuotaMb,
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
