using HpskSite.Models;
using HpskSite.Services;
using HpskSite.Services.ClubAdminRequests;
using HpskSite.Services.Hosting;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Website.Controllers;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>
    /// "Be om adminrättigheter": en medlem i en klubb utan aktiv admin ber om rollen; klubbens admin, kretsens admin eller sajtadmin avgör.
    ///
    /// <para><b>Två sorters anrop, två behörigheter.</b> Medlemmens (<c>Status</c>/<c>Submit</c>/<c>Withdraw</c>) rör bara medlemmens EGEN rad och
    /// kräver inloggning. Avgörandets (<c>Pending</c>/<c>Approve</c>/<c>Reject</c>) prövas mot <b>förfrågans egen klubb</b>
    /// (<c>IsClubAdminForClub</c>: klubbens admin, kretsens admin för klubbens krets, sajtadmin) — aldrig mot ett klubb-id i anropet.</para>
    ///
    /// <para><b>Reglerna ligger på servern</b> (<see cref="ClubAdminRequestRules"/>): en klubb med en aktiv admin (inom 30 dagar) tar inte emot
    /// förfrågningar, oavsett vad knappen visar.</para>
    /// </summary>
    [HpskSite.Services.Security.InCodeAuth("Medlemmens anrop: inloggad medlem, rör bara den egna raden. Avgörandet: AdminAuthorizationService.IsClubAdminForClub(förfrågans egen klubb)")]
    public class ClubAdminRequestController : SurfaceController
    {
        private readonly ClubAdminRequestService _requests;
        private readonly ClubAdminRequestNotifier _notifier;
        private readonly AdminAuthorizationService _auth;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _memberService;
        private readonly IContentService _contentService;
        private readonly MemberActivityService _activity;
        private readonly ILogger<ClubAdminRequestController> _logger;

        public ClubAdminRequestController(
            IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory, ServiceContext services,
            AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            ClubAdminRequestService requests, ClubAdminRequestNotifier notifier, AdminAuthorizationService auth,
            IMemberManager memberManager, IMemberService memberService, IContentService contentService,
            MemberActivityService activity, ILogger<ClubAdminRequestController> logger)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _requests = requests; _notifier = notifier; _auth = auth; _memberManager = memberManager;
            _memberService = memberService; _contentService = contentService; _activity = activity; _logger = logger;
        }

        private async Task<IMember?> CurrentAsync()
        {
            var current = await _memberManager.GetCurrentMemberAsync();
            return current == null ? null : _memberService.GetByEmail(current.Email ?? "");
        }

        private static IActionResult Deny(string? message = null) =>
            new JsonResult(new { success = false, message = message ?? "Du har inte behörighet." });

        private static readonly IActionResult NotLoggedIn = new JsonResult(new { success = false, message = "Logga in för att fortsätta." });

        private string ClubNameOf(int clubId)
        {
            var club = _contentService.GetById(clubId);
            return club?.GetValue<string>("clubName") ?? club?.Name ?? "";
        }

        // ── Medlemmens sida ──────────────────────────────────────────────────────────────────

        /// <summary>Läget för den inloggade medlemmen i klubben: vad rutan på klubbsidan ska visa.</summary>
        [HttpGet]
        public async Task<IActionResult> Status(int clubId)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            if (clubId <= 0) return Json(new { success = false, message = "Klubben saknas." });
            try
            {
                var (state, open, admins) = _requests.StateFor(clubId, me.Id);
                return Json(new
                {
                    success = true,
                    state,
                    inactiveDays = ClubAdminRequestRules.InactiveAfterDays,
                    // Namnen på de aktiva admin visas bara när medlemmen ska fråga dem — klubbens medlemmar får se vem som är admin.
                    admins = state == "ask-admin" ? admins.Where(a => a.Active).Select(a => a.Name).ToList() : new List<string>(),
                    open = open == null ? null : new { id = open.Id, createdAt = open.CreatedAt.ToString("yyyy-MM-dd"), message = open.Message }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubb {Club}: läget för förfrågan om klubbadmin kunde inte läsas.", clubId);
                return Json(new { success = false, message = "Läget kunde inte läsas just nu." });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int clubId, string? message)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            try
            {
                var r = _requests.Submit(clubId, me.Id, message);
                if (r.Request == null) return Json(new { success = false, message = r.Error ?? "Förfrågan kunde inte skickas." });

                var mails = await _notifier.SubmittedAsync(r.Request, ClubAdminRequestService.NameOf(me));
                _logger.LogInformation("Förfrågan om klubbadmin {RequestId}: medlem {Member}, klubb {Club}, {Mails} mejl.", r.Request.Id, me.Id, clubId, mails);
                return Json(new
                {
                    success = true,
                    message = mails > 0
                        ? "Din förfrågan är skickad. Klubbens och kretsens admin har fått ett mejl."
                        : "Din förfrågan är registrerad. Den syns för klubbens, kretsens och sajtens admin."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubb {Club}, medlem {Member}: förfrågan om klubbadmin kunde inte sparas.", clubId, me.Id);
                return Json(new { success = false, message = "Något gick fel. Ladda om sidan och försök igen." });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Withdraw(int id)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            var r = _requests.Withdraw(id, me.Id);
            return Json(new { success = r.Request != null, message = r.Request != null ? "Förfrågan är tillbakadragen." : r.Error });
        }

        // ── De som avgör ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Förfrågningarna som väntar och som den inloggade får avgöra. Utan behörighet över någon klubb: en tom lista (kortet döljer sig själv).
        /// <paramref name="clubId"/> begränsar till en klubb (klubbadminpanelen); utan visas alla (administrationssidan).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Pending(int? clubId)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            try
            {
                var rows = new List<object>();
                foreach (var req in _requests.OpenRequests())
                {
                    if (clubId.HasValue && req.ClubId != clubId.Value) continue;
                    if (!await _auth.IsClubAdminForClub(req.ClubId)) continue;
                    var member = _memberService.GetById(req.MemberId);
                    rows.Add(new
                    {
                        id = req.Id,
                        clubId = req.ClubId,
                        clubName = ClubNameOf(req.ClubId),
                        memberId = req.MemberId,
                        memberName = member == null ? "Borttagen medlem" : ClubAdminRequestService.NameOf(member),
                        message = req.Message,
                        createdAt = req.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
                        admins = _requests.AdminsOf(req.ClubId).Select(a => new
                        {
                            name = a.Name,
                            lastSeen = a.LastSeenUtc.HasValue ? SwedishTime.FromUtc(a.LastSeenUtc.Value).ToString("yyyy-MM-dd") : "aldrig sedd",
                            active = a.Active
                        })
                    });
                }
                return Json(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Förfrågningarna om klubbadmin kunde inte läsas.");
                return Json(new { success = false, message = "Förfrågningarna kunde inte läsas just nu." });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id, string? note)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            var req = _requests.Get(id);
            if (req == null) return Json(new { success = false, message = "Förfrågan finns inte." });
            if (!await _auth.IsClubAdminForClub(req.ClubId)) return Deny();
            try
            {
                var r = await _requests.ApproveAsync(id, me.Id, ClubAdminRequestService.NameOf(me), note,
                    (clubId, clubName) => _auth.EnsureClubAdminGroup(clubId, clubName));
                if (r.Request == null) return Json(new { success = false, message = r.Error });
                await _notifier.DecidedAsync(r.Request, approved: true);
                return Json(new { success = true, message = "Godkänd. Personen är nu klubbadmin och har fått ett mejl." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Förfrågan {RequestId} kunde inte godkännas.", id);
                return Json(new { success = false, message = "Något gick fel. Ladda om sidan och försök igen." });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id, string? note)
        {
            var me = await CurrentAsync();
            if (me == null) return NotLoggedIn;
            var req = _requests.Get(id);
            if (req == null) return Json(new { success = false, message = "Förfrågan finns inte." });
            if (!await _auth.IsClubAdminForClub(req.ClubId)) return Deny();
            try
            {
                var r = _requests.Reject(id, me.Id, ClubAdminRequestService.NameOf(me), note);
                if (r.Request == null) return Json(new { success = false, message = r.Error });
                await _notifier.DecidedAsync(r.Request, approved: false);
                return Json(new { success = true, message = "Avslagen. Personen har fått ett mejl." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Förfrågan {RequestId} kunde inte avslås.", id);
                return Json(new { success = false, message = "Något gick fel. Ladda om sidan och försök igen." });
            }
        }
    }
}
