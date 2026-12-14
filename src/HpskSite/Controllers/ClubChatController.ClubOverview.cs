using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    public partial class ClubChatController
    {
        /// <summary>
        /// Menyvalet Klubbchatt i klubbadminpanelen: vilka kanaler klubben har, vem som ansvarar, hur många som är med och hur mycket som skrivs. Bara antal, aldrig innehåll.
        /// Klubbens egen klubbadmin och styrelse ser den, och kretsens och webbplatsens administratörer som läsare (de kan inte starta chatten, den har klubbens egna ansvariga).
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben (inkl. kretsadmin och webbplatsens administratör, som läsare) eller styrelseledamot i klubben; bara antal och namn")]
        public async Task<IActionResult> ClubOverview(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            if (clubId <= 0) return Fail("Okänd klubb.", "notfound");
            var viewer = await _actors.ResolveAsync(memberId, clubId);
            bool member = viewer != null && viewer.Access != ChatAccessDecision.NotMember;
            bool admin = await _admin.IsClubAdminForClub(clubId);
            if (!admin && !(member && viewer!.IsBoardMember)) return Fail("Bara klubbens administratörer och styrelse ser översikten.", "denied");
            if (Throttled($"chat-overview:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var avail = await AvailabilityAsync(clubId);
            var rows = _store.ChannelOverview(clubId);
            var activeIds = new HashSet<int>(_roster.ActiveMemberIds(clubId));
            var settings = _store.GetClubSettings(clubId);
            bool opened = rows.Any(r => r.Kind == "Club");
            bool boardOpened = rows.Any(r => r.Kind == "Board");

            object? reach = null;
            if (avail == ChatAvailability.Available)
            {
                var s = ChatReachRules.Summarize(ReachBuckets(clubId).Select(b => b.Bucket));
                reach = new { total = s.Total, canUse = s.CanUse, missingPersonNumber = s.MissingPersonNumber + s.InvalidPersonNumber, minors = s.Minor };
            }

            // Namn på ansvariga i en och samma sväng (en uppslagning per person, inte per kanal och rad).
            var names = rows.Where(r => r.ResponsibleMemberId.HasValue).Select(r => r.ResponsibleMemberId!.Value).Distinct()
                .ToDictionary(id => id, id => _memberService.GetById(id)?.Name ?? "en medlem");

            bool manageRole = member && viewer!.Access == ChatAccessDecision.Allowed && (viewer.IsBoardMember || viewer.IsClubAdmin);
            var channels = rows.Select(r =>
            {
                string who; bool hasResponsible;
                if (r.ResponsibleKind == null) { who = ""; hasResponsible = false; }
                else if (r.ResponsibleKind == "Board") { who = "Styrelsen"; hasResponsible = true; }
                else
                {
                    hasResponsible = r.ResponsibleMemberId.HasValue && activeIds.Contains(r.ResponsibleMemberId.Value);
                    who = r.ResponsibleMemberId.HasValue ? names[r.ResponsibleMemberId.Value] : "";
                }
                return new
                {
                    id = r.Id, kind = r.Kind, name = r.Name, closed = r.ClosedDate != null,
                    responsible = who, hasResponsible, acceptedBy = r.AcceptedByName,
                    members = r.MemberCount, invited = r.Invited, messages = r.Messages, messages30Days = r.Messages30Days,
                    lastMessage = r.LastMessage?.ToString("yyyy-MM-dd"), created = r.CreatedDate.ToString("yyyy-MM-dd"),
                    adminOnly = r.WriteMode == "AdminOnly",
                    showReadCount = r.ShowReadCount,
                    // Egna kanaler kan stängas eller tas över härifrån (samma regler som i chatten, prövas igen av TakeOver och CloseChannel).
                    canClose = manageRole && r.Kind == "Custom" && r.ClosedDate == null,
                    canTakeOver = manageRole && r.Kind == "Custom" && r.ClosedDate == null && !(r.ResponsibleKind == "Member" && r.ResponsibleMemberId == memberId),
                };
            }).ToList();

            var pend = admin ? _store.GetPending(clubId) : null;
            object? pendingRetention = pend == null ? null : new { months = pend.Months, from = pend.FromDate.ToString("yyyy-MM-dd"), messages = _store.CountExpired(clubId, pend.Months).Messages };
            bool canStartRole = member && viewer!.Access == ChatAccessDecision.Allowed && (viewer.IsBoardMember || viewer.IsClubAdmin);
            bool needsPersonNumber = (viewer?.IsBoardMember == true || viewer?.IsClubAdmin == true) && member && viewer!.Access != ChatAccessDecision.Allowed;
            return Json(new
            {
                success = true, clubId, clubName = ClubName(clubId),
                available = avail == ChatAvailability.Available, reason = avail.ToString(),
                started = opened, boardStarted = boardOpened,
                canStart = avail == ChatAvailability.Available && !opened && canStartRole,
                canStartBoard = avail == ChatAvailability.Available && !boardOpened && canStartRole && viewer!.IsBoardMember,
                needsPersonNumber, isMember = member, readOnly = !canStartRole,
                // Får betraktaren öppna chatten och dess vyer? Kräver att man är medlem och tillåten (en administratör som inte är medlem ser bara översikten).
                canOpen = member && viewer!.Access == ChatAccessDecision.Allowed,
                isBoardMember = member && viewer!.IsBoardMember,
                channels, reach,
                reportsOpen = _store.OpenReportsForClub(clubId).Count,
                retentionMonths = settings.RetentionMonths,
                // Klubbens inställningar för chatten bor här, på klubbadminsidan (Stefan 2026-12-03), inte inne i chatten. Klubbadmin och webbplatsens administratör ändrar dem.
                canSettings = admin, whoCanCreate = settings.WhoCanCreate, retentionPending = pendingRetention,
                limits = new { maxChannels = ChatCustomChannelRules.MaxOpenChannelsPerClub, maxMembers = ChatCustomChannelRules.MaxMembersPerChannel, maxPerDay = ChatCustomChannelRules.MaxNewChannelsPerMemberPerDay },
                imageUsage = new { usedMb = Math.Round(_store.ImageUsageBytes(clubId) / 1048576.0, 1), limitMb = ClubQuotaBytes(clubId) / 1048576 },
                url = "/klubbchatt?clubId=" + clubId,
            });
        }
    }
}
