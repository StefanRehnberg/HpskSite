using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    public partial class ClubChatController
    {
        /// <summary>
        /// Fliken Kretschatt i kretsens adminpanel (spegling av klubbens Klubbchatt): vilka kanaler kretsen har, vem som ansvarar, hur många som är med och om kretsen kan skapa fler.
        /// Bara antal och namn, aldrig innehåll. Kretsens administratör (och webbplatsens) ser den, och kretsstyrelsen. Kretsen prövas mot id:t i anropet: den som inte får se den
        /// får samma svar som när kretsen inte finns.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kretsadmin för kretsen (inkl. webbplatsens administratör) eller ledamot i kretsens styrelse; bara antal och namn")]
        public async Task<IActionResult> RegionOverview(int regionId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            const string denied = "Bara kretsens administratörer och styrelse ser översikten.";
            var code = _regions.CodeOf(regionId);
            if (string.IsNullOrEmpty(code)) return Fail(denied, "denied");
            var owner = ChatOwner.Region(regionId);
            var viewer = await _actors.ResolveAsync(memberId, owner);
            bool member = viewer != null && viewer.Access != ChatAccessDecision.NotMember;
            bool admin = await _admin.IsRegionalAdminForRegion(code!);
            if (!admin && !(member && viewer!.IsBoardMember)) return Fail(denied, "denied");
            if (Throttled($"chat-regionoverview:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var avail = await _availability.AvailabilityAsync(owner);
            var rows = _store.ChannelOverviewRegion(regionId);
            var settings = _store.GetRegionSettings(owner);
            var names = rows.Where(r => r.ResponsibleMemberId.HasValue).Select(r => r.ResponsibleMemberId!.Value).Distinct()
                .ToDictionary(id => id, id => _memberService.GetById(id)?.Name ?? "en medlem");

            bool allowed = member && viewer!.Access == ChatAccessDecision.Allowed;
            bool manageRole = allowed && (viewer!.IsBoardMember || viewer.IsClubAdmin);
            var channels = rows.Select(r =>
            {
                string who; bool hasResponsible;
                if (r.ResponsibleKind == null) { who = ""; hasResponsible = false; }
                else if (r.ResponsibleKind == "Board") { who = "Kretsstyrelsen"; hasResponsible = true; }
                else { hasResponsible = r.ResponsibleMemberId.HasValue; who = r.ResponsibleMemberId.HasValue ? names[r.ResponsibleMemberId.Value] : ""; }
                return new
                {
                    id = r.Id, kind = r.Kind, name = r.Name, closed = r.ClosedDate != null,
                    responsible = who, hasResponsible,
                    members = r.MemberCount, invited = r.Invited, messages30Days = r.Messages30Days,
                    lastMessage = r.LastMessage?.ToString("yyyy-MM-dd"), created = r.CreatedDate.ToString("yyyy-MM-dd"),
                    showReadCount = r.ShowReadCount,
                };
            }).ToList();

            bool available = avail == ChatAvailability.Available;
            // Inställningen "Sett av" ändras av kretsens EGEN administratör med chattillgång (eller webbplatsens), som i SetRegionShowReadCount.
            bool canSettings = available && (await _admin.IsCurrentUserAdminAsync() || (allowed && viewer!.IsClubAdmin));
            var refusal = manageRole
                ? ChatCustomChannelRules.CanCreate(viewer!.ForChannel(false, false), ChatWhoCanCreate.Board, 0, _store.OpenCustomCountRegion(regionId))
                : ChatCreateRefusal.NotAllowed;
            return Json(new
            {
                success = true, regionId, regionName = _regions.NameOf(regionId) ?? "",
                available, reason = avail.ToString(), isMember = member, canOpen = allowed && available,
                // Skapa: kretsstyrelsen och kretsens egen administratör, och bara som medlem i en av kretsens klubbar (chatten kräver medlemskap). Servern prövar igen i CreateRegionChannel.
                canCreate = available && manageRole && refusal == ChatCreateRefusal.None,
                createRefusal = available ? refusal.ToString() : "NotAllowed",
                channels, retentionMonths = settings.RetentionMonths, canSettings,
                imageUsage = new { usedMb = Math.Round(_store.ImageUsageBytesRegion(regionId) / 1048576.0, 1), limitMb = RegionQuotaBytes(regionId) / 1048576 },
                reportsOpen = _store.OpenReportsForRegion(regionId).Count,
                limits = new { maxChannels = ChatCustomChannelRules.MaxOpenChannelsPerClub, maxMembers = ChatCustomChannelRules.MaxMembersPerChannel },
                url = "/klubbchatt",
            });
        }
    }
}
