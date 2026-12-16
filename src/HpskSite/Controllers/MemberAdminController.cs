using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Web.Website.Controllers;
using Umbraco.Extensions;
using HpskSite.Models;
using HpskSite.Services.Mail;
using HpskSite.Models.ViewModels;
using HpskSite.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Umbraco.Cms.Core.Security;
using System.Text;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Admin controller for member management operations
    /// Handles CRUD operations for members, member groups, and approvals
    /// </summary>
    public class MemberAdminController : SurfaceController
    {
        private readonly IMemberService _memberService;
        private readonly IMemberGroupService _memberGroupService;
        private readonly AdminAuthorizationService _authService;
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly EmailService _emailService;
        private readonly ReplyContactResolver _replyContacts;
        private readonly IWebHostEnvironment _webHostEnvironment;
        private readonly IMemberManager _memberManager;
        private readonly MemberDataPurgeService _purgeService;
        private readonly MemberClubService _memberClubs;
        private readonly ClubMembershipService _clubMemberships;
        private readonly string _adminEmail;
        private readonly MemberActivityService _activity;
        private readonly MemberDirectoryService _directory;
        private readonly HpskSite.Services.MemberPropertyReader _memberProperties;
        private readonly HpskSite.Services.MemberTokenService _tokens;
        private readonly HpskSite.Services.Hosting.RateCounterService _rateCounter;
        private readonly MemberNextOfKinService _nextOfKin;

        private const string ClubMemberTypeAlias = "hpskClub";

        public MemberAdminController(
            IUmbracoContextAccessor umbracoContextAccessor,
            IUmbracoDatabaseFactory databaseFactory,
            ServiceContext services,
            AppCaches appCaches,
            IProfilingLogger profilingLogger,
            IPublishedUrlProvider publishedUrlProvider,
            IMemberService memberService,
            IMemberGroupService memberGroupService,
            AdminAuthorizationService authService,
            EmailService emailService,
            ReplyContactResolver replyContacts,
            IWebHostEnvironment webHostEnvironment,
            IMemberManager memberManager,
            MemberDataPurgeService purgeService,
            MemberClubService memberClubs,
            ClubMembershipService clubMemberships,
            IConfiguration configuration,
            MemberActivityService activity,
            MemberDirectoryService directory,
            HpskSite.Services.MemberPropertyReader memberProperties,
            HpskSite.Services.MemberTokenService tokens,
            HpskSite.Services.Hosting.RateCounterService rateCounter,
            MemberNextOfKinService nextOfKin)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _nextOfKin = nextOfKin;
            _rateCounter = rateCounter;
            _tokens = tokens;
            _memberProperties = memberProperties;
            _activity = activity;
            _directory = directory;
            _memberService = memberService;
            _memberGroupService = memberGroupService;
            _authService = authService;
            _umbracoContextAccessor = umbracoContextAccessor;
            _emailService = emailService;
            _replyContacts = replyContacts;
            _webHostEnvironment = webHostEnvironment;
            _memberManager = memberManager;
            _purgeService = purgeService;
            _memberClubs = memberClubs;
            _clubMemberships = clubMemberships;
            _adminEmail = configuration["Email:AdminEmail"] ?? "";
        }

        /// <summary>
        /// Ser till att medlemmen har en <c>ClubMembership</c>-rad för var och en av sina klubbar.
        ///
        /// <para><b>⚠️⚠️ SKAPAR RELATIONEN, ALDRIG ETT DATUM.</b> <c>MemberSince</c> lämnas NULL —
        /// se <see cref="ClubMembershipService.EnsureMembership"/>. Poängen är att klubben ska HA
        /// någonstans att skriva "medlem sedan"; före backfillen 2026-09-09 saknade 595 av 910
        /// (medlem, klubb)-par en rad, och då fanns fältet inte att fylla i.</para>
        ///
        /// <para><b>⚠️ Klubbarna resolvas via <see cref="MemberClubService.GetAllClubIds"/></b> —
        /// husets enda svar på "vilka klubbar tillhör medlemmen", och det enda som ser BÅDE
        /// primärklubben och CSV:n. <c>GetValue&lt;int&gt;("primaryClubId")</c> ger dessutom tyst 0.</para>
        /// </summary>
        private void EnsureClubMemberships(int memberId)
        {
            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null) return;

                foreach (var clubId in _memberClubs.GetAllClubIds(member))
                {
                    if (_clubMemberships.EnsureMembership(memberId, clubId))
                        Console.WriteLine($"[EnsureClubMemberships] Skapade medlemskap {memberId}/{clubId} (utan datum)");
                }
            }
            catch (Exception ex)
            {
                // ⚠️ Sväljs. Ett misslyckat radskapande får inte fälla ett godkännande eller en
                // sparning — raden kan alltid skapas i efterhand, men ett nekat godkännande
                // stoppar en medlem från att komma in.
                Console.WriteLine($"[EnsureClubMemberships] Misslyckades for {memberId}: {ex.Message}");
            }
        }

        /// <summary>
        /// Gets members with pagination, search, and filtering
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMembers(
            int page = 1,
            int pageSize = 50,
            string? search = null,
            string? region = null,
            int? clubId = null,
            string? role = null,
            bool lockedOnly = false,
            string sortBy = "lastActiveSortValue",
            bool sortDesc = true)
        {
            // Allow site admins, regional admins, and club admins. Club admins are
            // restricted to members of their managed clubs further down so the picker
            // still works (e.g. assigning Tävlingsledare from the competition modal)
            // without exposing the full member roster.
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();
            var managedClubIds = (isSiteAdmin || isRegionalAdmin)
                ? new List<int>()
                : await _authService.GetManagedClubIds();
            bool isClubAdmin = !isSiteAdmin && !isRegionalAdmin && managedClubIds.Any();

            if (!isSiteAdmin && !isRegionalAdmin && !isClubAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Get current valid clubs for validation and filtering
                var validClubs = GetClubsFromStorage().Where(c => c.IsActive).ToList();

                // Build lookup for club regions
                var clubRegionLookup = validClubs.ToDictionary(c => c.Id ?? 0, c => c.RegionalFederation);

                // Determine effective region(s) for filtering
                // For regional admins: use their managed regions if no specific region provided
                // For site admins: use provided region or no filter
                string? effectiveRegion = region;
                List<string>? effectiveRegions = null;

                if (isRegionalAdmin && !isSiteAdmin)
                {
                    if (!string.IsNullOrEmpty(region) && managedRegions.Contains(region))
                    {
                        // Specific region selected that's in their managed regions - use it
                        effectiveRegion = region;
                    }
                    else if (managedRegions.Count == 1)
                    {
                        // Single region admin - force to their region
                        effectiveRegion = managedRegions.First();
                    }
                    else
                    {
                        // Multi-region admin with no specific region - filter by all their regions
                        effectiveRegion = null;
                        effectiveRegions = managedRegions;
                    }
                }

                // Get clubs in the selected region(s) if region filter is active
                var clubsInRegion = new HashSet<int>();
                if (!string.IsNullOrEmpty(effectiveRegion))
                {
                    clubsInRegion = validClubs
                        .Where(c => c.RegionalFederation == effectiveRegion)
                        .Select(c => c.Id ?? 0)
                        .Where(id => id > 0)
                        .ToHashSet();
                }
                else if (effectiveRegions != null && effectiveRegions.Any())
                {
                    // Multi-region filter
                    clubsInRegion = validClubs
                        .Where(c => effectiveRegions.Contains(c.RegionalFederation ?? ""))
                        .Select(c => c.Id ?? 0)
                        .Where(id => id > 0)
                        .ToHashSet();
                }

                // ⚠️ Medlemskatalogen (en SQL-fråga, sju egenskaper) i stället för GetAll av fullständiga
                // IMember — 4 s vid 20 000 medlemmar även när svaret var 50 rader (skalplanen 2026-10-12).
                var filteredMembers = _directory.All();

                // Apply search filter
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchLower = search.ToLowerInvariant();
                    filteredMembers = filteredMembers.Where(m =>
                        m.FirstName.ToLowerInvariant().Contains(searchLower) ||
                        m.LastName.ToLowerInvariant().Contains(searchLower) ||
                        m.Email.ToLowerInvariant().Contains(searchLower)
                    ).ToList();
                }

                // Apply region filter (always enforced for regional admins)
                if (clubsInRegion.Any())
                    filteredMembers = filteredMembers.Where(m => m.PrimaryClubId is int c && clubsInRegion.Contains(c)).ToList();

                // Apply club admin restriction (always enforced — club admins only see
                // members of clubs they manage; the explicit clubId filter below is
                // applied on top and an out-of-scope clubId yields an empty list).
                if (isClubAdmin)
                {
                    var managedClubIdsSet = managedClubIds.ToHashSet();
                    filteredMembers = filteredMembers.Where(m => m.PrimaryClubId is int c && managedClubIdsSet.Contains(c)).ToList();
                }

                // Apply club filter
                if (clubId.HasValue)
                    filteredMembers = filteredMembers.Where(m => m.PrimaryClubId == clubId.Value).ToList();

                // Pre-load all roles once into a dictionary (avoids N+1: was called per-member
                // in role filter AND again per-member in view model creation)
                var roleIndex = MemberRoleIndex.Load(DatabaseFactory);
                var memberRolesDict = filteredMembers.ToDictionary(
                    m => m.MemberId,
                    m => roleIndex.Of(m.MemberId)
                );

                // Apply role filter using pre-loaded roles
                if (!string.IsNullOrEmpty(role))
                {
                    filteredMembers = filteredMembers.Where(m =>
                    {
                        var memberRoles = memberRolesDict[m.MemberId];

                        // Handle special cases for ClubAdmin and RegionalAdmin which have suffixes like ClubAdmin_1234
                        if (role.Equals("ClubAdmin", StringComparison.OrdinalIgnoreCase))
                        {
                            return memberRoles.Any(r => r.StartsWith("ClubAdmin_", StringComparison.OrdinalIgnoreCase));
                        }
                        if (role.Equals("RegionalAdmin", StringComparison.OrdinalIgnoreCase))
                        {
                            return memberRoles.Any(r => r.StartsWith("RegionalAdmin_", StringComparison.OrdinalIgnoreCase));
                        }

                        return memberRoles.Contains(role, StringComparer.OrdinalIgnoreCase);
                    }).ToList();
                }

                // Count locked-out members within the current scope (region/club/search/role all
                // applied above), so the badge honours a regional admin's region restriction. This
                // is computed BEFORE the lockedOnly filter so the count is stable whether or not the
                // "show only locked" toggle is on. IMember.IsLockedOut is already loaded — no N+1.
                var lockedCount = filteredMembers.Count(m => m.IsLockedOut);

                // Apply "locked accounts only" filter
                if (lockedOnly)
                {
                    filteredMembers = filteredMembers.Where(m => m.IsLockedOut).ToList();
                }

                // Länkarna i radmenyn (klubb-/kretssida) — en uppslagning för hela listan
                var (clubUrlLookup, regionUrlLookup) = GetClubAndRegionUrls();

                // Transform to view models using pre-loaded roles
                var lastSeenAll = _activity.GetAll();
                var memberList = filteredMembers.Select(m => {
                    var primaryClubIdStr = m.PrimaryClubIdRaw;
                    var primaryClubName = "No Club";
                    var hasInvalidClubReference = false;
                    int? memberPrimaryClubId = null;
                    var memberRegion = "";

                    if (!string.IsNullOrEmpty(primaryClubIdStr) && int.TryParse(primaryClubIdStr, out var parsedClubId))
                    {
                        memberPrimaryClubId = parsedClubId;
                        var club = validClubs.FirstOrDefault(c => c.Id == parsedClubId);
                        if (club != null)
                        {
                            primaryClubName = club.Name;
                            memberRegion = club.RegionalFederation;
                        }
                        else
                        {
                            primaryClubName = $"⚠️ Invalid Club (ID: {parsedClubId})";
                            hasInvalidClubReference = true;
                        }
                    }

                    lastSeenAll.TryGetValue(m.MemberId, out var seenRow);
                    var lastActive = seenRow.Web;
                    var lastMobileActive = seenRow.Mobile;
                    var phoneNumber = m.Phone;
                    var memberRoles = memberRolesDict[m.MemberId];

                    var primaryClubUrl = memberPrimaryClubId.HasValue && clubUrlLookup.TryGetValue(memberPrimaryClubId.Value, out var cu)
                        ? cu
                        : "";
                    var regionUrl = !string.IsNullOrWhiteSpace(memberRegion) && regionUrlLookup.TryGetValue(memberRegion, out var ru)
                        ? ru
                        : "";

                    return new MemberListItem
                    {
                        Id = m.MemberId,
                        Name = m.Name,
                        Email = m.Email,
                        FirstName = m.FirstName,
                        LastName = m.LastName,
                        ProfilePictureUrl = m.ProfilePictureUrl,
                        PrimaryClubName = primaryClubName,
                        PrimaryClubId = memberPrimaryClubId,
                        PrimaryClubUrl = primaryClubUrl,
                        Region = memberRegion,
                        RegionUrl = regionUrl,
                        PhoneNumber = phoneNumber,
                        IsApproved = m.IsApproved,
                        IsLockedOut = m.IsLockedOut,
                        Groups = memberRoles,
                        HasInvalidClubReference = hasInvalidClubReference,
                        LastActive = lastActive,
                        LastActiveDisplay = FormatLastActive(lastActive),
                        LastActiveSortValue = lastActive?.Ticks ?? 0,
                        LastMobileActive = lastMobileActive,
                        LastMobileActiveDisplay = FormatLastActive(lastMobileActive),
                        LastMobileActiveSortValue = lastMobileActive?.Ticks ?? 0
                    };
                }).ToList();

                // Apply sorting
                memberList = sortBy switch
                {
                    "name" => sortDesc
                        ? memberList.OrderByDescending(m => m.FirstName).ThenByDescending(m => m.LastName).ToList()
                        : memberList.OrderBy(m => m.FirstName).ThenBy(m => m.LastName).ToList(),
                    "primaryClubName" => sortDesc
                        ? memberList.OrderByDescending(m => m.PrimaryClubName).ToList()
                        : memberList.OrderBy(m => m.PrimaryClubName).ToList(),
                    "lastMobileActiveSortValue" => sortDesc
                        ? memberList.OrderByDescending(m => m.LastMobileActiveSortValue).ToList()
                        : memberList.OrderBy(m => m.LastMobileActiveSortValue).ToList(),
                    _ => sortDesc
                        ? memberList.OrderByDescending(m => m.LastActiveSortValue).ToList()
                        : memberList.OrderBy(m => m.LastActiveSortValue).ToList()
                };

                // Pagination
                var totalCount = memberList.Count;
                var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
                var pagedMembers = memberList
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList();

                // Build club ID → name lookup for frontend badge display
                var clubLookup = validClubs
                    .Where(c => c.Id.HasValue)
                    .ToDictionary(c => c.Id.Value.ToString(), c => c.Name ?? "");

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        items = pagedMembers,
                        page = page,
                        pageSize = pageSize,
                        totalCount = totalCount,
                        totalPages = totalPages,
                        hasNextPage = page < totalPages,
                        hasPreviousPage = page > 1,
                        clubLookup = clubLookup,
                        lockedCount = lockedCount
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading members: " + ex.Message });
            }
        }

        /// <summary>
        /// Export members to CSV with current filters
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> ExportMembers(
            string? search = null,
            string? region = null,
            int? clubId = null,
            string? role = null)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Get current valid clubs for filtering
                var validClubs = GetClubsFromStorage().Where(c => c.IsActive).ToList();

                // Get clubs in the selected region if region filter is active
                var clubsInRegion = new HashSet<int>();
                if (!string.IsNullOrEmpty(region))
                {
                    clubsInRegion = validClubs
                        .Where(c => c.RegionalFederation == region)
                        .Select(c => c.Id ?? 0)
                        .Where(id => id > 0)
                        .ToHashSet();
                }

                // Fyra egenskaper per medlem (skalplanen B), inte hela registret som IMember.
                IEnumerable<HpskSite.Services.MemberPropertyRow> regularMembers =
                    _memberProperties.Read(new[] { "firstName", "lastName", "phoneNumber", "primaryClubId" });

                // Apply search filter
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchLower = search.ToLowerInvariant();
                    regularMembers = regularMembers.Where(m =>
                        (m.Get("firstName").ToLowerInvariant().Contains(searchLower)) ||
                        (m.Get("lastName").ToLowerInvariant().Contains(searchLower)) ||
                        (m.Email?.ToLowerInvariant().Contains(searchLower) ?? false)
                    );
                }

                // Apply region filter
                if (!string.IsNullOrEmpty(region) && clubsInRegion.Any())
                {
                    regularMembers = regularMembers.Where(m =>
                    {
                        var memberClubIdStr = m.Get("primaryClubId");
                        if (int.TryParse(memberClubIdStr, out var memberClubId))
                        {
                            return clubsInRegion.Contains(memberClubId);
                        }
                        return false;
                    });
                }

                // Apply club filter
                if (clubId.HasValue)
                {
                    regularMembers = regularMembers.Where(m =>
                    {
                        var memberClubIdStr = m.Get("primaryClubId");
                        if (int.TryParse(memberClubIdStr, out var memberClubId))
                        {
                            return memberClubId == clubId.Value;
                        }
                        return false;
                    });
                }

                // Apply role filter
                var exportRoles = MemberRoleIndex.Load(DatabaseFactory);
                if (!string.IsNullOrEmpty(role))
                {
                    regularMembers = regularMembers.Where(m =>
                    {
                        var memberRoles = exportRoles.Of(m.Id);

                        // Handle special cases for ClubAdmin and RegionalAdmin which have suffixes like ClubAdmin_1234
                        if (role.Equals("ClubAdmin", StringComparison.OrdinalIgnoreCase))
                        {
                            return memberRoles.Any(r => r.StartsWith("ClubAdmin_", StringComparison.OrdinalIgnoreCase));
                        }
                        if (role.Equals("RegionalAdmin", StringComparison.OrdinalIgnoreCase))
                        {
                            return memberRoles.Any(r => r.StartsWith("RegionalAdmin_", StringComparison.OrdinalIgnoreCase));
                        }

                        return memberRoles.Contains(role, StringComparer.OrdinalIgnoreCase);
                    });
                }

                // Exclude the demo/test club Ankeborg — its members are fake test users
                // that shouldn't appear in the exported member list. Match by primaryClubId
                // (same approach as the admin statistics exclusion), resolving the club id(s)
                // whose name contains "ankeborg" (case-insensitive). Uses the unfiltered club
                // list so the demo club is caught even if it's currently unpublished.
                var ankeborgClubIds = GetClubsFromStorage()
                    .Where(c => (c.Name ?? "").Contains("ankeborg", StringComparison.OrdinalIgnoreCase))
                    .Select(c => c.Id ?? 0)
                    .Where(id => id > 0)
                    .ToHashSet();

                if (ankeborgClubIds.Any())
                {
                    regularMembers = regularMembers.Where(m =>
                    {
                        var memberClubIdStr = m.Get("primaryClubId");
                        if (int.TryParse(memberClubIdStr, out var memberClubId))
                        {
                            return !ankeborgClubIds.Contains(memberClubId);
                        }
                        return true; // no/invalid primary club → keep
                    });
                }

                // Build CSV
                var csv = new StringBuilder();
                csv.AppendLine("Namn,E-post,Telefon,Klubb,Krets,Grupper,Status,Senast aktiv (webb),Senast aktiv (app)");

                foreach (var m in regularMembers)
                {
                    var primaryClubIdStr = m.Get("primaryClubId");
                    var primaryClubName = "";
                    var memberRegion = "";

                    if (!string.IsNullOrEmpty(primaryClubIdStr) && int.TryParse(primaryClubIdStr, out var parsedClubId))
                    {
                        var club = validClubs.FirstOrDefault(c => c.Id == parsedClubId);
                        if (club != null)
                        {
                            primaryClubName = club.Name;
                            memberRegion = GetRegionDescription(club.RegionalFederation);
                        }
                    }

                    var firstName = m.Get("firstName") ?? "";
                    var lastName = m.Get("lastName") ?? "";
                    var phoneNumber = m.Get("phoneNumber") ?? "";
                    var memberRoles = exportRoles.Of(m.Id)
                        .Where(g => !g.StartsWith("ClubAdmin_", StringComparison.OrdinalIgnoreCase));
                    var seenCsv = _activity.Get(m.Id);
                    var lastActive = seenCsv.Web;
                    var lastMobileActive = seenCsv.Mobile;

                    csv.AppendLine(string.Join(",",
                        EscapeCsvField($"{firstName} {lastName}"),
                        EscapeCsvField(m.Email ?? ""),
                        EscapeCsvField(phoneNumber),
                        EscapeCsvField(primaryClubName),
                        EscapeCsvField(memberRegion),
                        EscapeCsvField(string.Join("; ", memberRoles)),
                        m.IsApproved ? "Godkänd" : "Väntande",
                        SwedishTime.FromUtc(lastActive)?.ToString("yyyy-MM-dd HH:mm") ?? "",
                        SwedishTime.FromUtc(lastMobileActive)?.ToString("yyyy-MM-dd HH:mm") ?? ""
                    ));
                }

                var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
                var fileName = $"medlemmar_{DateTime.Now:yyyy-MM-dd}.csv";
                return File(bytes, "text/csv; charset=utf-8", fileName);
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error exporting members: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets all regions for user management filter dropdown
        /// Returns ALL regions from the Federations enum, sorted in Swedish alphabetical order
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRegionsForUserManagement()
        {
            // Allow site admins and regional admins
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var swedishComparer = StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false);

                // Get all regions from the enum
                var regions = Enum.GetValues(typeof(Federations.RegionalFederations))
                    .Cast<Federations.RegionalFederations>()
                    .Select(f => new
                    {
                        id = f.ToString(),
                        name = f.GetDescription()
                    })
                    .OrderBy(r => r.name, swedishComparer)
                    .ToList();

                return Json(new { success = true, regions = regions });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading regions: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets clubs for a specific region (for cascading dropdown in user management)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetClubsForRegion(string region)
        {
            // Allow site admins and regional admins
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var clubs = GetClubsFromStorage()
                    .Where(c => c.IsActive);

                // Determine effective region(s) for filtering
                string? effectiveRegion = region;
                List<string>? effectiveRegions = null;

                if (isRegionalAdmin && !isSiteAdmin)
                {
                    if (!string.IsNullOrEmpty(region) && managedRegions.Contains(region))
                    {
                        // Specific region selected that's in their managed regions - use it
                        effectiveRegion = region;
                    }
                    else if (managedRegions.Count == 1)
                    {
                        // Single region admin - force to their region
                        effectiveRegion = managedRegions.First();
                    }
                    else
                    {
                        // Multi-region admin with no specific region - filter by all their regions
                        effectiveRegion = null;
                        effectiveRegions = managedRegions;
                    }
                }

                // Apply region filter
                if (!string.IsNullOrEmpty(effectiveRegion))
                {
                    clubs = clubs.Where(c => c.RegionalFederation == effectiveRegion);
                }
                else if (effectiveRegions != null && effectiveRegions.Any())
                {
                    // Multi-region filter
                    clubs = clubs.Where(c => effectiveRegions.Contains(c.RegionalFederation ?? ""));
                }

                var clubList = clubs
                    .OrderBy(c => c.Name, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false))
                    .Select(c => new { id = c.Id, name = c.Name })
                    .ToList();

                return Json(new { success = true, clubs = clubList });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        private string EscapeCsvField(string field)
        {
            if (string.IsNullOrEmpty(field)) return "";
            if (field.Contains(',') || field.Contains('"') || field.Contains('\n'))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }

        private string GetRegionDescription(string regionCode)
        {
            if (string.IsNullOrEmpty(regionCode)) return "";
            if (Enum.TryParse<Federations.RegionalFederations>(regionCode, out var federation))
            {
                return federation.GetDescription();
            }
            return regionCode;
        }

        /// <summary>
        /// Internal class for member list items
        /// </summary>
        private class MemberListItem
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public string Email { get; set; } = "";
            public string FirstName { get; set; } = "";
            public string LastName { get; set; } = "";
            public string ProfilePictureUrl { get; set; } = "";
            public string PrimaryClubName { get; set; } = "";
            public int? PrimaryClubId { get; set; }
            public string PrimaryClubUrl { get; set; } = "";
            public string Region { get; set; } = "";
            public string RegionUrl { get; set; } = "";
            public string PhoneNumber { get; set; } = "";
            public bool IsApproved { get; set; }
            public bool IsLockedOut { get; set; }
            public string[] Groups { get; set; } = Array.Empty<string>();
            public bool HasInvalidClubReference { get; set; }
            public DateTime? LastActive { get; set; }
            public string LastActiveDisplay { get; set; } = "";
            public long LastActiveSortValue { get; set; }
            public DateTime? LastMobileActive { get; set; }
            public string LastMobileActiveDisplay { get; set; } = "";
            public long LastMobileActiveSortValue { get; set; }
        }

        /// <summary>
        /// Gets a single member by ID with all details
        /// Optimized: Clubs and groups are loaded separately by frontend on tab init
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMember(int id)
        {
            // Allow site admins or club admins for member's clubs
            if (!await _authService.CanEditMemberAsync(id))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Check if current user is site admin (for frontend to show/hide certain features)
                var isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
                var member = _memberService.GetById(id);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                var editorGroups = new HashSet<string>(
                    await GetGroupEditorGroupNamesAsync(), StringComparer.OrdinalIgnoreCase);

                // Parse additional club IDs
                var additionalClubIds = new List<int>();
                var memberClubIdsStr = member.GetValue("memberClubIds")?.ToString() ?? "";
                if (!string.IsNullOrEmpty(memberClubIdsStr))
                {
                    additionalClubIds = memberClubIdsStr.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Where(s => int.TryParse(s.Trim(), out _))
                        .Select(s => int.Parse(s.Trim()))
                        .ToList();
                }

                // Parse primary club ID as int for frontend
                var primaryClubIdStr = member.GetValue("primaryClubId")?.ToString() ?? "";
                int? primaryClubId = null;
                if (!string.IsNullOrEmpty(primaryClubIdStr) && int.TryParse(primaryClubIdStr, out var parsedClubId))
                {
                    primaryClubId = parsedClubId;
                }

                var memberData = new
                {
                    id = member.Id,
                    firstName = member.GetValue("firstName")?.ToString() ?? "",
                    lastName = member.GetValue("lastName")?.ToString() ?? "",
                    email = member.Email,
                    phoneNumber = member.GetValue("phoneNumber")?.ToString() ?? "",
                    shooterIdNumber = member.GetValue("shooterIdNumber")?.ToString() ?? "",
                    address = member.GetValue("address")?.ToString() ?? "",
                    postalCode = member.GetValue("postalCode")?.ToString() ?? "",
                    city = member.GetValue("city")?.ToString() ?? "",
                    personNumber = member.GetValue("personNumber")?.ToString() ?? "",
                    memberSince = member.GetValue("memberSince")?.ToString() ?? "",
                    profilePictureUrl = member.GetValue<string>("profilePictureUrl") ?? "",
                    primaryClubId = primaryClubId,
                    additionalClubIds = additionalClubIds.ToArray(),
                    precisionShooterClass = member.GetValue("precisionShooterClass")?.ToString() ?? "",
                    isApproved = member.IsApproved,
                    // Member-database expansion — PERSON-LEVEL fields only (club-scoped facts
                    // come from ClubMembership via ClubMembershipController). Guarded reads.
                    birthDate = GetVal(member, "birthDate"),
                    landlinePhone = GetVal(member, "landlinePhone"),
                    gender = GetVal(member, "gender"),
                    coAddress = GetVal(member, "coAddress"),
                    pnrIncomplete = GetVal(member, "pnrIncomplete"),
                    guardian1Name = GetVal(member, "guardian1Name"),
                    guardian1Mobile = GetVal(member, "guardian1Mobile"),
                    guardian1Email = GetVal(member, "guardian1Email"),
                    guardian2Name = GetVal(member, "guardian2Name"),
                    guardian2Mobile = GetVal(member, "guardian2Mobile"),
                    guardian2Email = GetVal(member, "guardian2Email"),
                    emergencyContactName = GetVal(member, "emergencyContactName"),
                    emergencyContactPhone = GetVal(member, "emergencyContactPhone"),
                    // Which checkboxes start out ticked — so only the roles the editor offers at
                    // all (GetGroupEditorGroupNamesAsync), which leaves out ClubAdmin_* because
                    // those are managed via the club-admin surface.
                    groups = _memberService.GetAllRoles(member.Id)
                        .Where(g => editorGroups.Contains(g))
                        .ToArray()
                };

                return Json(new { success = true, data = memberData, isSiteAdmin = isSiteAdmin });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading member: " + ex.Message });
            }
        }

        /// <summary>
        /// Närmast anhörig och målsman för EN medlem — klubbens medlemslista, Åtgärder →
        /// "Anhörig och målsman…". Klubbadmin eller styrelseledamot i någon av medlemmens klubbar,
        /// eller sajtadmin. Läsningen loggas; uppgifterna finns aldrig i listans rader.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("klubbadmin/styrelse i medlemmens klubb eller sajtadmin: _nextOfKin.CanReadViaClubAsync prövas först")]
        public async Task<IActionResult> GetMemberNextOfKin(int id)
        {
            // Samma svar för "finns inte" och "får inte" — ingen ska kunna pröva sig fram till id:n.
            if (!await _nextOfKin.CanReadViaClubAsync(id))
                return Json(new { success = false, message = "Du har inte behörighet att se de här uppgifterna." });

            var info = await _nextOfKin.ReadForClubAsync(id);
            if (info == null)
                return Json(new { success = false, message = "Medlemmen hittades inte." });

            return Json(new { success = true, data = info });
        }

        /// <summary>
        /// Creates or updates a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveMember(
            int? id,
            string firstName,
            string lastName,
            string email,
            string phoneNumber = "",
            string shooterIdNumber = "",
            string address = "",
            string postalCode = "",
            string city = "",
            string personNumber = "",
            // ⚠️⚠️ NULL SOM DEFAULT, inte "". Fältet är borttaget ur båda medlemsdialogerna, så
            // det kommer inte längre med i posten — och med "" som default hade varje sparning
            // skrivit tom sträng över det gamla värdet. Det är den enda uppgift som finns för
            // medlemmar som ännu inte har ett klubbmedlemskap med datum, och föreningsintygets
            // reservläsning hänger på den tills omarbetningen är klar.
            //
            // Samma regel som `UpdateProfile` redan följer: sätt bara det som skickades.
            string? memberSince = null,
            int? primaryClubId = null,
            string additionalClubIds = "",
            string precisionShooterClass = "",
            bool isApproved = false,
            string[] groups = null,
            // Member-database expansion — PERSON-LEVEL fields only (see Documentation/MEMBER_DATABASE.md).
            // Club-scoped membership facts live in the ClubMembership table (ClubMembershipController),
            // NOT on the shared member/login. Default null = "not submitted" → field is preserved.
            string birthDate = null, string landlinePhone = null, string gender = null, string coAddress = null,
            string pnrIncomplete = null,
            string guardian1Name = null, string guardian1Mobile = null, string guardian1Email = null,
            string guardian2Name = null, string guardian2Mobile = null, string guardian2Email = null,
            string emergencyContactName = null, string emergencyContactPhone = null)
        {
            try
            {
                // Check authorization: site admins can do anything, club admins can edit members of their clubs
                bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();

                if (id.HasValue && id.Value > 0)
                {
                    // Editing existing member - check if allowed
                    if (!await _authService.CanEditMemberAsync(id.Value))
                    {
                        return Json(new { success = false, message = "Access denied" });
                    }
                }
                else
                {
                    // Creating new member - require site admin (club admins use the Add Member flow in club admin panel)
                    if (!isSiteAdmin)
                    {
                        return Json(new { success = false, message = "Access denied" });
                    }
                }

                Console.WriteLine($"SaveMember - ID: {id}, Email: {email}, FirstName: {firstName}");
                Console.WriteLine($"PrimaryClubId: {primaryClubId}, AdditionalClubIds: {additionalClubIds}");
                Console.WriteLine($"Groups: {string.Join(", ", groups ?? new string[0])}");

                // Get current valid clubs for validation
                var clubs = GetClubsFromStorage();
                var validClubs = clubs.Where(c => c.IsActive).ToList();

                // Validate primary club ID if provided
                if (primaryClubId.HasValue)
                {
                    var primaryClub = validClubs.FirstOrDefault(c => c.Id == primaryClubId.Value);
                    if (primaryClub == null)
                    {
                        return Json(new { success = false, message = $"Invalid primary club ID: {primaryClubId}. Club does not exist or is inactive." });
                    }
                }

                // New member — require club selection
                if (!id.HasValue || id.Value <= 0)
                {
                    if (!primaryClubId.HasValue || primaryClubId.Value <= 0)
                    {
                        return Json(new { success = false, message = "Du måste välja en klubb för ny medlem" });
                    }
                }

                // Validate additional club IDs if provided
                var additionalClubIdList = new List<int>();
                if (!string.IsNullOrEmpty(additionalClubIds))
                {
                    var additionalIds = additionalClubIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Trim())
                        .Where(s => int.TryParse(s, out _))
                        .Select(s => int.Parse(s))
                        .ToList();

                    foreach (var clubId in additionalIds)
                    {
                        var club = validClubs.FirstOrDefault(c => c.Id == clubId);
                        if (club == null)
                        {
                            return Json(new { success = false, message = $"Invalid additional club ID: {clubId}. Club does not exist or is inactive." });
                        }
                        additionalClubIdList.Add(clubId);
                    }
                }

                if (id.HasValue && id.Value > 0)
                {
                    // Edit existing member
                    var member = _memberService.GetById(id.Value);
                    if (member == null)
                    {
                        return Json(new { success = false, message = "Member not found" });
                    }

                    Console.WriteLine($"Updating member: {member.Name}");

                    // Track approval status change for email notification
                    bool wasApproved = member.IsApproved;
                    bool nowApproved = isApproved;

                    // Update member properties
                    member.SetValue("firstName", firstName ?? "");
                    member.SetValue("lastName", lastName ?? "");
                    member.Email = email ?? "";
                    member.Username = email ?? "";
                    member.SetValue("phoneNumber", phoneNumber ?? "");
                    member.SetValue("shooterIdNumber", shooterIdNumber ?? "");
                    member.SetValue("address", address ?? "");
                    member.SetValue("postalCode", postalCode ?? "");
                    member.SetValue("city", city ?? "");
                    member.SetValue("personNumber", personNumber ?? "");
                    // ⚠️ Bara när fältet FAKTISKT skickades. Se parameterns kommentar.
                    if (memberSince != null) member.SetValue("memberSince", memberSince);
                    // ⚠️ Klubbtillhörigheten ändras i dialogen Medlemskap (ClubMembership/SaveCard) sedan 2026-11-26. Redigera medlem
                    // skickar inte längre fälten, och en utebliven parameter får ALDRIG tömma medlemmens klubbar.
                    if (Request.Form.ContainsKey("primaryClubId") || Request.Form.ContainsKey("additionalClubIds"))
                    {
                        member.SetValue("primaryClubId", primaryClubId);
                        member.SetValue("memberClubIds", string.Join(",", additionalClubIdList));
                    }
                    // Only update shooter class if explicitly provided (prevents clearing on general profile updates)
                    if (!string.IsNullOrEmpty(precisionShooterClass))
                    {
                        member.SetValue("precisionShooterClass", precisionShooterClass);
                    }
                    ApplyPersonFields(member, birthDate, landlinePhone, gender, coAddress, pnrIncomplete,
                        guardian1Name, guardian1Mobile, guardian1Email, guardian2Name, guardian2Mobile, guardian2Email,
                        emergencyContactName, emergencyContactPhone);
                    member.IsApproved = isApproved;
                    member.Name = $"{firstName} {lastName}";

                    _memberService.Save(member);
                    Console.WriteLine("Member saved successfully");

                    // ⚠️ Klubbtillhörigheten kan just ha ändrats (primaryClubId / memberClubIds).
                    // Relationen ska då finnas i ClubMembership så klubben HAR någonstans att
                    // skriva "medlem sedan". Datumet sätts aldrig här — se `EnsureClubMemberships`.
                    // EFTER Save: raden härleds ur egenskaperna, som måste vara skrivna först.
                    EnsureClubMemberships(member.Id);

                    // Send email notification if approval status changed from false to true
                    if (!wasApproved && nowApproved)
                    {
                        try
                        {
                            // Generate auto-login token for newly approved member
                            var autoLoginToken = Guid.NewGuid().ToString("N");
                            var tokenExpiry = DateTime.UtcNow.AddDays(7);
                            _tokens.Issue(member.Id, MemberTokenPurpose.AutoLogin, autoLoginToken, tokenExpiry); // skalplanen B5: ingen medlemssparning

                            // Beskedet kommer från KLUBBEN — svaret ska dit, inte till sajtägaren.
                            await _emailService.SendApprovalNotificationAsync(
                                email, member.Name, autoLoginToken,
                                _replyContacts.ForMembersOwnClub(member));
                            Console.WriteLine($"Approval email sent to {email}");
                        }
                        catch (Exception emailEx)
                        {
                            Console.WriteLine($"Failed to send approval email: {emailEx.Message}");
                            // Don't fail the operation if email fails
                        }
                    }

                    // Update groups - only site admins can modify member groups
                    if (isSiteAdmin)
                    {
                        var currentRoles = _memberService.GetAllRoles(member.Id).ToList();
                        var newGroups = groups ?? new string[0];

                        // Only roles the editor actually offered may be removed by this diff. The
                        // client cannot post back a role it was never shown (see
                        // GetGroupEditorGroupNamesAsync), so an unfiltered Except() reads "not
                        // posted" as "unchecked" and silently deletes it.
                        var offered = new HashSet<string>(
                            await GetGroupEditorGroupNamesAsync(), StringComparer.OrdinalIgnoreCase);
                        var rolesToRemove = currentRoles
                            .Except(newGroups)
                            .Where(role => offered.Contains(role))
                            .ToList();
                        var rolesToAdd = newGroups.Except(currentRoles).ToList();

                        var keptRoles = currentRoles.Except(newGroups).Except(rolesToRemove).ToList();
                        if (keptRoles.Count > 0)
                        {
                            Console.WriteLine($"Kept roles not offered by the group editor: {string.Join(", ", keptRoles)}");
                        }

                        Console.WriteLine($"Current roles: {string.Join(", ", currentRoles)}");
                        Console.WriteLine($"New roles: {string.Join(", ", newGroups)}");

                        foreach (var role in rolesToRemove)
                        {
                            _memberService.DissociateRole(member.Id, role);
                        }
                        foreach (var role in rolesToAdd)
                        {
                            _memberService.AssignRole(member.Id, role);
                        }
                    }
                    else
                    {
                        Console.WriteLine("Skipping group update - user is not a site admin");
                    }

                    return Json(new { success = true, message = "Member updated successfully." });
                }
                else
                {
                    Console.WriteLine("Creating new member");

                    // Check if email already exists
                    var existingMember = _memberService.GetByEmail(email);
                    if (existingMember != null)
                    {
                        return Json(new { success = false, message = "A member with this email already exists" });
                    }

                    // Create member
                    var newMember = _memberService.CreateMember(
                        email,
                        email,
                        $"{firstName} {lastName}",
                        "hpskMember"
                    );

                    // Set custom properties
                    newMember.SetValue("firstName", firstName ?? "");
                    newMember.SetValue("lastName", lastName ?? "");
                    newMember.SetValue("phoneNumber", phoneNumber ?? "");
                    newMember.SetValue("shooterIdNumber", shooterIdNumber ?? "");
                    newMember.SetValue("address", address ?? "");
                    newMember.SetValue("postalCode", postalCode ?? "");
                    newMember.SetValue("city", city ?? "");
                    newMember.SetValue("personNumber", personNumber ?? "");
                    // En NY medlem har inget att förlora, men håll formen lika: tomt = skriv inte.
                    if (memberSince != null) newMember.SetValue("memberSince", memberSince);
                    newMember.SetValue("primaryClubId", primaryClubId);
                    newMember.SetValue("memberClubIds", string.Join(",", additionalClubIdList));
                    newMember.SetValue("precisionShooterClass", precisionShooterClass ?? "");
                    ApplyPersonFields(newMember, birthDate, landlinePhone, gender, coAddress, pnrIncomplete,
                        guardian1Name, guardian1Mobile, guardian1Email, guardian2Name, guardian2Mobile, guardian2Email,
                        emergencyContactName, emergencyContactPhone);
                    newMember.IsApproved = isApproved;

                    _memberService.Save(newMember);
                    Console.WriteLine("New member saved successfully");

                    // Samma sak för en nyskapad medlem: relationen, aldrig datumet.
                    EnsureClubMemberships(newMember.Id);

                    // Always assign to Users group first (default for all members)
                    _memberService.AssignRole(newMember.Id, "Users");

                    // Assign additional groups if provided
                    if (groups != null)
                    {
                        foreach (var role in groups.Where(g => g != "Users")) // Avoid duplicate Users assignment
                        {
                            _memberService.AssignRole(newMember.Id, role);
                        }
                    }

                    return Json(new { success = true, message = "Member created successfully. They will need to set their password via registration." });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"SaveMember error: {ex.Message}");
                Console.WriteLine($"Stack trace: {ex.StackTrace}");
                return Json(new { success = false, message = "Error saving member: " + ex.Message });
            }
        }

        // ---- Member-database expansion helpers (see Documentation/MEMBER_DATABASE.md) ----
        // Reads a member property, returning "" if the alias doesn't exist yet (guarded so
        // GetMember is safe before the backoffice properties have been created).
        private static string GetVal(IMember member, string alias)
            => member.HasProperty(alias) ? (member.GetValue(alias)?.ToString() ?? "") : "";

        // Writes a member property only if the alias exists on the member type (no-op otherwise).
        private static void SetIfPresent(IMember member, string alias, object value)
        {
            if (member.HasProperty(alias))
            {
                member.SetValue(alias, value);
            }
        }

        // Applies PERSON-LEVEL expansion fields to a member (shared across all the person's
        // clubs). Club-scoped facts belong in ClubMembership, not here. A null value means
        // "not submitted by this form" and is skipped so the field is preserved; an empty
        // string is a submitted value and clears the field.
        private static void ApplyPersonFields(IMember member,
            string birthDate, string landlinePhone, string gender, string coAddress, string pnrIncomplete,
            string guardian1Name, string guardian1Mobile, string guardian1Email,
            string guardian2Name, string guardian2Mobile, string guardian2Email,
            string emergencyContactName, string emergencyContactPhone)
        {
            SetStrIfProvided(member, "birthDate", birthDate);
            SetStrIfProvided(member, "landlinePhone", landlinePhone);
            SetStrIfProvided(member, "gender", gender);
            SetStrIfProvided(member, "coAddress", coAddress);
            SetBoolIfProvided(member, "pnrIncomplete", pnrIncomplete);
            SetStrIfProvided(member, "guardian1Name", guardian1Name);
            SetStrIfProvided(member, "guardian1Mobile", guardian1Mobile);
            SetStrIfProvided(member, "guardian1Email", guardian1Email);
            SetStrIfProvided(member, "guardian2Name", guardian2Name);
            SetStrIfProvided(member, "guardian2Mobile", guardian2Mobile);
            SetStrIfProvided(member, "guardian2Email", guardian2Email);
            SetStrIfProvided(member, "emergencyContactName", emergencyContactName);
            SetStrIfProvided(member, "emergencyContactPhone", emergencyContactPhone);
        }

        // Writes only when the form actually submitted the field (value != null).
        private static void SetStrIfProvided(IMember member, string alias, string value)
        {
            if (value != null) SetIfPresent(member, alias, value);
        }
        private static void SetBoolIfProvided(IMember member, string alias, string value)
        {
            if (value != null) SetIfPresent(member, alias, ToBool(value));
        }

        // Boolean member properties (True/false editor) store a bool; the forms POST
        // "true"/"false"/"on" strings, so normalise here.
        private static bool ToBool(string value)
            => value == "true" || value == "True" || value == "on" || value == "1";

        /// <summary>
        /// Deletes a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteMember(int memberId)
        {
            // Hard delete purges the person + ALL their data across every club and competition,
            // so it's SITE-ADMIN ONLY. A club admin "removes" a member by ending that club's
            // membership (ClubMembership → Utträdd via ClubMembershipController.EndMembership),
            // which is club-scoped and reversible.
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Endast systemadministratör kan radera en medlem permanent. Använd \"Avsluta medlemskap\" för att ta bort medlemmen ur klubben." });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member != null)
                {
                    // Purge the member's subject-owned rows across all custom tables FIRST, so a
                    // hard delete doesn't leave orphaned training/competition/match/märken/etc. data.
                    var purge = _purgeService.PurgeMemberData(memberId);
                    if (purge.Errors.Count > 0)
                    {
                        Console.WriteLine($"[DeleteMember] Purge for {memberId} had {purge.Errors.Count} error(s): {string.Join("; ", purge.Errors)}");
                    }

                    _memberService.Delete(member);
                    var anonymized = purge.TotalRowsAnonymized > 0
                        ? $", {purge.TotalRowsAnonymized} uppdrag i tävlingars planering avidentifierade"
                        : "";
                    return Json(new { success = true, message = $"Member deleted successfully ({purge.TotalRowsDeleted} kopplade rader raderade{anonymized})" });
                }
                return Json(new { success = false, message = "Member not found" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error deleting member: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets security status for a member (lockout status, failed login attempts, etc.)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMemberSecurityStatus(int memberId)
        {
            if (!await _authService.CanEditMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                // Get identity user
                var identityUser = await _memberManager.FindByEmailAsync(member.Email ?? "");
                if (identityUser == null)
                {
                    return Json(new { success = false, message = "Identity user not found" });
                }

                var isLockedOut = await _memberManager.IsLockedOutAsync(identityUser);
                var lockoutEnd = identityUser.LockoutEnd;
                var accessFailedCount = identityUser.AccessFailedCount;
                var lastActive = _activity.Get(member.Id).Web;
                var hasPassword = !string.IsNullOrEmpty(identityUser.PasswordHash);

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        memberId = memberId,
                        memberName = member.Name ?? $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim(),
                        email = member.Email,
                        isLockedOut = isLockedOut,
                        lockoutEndUtc = lockoutEnd?.UtcDateTime,
                        lockoutEndLocal = lockoutEnd.HasValue ? lockoutEnd.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : null,
                        accessFailedCount = accessFailedCount,
                        lastActiveDate = SwedishTime.FromUtc(lastActive),
                        lastActiveDisplay = FormatLastActive(lastActive),
                        hasPassword = hasPassword,
                        isApproved = member.IsApproved
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error getting security status: " + ex.Message });
            }
        }

        /// <summary>
        /// Unlocks a locked-out member
        /// Members get locked out after too many failed login attempts
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UnlockMember(int memberId)
        {
            if (!await _authService.CanEditMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                // Get identity user
                var identityUser = await _memberManager.FindByEmailAsync(member.Email ?? "");
                if (identityUser == null)
                {
                    return Json(new { success = false, message = "Identity user not found" });
                }

                // Check if actually locked out
                var isLockedOut = await _memberManager.IsLockedOutAsync(identityUser);
                if (!isLockedOut)
                {
                    return Json(new { success = true, message = "Member is not locked out" });
                }

                // Unlock the member
                await _memberManager.SetLockoutEndDateAsync(identityUser, null);
                await _memberManager.ResetAccessFailedCountAsync(identityUser);

                return Json(new { success = true, message = "Member unlocked successfully" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error unlocking member: " + ex.Message });
            }
        }

        /// <summary>
        /// Sets a new password for a member (admin only)
        /// This allows admins to directly set a password for members who can't receive emails
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetMemberPassword(int memberId, string newPassword)
        {
            if (!await _authService.CanEditMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Validate password
                if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 6)
                {
                    return Json(new { success = false, message = "Password must be at least 6 characters" });
                }

                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                // Get identity user
                var identityUser = await _memberManager.FindByEmailAsync(member.Email ?? "");
                if (identityUser == null)
                {
                    return Json(new { success = false, message = "Identity user not found" });
                }

                // Generate a reset token and use it to set the new password
                var resetToken = await _memberManager.GeneratePasswordResetTokenAsync(identityUser);
                var result = await _memberManager.ResetPasswordAsync(identityUser, resetToken, newPassword);

                if (!result.Succeeded)
                {
                    var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                    return Json(new { success = false, message = "Failed to set password: " + errors });
                }

                // Also unlock the account if it was locked
                if (await _memberManager.IsLockedOutAsync(identityUser))
                {
                    await _memberManager.SetLockoutEndDateAsync(identityUser, null);
                    await _memberManager.ResetAccessFailedCountAsync(identityUser);
                }

                Console.WriteLine($"[SetMemberPassword] Password set for member {member.Email} by admin");

                return Json(new { success = true, message = "Password set successfully" });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SetMemberPassword] Error: {ex.Message}");
                return Json(new { success = false, message = "Error setting password: " + ex.Message });
            }
        }

        /// <summary>
        /// Sends a password reset email to a member (admin-triggered)
        /// This allows admins to help members who have forgotten their password
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendPasswordResetAdmin(int memberId)
        {
            if (!await _authService.CanEditMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                if (string.IsNullOrEmpty(member.Email))
                {
                    return Json(new { success = false, message = "Member has no email address" });
                }

                // Get identity user
                var identityUser = await _memberManager.FindByEmailAsync(member.Email);
                if (identityUser == null)
                {
                    return Json(new { success = false, message = "Identity user not found" });
                }

                // Generate password reset token
                var resetToken = await _memberManager.GeneratePasswordResetTokenAsync(identityUser);

                // Store token with expiry (24 hours)
                var tokenExpiry = DateTime.UtcNow.AddHours(24);
                _tokens.Issue(member.Id, MemberTokenPurpose.PasswordReset, resetToken, tokenExpiry); // skalplanen B5: ingen medlemssparning

                // Send password reset email
                var memberName = member.Name ?? $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();
                await _emailService.SendPasswordResetEmailAsync(
                    member.Email,
                    memberName,
                    resetToken
                );

                Console.WriteLine($"[SendPasswordResetAdmin] Password reset email sent to {member.Email} by admin");

                return Json(new { success = true, message = "Password reset email sent successfully" });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SendPasswordResetAdmin] Error: {ex.Message}");
                return Json(new { success = false, message = "Error sending password reset: " + ex.Message });
            }
        }

        /// <summary>
        /// The member groups the generic group editor in the member modal offers as checkboxes.
        /// ClubAdmin_* is left out to reduce response size and UI clutter — those roles are owned
        /// by the club-admin surface (<c>ClubAdminController.AssignClubAdmin</c>), not by a generic
        /// checkbox.
        ///
        /// This is the ONE place that decides what the editor offers, because
        /// <see cref="SaveMember"/> removes roles by diffing against this same list. A role the
        /// editor never offered cannot be posted back, so diffing against every role the member
        /// has would silently strip it — that is exactly how saving the modal on a club admin used
        /// to delete their ClubAdmin_* role without a word. Filter something out here and it is
        /// protected there for free.
        /// </summary>
        private async Task<List<string>> GetGroupEditorGroupNamesAsync()
        {
            return (await _memberGroupService.GetAllAsync())
                .Select(g => g.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Where(name => !name!.StartsWith("ClubAdmin_", StringComparison.OrdinalIgnoreCase))
                .ToList()!;
        }

        /// <summary>
        /// Gets all available member groups
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMemberGroups()
        {
            // Allow site admins and regional admins
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var groups = (await GetGroupEditorGroupNamesAsync()).ToArray();
                return Json(new { success = true, data = groups });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading groups: " + ex.Message });
            }
        }

        /// <summary>
        /// Approves a pending member and sends approval notification email
        /// Accessible by site admins or club admins for their club's members
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> ApproveMember(int memberId)
        {
            Console.WriteLine($"[ApproveMember] Starting approval for memberId: {memberId}");

            // Check if current user can approve this specific member
            var canApprove = await _authService.CanApproveMemberAsync(memberId);
            Console.WriteLine($"[ApproveMember] Authorization check result: {canApprove}");

            if (!canApprove)
            {
                Console.WriteLine($"[ApproveMember] Access denied for memberId: {memberId}");
                return Json(new { success = false, message = "Access denied - you do not have permission to approve this member" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    Console.WriteLine($"[ApproveMember] Member not found: {memberId}");
                    return Json(new { success = false, message = "Member not found" });
                }

                Console.WriteLine($"[ApproveMember] Member found: {member.Email}, IsApproved: {member.IsApproved}");

                // Check if already approved
                if (member.IsApproved)
                {
                    Console.WriteLine($"[ApproveMember] Member already approved: {memberId}");
                    return Json(new { success = false, message = "Member is already approved" });
                }

                // Approve the member
                member.IsApproved = true;
                _memberService.Save(member);
                Console.WriteLine($"[ApproveMember] Member approved and saved: {memberId}");

                // Assign to Users group and remove from PendingApproval group
                _memberService.AssignRole(member.Id, "Users");
                _memberService.DissociateRole(member.Id, "PendingApproval");
                Console.WriteLine($"[ApproveMember] Member groups updated: {memberId}");

                // ⚠️ RELATIONEN, inte datumet. Godkännandet är när klubben tagit emot medlemmen,
                // alltså när medlemskapet finns — men NÄR hen blev medlem i klubben vet vi inte,
                // och får inte gissa. Se `EnsureClubMemberships`.
                EnsureClubMemberships(member.Id);

                // Generate auto-login token (single-use, 7-day validity)
                var autoLoginToken = Guid.NewGuid().ToString("N"); // 32-character hex string
                var tokenExpiry = DateTime.UtcNow.AddDays(7);
                _tokens.Issue(member.Id, MemberTokenPurpose.AutoLogin, autoLoginToken, tokenExpiry); // skalplanen B5: ingen medlemssparning
                Console.WriteLine($"[ApproveMember] Auto-login token generated and saved for: {memberId}");

                // Resolve club info (needed for email and first-member check).
                // ⚠️ primaryClubId är en STRÄNG — GetValue<int> gav tyst 0 och "Ingen klubb" i mejlen.
                var clubId = _memberClubs.GetPrimaryClubId(member);
                var clubName = "Ingen klubb";
                if (clubId > 0)
                {
                    var clubNode = Services.ContentService?.GetById(clubId);
                    clubName = clubNode?.GetValue<string>("clubName") ?? clubNode?.Name ?? $"Klubb (ID: {clubId})";
                }

                // Send approval email - use firstName + lastName as fallback if Name is empty
                var emailSent = false;
                try
                {
                    var memberName = member.Name;
                    if (string.IsNullOrEmpty(memberName))
                    {
                        var firstName = member.GetValue<string>("firstName") ?? "";
                        var lastName = member.GetValue<string>("lastName") ?? "";
                        memberName = $"{firstName} {lastName}".Trim();
                        Console.WriteLine($"[ApproveMember] Using fallback name: '{memberName}' (original Name was empty)");
                    }
                    else
                    {
                        Console.WriteLine($"[ApproveMember] Using member.Name: '{memberName}'");
                    }

                    Console.WriteLine($"[ApproveMember] Sending approval email to: {member.Email}, Name: {memberName}");
                    emailSent = await _emailService.SendApprovalNotificationAsync(
                        member.Email,
                        memberName,
                        autoLoginToken,
                        _replyContacts.ForMembersOwnClub(member)
                    );
                    Console.WriteLine($"[ApproveMember] Approval email sent successfully to: {member.Email}");

                    // Send confirmation to admin
                    var approvedBy = "Administrat\u00f6r (adminpanelen)";
                    var currentUser = await _memberManager.GetCurrentMemberAsync();
                    if (currentUser != null)
                        approvedBy = currentUser.Name ?? currentUser.Email ?? approvedBy;

                    await _emailService.SendApprovalConfirmationToAdminAsync(
                        memberName, member.Email, clubName, approvedBy);
                }
                catch (Exception emailEx)
                {
                    // Log email error but don't fail the approval
                    Console.WriteLine($"[ApproveMember] Failed to send approval email to {member.Email}: {emailEx.Message}");
                    Console.WriteLine($"[ApproveMember] Email exception stack trace: {emailEx.StackTrace}");
                }

                Console.WriteLine($"[ApproveMember] Approval completed successfully for: {memberId}");

                // Check if this is the first approved member in their club
                bool isFirstClubMember = false;
                string firstMemberClubName = "";
                int firstMemberClubId = 0;
                if (clubId > 0)
                {
                    // Klubbens register (ClubMembership, fas B) i en fråga — förut lästes hela
                    // medlemsregistret vid varje godkännande (genomgången 2026-10-13, B).
                    var otherApprovedClubMembers = _clubMemberships.GetForClubApprovedMembers(clubId)
                        .Any(cm => cm.MemberId != memberId && !ClubAffiliation.IsEnded(cm.MembershipStatus));

                    if (!otherApprovedClubMembers)
                    {
                        isFirstClubMember = true;
                        firstMemberClubId = clubId;
                        firstMemberClubName = clubName;
                        Console.WriteLine($"[ApproveMember] First member in club {clubName} (ID: {clubId})");
                    }
                }

                return Json(new
                {
                    success = true,
                    message = "Member approved successfully",
                    // Om godkännandemejlet faktiskt gick iväg — klienten säger det bara då.
                    emailSent,
                    isFirstClubMember,
                    firstMemberClubId,
                    firstMemberClubName,
                    memberName = member.Name ?? $"{member.GetValue<string>("firstName")} {member.GetValue<string>("lastName")}".Trim()
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ApproveMember] Error approving member {memberId}: {ex.Message}");
                Console.WriteLine($"[ApproveMember] Exception stack trace: {ex.StackTrace}");
                return Json(new { success = false, message = "Error approving member: " + ex.Message });
            }
        }

        /// <summary>
        /// Rejects a pending member application and sends rejection notification email
        /// Accessible by site admins or club admins for their club's members
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> RejectMember(int memberId, string reason = "")
        {
            // Check if current user can reject this specific member
            if (!await _authService.CanApproveMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Access denied - you do not have permission to reject this member" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                // Send rejection email before deleting
                try
                {
                    // ⚠️ ETT AVSLAG ÄR DÄR SVARSADRESSEN BETYDER MEST. "Varför?" är det självklara
                    // svaret, och den frågan kan bara klubben besvara.
                    await _emailService.SendRejectionNotificationAsync(
                        member.Email,
                        member.Name,
                        _replyContacts.ForMembersOwnClub(member),
                        reason
                    );
                }
                catch (Exception emailEx)
                {
                    // Log email error but continue with rejection
                    Console.WriteLine($"Failed to send rejection email: {emailEx.Message}");
                }

                // Delete the member account
                _memberService.Delete(member);

                return Json(new { success = true, message = "Member rejected and notification sent" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error rejecting member: " + ex.Message });
            }
        }

        /// <summary>
        /// Skickar en påminnelse om en väntande medlem till ALLA klubb- och kretsadmins för
        /// medlemmens klubb (samma mottagare och mejlmall som vid registreringen).
        /// Samma behörighet som att godkänna. Spärr: en påminnelse per medlem och 6 timmar.
        /// </summary>
        [HttpPost]
        [HpskSite.Services.Security.InCodeAuth("samma behörighet som att godkänna: _authService.CanApproveMemberAsync prövas först")]
        public async Task<IActionResult> RemindAdmins(int memberId)
        {
            if (!await _authService.CanApproveMemberAsync(memberId))
            {
                return Json(new { success = false, message = "Åtkomst nekad" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null || member.IsApproved)
                {
                    return Json(new { success = false, message = "Medlemmen väntar inte på godkännande" });
                }

                var clubId = _memberClubs.GetAllClubIds(member).FirstOrDefault();
                var club = clubId > 0 ? GetClubsFromStorage().FirstOrDefault(c => c.Id == clubId) : null;
                if (club == null)
                {
                    return Json(new { success = false, message = "Medlemmen har ingen klubb att påminna admins i" });
                }

                // Spärren tas före utskicket (en dubbelklickad knapp ger ett mejl).
                if (!_rateCounter.TryClaimOnce($"pending-remind:{memberId}", TimeSpan.FromHours(6)))
                {
                    return Json(new { success = false, message = "En påminnelse har redan skickats för den här medlemmen under de senaste 6 timmarna." });
                }

                List<(string Name, string Email)> Contacts(string group) =>
                    _memberService.GetMembersInRole(group)
                        .Where(m => m.ContentType.Alias != ClubMemberTypeAlias && !string.IsNullOrEmpty(m.Email))
                        .Select(m => ($"{m.GetValue("firstName")} {m.GetValue("lastName")}".Trim(), m.Email))
                        .ToList();

                var clubAdmins = Contacts($"ClubAdmin_{clubId}");
                var region = club.RegionalFederation ?? "";
                var regionalAdmins = string.IsNullOrEmpty(region)
                    ? new List<(string Name, string Email)>()
                    : Contacts($"RegionalAdmin_{region}");

                if (!clubAdmins.Any() && !regionalAdmins.Any())
                {
                    return Json(new { success = false, message = "Det finns inga klubb- eller kretsadmins att påminna (bara webbadmin kan godkänna)." });
                }

                var fullName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();
                if (string.IsNullOrEmpty(fullName)) fullName = member.Name ?? member.Email;
                var clubAdminNames = clubAdmins.Select(a => a.Name).ToList();

                int sent = 0, failed = 0;
                foreach (var (name, email) in clubAdmins)
                {
                    try
                    {
                        await _emailService.SendRegistrationNotificationToClubAdminAsync(
                            email, name, fullName, member.Email, club.Name, member.Id, reminder: true);
                        sent++;
                    }
                    catch (Exception ex) { failed++; Console.WriteLine($"[RemindAdmins] {email}: {ex.Message}"); }
                }
                foreach (var (name, email) in regionalAdmins)
                {
                    try
                    {
                        await _emailService.SendRegistrationNotificationToRegionalAdminAsync(
                            email, name, fullName, member.Email, club.Name,
                            clubAdmins.Any(), clubAdminNames, member.Id, reminder: true);
                        sent++;
                    }
                    catch (Exception ex) { failed++; Console.WriteLine($"[RemindAdmins] {email}: {ex.Message}"); }
                }

                return Json(new { success = sent > 0, sent, failed,
                    message = sent > 0 ? $"Påminnelse skickad till {sent} admin(s)." : "Inget mejl kunde skickas." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Fel vid utskick: " + ex.Message });
            }
        }

        /// <summary>
        /// Sends invitation email to a member to set their password
        /// Accessible by site admins or club admins for their club's members
        /// Sends confirmation emails to the admin who sent the invitation and the general admin email
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> SendInvitation(int memberId)
        {
            Console.WriteLine($"[SendInvitation] Starting invitation for memberId: {memberId}");

            // Check if current user can manage this specific member
            var canApprove = await _authService.CanApproveMemberAsync(memberId);
            Console.WriteLine($"[SendInvitation] Authorization check result: {canApprove}");

            if (!canApprove)
            {
                Console.WriteLine($"[SendInvitation] Access denied for memberId: {memberId}");
                return Json(new { success = false, message = "Access denied - you do not have permission to send invitation to this member" });
            }

            // Get current admin info early for confirmation emails
            string? adminEmail = null;
            string senderName = "Admin";
            try
            {
                var currentMember = await _memberManager.GetCurrentMemberAsync();
                if (currentMember != null)
                {
                    adminEmail = currentMember.Email;
                    var currentMemberData = _memberService.GetByEmail(currentMember.Email);
                    if (currentMemberData != null)
                    {
                        var firstName = currentMemberData.GetValue<string>("firstName") ?? "";
                        var lastName = currentMemberData.GetValue<string>("lastName") ?? "";
                        senderName = $"{firstName} {lastName}".Trim();
                        if (string.IsNullOrEmpty(senderName))
                        {
                            senderName = currentMemberData.Name ?? "Admin";
                        }
                    }
                }
                Console.WriteLine($"[SendInvitation] Admin sending invitation: {senderName} ({adminEmail})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SendInvitation] Could not get current admin info: {ex.Message}");
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    Console.WriteLine($"[SendInvitation] Member not found: {memberId}");
                    return Json(new { success = false, message = "Member not found" });
                }

                Console.WriteLine($"[SendInvitation] Member found: {member.Email}");

                // Generate invitation token (single-use, 7-day validity)
                var invitationToken = Guid.NewGuid().ToString("N");
                var tokenExpiry = DateTime.UtcNow.AddDays(7);
                _tokens.Issue(member.Id, MemberTokenPurpose.Invitation, invitationToken, tokenExpiry); // skalplanen B5: ingen medlemssparning
                Console.WriteLine($"[SendInvitation] Invitation token generated and saved for: {memberId}");

                // Get member name and club name for emails
                var memberName = member.Name;
                if (string.IsNullOrEmpty(memberName))
                {
                    var firstName = member.GetValue<string>("firstName") ?? "";
                    var lastName = member.GetValue<string>("lastName") ?? "";
                    memberName = $"{firstName} {lastName}".Trim();
                    Console.WriteLine($"[SendInvitation] Using fallback name: '{memberName}'");
                }

                // Get primary club name
                string clubName = "din klubb";
                var primaryClubIdStr = member.GetValue("primaryClubId")?.ToString();
                if (!string.IsNullOrEmpty(primaryClubIdStr) && int.TryParse(primaryClubIdStr, out int primaryClubId))
                {
                    if (UmbracoContext?.Content != null)
                    {
                        var clubNode = UmbracoContext.Content.GetById(primaryClubId);
                        if (clubNode != null && clubNode.ContentType.Alias == "club")
                        {
                            clubName = clubNode.Value<string>("clubName") ?? clubNode.Name ?? "din klubb";
                            Console.WriteLine($"[SendInvitation] Using club name: '{clubName}'");
                        }
                    }
                }

                // Send invitation email to member
                bool invitationSuccess = false;
                string? failureReason = null;

                try
                {
                    Console.WriteLine($"[SendInvitation] Sending invitation email to: {member.Email}");
                    await _emailService.SendMemberInvitationAsync(
                        member.Email,
                        memberName,
                        invitationToken,
                        _replyContacts.ForMembersOwnClub(member),
                        clubName
                    );
                    invitationSuccess = true;
                    Console.WriteLine($"[SendInvitation] Invitation email sent successfully to: {member.Email}");
                }
                catch (Exception emailEx)
                {
                    invitationSuccess = false;
                    failureReason = emailEx.Message;
                    Console.WriteLine($"[SendInvitation] Failed to send invitation email to {member.Email}: {emailEx.Message}");
                    Console.WriteLine($"[SendInvitation] Email exception stack trace: {emailEx.StackTrace}");
                }

                // Send confirmation email to the admin who sent the invitation
                if (!string.IsNullOrEmpty(adminEmail))
                {
                    try
                    {
                        Console.WriteLine($"[SendInvitation] Sending confirmation email to admin: {adminEmail}");
                        await _emailService.SendInvitationConfirmationAsync(
                            adminEmail,
                            senderName,
                            memberName,
                            member.Email,
                            clubName,
                            invitationSuccess,
                            failureReason
                        );
                        Console.WriteLine($"[SendInvitation] Confirmation email sent to admin: {adminEmail}");
                    }
                    catch (Exception confirmEx)
                    {
                        Console.WriteLine($"[SendInvitation] Failed to send confirmation to admin {adminEmail}: {confirmEx.Message}");
                    }
                }

                // Send confirmation email to general admin email (if different from sender)
                if (!string.IsNullOrEmpty(_adminEmail) && !string.Equals(_adminEmail, adminEmail, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Console.WriteLine($"[SendInvitation] Sending confirmation email to general admin: {_adminEmail}");
                        await _emailService.SendInvitationConfirmationAsync(
                            _adminEmail,
                            senderName,
                            memberName,
                            member.Email,
                            clubName,
                            invitationSuccess,
                            failureReason
                        );
                        Console.WriteLine($"[SendInvitation] Confirmation email sent to general admin: {_adminEmail}");
                    }
                    catch (Exception confirmEx)
                    {
                        Console.WriteLine($"[SendInvitation] Failed to send confirmation to general admin {_adminEmail}: {confirmEx.Message}");
                    }
                }

                // Return appropriate response based on invitation success
                if (invitationSuccess)
                {
                    Console.WriteLine($"[SendInvitation] Invitation sent successfully for: {memberId}");
                    return Json(new { success = true, message = "Invitation sent successfully" });
                }
                else
                {
                    Console.WriteLine($"[SendInvitation] Invitation failed for: {memberId}");
                    return Json(new { success = false, message = "Failed to send invitation email: " + failureReason });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SendInvitation] Error sending invitation for member {memberId}: {ex.Message}");
                Console.WriteLine($"[SendInvitation] Exception stack trace: {ex.StackTrace}");
                return Json(new { success = false, message = "Error sending invitation: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets all members pending approval
        /// Optionally filtered by region (filters by club's RegionalFederation)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetPendingApprovals(string? region = null)
        {
            // Allow site admins and regional admins
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var allMembers = _memberProperties.Read(new[] { "firstName", "lastName", "primaryClubId" }, unapprovedOnly: true); // skalplanen B: bara de som inte godkants, tre egenskaper

                // Get clubs for club name lookup and region filtering
                var clubs = GetClubsFromStorage();

                // Determine effective region(s) for filtering
                string? effectiveRegion = region;
                List<string>? effectiveRegions = null;

                if (isRegionalAdmin && !isSiteAdmin)
                {
                    if (!string.IsNullOrEmpty(region) && managedRegions.Contains(region))
                    {
                        // Specific region selected that's in their managed regions - use it
                        effectiveRegion = region;
                    }
                    else if (managedRegions.Count == 1)
                    {
                        // Single region admin - force to their region
                        effectiveRegion = managedRegions.First();
                    }
                    else
                    {
                        // Multi-region admin with no specific region - filter by all their regions
                        effectiveRegion = null;
                        effectiveRegions = managedRegions;
                    }
                }

                // Build a set of club IDs in the selected region(s) (if region filter is active)
                var clubsInRegion = new HashSet<int>();
                if (!string.IsNullOrEmpty(effectiveRegion))
                {
                    clubsInRegion = clubs
                        .Where(c => c.IsActive && c.RegionalFederation == effectiveRegion)
                        .Select(c => c.Id ?? 0)
                        .Where(id => id > 0)
                        .ToHashSet();
                }
                else if (effectiveRegions != null && effectiveRegions.Any())
                {
                    // Multi-region filter
                    clubsInRegion = clubs
                        .Where(c => c.IsActive && effectiveRegions.Contains(c.RegionalFederation ?? ""))
                        .Select(c => c.Id ?? 0)
                        .Where(id => id > 0)
                        .ToHashSet();
                }

                // (Admin per klubb och krets slås upp längre ned, bara för klubbarna och kretsarna som har någon som väntar —
                // förut ett grupp-uppslag för VARJE grupp på sajten.)

                // Build clubId → region lookup for quick region resolution per prospect
                var clubRegionLookup = clubs
                    .Where(c => c.Id.HasValue)
                    .GroupBy(c => c.Id!.Value)
                    .ToDictionary(g => g.Key, g => g.First().RegionalFederation ?? "");

                var baseList = allMembers
                    // (klubbar lagrade som medlemmar filtreras bort i lasningen)
                    .Where(m => !m.IsApproved) // Only non-approved members
                    .Select(m => {
                        var primaryClubIdStr = m.Get("primaryClubId");
                        var clubName = "No Club";
                        int? parsedClubId = null;
                        var region = "";

                        if (!string.IsNullOrEmpty(primaryClubIdStr) && int.TryParse(primaryClubIdStr, out var clubId))
                        {
                            parsedClubId = clubId;
                            var club = clubs.FirstOrDefault(c => c.Id == clubId);
                            clubName = club?.Name ?? $"Unknown Club (ID: {clubId})";
                            clubRegionLookup.TryGetValue(clubId, out region!);
                        }

                        return new {
                            Id = m.Id,
                            Name = $"{m.Get("firstName")} {m.Get("lastName")}".Trim(),
                            Email = m.Email,
                            ClubName = clubName,
                            ClubId = parsedClubId,
                            Region = region ?? "",
                            RegistrationDate = UmbracoTime.Local(m.CreateDate)
                        };
                    })
                    // Apply region filter (always enforced for regional admins)
                    .Where(m => !clubsInRegion.Any() || (m.ClubId.HasValue && clubsInRegion.Contains(m.ClubId.Value)))
                    .ToList();

                // Vem tar hand om varje person? Samma 30-dagarsregel som resten av sajten (ClubAdminRequestRules.IsActive):
                // klubbens admin aktiv → grön (gul efter ett dygn utan svar), bara kretsens aktiv → gul, ingen aktiv → röd.
                var nowUtc = DateTime.UtcNow;
                List<(string Name, bool Active)> AdminsIn(string group) =>
                    _memberService.GetMembersInRole(group)
                        .Where(a => a.IsApproved && a.ContentType.Alias != ClubMemberTypeAlias)
                        .Select(a => (HpskSite.Services.ClubAdminRequests.ClubAdminRequestService.NameOf(a),
                                      HpskSite.Services.ClubAdminRequests.ClubAdminRequestRules.IsActive(_activity.Get(a.Id).Any, nowUtc)))
                        .ToList();
                var clubAdminsBy = baseList.Where(m => m.ClubId.HasValue).Select(m => m.ClubId!.Value).Distinct()
                    .ToDictionary(id => id, id => AdminsIn($"ClubAdmin_{id}"));
                var regionAdminsBy = baseList.Select(m => m.Region).Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(r => r, r => AdminsIn($"RegionalAdmin_{r}"), StringComparer.OrdinalIgnoreCase);
                var nowLocal = HpskSite.Services.Hosting.SwedishTime.Now;

                var pendingMembers = baseList.Select(m =>
                {
                    var clubAdmins = m.ClubId.HasValue && clubAdminsBy.TryGetValue(m.ClubId.Value, out var ca) ? ca : new List<(string Name, bool Active)>();
                    var regionAdmins = !string.IsNullOrEmpty(m.Region) && regionAdminsBy.TryGetValue(m.Region, out var ra) ? ra : new List<(string Name, bool Active)>();
                    var waited = Math.Max(0, (nowLocal - m.RegistrationDate).TotalDays);
                    return new
                    {
                        m.Id, m.Name, m.Email, m.ClubName, m.ClubId, m.Region, m.RegistrationDate,
                        ClubAdminCount = clubAdmins.Count,
                        RegionalAdminCount = regionAdmins.Count,
                        Level = HpskSite.Services.ClubAdminRequests.PendingMemberCoverageRules.Level(
                            clubAdmins.Any(a => a.Active), regionAdmins.Any(a => a.Active), waited),
                        WaitedDays = HpskSite.Services.ClubAdminRequests.PendingMemberCoverageRules.WaitedDays(nowLocal, m.RegistrationDate),
                        ActiveClubAdmins = clubAdmins.Where(a => a.Active).Select(a => a.Name).ToList(),
                        ActiveRegionalAdmins = regionAdmins.Where(a => a.Active).Select(a => a.Name).ToList()
                    };
                })
                // Det som kräver sajtadmin först, sedan äldst först.
                .OrderBy(m => HpskSite.Services.ClubAdminRequests.PendingMemberCoverageRules.Priority(m.Level))
                .ThenBy(m => m.RegistrationDate)
                .ToList();

                return Json(new { success = true, data = pendingMembers });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// Assigns "Users" group to all members that don't have any groups
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> FixUsersWithoutGroups()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Medlemmar utan grupp i EN fråga (skalplanen B) — förut en rollfråga per medlem i hela registret.
                List<int> withoutGroups;
                using (var db = DatabaseFactory.CreateDatabase())
                {
                    withoutGroups = db.Fetch<int>(
                        @"SELECT m.nodeId FROM cmsMember m
                            JOIN umbracoNode n     ON n.id = m.nodeId AND n.trashed = 0
                            JOIN umbracoContent c  ON c.nodeId = m.nodeId
                            JOIN cmsContentType ct ON ct.nodeId = c.contentTypeId AND ct.alias <> 'hpskClub'
                           WHERE NOT EXISTS (SELECT 1 FROM cmsMember2MemberGroup g WHERE g.Member = m.nodeId)");
                }
                var membersFixed = 0;

                foreach (var memberId in withoutGroups)
                {
                    _memberService.AssignRole(memberId, "Users");
                    membersFixed++;
                }

                return Json(new {
                    success = true,
                    message = $"Fixed {membersFixed} members without groups. All members now belong to at least the 'Users' group.",
                    membersFixed = membersFixed
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error fixing users without groups: " + ex.Message });
            }
        }

        #region Helper Methods

        /// <summary>
        /// Helper method to retrieve clubs from Umbraco content tree
        /// TODO: This should be refactored into a ClubDataService
        /// </summary>
        private List<ClubViewModel> GetClubsFromStorage()
        {
            try
            {
                var clubs = new List<ClubViewModel>();

                if (_umbracoContextAccessor.TryGetUmbracoContext(out var umbracoContext) && umbracoContext.Content != null)
                {
                    var root = umbracoContext.Content.GetAtRoot().FirstOrDefault();
                    if (root == null) return clubs;

                    // Collect all clubsPage nodes from multiple locations:
                    // 1. Direct child of root (legacy structure)
                    // 2. Under regional pages (new structure)
                    var clubsHubs = new List<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent>();

                    // Check for direct clubsPage under root (legacy)
                    var directClubsHub = root.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (directClubsHub != null)
                    {
                        clubsHubs.Add(directClubsHub);
                    }

                    // Check for clubsPage under regional pages
                    var regionalPages = root.Children().Where(c => c.ContentType.Alias == "regionalPage");
                    foreach (var region in regionalPages)
                    {
                        var regionClubsHub = region.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                        if (regionClubsHub != null)
                        {
                            clubsHubs.Add(regionClubsHub);
                        }
                    }

                    // Get all club nodes from all clubsPage hubs
                    foreach (var clubsHub in clubsHubs)
                    {
                        var clubNodes = clubsHub.Children().Where(c => c.ContentType.Alias == "club").ToList();

                        foreach (var clubNode in clubNodes)
                        {
                            var clubId = clubNode.Id;
                            var clubName = clubNode.Value<string>("clubName") ?? clubNode.Name ?? "";
                            var regionalFederation = clubNode.Value<string>("regionalFederation") ?? "";

                            var club = new ClubViewModel
                            {
                                Id = clubId,
                                Name = clubName,
                                IsActive = clubNode.IsPublished(),
                                RegionalFederation = regionalFederation
                            };

                            clubs.Add(club);
                        }
                    }
                }

                return clubs.OrderBy(c => c.Name).ToList();
            }
            catch
            {
                return new List<ClubViewModel>();
            }
        }

        /// <summary>
        /// Node-URL:er för radmenyns "Gå till klubb"/"Gå till krets". Klubbens id ÄR nodens id och
        /// kretssidan hittas på sin regionCode. Byggs en gång per sidladdning — aldrig en
        /// trädskanning per medlem.
        /// </summary>
        private (Dictionary<int, string> ClubUrls, Dictionary<string, string> RegionUrls) GetClubAndRegionUrls()
        {
            var clubUrls = new Dictionary<int, string>();
            var regionUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (!_umbracoContextAccessor.TryGetUmbracoContext(out var umbracoContext) || umbracoContext.Content == null)
                {
                    return (clubUrls, regionUrls);
                }

                var root = umbracoContext.Content.GetAtRoot().FirstOrDefault();
                if (root == null) return (clubUrls, regionUrls);

                var clubsHubs = new List<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent>();

                // Legacy: clubsPage direkt under roten
                var directClubsHub = root.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                if (directClubsHub != null) clubsHubs.Add(directClubsHub);

                // Nuvarande: en clubsPage under varje kretssida
                foreach (var region in root.Children().Where(c => c.ContentType.Alias == "regionalPage"))
                {
                    var code = region.Value<string>("regionCode");
                    if (!string.IsNullOrWhiteSpace(code)) regionUrls[code] = region.Url();

                    var regionClubsHub = region.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (regionClubsHub != null) clubsHubs.Add(regionClubsHub);
                }

                foreach (var clubsHub in clubsHubs)
                {
                    foreach (var clubNode in clubsHub.Children().Where(c => c.ContentType.Alias == "club"))
                    {
                        clubUrls[clubNode.Id] = clubNode.Url();
                    }
                }
            }
            catch
            {
                // En trasig länk får aldrig fälla medlemslistan.
            }

            return (clubUrls, regionUrls);
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Format last active timestamp in hybrid format
        /// Recent: "5 min ago", "2 hours ago"
        /// Older than 24h: "2025-11-16 14:30"
        /// Never: "Never"
        /// </summary>
        private string FormatLastActive(DateTime? lastActive)
        {
            if (!lastActive.HasValue)
            {
                return "Aldrig";
            }

            var elapsed = DateTime.UtcNow - lastActive.Value;

            // Less than 5 minutes
            if (elapsed.TotalMinutes < 5)
            {
                return "Just nu";
            }

            // Less than 1 hour
            if (elapsed.TotalMinutes < 60)
            {
                var minutes = (int)elapsed.TotalMinutes;
                return $"{minutes} min sedan";
            }

            // Less than 24 hours
            if (elapsed.TotalHours < 24)
            {
                var hours = (int)elapsed.TotalHours;
                return $"{hours}h sedan";
            }

            // Less than 7 days - show days
            if (elapsed.TotalDays < 7)
            {
                var days = (int)elapsed.TotalDays;
                return $"{days}d sedan";
            }

            // 7 days or more - show date only (no time)
            return SwedishTime.FromUtc(lastActive.Value).ToString("yyyy-MM-dd");
        }

        #endregion

        #region Profile Picture Management

        /// <summary>
        /// Upload a profile picture for a member (admin only)
        /// POST: /umbraco/surface/MemberAdmin/UploadMemberProfilePicture
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadMemberProfilePicture(int memberId, IFormFile profilePicture)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Validate file
                if (profilePicture == null || profilePicture.Length == 0)
                {
                    return Json(new { success = false, message = "Ingen fil vald" });
                }

                // Validate file size (max 5MB)
                const long maxFileSize = 5 * 1024 * 1024; // 5MB
                if (profilePicture.Length > maxFileSize)
                {
                    return Json(new { success = false, message = "Bilden är för stor. Max storlek är 5MB." });
                }

                // Validate file type
                var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" };
                var extension = Path.GetExtension(profilePicture.FileName).ToLowerInvariant();
                if (!allowedExtensions.Contains(extension))
                {
                    return Json(new { success = false, message = "Ogiltigt filformat. Tillåtna format: JPG, PNG, GIF, WebP" });
                }

                // Get member
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Medlem hittades inte" });
                }

                // Delete old profile picture if exists
                var oldPictureUrl = member.GetValue<string>("profilePictureUrl");
                if (!string.IsNullOrEmpty(oldPictureUrl))
                {
                    // Bara inom mediamappen (skalplanen D3) — en adress utanför den rörs aldrig.
                    HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Storage.MediaFiles>().DeleteByUrl(oldPictureUrl);
                }

                // Generate unique filename
                var fileName = $"{member.Id}_{DateTime.UtcNow.Ticks}{extension}";

                // Save file — through the media file system (skalplanen D3)
                var imageUrl = await HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Storage.MediaFiles>()
                    .SaveAsync("profile-pictures", fileName, profilePicture);

                // Update member with new profile picture URL
                member.SetValue("profilePictureUrl", imageUrl);
                _memberService.Save(member);

                return Json(new { success = true, imageUrl = imageUrl, message = "Profilbild uppladdad" });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error uploading profile picture: {ex.Message}");
                return Json(new { success = false, message = "Ett fel uppstod vid uppladdning: " + ex.Message });
            }
        }

        /// <summary>
        /// Remove profile picture for a member (admin only)
        /// POST: /umbraco/surface/MemberAdmin/RemoveMemberProfilePicture
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveMemberProfilePicture(int memberId)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Get member
                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Medlem hittades inte" });
                }

                // Get current profile picture URL
                var pictureUrl = member.GetValue<string>("profilePictureUrl");
                if (string.IsNullOrEmpty(pictureUrl))
                {
                    return Json(new { success = true, message = "Ingen profilbild att ta bort" });
                }

                // Delete file from disk
                try
                {
                    HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Storage.MediaFiles>().DeleteByUrl(pictureUrl);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Warning: Could not delete profile picture file: {ex.Message}");
                    // Continue anyway - we'll clear the URL
                }

                // Clear profile picture URL from member
                member.SetValue("profilePictureUrl", string.Empty);
                _memberService.Save(member);

                return Json(new { success = true, message = "Profilbild borttagen" });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error removing profile picture: {ex.Message}");
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        #endregion
    }
}
