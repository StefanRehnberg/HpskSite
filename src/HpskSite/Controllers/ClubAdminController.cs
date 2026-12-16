using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Web.Website.Controllers;
using Umbraco.Extensions;
using HpskSite.Models;
using HpskSite.Models.ViewModels;
using HpskSite.Services;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Admin controller for club management operations
    /// Handles CRUD operations for clubs, club admin assignments, and member management
    /// </summary>
    public class ClubAdminController : SurfaceController
    {
        private readonly IMemberService _memberService;
        private readonly IMemberGroupService _memberGroupService;
        private readonly IContentService _contentService;
        private readonly AdminAuthorizationService _authService;
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly ILogger<ClubAdminController> _logger;
        private readonly EmailService _emailService;
        private readonly ClubMembershipService _clubMembershipService;
        private readonly MemberActivityService _activity;
        private readonly ClubRosterService _roster;
        private readonly MemberDirectoryService _directory;
        private readonly HpskSite.Services.MemberPropertyReader _memberProperties;
        private readonly HpskSite.Services.MembershipTypeCatalog _membershipTypes;

        private const string ClubMemberTypeAlias = "hpskClub";

        public ClubAdminController(
            IUmbracoContextAccessor umbracoContextAccessor,
            IUmbracoDatabaseFactory databaseFactory,
            ServiceContext services,
            AppCaches appCaches,
            IProfilingLogger profilingLogger,
            IPublishedUrlProvider publishedUrlProvider,
            IMemberService memberService,
            IMemberGroupService memberGroupService,
            IContentService contentService,
            AdminAuthorizationService authService,
            ILogger<ClubAdminController> logger,
            EmailService emailService,
            ClubMembershipService clubMembershipService,
            MemberActivityService activity,
            ClubRosterService roster,
            MemberDirectoryService directory,
            HpskSite.Services.MemberPropertyReader memberProperties,
            HpskSite.Services.MembershipTypeCatalog membershipTypes)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _memberProperties = memberProperties;
            _membershipTypes = membershipTypes;
            _activity = activity;
            _roster = roster;
            _directory = directory;
            _memberService = memberService;
            _memberGroupService = memberGroupService;
            _contentService = contentService;
            _authService = authService;
            _umbracoContextAccessor = umbracoContextAccessor;
            _logger = logger;
            _emailService = emailService;
            _clubMembershipService = clubMembershipService;
        }

        /// <summary>
        /// Medlemmarna i en medlemsgrupp, i EN fråga (skalplanen B2, 2026-10-12). Förut lästes hela
        /// registret och sedan <c>GetAllRoles</c> per medlem — vid 20 000 medlemmar 20 000 frågor för att
        /// lista en klubbs administratörer. En grupp som inte finns har inga medlemmar.
        /// </summary>
        private IEnumerable<Umbraco.Cms.Core.Models.IMember> MembersInGroup(string groupName)
        {
            try
            {
                return _memberService.GetMembersInRole(groupName)
                    .Where(m => m.ContentType.Alias != ClubMemberTypeAlias)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunde inte läsa medlemmarna i gruppen {Group}.", groupName);
                return Array.Empty<Umbraco.Cms.Core.Models.IMember>();
            }
        }

        /// <summary>En kandidat i en väljare: id, namn (för- och efternamn) och e-post, sorterat på namn.</summary>
        public sealed record MemberCandidate(int Id, string Name, string Email);

        private static List<MemberCandidate> Candidates(IEnumerable<MemberDirectoryEntry> entries)
            => entries.Select(m => new MemberCandidate(m.MemberId, $"{m.FirstName} {m.LastName}".Trim(), m.Email))
                      .OrderBy(m => m.Name)
                      .ToList();

        /// <summary>Namn eller e-post innehåller söktexten (minst 2 tecken; kortare = ingen filtrering).</summary>
        private static IEnumerable<MemberDirectoryEntry> Search(IEnumerable<MemberDirectoryEntry> entries, string? search)
        {
            var q = (search ?? "").Trim();
            if (q.Length < 2) return entries;
            return entries.Where(m =>
                $"{m.FirstName} {m.LastName}".Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Email.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        #region Club CRUD Operations

        [HttpGet]
        public async Task<IActionResult> GetClubs()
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
                // Return clubs without member/admin counts for performance
                // Counts are calculated when editing a specific club (GetClub)
                var clubs = GetClubsFromStorage();
                return Json(new { success = true, data = clubs });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetClub(int id)
        {
            if (!await _authService.IsCurrentUserAdminAsync() && !await _authService.IsClubAdminForClub(id))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Try to get club from content first (new hierarchical structure)
                IPublishedContent clubNode = null;
                if (UmbracoContext.Content != null)
                {
                    clubNode = UmbracoContext.Content.GetById(id);
                    if (clubNode != null && clubNode.ContentType.Alias != "club")
                    {
                        clubNode = null; // Not a club node
                    }
                }

                // Fall back to member-based clubs if content not found
                if (clubNode == null)
                {
                    var clubs = GetClubsFromStorage();
                    var club = clubs.FirstOrDefault(c => c.Id == id);

                    if (club == null)
                    {
                        return Json(new { success = false, message = "Club not found" });
                    }

                    // Klubbens medlemmar ur klubbregistret (skalplanen B), inte hela medlemsregistret.
                    var clubMembers = _roster.Active(club.Id ?? 0)
                        .Select(m => new {
                            id = m.MemberId,
                            name = $"{m.FirstName} {m.LastName}".Trim(),
                            email = m.Email
                        }).ToArray();

                    var clubData = new
                    {
                        Id = club.Id,
                        Name = club.Name,
                        Description = club.Description,
                        ContactPerson = club.ContactPerson,
                        ContactEmail = club.ContactEmail,
                        ContactPhone = club.ContactPhone,
                        Address = club.Address,
                        City = club.City,
                        PostalCode = club.PostalCode,
                        IsActive = club.IsActive,
                        MemberCount = club.MemberCount,
                        ClubMembers = clubMembers
                    };

                    return Json(new { success = true, data = clubData });
                }

                // Get club data from content node
                var clubName = clubNode.Value<string>("clubName") ?? clubNode.Name ?? "";

                // Klubbens medlemmar ur klubbregistret (skalplanen B), inte hela medlemsregistret.
                var clubMembersFromContent = _roster.Active(id)
                    .Select(m => new {
                        id = m.MemberId,
                        name = $"{m.FirstName} {m.LastName}".Trim(),
                        email = m.Email
                    }).ToArray();

                var memberCount = clubMembersFromContent.Length;

                var clubDataFromContent = new
                {
                    Id = clubNode.Id,
                    Name = clubName,
                    Description = clubNode.Value<string>("description") ?? "",
                    ContactPerson = clubNode.Value<string>("contactPerson") ?? "",
                    ContactEmail = clubNode.Value<string>("contactEmail") ?? "",
                    ContactPhone = clubNode.Value<string>("contactPhone") ?? "",
                    Address = clubNode.Value<string>("address") ?? "",
                    City = clubNode.Value<string>("city") ?? "",
                    PostalCode = clubNode.Value<string>("postalCode") ?? "",
                    OrgNumber = clubNode.Value<string>("orgNumber") ?? "",
                    ReceiptEmail = clubNode.Value<string>("receiptEmail") ?? "",
                    SwishNumber = clubNode.Value<string>("swishNumber") ?? "",
                    BgNumber = clubNode.Value<string>("bgNumber") ?? "",
                    WebSite = clubNode.Value<string>("clubUrl") ?? "",
                    IsActive = clubNode.IsPublished(),
                    MemberCount = memberCount,
                    ClubMembers = clubMembersFromContent,
                    ClubIdNumber = clubNode.Value<int?>("clubId"),
                    RegionalFederation = clubNode.Value<string>("regionalFederation") ?? ""
                };

                return Json(new { success = true, data = clubDataFromContent });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading club: " + ex.Message });
            }
        }

        /// <summary>
        /// Writes an organisation's payment details (Swish + bankgiro). These end up on the invoices the
        /// organisation issues, so both are guarded: SetValue on an alias the doctype doesn't have is a
        /// silent no-op, and a payment number that looked saved but wasn't would send money nowhere.
        /// Whitespace is trimmed because these values are pasted into QR payloads and payment references.
        /// </summary>
        private static void SetPaymentDetails(Umbraco.Cms.Core.Models.IContent node, string? swishNumber, string? bgNumber)
        {
            if (node.HasProperty("swishNumber")) node.SetValue("swishNumber", (swishNumber ?? "").Trim());
            if (node.HasProperty("bgNumber")) node.SetValue("bgNumber", (bgNumber ?? "").Trim());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveClub(
            int? id,
            string name,
            string description,
            string contactPerson,
            string contactEmail,
            string contactPhone,
            string webSite,
            string address,
            string city,
            string postalCode,
            string orgNumber,
            string receiptEmail,
            bool isActive,
            int? clubIdNumber,
            string regionalFederation,
            string swishNumber = "",
            string bgNumber = "")
        {
            _logger.LogInformation("=== SaveClub called === ID: {Id}, Name: {Name}", id, name);

            try
            {
                bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();

                // Editing existing club: allow site admin, club admin, or regional admin
                // Creating new club: site admin only
                if (id.HasValue && id.Value > 0)
                {
                    if (!isSiteAdmin && !await _authService.IsClubAdminForClub(id.Value))
                    {
                        _logger.LogWarning("SaveClub: Access denied for club {ClubId}", id.Value);
                        return Json(new { success = false, message = "Access denied" });
                    }
                }
                else
                {
                    if (!isSiteAdmin)
                    {
                        _logger.LogWarning("SaveClub: Access denied - only site admins can create clubs");
                        return Json(new { success = false, message = "Access denied" });
                    }
                }

                if (string.IsNullOrEmpty(name))
                {
                    _logger.LogWarning("SaveClub: Name is required");
                    return Json(new { success = false, message = "Club name is required" });
                }

                _logger.LogInformation("SaveClub: Validation passed, proceeding with save");

                if (id.HasValue && id.Value > 0)
                {
                    _logger.LogInformation("SaveClub: Editing existing club ID {Id}", id.Value);

                    // Edit existing club - try content first
                    IPublishedContent clubNode = null;
                    if (UmbracoContext.Content != null)
                    {
                        clubNode = UmbracoContext.Content.GetById(id.Value);
                        _logger.LogInformation("SaveClub: clubNode from published cache: {IsNull}", clubNode == null ? "NULL" : "Found");
                        if (clubNode != null && clubNode.ContentType.Alias != "club")
                        {
                            _logger.LogWarning("SaveClub: clubNode contentType is {Type}, not 'club'. Setting to null.", clubNode.ContentType.Alias);
                            clubNode = null;
                        }
                    }
                    else
                    {
                        _logger.LogWarning("SaveClub: UmbracoContext.Content is NULL");
                    }

                    if (clubNode != null)
                    {
                        _logger.LogInformation("SaveClub: Proceeding with content-based club update");
                        // Update content-based club
                        var clubContent = _contentService.GetById(id.Value);
                        if (clubContent == null)
                        {
                            return Json(new { success = false, message = "Club not found" });
                        }

                        _logger.LogInformation("=== Starting duplicate name check for club edit ===");
                        _logger.LogInformation("Club being edited - ID: {ClubId}, Name: {ClubName}", id.Value, name);

                        // Check for duplicate names using ContentService (gets current saved data, not stale published cache)
                        var rootContent = _contentService.GetRootContent().FirstOrDefault();
                        if (rootContent != null)
                        {
                            _logger.LogInformation("Found root content node: {RootId}", rootContent.Id);

                            // Collect all clubs from all locations (legacy + regional)
                            var allClubs = new List<Umbraco.Cms.Core.Models.IContent>();
                            var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);

                            // Check direct clubsPage under root (legacy structure)
                            var directClubsHub = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                            if (directClubsHub != null)
                            {
                                _logger.LogInformation("Found direct clubsPage hub: {HubId}", directClubsHub.Id);
                                var directClubs = _contentService.GetPagedChildren(directClubsHub.Id, 0, int.MaxValue, out _)
                                    .Where(c => c.ContentType.Alias == "club");
                                allClubs.AddRange(directClubs);
                            }

                            // Check clubsPage under regional pages
                            var regionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage");
                            foreach (var region in regionalPages)
                            {
                                var regionChildren = _contentService.GetPagedChildren(region.Id, 0, int.MaxValue, out _);
                                var regionClubsHub = regionChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                                if (regionClubsHub != null)
                                {
                                    var regionClubs = _contentService.GetPagedChildren(regionClubsHub.Id, 0, int.MaxValue, out _)
                                        .Where(c => c.ContentType.Alias == "club");
                                    allClubs.AddRange(regionClubs);
                                }
                            }

                            _logger.LogInformation("Found {ClubCount} total clubs to check against", allClubs.Count);

                            foreach (var existingClub in allClubs)
                            {
                                var existingName = existingClub.GetValue<string>("clubName") ?? existingClub.Name ?? "";

                                _logger.LogInformation("Checking club - ID: {ExistingId}, Name: '{ExistingName}'",
                                    existingClub.Id, existingName);

                                if (existingClub.Id == id.Value)
                                {
                                    _logger.LogInformation("  → Skipping (this is the club being edited)");
                                    continue; // Skip the club being edited
                                }

                                _logger.LogInformation("  → Comparing names: '{ExistingName}' vs '{NewName}' (case-insensitive)",
                                    existingName, name);

                                if (existingName.Equals(name, StringComparison.OrdinalIgnoreCase))
                                {
                                    _logger.LogWarning("  → DUPLICATE FOUND! Existing club ID {ExistingId} has same name",
                                        existingClub.Id);
                                    return Json(new { success = false, message = "A club with this name already exists" });
                                }
                                else
                                {
                                    _logger.LogInformation("  → Names do not match, continuing");
                                }
                            }

                            _logger.LogInformation("No duplicate names found, proceeding with save");
                        }
                        else
                        {
                            _logger.LogWarning("Root content not found!");
                        }

                        _logger.LogInformation("=== Duplicate name check completed successfully ===");

                        // Update club properties
                        clubContent.Name = name;
                        clubContent.SetValue("clubName", name);
                        clubContent.SetValue("description", description ?? "");
                        clubContent.SetValue("contactPerson", contactPerson ?? "");
                        clubContent.SetValue("contactEmail", contactEmail ?? "");
                        clubContent.SetValue("contactPhone", contactPhone ?? "");
                        clubContent.SetValue("clubUrl", webSite ?? "");
                        clubContent.SetValue("address", address ?? "");
                        clubContent.SetValue("city", city ?? "");
                        clubContent.SetValue("postalCode", postalCode ?? "");
                        clubContent.SetValue("orgNumber", orgNumber ?? "");
                        clubContent.SetValue("receiptEmail", receiptEmail ?? "");
                        SetPaymentDetails(clubContent, swishNumber, bgNumber);
                        clubContent.SetValue("clubId", clubIdNumber);
                        clubContent.SetValue("regionalFederation", regionalFederation ?? "");

                        _contentService.Save(clubContent);

                        // Publish if active, unpublish if inactive
                        if (isActive)
                        {
                            _contentService.Publish(clubContent, new[] { "*" }, -1);
                        }
                        else
                        {
                            _contentService.Unpublish(clubContent);
                        }

                        return Json(new { success = true, message = "Club updated successfully" });
                    }
                    else
                    {
                        return Json(new { success = false, message = "Club not found in content hierarchy" });
                    }
                }
                else
                {
                    // Create new club in content hierarchy
                    var clubs = GetClubsFromStorage();
                    if (clubs.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        return Json(new { success = false, message = "A club with this name already exists" });
                    }

                    // Try to create as content first if clubsPage exists
                    if (UmbracoContext.Content != null)
                    {
                        var root = UmbracoContext.Content.GetAtRoot().FirstOrDefault();
                        if (root != null)
                        {
                            var clubsHub = root.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                            if (clubsHub != null)
                            {
                                // Create new club content node
                                var newClubContent = _contentService.Create(
                                    name,
                                    clubsHub.Id,
                                    "club"
                                );

                                newClubContent.SetValue("clubName", name);
                                newClubContent.SetValue("description", description ?? "");
                                newClubContent.SetValue("contactPerson", contactPerson ?? "");
                                newClubContent.SetValue("contactEmail", contactEmail ?? "");
                                newClubContent.SetValue("contactPhone", contactPhone ?? "");
                                newClubContent.SetValue("clubUrl", webSite ?? "");
                                newClubContent.SetValue("address", address ?? "");
                                newClubContent.SetValue("city", city ?? "");
                                newClubContent.SetValue("postalCode", postalCode ?? "");
                                newClubContent.SetValue("orgNumber", orgNumber ?? "");
                                newClubContent.SetValue("receiptEmail", receiptEmail ?? "");
                                SetPaymentDetails(newClubContent, swishNumber, bgNumber);
                                newClubContent.SetValue("clubId", clubIdNumber);
                                newClubContent.SetValue("regionalFederation", regionalFederation ?? "");

                                _contentService.Save(newClubContent);

                                if (isActive)
                                {
                                    _contentService.Publish(newClubContent, new[] { "*" }, -1);
                                }

                                // Create corresponding club admin group
                                await _authService.EnsureClubAdminGroup(newClubContent.Id, name);

                                return Json(new { success = true, message = "Club created successfully" });
                            }
                        }
                    }

                    return Json(new { success = false, message = "Unable to create club: clubsPage not found in content hierarchy" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error saving club: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteClub(int clubId)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var clubs = GetClubsFromStorage();
                var club = clubs.FirstOrDefault(c => c.Id == clubId);

                if (club == null)
                {
                    return Json(new { success = false, message = "Club not found" });
                }

                // Klubbens medlemmar ur klubbregistret (skalplanen B), inte hela medlemsregistret.
                var linkedMembers = _roster.Active(clubId);
                var membersWithThisClubAsPrimary = linkedMembers.Where(m => m.IsPrimary).ToList();
                var membersWithThisClubAsAdditional = linkedMembers.Where(m => !m.IsPrimary).ToList();

                var totalMembersWithThisClub = membersWithThisClubAsPrimary.Count + membersWithThisClubAsAdditional.Count;

                if (totalMembersWithThisClub > 0)
                {
                    var primaryCount = membersWithThisClubAsPrimary.Count;
                    var additionalCount = membersWithThisClubAsAdditional.Count;
                    var message = $"Cannot delete club '{club.Name}'. {totalMembersWithThisClub} member(s) are still linked to this club";

                    if (primaryCount > 0 && additionalCount > 0)
                    {
                        message += $" ({primaryCount} as primary club, {additionalCount} as additional club)";
                    }
                    else if (primaryCount > 0)
                    {
                        message += $" (as primary club)";
                    }
                    else
                    {
                        message += $" (as additional club)";
                    }

                    message += ". Please unlink all members from this club before deletion.";

                    // Add member details for better user experience
                    var memberDetails = new List<object>();

                    foreach (var member in membersWithThisClubAsPrimary)
                    {
                        memberDetails.Add(new
                        {
                            Id = member.MemberId,
                            Name = $"{member.FirstName} {member.LastName}".Trim(),
                            Email = member.Email,
                            LinkType = "Primary Club"
                        });
                    }

                    foreach (var member in membersWithThisClubAsAdditional)
                    {
                        memberDetails.Add(new
                        {
                            Id = member.MemberId,
                            Name = $"{member.FirstName} {member.LastName}".Trim(),
                            Email = member.Email,
                            LinkType = "Additional Club"
                        });
                    }

                    return Json(new {
                        success = false,
                        message = message,
                        linkedMembers = memberDetails
                    });
                }

                // Try to delete as content first (new hierarchical structure)
                IPublishedContent clubNode = null;
                if (UmbracoContext.Content != null)
                {
                    clubNode = UmbracoContext.Content.GetById(clubId);
                    if (clubNode != null && clubNode.ContentType.Alias != "club")
                    {
                        clubNode = null;
                    }
                }

                if (clubNode != null)
                {
                    // Delete content-based club
                    var clubContent = _contentService.GetById(clubId);
                    if (clubContent != null)
                    {
                        // Unpublish first to remove from public site
                        _contentService.Unpublish(clubContent);
                        // Then delete
                        _contentService.Delete(clubContent);
                    }
                    return Json(new { success = true, message = "Club deleted successfully" });
                }
                else
                {
                    // Fall back to member-based club deletion for backward compatibility
                    var clubMember = _memberService.GetById(clubId);
                    if (clubMember != null)
                    {
                        _memberService.Delete(clubMember);
                    }
                    return Json(new { success = true, message = "Club deleted successfully" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error deleting club: " + ex.Message });
            }
        }

        #endregion

        #region Club Validation & Cleanup

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CleanupInvalidClubReferences()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Get current valid clubs
                var validClubs = GetClubsFromStorage().Where(c => c.IsActive).ToList();
                var validClubIds = validClubs.Select(c => c.Id).ToHashSet();

                // Kandidaterna ur en lätt läsning (skalplanen B); bara de som behöver rättas laddas som IMember.
                var candidateIds = _memberProperties.Read(new[] { "primaryClubName", "primaryClubId", "memberClubIds" })
                    .Where(m => m.Get("primaryClubName").Length > 0
                        || (int.TryParse(m.Get("primaryClubId"), out var pc) && !validClubIds.Contains(pc))
                        || m.Get("memberClubIds").Split(',', StringSplitOptions.RemoveEmptyEntries)
                              .Any(s => int.TryParse(s.Trim(), out var c) && !validClubIds.Contains(c)))
                    .Select(m => m.Id)
                    .ToList();
                var regularMembers = candidateIds.Chunk(1000)
                    .SelectMany(chunk => _memberService.GetAllMembers(chunk))
                    .Where(m => m.ContentType.Alias != ClubMemberTypeAlias)
                    .ToList();
                var membersUpdated = 0;
                var membersWithInvalidRefs = new List<string>();

                foreach (var member in regularMembers)
                {
                    var memberUpdated = false;
                    var memberName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();

                    // ALWAYS remove primaryClubName field (data normalization)
                    var primaryClubName = member.GetValue("primaryClubName")?.ToString();
                    if (!string.IsNullOrEmpty(primaryClubName))
                    {
                        member.SetValue("primaryClubName", "");
                        memberUpdated = true;
                    }

                    // Check and clean invalid primary club IDs
                    var primaryClubId = member.GetValue("primaryClubId")?.ToString();
                    if (!string.IsNullOrEmpty(primaryClubId) && int.TryParse(primaryClubId, out var clubId) && !validClubIds.Contains(clubId))
                    {
                        member.SetValue("primaryClubId", null);
                        memberUpdated = true;
                        membersWithInvalidRefs.Add($"{memberName} (Invalid Primary Club ID: {primaryClubId})");
                    }

                    // Check and clean additional club references
                    var memberClubIds = member.GetValue("memberClubIds")?.ToString();
                    if (!string.IsNullOrEmpty(memberClubIds))
                    {
                        var clubIds = memberClubIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim())
                            .Where(s => int.TryParse(s, out _))
                            .Select(s => int.Parse(s))
                            .ToList();

                        var validAdditionalClubIds = clubIds.Where(id => validClubIds.Contains(id)).ToList();

                        if (validAdditionalClubIds.Count != clubIds.Count)
                        {
                            var invalidIds = clubIds.Except(validAdditionalClubIds);
                            member.SetValue("memberClubIds", string.Join(",", validAdditionalClubIds));
                            memberUpdated = true;
                            membersWithInvalidRefs.Add($"{memberName} (Invalid Additional Club IDs: {string.Join(", ", invalidIds)})");
                        }
                    }

                    if (memberUpdated)
                    {
                        _memberService.Save(member);
                        membersUpdated++;
                    }
                }

                var message = membersUpdated > 0
                    ? $"Cleaned up {membersUpdated} member(s) - removed redundant club name fields and invalid club references."
                    : "No cleanup needed - all member data is valid.";

                return Json(new {
                    success = true,
                    message = message,
                    membersUpdated = membersUpdated,
                    invalidReferences = membersWithInvalidRefs
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error cleaning up club references: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> CheckClubCanBeDeleted(int clubId)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var clubs = GetClubsFromStorage();
                var club = clubs.FirstOrDefault(c => c.Id == clubId);

                if (club == null)
                {
                    return Json(new { success = false, message = "Club not found" });
                }

                // Klubbens medlemmar ur klubbregistret (skalplanen B), inte hela medlemsregistret.
                var linkedMembers = _roster.Active(clubId);
                var membersWithThisClubAsPrimary = linkedMembers.Where(m => m.IsPrimary).ToList();
                var membersWithThisClubAsAdditional = linkedMembers.Where(m => !m.IsPrimary).ToList();

                var totalMembersWithThisClub = membersWithThisClubAsPrimary.Count + membersWithThisClubAsAdditional.Count;

                if (totalMembersWithThisClub > 0)
                {
                    var primaryCount = membersWithThisClubAsPrimary.Count;
                    var additionalCount = membersWithThisClubAsAdditional.Count;
                    var message = $"Cannot delete club '{club.Name}'. {totalMembersWithThisClub} member(s) are still linked to this club";

                    if (primaryCount > 0 && additionalCount > 0)
                    {
                        message += $" ({primaryCount} as primary club, {additionalCount} as additional club)";
                    }
                    else if (primaryCount > 0)
                    {
                        message += $" (as primary club)";
                    }
                    else
                    {
                        message += $" (as additional club)";
                    }

                    message += ". Please unlink all members from this club before deletion.";

                    // Add member details for better user experience
                    var memberDetails = new List<object>();

                    foreach (var member in membersWithThisClubAsPrimary)
                    {
                        memberDetails.Add(new
                        {
                            Id = member.MemberId,
                            Name = $"{member.FirstName} {member.LastName}".Trim(),
                            Email = member.Email,
                            LinkType = "Primary Club"
                        });
                    }

                    foreach (var member in membersWithThisClubAsAdditional)
                    {
                        memberDetails.Add(new
                        {
                            Id = member.MemberId,
                            Name = $"{member.FirstName} {member.LastName}".Trim(),
                            Email = member.Email,
                            LinkType = "Additional Club"
                        });
                    }

                    return Json(new {
                        canDelete = false,
                        message = message,
                        linkedMembers = memberDetails
                    });
                }

                return Json(new { canDelete = true, message = "Club can be deleted safely." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error checking club: " + ex.Message });
            }
        }

        #endregion

        #region Club Members

        [HttpGet]
        public async Task<IActionResult> GetClubMembers(int clubId)
        {
            // Allow site admins or club admins for this specific club
            if (!await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var clubs = GetClubsFromStorage();
                var club = clubs.FirstOrDefault(c => c.Id == clubId);

                if (club == null)
                {
                    return Json(new { success = false, message = "Club not found" });
                }

                // Klubbregistret i EN fråga (skalplanen B3) — förut hela medlemsregistret (3,8 s vid 20 000).
                var lastSeenAll = _activity.GetAll();
                // Medlemstyp och medlemskapets status per medlem (en fråga): listan visar typen och filtrerar på "saknar typ".
                var memberships = _clubMembershipService.GetForClub(clubId).GroupBy(r => r.MemberId).ToDictionary(g => g.Key, g => g.First());
                var typeEntries = _membershipTypes.Types(clubId);
                var members = _roster.Active(clubId)
                    .Select(m =>
                    {
                        lastSeenAll.TryGetValue(m.MemberId, out var seenRow);
                        var lastActive = seenRow.Web;
                        var lastMobile = seenRow.Mobile;
                        return new
                        {
                            id = m.MemberId,
                            memberName = $"{m.FirstName} {m.LastName}".Trim(),
                            firstName = m.FirstName,
                            lastName = m.LastName,
                            email = m.Email,
                            phoneNumber = m.Phone,
                            shooterIdNumber = m.ShooterIdNumber,
                            profilePictureUrl = m.ProfilePictureUrl,
                            isApproved = m.IsApproved,
                            membershipType = memberships.TryGetValue(m.MemberId, out var ms) ? (ms.MembershipType ?? "") : "",
                            membershipTypeLabel = memberships.TryGetValue(m.MemberId, out var ms2) && !string.IsNullOrWhiteSpace(ms2.MembershipType)
                                ? MembershipTypeNames.LabelFor(typeEntries, ms2.MembershipType) : "",
                            membershipStatus = memberships.TryGetValue(m.MemberId, out var ms3) ? (ms3.MembershipStatus ?? "Aktiv") : "Aktiv",
                            lastActiveDisplay = FormatLastActive(lastActive),
                            lastActiveSortValue = lastActive.HasValue ? new DateTimeOffset(lastActive.Value).ToUnixTimeSeconds() : 0L,
                            lastMobileActiveDisplay = FormatLastActive(lastMobile),
                            lastMobileActiveSortValue = lastMobile.HasValue ? new DateTimeOffset(lastMobile.Value).ToUnixTimeSeconds() : 0L
                        };
                    }).ToList();

                return Json(new { success = true, data = members });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading club members: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetClubMembersForClubAdmin(int clubId)
        {
            if (!await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var clubMembers = _roster.Active(clubId)
                    .Select(m => new
                    {
                        id = m.MemberId,
                        firstName = m.FirstName,
                        lastName = m.LastName,
                        email = m.Email,
                        primaryClubId = m.PrimaryClubId,
                        isApproved = m.IsApproved,
                        additionalClubIds = m.AdditionalClubIds
                    }).ToList();

                return Json(new { success = true, data = clubMembers });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading club members: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetPendingApprovalsCount(int clubId)
        {
            if (!await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var pendingCount = _roster.Active(clubId).Count(m => !m.IsApproved);

                return Json(new { success = true, count = pendingCount });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading pending count: " + ex.Message });
            }
        }

        /// <summary>
        /// Adds a new member to a club (Club Admin feature)
        /// Member is auto-approved and assigned to Users group
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> AddClubMember(int clubId, string firstName, string lastName, string email,
            string phoneNumber = "", string shooterIdNumber = "", string address = "", string postalCode = "",
            string city = "", string personNumber = "",
            // Club-membership fields → ClubMembership row for (member, club). Person-level facts
            // (birthDate, guardians, etc.) are set by the member at Min sida, not here.
            string memberSince = "", string membershipType = "", string membershipStatus = "Aktiv",
            string backgroundCheckApproved = "", string backgroundCheckDate = "",
            string registeredInMap = "", string federations = "", string memberNotes = "",
            string householdId = "", string householdPrimary = "")
        {
            _logger.LogInformation($"[AddClubMember] Starting for clubId: {clubId}, email: {email}");

            // Authorization: Site Admin OR Club Admin for this specific club
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            bool isClubAdmin = await _authService.IsClubAdminForClub(clubId);

            if (!isSiteAdmin && !isClubAdmin)
            {
                _logger.LogWarning($"[AddClubMember] Access denied for clubId: {clubId}");
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Validate required fields
                if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName) || string.IsNullOrWhiteSpace(email))
                {
                    return Json(new { success = false, message = "Förnamn, efternamn och e-post är obligatoriska" });
                }

                // Validate club exists
                var clubs = GetClubsFromStorage();
                var club = clubs.FirstOrDefault(c => c.Id == clubId);
                if (club == null)
                {
                    return Json(new { success = false, message = "Klubben hittades inte" });
                }

                // Check if email already exists
                var existingMember = _memberService.GetByEmail(email);
                if (existingMember != null)
                {
                    return Json(new { success = false, message = "En medlem med denna e-postadress finns redan" });
                }

                // Create new member (password will be set via invitation)
                var member = _memberService.CreateMember(email, email, $"{firstName} {lastName}", "hpskMember");

                // Set member properties
                member.SetValue("firstName", firstName);
                member.SetValue("lastName", lastName);
                member.SetValue("primaryClubId", clubId);
                member.SetValue("phoneNumber", phoneNumber ?? "");
                member.SetValue("shooterIdNumber", shooterIdNumber ?? "");
                member.SetValue("address", address ?? "");
                member.SetValue("postalCode", postalCode ?? "");
                member.SetValue("city", city ?? "");
                member.SetValue("personNumber", personNumber ?? "");

                // Auto-approve member
                member.IsApproved = true;

                // Save member (person-level)
                _memberService.Save(member);

                // Assign to Users group
                _memberService.AssignRole(member.Id, "Users");

                // Create the per-club membership record (ClubMembership) with the club-scoped fields.
                _clubMembershipService.Save(new HpskSite.Models.ClubMembership
                {
                    MemberId = member.Id,
                    ClubId = clubId,
                    MembershipType = string.IsNullOrWhiteSpace(membershipType) ? null : membershipType.Trim(),
                    MembershipStatus = string.IsNullOrWhiteSpace(membershipStatus) ? "Aktiv" : membershipStatus.Trim(),
                    MemberSince = ParseDateOrNull(memberSince),
                    BackgroundCheckApproved = ToBool(backgroundCheckApproved),
                    BackgroundCheckDate = ParseDateOrNull(backgroundCheckDate),
                    RegisteredInMap = ToBool(registeredInMap),
                    Federations = string.IsNullOrWhiteSpace(federations) ? null : federations.Trim(),
                    MemberNotes = string.IsNullOrWhiteSpace(memberNotes) ? null : memberNotes.Trim(),
                    HouseholdId = string.IsNullOrWhiteSpace(householdId) ? null : householdId.Trim(),
                    HouseholdPrimary = ToBool(householdPrimary)
                });

                _logger.LogInformation($"[AddClubMember] Successfully added member {member.Id} to club {clubId}");

                return Json(new
                {
                    success = true,
                    message = "Medlem tillagd",
                    memberId = member.Id
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"[AddClubMember] Error adding member to club {clubId}");
                return Json(new { success = false, message = "Fel vid tillägg av medlem: " + ex.Message });
            }
        }

        // ---- Member-database expansion helpers (see Documentation/MEMBER_DATABASE.md) ----
        // Boolean form fields POST "true"/"on"/"" strings.
        private static bool ToBool(string value)
            => value == "true" || value == "True" || value == "on" || value == "1";

        // Parse a "yyyy-MM-dd" (or parseable) date string to DateTime?, null when blank/invalid.
        private static DateTime? ParseDateOrNull(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return DateTime.TryParse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null;
        }

        #endregion

        #region Public Endpoints

        /// <summary>
        /// Public endpoint to get regions (kretsar) for registration dropdown
        /// Returns ALL regions from the Federations enum, sorted in Swedish alphabetical order
        /// </summary>
        [HttpGet]
        public IActionResult GetRegionsForRegistration()
        {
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
        /// Public endpoint to get active clubs for a specific region (krets)
        /// Sorted in Swedish alphabetical order
        /// </summary>
        [HttpGet]
        public IActionResult GetClubsForRegion(string region)
        {
            try
            {
                var clubs = GetClubsFromStorage();
                var swedishComparer = StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false);

                var activeClubs = clubs
                    .Where(c => c.IsActive && c.RegionalFederation == region)
                    .Select(c => new {
                        id = c.Id,
                        name = c.Name
                    })
                    .OrderBy(c => c.name, swedishComparer)
                    .ToList();

                return Json(new { success = true, clubs = activeClubs });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        /// <summary>
        /// Public endpoint to get active clubs for registration dropdown
        /// </summary>
        [HttpGet]
        public IActionResult GetClubsForRegistration()
        {
            try
            {
                var clubs = GetClubsFromStorage();
                var activeClubs = clubs.Where(c => c.IsActive)
                    .Select(c => new {
                        id = c.Id,
                        name = c.Name
                    })
                    .OrderBy(c => c.name)
                    .ToList();

                return Json(new { success = true, clubs = activeClubs });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        /// <summary>
        /// Public endpoint to get active clubs filtered by regional federation (krets)
        /// OPTIMIZED: Server-side filtering for performance with 500+ clubs
        /// </summary>
        [HttpGet]
        public IActionResult GetClubsByKrets(string krets = "")
        {
            try
            {
                var clubs = GetClubsFromStorage();

                // Filter by krets if specified
                var filteredClubs = clubs.Where(c => c.IsActive);
                if (!string.IsNullOrEmpty(krets))
                {
                    filteredClubs = filteredClubs.Where(c => c.RegionalFederation == krets);
                }

                var result = filteredClubs
                    .Select(c => new {
                        id = c.Id,
                        name = c.Name,
                        description = c.Description,
                        city = c.City,
                        webSite = c.WebSite,
                        contactPerson = c.ContactPerson,
                        contactEmail = c.ContactEmail,
                        contactPhone = c.ContactPhone,
                        urlSegment = c.UrlSegment,
                        url = c.Url,
                        isActive = c.IsActive,
                        clubId = c.ClubId,
                        regionalFederation = c.RegionalFederation,
                        logoUrl = c.LogoUrl
                    })
                    .OrderBy(c => c.name)
                    .ToList();

                return Json(new { success = true, clubs = result });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        /// <summary>
        /// Public endpoint to get active clubs for clubs page (no authentication required)
        /// OPTIMIZED: Does not calculate member counts - not displayed on public page
        /// </summary>
        [HttpGet]
        public IActionResult GetClubsPublic()
        {
            try
            {
                var clubs = GetClubsFromStorage();

                // Note: Member counts NOT calculated for performance (not shown on public page)
                var activeClubs = clubs.Where(c => c.IsActive)
                    .Select(c => new {
                        id = c.Id,
                        name = c.Name,
                        description = c.Description,
                        city = c.City,
                        webSite = c.WebSite,
                        contactEmail = c.ContactEmail,
                        contactPhone = c.ContactPhone,
                        urlSegment = c.UrlSegment,
                        isActive = c.IsActive,
                        clubId = c.ClubId,
                        regionalFederation = c.RegionalFederation
                    })
                    .OrderBy(c => c.name)
                    .ToList();

                return Json(new { success = true, clubs = activeClubs });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading clubs: " + ex.Message });
            }
        }

        /// <summary>
        /// Export all active clubs as CSV for Brevo/email campaigns.
        /// Site admin only.
        /// GET /umbraco/surface/ClubAdmin/ExportClubEmailsCsv
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> ExportClubEmailsCsv()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Unauthorized();
            }

            var clubs = GetClubsFromStorage()
                .Where(c => c.IsActive && !string.IsNullOrWhiteSpace(c.ContactEmail))
                .OrderBy(c => c.Name)
                .ToList();

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("ClubName,ContactEmail,ContactPerson,City,RegionalFederation");
            foreach (var c in clubs)
            {
                sb.AppendLine($"\"{c.Name.Replace("\"", "\"\"")}\",\"{c.ContactEmail}\",\"{c.ContactPerson?.Replace("\"", "\"\"") ?? ""}\",\"{c.City?.Replace("\"", "\"\"") ?? ""}\",\"{c.RegionalFederation?.Replace("\"", "\"\"") ?? ""}\"");
            }

            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", "club-emails.csv");
        }

        /// <summary>
        /// ONE-TIME FIX: Resync clubs cache after direct SQL import
        /// Re-saves all clubs through Umbraco's content service to trigger cache refresh
        /// </summary>
        [HttpGet]
        public IActionResult ResyncClubsCache()
        {
            try
            {
                _logger.LogInformation("Starting club cache resync...");

                // Get clubsPage from content service (database query, bypasses cache)
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);

                // Collect all clubs from all locations (legacy + regional)
                var allClubs = new List<Umbraco.Cms.Core.Models.IContent>();

                // Check direct clubsPage under root (legacy structure)
                var directClubsHub = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                if (directClubsHub != null)
                {
                    var directClubs = _contentService.GetPagedChildren(directClubsHub.Id, 0, int.MaxValue, out _)
                        .Where(c => c.ContentType.Alias == "club");
                    allClubs.AddRange(directClubs);
                }

                // Check clubsPage under regional pages
                var regionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage");
                foreach (var region in regionalPages)
                {
                    var regionChildren = _contentService.GetPagedChildren(region.Id, 0, int.MaxValue, out _);
                    var regionClubsHub = regionChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (regionClubsHub != null)
                    {
                        var regionClubs = _contentService.GetPagedChildren(regionClubsHub.Id, 0, int.MaxValue, out _)
                            .Where(c => c.ContentType.Alias == "club");
                        allClubs.AddRange(regionClubs);
                    }
                }

                if (allClubs.Count == 0)
                {
                    return Json(new { success = false, message = "No clubs found in any clubsPage" });
                }

                _logger.LogInformation("Found {ClubCount} clubs to resync", allClubs.Count);

                int syncedCount = 0;
                foreach (var club in allClubs)
                {
                    try
                    {
                        // Re-save and publish each club to trigger cache refresh
                        _contentService.Save(club);
                        var publishResult = _contentService.Publish(club, new[] { "*" }, -1);

                        if (publishResult.Success)
                        {
                            syncedCount++;
                            _logger.LogInformation("Resynced club {ClubId}: {ClubName}", club.Id, club.Name);
                        }
                        else
                        {
                            _logger.LogWarning("Failed to publish club {ClubId}: {ClubName}", club.Id, club.Name);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error resyncing club {ClubId}: {ClubName}", club.Id, club.Name);
                    }
                }

                _logger.LogInformation("Club cache resync complete: {SyncedCount}/{TotalCount} clubs synced", syncedCount, allClubs.Count);

                return Json(new {
                    success = true,
                    message = $"Successfully resynced {syncedCount} out of {allClubs.Count} clubs",
                    totalClubs = allClubs.Count,
                    syncedCount = syncedCount,
                    clubs = allClubs.Select(c => new { id = c.Id, name = c.Name }).ToList()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during club cache resync");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        #endregion

        #region Club Admin Assignment

        /// <summary>
        /// Assigns club admin role to a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignClubAdmin(int memberId, int clubId)
        {
            var isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            if (!isSiteAdmin && !await _authService.IsClubAdminForClub(clubId))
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

                // ⚠️ Säkerhetsplanen 2026-11-02 (M6/B5): en klubbadmin kunde göra VILKEN medlem som helst på sajten till
                // admin för sin klubb. Nu måste målet vara en aktiv medlem i klubben (en nyligen importerad räknas) —
                // sajtadmin får fortfarande utse vem som helst.
                if (!isSiteAdmin && !_roster.ActiveMemberIds(clubId).Contains(member.Id))
                {
                    _logger.LogWarning("SEC: AssignClubAdmin nekades — medlem {MemberId} är inte aktiv medlem i klubb {ClubId}", member.Id, clubId);
                    return Json(new
                    {
                        success = false,
                        message = $"{member.Name} är inte medlem i klubben. Lägg först till {member.Name} som medlem och försök sedan igen."
                    });
                }

                // Get club from content service (clubs are Document Type nodes, NOT members)
                var club = _contentService.GetById(clubId);
                if (club == null || club.ContentType.Alias != "club")
                {
                    return Json(new { success = false, message = "Club not found" });
                }

                // Ensure club admin group exists
                var clubName = club.GetValue<string>("clubName") ?? club.Name ?? $"Club_{clubId}";
                await _authService.EnsureClubAdminGroup(clubId, clubName);

                // Assign club admin role
                var groupName = $"ClubAdmin_{clubId}";
                var adminsBefore = MembersInGroup(groupName).Count();
                _memberService.AssignRole(member.Id, groupName);
                _logger.LogWarning("SEC: Klubbadmin tilldelad — medlem {MemberId} för klubb {ClubId} (av {ByAdmin})",
                    member.Id, clubId, isSiteAdmin ? "sajtadmin" : "klubbadmin");

                // Tillfällig första admin (Stefan 2026-12-16): gör sajtadmin en klubbs FÖRSTA medlem till admin gäller rollen i 30 dagar
                // tills personen själv bekräftar. Ett fel här får aldrig fälla själva tilldelningen — rollen är redan given.
                DateTime? provisionalUntil = null;
                if (HpskSite.Services.ClubAdminRequests.ClubAdminProvisionalRules.ShouldBeProvisional(isSiteAdmin, adminsBefore))
                {
                    try
                    {
                        var provisional = HttpContext.RequestServices.GetService<HpskSite.Services.ClubAdminRequests.ClubAdminProvisionalService>()
                            ?.Grant(clubId, member.Id);
                        provisionalUntil = provisional?.ExpiresAt;
                    }
                    catch (Exception pex)
                    {
                        _logger.LogError(pex, "Klubb {ClubId}, medlem {MemberId}: rollen kunde inte göras tillfällig (rollen är given och bestående).", clubId, member.Id);
                    }
                }

                return Json(new {
                    success = true,
                    message = $"Member assigned as admin for {club.Name}",
                    provisionalUntil = provisionalUntil?.ToString("yyyy-MM-dd")
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error assigning club admin: " + ex.Message });
            }
        }

        /// <summary>
        /// Removes club admin role from a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveClubAdmin(int memberId, int clubId)
        {
            if (!await _authService.IsCurrentUserAdminAsync() && !await _authService.IsClubAdminForClub(clubId))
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

                var groupName = $"ClubAdmin_{clubId}";
                var currentRoles = _memberService.GetAllRoles(member.Id);

                if (currentRoles.Contains(groupName))
                {
                    // Last-admin guard: refuse if removing this member would leave the
                    // club with zero admins (the claim-your-club flow can't recover from
                    // an orphaned club without site-admin intervention). Mirrored client-
                    // side in ClubAdminPanel.cshtml so the round-trip is usually avoided.
                    var adminCount = MembersInGroup(groupName).Count();
                    if (adminCount <= 1)
                    {
                        return Json(new { success = false, message = "Minst en klubbadmin måste finnas. Tilldela en annan medlem som klubbadmin innan du tar bort den sista." });
                    }

                    _memberService.DissociateRole(member.Id, groupName);
                    _logger.LogWarning("SEC: Klubbadmin borttagen — medlem {MemberId} för klubb {ClubId}", member.Id, clubId);
                    return Json(new { success = true, message = "Club admin role removed" });
                }

                return Json(new { success = true, message = "Member was not a club admin" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error removing club admin: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets list of club admins for a specific club
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetClubAdmins(int clubId)
        {
            if (!await _authService.IsCurrentUserAdminAsync() && !await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var groupName = $"ClubAdmin_{clubId}";

                var clubAdmins = MembersInGroup(groupName)
                    .Select(m => new {
                        Id = m.Id,
                        Name = $"{m.GetValue("firstName")} {m.GetValue("lastName")}".Trim(),
                        Email = m.Email,
                        IsApproved = m.IsApproved
                    })
                    .ToList();

                return Json(new { success = true, admins = clubAdmins });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading club admins: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets available members for club admin assignment (excluding existing admins)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetAvailableMembersForClubAdmin(int clubId, int filterClubId = 0, string? search = null, int take = 50, string? regionCode = null)
        {
            if (!await _authService.IsCurrentUserAdminAsync() && !await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var groupName = $"ClubAdmin_{clubId}";
                var existingAdmins = MembersInGroup(groupName).Select(m => m.Id).ToHashSet();

                // ⚠️ Medlemskatalogen (en SQL-fråga) i stället för GetAll av fullständiga IMember — 22 s
                // vid 20 000 medlemmar (skalplanen 2026-10-12).
                var candidates = _directory.All()
                    .Where(m => m.IsApproved && !existingAdmins.Contains(m.MemberId));

                // Filter by club membership if filterClubId is specified — hela klubben, ingen kapning.
                if (filterClubId > 0)
                {
                    var all = Candidates(candidates.Where(m => m.ClubIds.Contains(filterClubId)));
                    return Json(new { success = true, members = all, totalCount = all.Count, truncated = false });
                }

                // "Alla klubbar i kretsen" — skickade förut inget filter alls och fick hela registret.
                if (!string.IsNullOrWhiteSpace(regionCode))
                {
                    var clubIdsInRegion = GetClubsFromStorage()
                        .Where(c => c.IsActive && c.RegionalFederation == regionCode && c.Id.HasValue)
                        .Select(c => c.Id!.Value)
                        .ToHashSet();
                    candidates = candidates.Where(m => m.ClubIds.Any(clubIdsInRegion.Contains));
                }

                // ⚠️ Utan klubbfilter kan det vara hela registret — en rullgardin med 20 000 alternativ går
                // inte att använda. Sökning på servern, högst `take` träffar; svaret säger hur många som finns.
                var matched = Candidates(Search(candidates, search));
                var shown = matched.Take(Math.Clamp(take, 1, 200)).ToList();
                return Json(new { success = true, members = shown, totalCount = matched.Count, truncated = shown.Count < matched.Count });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading available members: " + ex.Message });
            }
        }

        // ==================== Skjutledare Management ====================

        /// <summary>
        /// Gets list of Skjutledare for a specific club
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetSkjutledare(int clubId)
        {
            if (!await _authService.IsClubAdminForClub(clubId))
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var groupName = $"Skjutledare_{clubId}";

                var skjutledare = MembersInGroup(groupName)
                    .Select(m => new {
                        Id = m.Id,
                        Name = $"{m.GetValue("firstName")} {m.GetValue("lastName")}".Trim(),
                        Email = m.Email
                    })
                    .ToList();

                return Json(new { success = true, data = skjutledare });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading skjutledare: " + ex.Message });
            }
        }

        /// <summary>
        /// Assigns the Skjutledare role to a member for a specific club
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignSkjutledare(int memberId, int clubId)
        {
            if (!await _authService.IsClubAdminForClub(clubId))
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

                await _authService.EnsureSkjutledareGroup(clubId);

                var groupName = $"Skjutledare_{clubId}";
                _memberService.AssignRole(member.Id, groupName);

                return Json(new {
                    success = true,
                    message = $"{member.Name} tilldelad som skjutledare"
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error assigning skjutledare: " + ex.Message });
            }
        }

        /// <summary>
        /// Removes the Skjutledare role from a member for a specific club
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveSkjutledare(int memberId, int clubId)
        {
            if (!await _authService.IsClubAdminForClub(clubId))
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

                var groupName = $"Skjutledare_{clubId}";
                var currentRoles = _memberService.GetAllRoles(member.Id);

                if (currentRoles.Contains(groupName))
                {
                    _memberService.DissociateRole(member.Id, groupName);
                    return Json(new { success = true, message = "Skjutledarroll borttagen" });
                }

                return Json(new { success = true, message = "Medlemmen var inte skjutledare" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error removing skjutledare: " + ex.Message });
            }
        }

        // ==================== Member Admin Roles ====================

        /// <summary>
        /// Gets all admin roles (ClubAdmin and RegionalAdmin) for a specific member, with resolved names
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMemberAdminRoles(int memberId)
        {
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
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

                var allRoles = _memberService.GetAllRoles(member.Id);
                var clubs = GetClubsFromStorage();

                var clubAdminRoles = allRoles
                    .Where(r => r.StartsWith("ClubAdmin_", StringComparison.OrdinalIgnoreCase))
                    .Select(r =>
                    {
                        var idStr = r.Replace("ClubAdmin_", "");
                        int.TryParse(idStr, out var clubId);
                        var club = clubs.FirstOrDefault(c => c.Id == clubId);
                        var clubRegion = club?.RegionalFederation ?? "";
                        return new { id = clubId, name = club?.Name ?? $"Okänd klubb ({idStr})", role = r, regionCode = clubRegion };
                    })
                    .ToList();

                var regionalAdminRoles = allRoles
                    .Where(r => r.StartsWith("RegionalAdmin_", StringComparison.OrdinalIgnoreCase))
                    .Select(r =>
                    {
                        var regionCode = r.Replace("RegionalAdmin_", "");
                        var regionName = regionCode;
                        if (Enum.TryParse<HpskSite.Models.Federations.RegionalFederations>(regionCode, out var federation))
                        {
                            regionName = federation.GetDescription();
                        }
                        return new { regionCode = regionCode, name = regionName, role = r };
                    })
                    .ToList();

                var memberName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();

                return Json(new
                {
                    success = true,
                    memberName = memberName,
                    clubAdminRoles = clubAdminRoles,
                    regionalAdminRoles = regionalAdminRoles,
                    managedRegions = managedRegions
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error loading member admin roles: " + ex.Message });
            }
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Get clubs from content hierarchy (club document type nodes)
        /// OPTIMIZED: Does NOT load members - member/admin counts are loaded on-demand when editing
        /// </summary>
        private List<ClubViewModel> GetClubsAsContent()
        {
            try
            {
                var clubs = new List<ClubViewModel>();

                if (UmbracoContext.Content == null)
                    return clubs;

                var root = UmbracoContext.Content.GetAtRoot().FirstOrDefault();
                if (root == null)
                    return clubs;

                var clubNodes = new List<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent>();

                // NEW STRUCTURE: Find clubs under regional pages (Home → RegionalPage → clubsPage → clubs)
                var regionalPages = root.Children().Where(c => c.ContentType.Alias == "regionalPage").ToList();
                foreach (var regionalPage in regionalPages)
                {
                    var regionalClubsPage = regionalPage.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (regionalClubsPage != null)
                    {
                        var regionalClubs = regionalClubsPage.Children().Where(c => c.ContentType.Alias == "club");
                        clubNodes.AddRange(regionalClubs);
                    }
                }

                // BACKWARDS COMPATIBILITY: Also check for clubs under root-level clubsPage
                var rootClubsHub = root.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                if (rootClubsHub != null)
                {
                    var rootClubs = rootClubsHub.Children().Where(c => c.ContentType.Alias == "club");
                    clubNodes.AddRange(rootClubs);
                }

                // Convert club nodes to ClubViewModels (NO member counting - too slow with 500+ clubs)
                foreach (var clubNode in clubNodes)
                {
                    var clubId = clubNode.Id;
                    var clubName = clubNode.Value<string>("clubName") ?? clubNode.Name ?? "";

                    // Get logo URL if logo exists
                    var logo = clubNode.Value<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent>("logo");
                    var logoUrl = logo?.Url() ?? "";

                    var club = new ClubViewModel
                    {
                        Id = clubId,
                        Name = clubName,
                        Description = clubNode.Value<string>("description") ?? "",
                        ContactPerson = clubNode.Value<string>("contactPerson") ?? "",
                        ContactEmail = clubNode.Value<string>("contactEmail") ?? "",
                        ContactPhone = clubNode.Value<string>("contactPhone") ?? "",
                        WebSite = clubNode.Value<string>("clubUrl") ?? "",
                        Address = clubNode.Value<string>("address") ?? "",
                        City = clubNode.Value<string>("city") ?? "",
                        PostalCode = clubNode.Value<string>("postalCode") ?? "",
                        UrlSegment = clubNode.UrlSegment,
                        // Canonical URL from the node's real tree position (regional or legacy-root),
                        // so club links resolve regardless of where the node physically lives.
                        Url = clubNode.Url(),
                        IsActive = clubNode.IsPublished(),
                        MemberCount = 0,  // Not calculated for performance - load on demand
                        AdminCount = 0,   // Not calculated for performance - load on demand
                        ClubId = clubNode.Value<int?>("clubId"),
                        RegionalFederation = clubNode.Value<string>("regionalFederation") ?? "",
                        LogoUrl = logoUrl
                    };

                    clubs.Add(club);
                }

                return clubs.OrderBy(c => c.Name).ToList();
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to read clubs from content: {ex.Message}");
            }
        }

        private List<ClubViewModel> GetClubsFromStorage()
        {
            try
            {
                // Get clubs from content nodes (Document Type: club)
                return GetClubsAsContent();
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to read clubs from storage: {ex.Message}");
            }
        }

        /// <summary>
        /// MIGRATION ENDPOINT: Fix all clubs to have clubName property set
        /// Supports both regional structure and legacy root-level clubsPage
        /// </summary>
        [HttpGet]
        public IActionResult FixClubNameProperties()
        {
            try
            {
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);
                var allClubs = new List<Umbraco.Cms.Core.Models.IContent>();

                // NEW STRUCTURE: Find clubs under regional pages (Home → RegionalPage → clubsPage → clubs)
                var regionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage").ToList();
                foreach (var regionalPage in regionalPages)
                {
                    var regionalChildren = _contentService.GetPagedChildren(regionalPage.Id, 0, int.MaxValue, out _);
                    var regionalClubsPage = regionalChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (regionalClubsPage != null)
                    {
                        var regionalClubs = _contentService.GetPagedChildren(regionalClubsPage.Id, 0, int.MaxValue, out _)
                            .Where(c => c.ContentType.Alias == "club");
                        allClubs.AddRange(regionalClubs);
                    }
                }

                // BACKWARDS COMPATIBILITY: Also check for clubs under root-level clubsPage
                var rootClubsHub = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                if (rootClubsHub != null)
                {
                    var rootClubs = _contentService.GetPagedChildren(rootClubsHub.Id, 0, int.MaxValue, out _)
                        .Where(c => c.ContentType.Alias == "club");
                    allClubs.AddRange(rootClubs);
                }

                if (!allClubs.Any())
                {
                    return Json(new { success = false, message = "No clubs found in either regional or root-level structure" });
                }

                int fixedCount = 0;
                foreach (var club in allClubs)
                {
                    var clubNameProp = club.GetValue<string>("clubName");
                    if (string.IsNullOrEmpty(clubNameProp))
                    {
                        // Set clubName property to match the node name
                        club.SetValue("clubName", club.Name);
                        _contentService.Save(club);
                        fixedCount++;
                        _logger.LogInformation("Fixed club {ClubId}: Set clubName to '{ClubName}'", club.Id, club.Name);
                    }
                }

                return Json(new { success = true, message = $"Fixed {fixedCount} out of {allClubs.Count} clubs", totalClubs = allClubs.Count, fixedCount = fixedCount });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fixing club name properties");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        #endregion

        #region Regional Management

        /// <summary>
        /// Gets all regions with basic info for the admin table
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRegions()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var regions = new List<object>();

                if (UmbracoContext.Content == null)
                {
                    return Json(new { success = false, message = "Content context not available" });
                }

                var root = UmbracoContext.Content.GetAtRoot().FirstOrDefault();
                if (root == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                // Find all regional pages
                var regionalPages = root.Children()
                    .Where(c => c.ContentType.Alias == "regionalPage")
                    .ToList();

                foreach (var regionalPage in regionalPages)
                {
                    var regionCode = regionalPage.Value<string>("regionCode") ?? "";
                    var regionName = regionalPage.Value<string>("regionName") ?? regionalPage.Name ?? "";
                    var contactPerson = regionalPage.Value<string>("contactPerson") ?? "";
                    var contactEmail = regionalPage.Value<string>("contactEmail") ?? "";

                    // Count clubs in this region
                    var clubsPage = regionalPage.Children().FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    var clubCount = clubsPage?.Children().Count(c => c.ContentType.Alias == "club") ?? 0;

                    regions.Add(new
                    {
                        regionCode = regionCode,
                        regionName = regionName,
                        contactPerson = contactPerson,
                        contactEmail = contactEmail,
                        clubCount = clubCount,
                        pageId = regionalPage.Id
                    });
                }

                // Sort by Swedish alphabetical order
                var sortedRegions = regions
                    .Cast<dynamic>()
                    .OrderBy(r => (string)r.regionName, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false))
                    .ToList();

                return Json(new { success = true, data = sortedRegions });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading regions");
                return Json(new { success = false, message = "Error loading regions: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets full regional page data for editing
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRegion(string regionCode)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                if (UmbracoContext.Content == null)
                {
                    return Json(new { success = false, message = "Content context not available" });
                }

                var root = UmbracoContext.Content.GetAtRoot().FirstOrDefault();
                if (root == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                // Find the regional page
                var regionalPage = root.Children()
                    .FirstOrDefault(c => c.ContentType.Alias == "regionalPage" &&
                                        (c.Value<string>("regionCode") ?? "").Equals(regionCode, StringComparison.OrdinalIgnoreCase));

                if (regionalPage == null)
                {
                    return Json(new { success = false, message = "Region not found" });
                }

                var regionData = new
                {
                    regionCode = regionalPage.Value<string>("regionCode") ?? "",
                    regionName = regionalPage.Value<string>("regionName") ?? regionalPage.Name ?? "",
                    welcomeTitle = regionalPage.Value<string>("welcomeTitle") ?? "",
                    welcomeText = regionalPage.Value<string>("welcomeText") ?? "",
                    contactPerson = regionalPage.Value<string>("contactPerson") ?? "",
                    contactEmail = regionalPage.Value<string>("contactEmail") ?? "",
                    contactPhone = regionalPage.Value<string>("contactPhone") ?? "",
                    orgNumber = regionalPage.Value<string>("orgNumber") ?? "",
                    address = regionalPage.Value<string>("address") ?? "",
                    city = regionalPage.Value<string>("city") ?? "",
                    postalCode = regionalPage.Value<string>("postalCode") ?? "",
                    receiptEmail = regionalPage.Value<string>("receiptEmail") ?? "",
                    swishNumber = regionalPage.Value<string>("swishNumber") ?? "",
                    bgNumber = regionalPage.Value<string>("bgNumber") ?? "",
                    pageId = regionalPage.Id
                };

                return Json(new { success = true, data = regionData });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading region {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error loading region: " + ex.Message });
            }
        }

        /// <summary>
        /// Saves regional page changes
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveRegion(
            string regionCode,
            string regionName,
            string welcomeTitle,
            string welcomeText,
            string contactPerson,
            string contactEmail,
            string contactPhone,
            string orgNumber,
            string address,
            string city,
            string postalCode,
            string receiptEmail,
            string swishNumber = "",
            string bgNumber = "")
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                // Find the regional page using content service
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);
                var regionalPage = rootChildren.FirstOrDefault(c =>
                    c.ContentType.Alias == "regionalPage" &&
                    (c.GetValue<string>("regionCode") ?? "").Equals(regionCode, StringComparison.OrdinalIgnoreCase));

                if (regionalPage == null)
                {
                    return Json(new { success = false, message = "Region not found" });
                }

                // Update the regional page properties
                regionalPage.SetValue("regionName", regionName ?? "");
                regionalPage.SetValue("welcomeTitle", welcomeTitle ?? "");
                // Rik text som visas för andra: saneras vid skrivning med samma vitlista som vid visning.
                regionalPage.SetValue("welcomeText", HpskSite.Extensions.RteHelper.SafeMarkup(welcomeText));
                regionalPage.SetValue("contactPerson", contactPerson ?? "");
                regionalPage.SetValue("contactEmail", contactEmail ?? "");
                regionalPage.SetValue("contactPhone", contactPhone ?? "");
                regionalPage.SetValue("orgNumber", orgNumber ?? "");
                regionalPage.SetValue("address", address ?? "");
                regionalPage.SetValue("city", city ?? "");
                regionalPage.SetValue("postalCode", postalCode ?? "");
                regionalPage.SetValue("receiptEmail", receiptEmail ?? "");
                SetPaymentDetails(regionalPage, swishNumber, bgNumber);

                _contentService.Save(regionalPage);
                _contentService.Publish(regionalPage, new[] { "*" }, -1);

                _logger.LogInformation("Updated regional page {RegionCode}", regionCode);

                return Json(new { success = true, message = "Region updated successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving region {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error saving region: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets current regional admins for a specific region
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRegionalAdmins(string regionCode)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                var groupName = $"RegionalAdmin_{regionCode}";

                var regionalAdmins = MembersInGroup(groupName)
                    .Select(m => new
                    {
                        id = m.Id,
                        name = $"{m.GetValue("firstName")} {m.GetValue("lastName")}".Trim(),
                        email = m.Email
                    })
                    .ToList();

                return Json(new { success = true, admins = regionalAdmins });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading regional admins for {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error loading regional admins: " + ex.Message });
            }
        }

        /// <summary>
        /// Gets available members for regional admin assignment (excluding existing regional admins)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetAvailableMembersForRegionalAdmin(string regionCode, int clubId = 0)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                var groupName = $"RegionalAdmin_{regionCode}";
                var existingAdmins = MembersInGroup(groupName).Select(m => m.Id).ToHashSet();

                // Medlemskatalogen i stället för GetAll av fullständiga IMember (skalplanen 2026-10-12).
                var query = _directory.All()
                    .Where(m => m.IsApproved && !existingAdmins.Contains(m.MemberId));

                if (clubId > 0)
                {
                    // Filter by specific club
                    query = query.Where(m => m.ClubIds.Contains(clubId));
                }
                else
                {
                    // Filter by all clubs in the region
                    var clubIdsInRegion = GetClubsFromStorage()
                        .Where(c => c.IsActive && c.RegionalFederation == regionCode && c.Id.HasValue)
                        .Select(c => c.Id!.Value)
                        .ToHashSet();
                    query = query.Where(m => m.ClubIds.Any(clubIdsInRegion.Contains));
                }

                var availableMembers = Candidates(query);

                return Json(new { success = true, members = availableMembers });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading available members for regional admin {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error loading available members: " + ex.Message });
            }
        }

        /// <summary>
        /// Assigns regional admin role to a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignRegionalAdmin(int memberId, string regionCode)
        {
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            if (!isSiteAdmin)
            {
                var managedRegions = await _authService.GetManagedRegions();
                if (!managedRegions.Contains(regionCode))
                    return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                // Ensure regional admin group exists
                await _authService.EnsureRegionalAdminGroup(regionCode);

                // Assign regional admin role
                var groupName = $"RegionalAdmin_{regionCode}";
                _memberService.AssignRole(member.Id, groupName);

                var memberName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();
                _logger.LogInformation("Assigned {MemberName} as regional admin for {RegionCode}", memberName, regionCode);

                return Json(new { success = true, message = $"Member assigned as regional admin for {regionCode}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error assigning regional admin for {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error assigning regional admin: " + ex.Message });
            }
        }

        /// <summary>
        /// Removes regional admin role from a member
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveRegionalAdmin(int memberId, string regionCode)
        {
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            if (!isSiteAdmin)
            {
                var managedRegions = await _authService.GetManagedRegions();
                if (!managedRegions.Contains(regionCode))
                    return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                if (string.IsNullOrEmpty(regionCode))
                {
                    return Json(new { success = false, message = "Region code is required" });
                }

                var member = _memberService.GetById(memberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Member not found" });
                }

                var groupName = $"RegionalAdmin_{regionCode}";
                var currentRoles = _memberService.GetAllRoles(member.Id);

                if (currentRoles.Contains(groupName))
                {
                    _memberService.DissociateRole(member.Id, groupName);

                    var memberName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();
                    _logger.LogInformation("Removed {MemberName} as regional admin for {RegionCode}", memberName, regionCode);

                    return Json(new { success = true, message = "Regional admin role removed" });
                }

                return Json(new { success = true, message = "Member was not a regional admin" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing regional admin for {RegionCode}", regionCode);
                return Json(new { success = false, message = "Error removing regional admin: " + ex.Message });
            }
        }

        /// <summary>
        /// Sends a welcome email to a member for their admin role
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendAdminRoleWelcomeEmail(int memberId, string roleType, string roleIdentifier)
        {
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            if (!isSiteAdmin)
            {
                var managedRegions = await _authService.GetManagedRegions();
                if (roleType == "regional" && !managedRegions.Contains(roleIdentifier))
                    return Json(new { success = false, message = "Access denied" });
                if (roleType == "club" && int.TryParse(roleIdentifier, out var clubId) && !await _authService.IsClubAdminForClub(clubId))
                    return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var member = _memberService.GetById(memberId);
                if (member == null)
                    return Json(new { success = false, message = "Member not found" });

                var memberEmail = member.Email;
                if (string.IsNullOrEmpty(memberEmail))
                    return Json(new { success = false, message = "Medlemmen har ingen e-postadress" });

                var memberName = $"{member.GetValue("firstName")} {member.GetValue("lastName")}".Trim();
                if (string.IsNullOrEmpty(memberName)) memberName = memberEmail;

                string roleName;
                string tutorialId;

                if (roleType == "regional")
                {
                    tutorialId = "tutorial-06";
                    if (Enum.TryParse<Federations.RegionalFederations>(roleIdentifier, out var federation))
                        roleName = federation.GetDescription();
                    else
                        roleName = roleIdentifier;
                }
                else
                {
                    tutorialId = "tutorial-07";
                    if (int.TryParse(roleIdentifier, out var cId))
                    {
                        var club = _contentService.GetById(cId);
                        roleName = club?.GetValue<string>("clubName") ?? club?.Name ?? $"Klubb ({cId})";
                    }
                    else
                    {
                        roleName = roleIdentifier;
                    }
                }

                // Är klubbadmin-rollen tillfällig (klubbens första admin) säger välkomstmejlet det, med datum.
                DateTime? provisionalUntil = null;
                if (roleType != "regional" && int.TryParse(roleIdentifier, out var provClubId))
                {
                    try
                    {
                        provisionalUntil = HttpContext.RequestServices.GetService<HpskSite.Services.ClubAdminRequests.ClubAdminProvisionalService>()
                            ?.OpenOf(provClubId, memberId)?.ExpiresAt;
                    }
                    catch (Exception pex) { _logger.LogWarning(pex, "Välkomstmejlet: den tillfälliga rollen kunde inte läsas."); }
                }

                await _emailService.SendAdminRoleWelcomeEmailAsync(memberEmail, memberName, roleType, roleName, tutorialId, provisionalUntil);

                _logger.LogInformation("Sent admin role welcome email to {MemberName} ({Email}) for {RoleType} {RoleIdentifier}",
                    memberName, memberEmail, roleType, roleIdentifier);

                return Json(new { success = true, message = $"Välkomstmail skickat till {memberEmail}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending admin role welcome email");
                return Json(new { success = false, message = "Fel vid skickande av e-post: " + ex.Message });
            }
        }

        #endregion

        #region Regional Structure Migration

        /// <summary>
        /// MIGRATION ENDPOINT: Creates regional structure and moves clubs
        /// Creates 26 regional pages under Home, each with a clubsPage child
        /// Moves existing clubs to their regional clubsPage based on regionalFederation property
        /// Creates RegionalAdmin_{regionCode} member groups for each region
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MigrateClubsToRegionalStructure(bool dryRun = true)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied. Only site administrators can run this migration." });
            }

            try
            {
                var results = new List<string>();
                var errors = new List<string>();

                // Get root content node
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                _logger.LogInformation("Starting regional structure migration (DryRun: {DryRun})", dryRun);
                results.Add($"Migration started (DryRun: {dryRun})");

                // Get existing clubsPage at root level
                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);
                var existingClubsPage = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");

                List<Umbraco.Cms.Core.Models.IContent> existingClubs = new();
                if (existingClubsPage != null)
                {
                    existingClubs = _contentService.GetPagedChildren(existingClubsPage.Id, 0, int.MaxValue, out _)
                        .Where(c => c.ContentType.Alias == "club")
                        .ToList();
                    results.Add($"Found {existingClubs.Count} existing clubs to migrate");
                }
                else
                {
                    results.Add("No existing clubsPage found at root level - will create regional structure from scratch");
                }

                // Get all regional federations from enum
                var regionalFederations = Enum.GetValues(typeof(HpskSite.Models.Federations.RegionalFederations))
                    .Cast<HpskSite.Models.Federations.RegionalFederations>()
                    .ToList();

                results.Add($"Creating structure for {regionalFederations.Count} regions");

                var createdRegions = new List<string>();
                var movedClubs = new Dictionary<string, List<string>>();

                foreach (var federation in regionalFederations)
                {
                    var regionCode = federation.ToString();
                    var regionDescription = federation.GetDescription();

                    try
                    {
                        if (!dryRun)
                        {
                            // 1. Create regional page - use regionCode as node name for clean URLs
                            var regionalPage = _contentService.Create(
                                regionCode, // Node name (e.g., "Halland" for URL /halland/)
                                rootContent.Id,
                                "regionalPage"
                            );

                            regionalPage.SetValue("regionCode", regionCode);
                            regionalPage.SetValue("regionName", regionDescription);
                            regionalPage.SetValue("welcomeTitle", $"Välkommen till {regionDescription}");
                            regionalPage.SetValue("welcomeText", $"<p>Vi hälsar dig välkommen till {regionDescription}. Här hittar du information om våra klubbar och aktiviteter.</p>");

                            _contentService.Save(regionalPage);
                            _contentService.Publish(regionalPage, new[] { "*" }, -1);

                            // 2. Create clubsPage under regional page
                            var clubsPage = _contentService.Create(
                                "Klubbar",
                                regionalPage.Id,
                                "clubsPage"
                            );

                            clubsPage.SetValue("regionCode", regionCode);
                            _contentService.Save(clubsPage);
                            _contentService.Publish(clubsPage, new[] { "*" }, -1);

                            // 3. Create RegionalAdmin group
                            await _authService.EnsureRegionalAdminGroup(regionCode);

                            // 4. Move clubs that belong to this region
                            var clubsForRegion = existingClubs.Where(c =>
                            {
                                var clubRegion = c.GetValue<string>("regionalFederation") ?? "";
                                return clubRegion.Equals(regionCode, StringComparison.OrdinalIgnoreCase);
                            }).ToList();

                            movedClubs[regionCode] = new List<string>();

                            foreach (var club in clubsForRegion)
                            {
                                var clubName = club.GetValue<string>("clubName") ?? club.Name ?? "";
                                _contentService.Move(club, clubsPage.Id);
                                movedClubs[regionCode].Add(clubName);
                            }

                            createdRegions.Add(regionCode);
                            results.Add($"Created {regionCode}: {regionDescription} with {clubsForRegion.Count} clubs");
                        }
                        else
                        {
                            // Dry run - just count and log
                            var clubsForRegion = existingClubs.Where(c =>
                            {
                                var clubRegion = c.GetValue<string>("regionalFederation") ?? "";
                                return clubRegion.Equals(regionCode, StringComparison.OrdinalIgnoreCase);
                            }).ToList();

                            movedClubs[regionCode] = clubsForRegion.Select(c => c.GetValue<string>("clubName") ?? c.Name ?? "").ToList();
                            results.Add($"[DryRun] Would create {regionCode}: {regionDescription} with {clubsForRegion.Count} clubs");
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Error processing region {regionCode}: {ex.Message}");
                        _logger.LogError(ex, "Error creating regional structure for {RegionCode}", regionCode);
                    }
                }

                // Count clubs without a region
                var clubsWithoutRegion = existingClubs.Where(c =>
                {
                    var clubRegion = c.GetValue<string>("regionalFederation") ?? "";
                    return string.IsNullOrEmpty(clubRegion);
                }).ToList();

                if (clubsWithoutRegion.Any())
                {
                    var clubNames = clubsWithoutRegion.Select(c => c.GetValue<string>("clubName") ?? c.Name ?? "").ToList();
                    results.Add($"WARNING: {clubsWithoutRegion.Count} clubs have no regionalFederation set: {string.Join(", ", clubNames.Take(10))}{(clubNames.Count > 10 ? "..." : "")}");
                }

                if (!dryRun && existingClubsPage != null && existingClubs.All(c =>
                {
                    var clubRegion = c.GetValue<string>("regionalFederation") ?? "";
                    return !string.IsNullOrEmpty(clubRegion);
                }))
                {
                    // All clubs have been moved - unpublish the old clubsPage
                    _contentService.Unpublish(existingClubsPage);
                    results.Add("Unpublished old root-level clubsPage (all clubs have been moved)");
                }

                _logger.LogInformation("Regional structure migration completed. Created {RegionCount} regions, processed {ClubCount} clubs",
                    createdRegions.Count, existingClubs.Count);

                return Json(new
                {
                    success = true,
                    dryRun = dryRun,
                    message = dryRun
                        ? $"Dry run completed. Would create {regionalFederations.Count} regions and move {existingClubs.Count} clubs."
                        : $"Migration completed. Created {createdRegions.Count} regions and moved clubs.",
                    results = results,
                    errors = errors,
                    clubsByRegion = movedClubs,
                    clubsWithoutRegion = clubsWithoutRegion.Select(c => new
                    {
                        id = c.Id,
                        name = c.GetValue<string>("clubName") ?? c.Name ?? ""
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during regional structure migration");
                return Json(new { success = false, message = "Migration failed: " + ex.Message });
            }
        }

        /// <summary>
        /// Fix regional page names - renames pages from description to enum code for clean URLs
        /// Example: "Hallands Pistolskyttekrets" -> "Halland" (URL: /halland/)
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FixRegionalPageNames()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var results = new List<string>();

                // Get root content node
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                // Get existing regional pages
                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);
                var existingRegionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage").ToList();

                if (!existingRegionalPages.Any())
                {
                    return Json(new { success = false, message = "No regional pages found to fix" });
                }

                // Build lookup from description to code
                var descriptionToCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var federation in Enum.GetValues(typeof(HpskSite.Models.Federations.RegionalFederations))
                    .Cast<HpskSite.Models.Federations.RegionalFederations>())
                {
                    var code = federation.ToString();
                    var description = federation.GetDescription();
                    descriptionToCode[description] = code;
                    // Also add the code itself in case it's already partially fixed
                    descriptionToCode[code] = code;
                }

                int fixedCount = 0;
                foreach (var page in existingRegionalPages)
                {
                    var currentName = page.Name ?? "";
                    var regionCode = page.GetValue<string>("regionCode") ?? "";

                    // Determine what the name should be
                    string correctName = regionCode;
                    if (string.IsNullOrEmpty(correctName) && descriptionToCode.ContainsKey(currentName))
                    {
                        correctName = descriptionToCode[currentName];
                    }

                    if (string.IsNullOrEmpty(correctName))
                    {
                        results.Add($"SKIP: Could not determine correct name for '{currentName}'");
                        continue;
                    }

                    if (currentName.Equals(correctName, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add($"OK: '{currentName}' already has correct name");
                        continue;
                    }

                    // Rename the page
                    page.Name = correctName;
                    _contentService.Save(page);
                    _contentService.Publish(page, new[] { "*" }, -1);

                    results.Add($"FIXED: '{currentName}' -> '{correctName}'");
                    fixedCount++;
                }

                _logger.LogInformation("Fixed {FixedCount} regional page names", fixedCount);

                return Json(new
                {
                    success = true,
                    message = $"Fixed {fixedCount} regional page names",
                    fixedCount = fixedCount,
                    totalPages = existingRegionalPages.Count,
                    results = results
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fixing regional page names");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        /// <summary>
        /// Preview migration - shows what would be created/moved without making changes
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> PreviewRegionalMigration()
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Get root content node
                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                // Get existing clubsPage at root level
                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);
                var existingClubsPage = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");

                List<Umbraco.Cms.Core.Models.IContent> existingClubs = new();
                if (existingClubsPage != null)
                {
                    existingClubs = _contentService.GetPagedChildren(existingClubsPage.Id, 0, int.MaxValue, out _)
                        .Where(c => c.ContentType.Alias == "club")
                        .ToList();
                }

                // Check if regional structure already exists
                var existingRegionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage").ToList();

                // Group clubs by region - use object list for JSON serialization
                var clubsByRegion = existingClubs
                    .GroupBy(c => c.GetValue<string>("regionalFederation") ?? "")
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(c => (object)new
                        {
                            id = c.Id,
                            name = c.GetValue<string>("clubName") ?? c.Name ?? ""
                        }).ToList()
                    );

                // Get all regional federations from enum
                var regionalFederations = Enum.GetValues(typeof(HpskSite.Models.Federations.RegionalFederations))
                    .Cast<HpskSite.Models.Federations.RegionalFederations>()
                    .Select(f => new
                    {
                        code = f.ToString(),
                        name = f.GetDescription(),
                        clubCount = clubsByRegion.ContainsKey(f.ToString()) ? clubsByRegion[f.ToString()].Count : 0
                    })
                    .OrderBy(r => r.name)
                    .ToList();

                // Get clubs without region
                var clubsWithoutRegion = clubsByRegion.ContainsKey("")
                    ? clubsByRegion[""]
                    : new List<object>();

                return Json(new
                {
                    success = true,
                    existingClubsPageExists = existingClubsPage != null,
                    existingClubsCount = existingClubs.Count,
                    existingRegionalPagesCount = existingRegionalPages.Count,
                    existingRegionalPages = existingRegionalPages.Select(r => r.Name).ToList(),
                    regionalFederations = regionalFederations,
                    clubsByRegion = clubsByRegion,
                    clubsWithoutRegion = clubsWithoutRegion,
                    canMigrate = existingRegionalPages.Count == 0 // Only migrate if no regional pages exist yet
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error previewing regional migration");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        /// <summary>
        /// MIGRATION ENDPOINT: Move clubUrl content to aboutClub
        /// For clubs that have data in clubUrl but empty aboutClub
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> MigrateClubUrlToAboutClub(bool dryRun = true)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var results = new List<string>();
                var migratedClubs = new List<object>();

                // Get all clubs from both root clubsPage and regional clubsPages
                var allClubs = new List<Umbraco.Cms.Core.Models.IContent>();

                var rootContent = _contentService.GetRootContent().FirstOrDefault();
                if (rootContent == null)
                {
                    return Json(new { success = false, message = "Root content not found" });
                }

                var rootChildren = _contentService.GetPagedChildren(rootContent.Id, 0, int.MaxValue, out _);

                // Get clubs from root-level clubsPage
                var rootClubsPage = rootChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                if (rootClubsPage != null)
                {
                    var clubs = _contentService.GetPagedChildren(rootClubsPage.Id, 0, int.MaxValue, out _)
                        .Where(c => c.ContentType.Alias == "club");
                    allClubs.AddRange(clubs);
                }

                // Get clubs from regional clubsPages
                var regionalPages = rootChildren.Where(c => c.ContentType.Alias == "regionalPage");
                foreach (var regionalPage in regionalPages)
                {
                    var regionChildren = _contentService.GetPagedChildren(regionalPage.Id, 0, int.MaxValue, out _);
                    var regionalClubsPage = regionChildren.FirstOrDefault(c => c.ContentType.Alias == "clubsPage");
                    if (regionalClubsPage != null)
                    {
                        var clubs = _contentService.GetPagedChildren(regionalClubsPage.Id, 0, int.MaxValue, out _)
                            .Where(c => c.ContentType.Alias == "club");
                        allClubs.AddRange(clubs);
                    }
                }

                results.Add($"Found {allClubs.Count} total clubs");

                foreach (var club in allClubs)
                {
                    var clubName = club.GetValue<string>("clubName") ?? club.Name ?? "Unknown";
                    var clubUrl = club.GetValue<string>("clubUrl") ?? "";
                    var aboutClub = club.GetValue<string>("aboutClub") ?? "";

                    // Only migrate if clubUrl has content
                    if (!string.IsNullOrWhiteSpace(clubUrl))
                    {
                        migratedClubs.Add(new
                        {
                            id = club.Id,
                            name = clubName,
                            clubUrl = clubUrl,
                            existingAboutClub = aboutClub
                        });

                        if (!dryRun)
                        {
                            // Move clubUrl content to aboutClub
                            club.SetValue("aboutClub", clubUrl);
                            club.SetValue("clubUrl", ""); // Clear the old field
                            _contentService.Save(club);
                            _contentService.Publish(club, new[] { "*" }, -1);
                        }

                        results.Add($"{(dryRun ? "[DryRun] Would migrate" : "Migrated")} {clubName}: '{clubUrl}'");
                    }
                }

                return Json(new
                {
                    success = true,
                    dryRun = dryRun,
                    message = $"{(dryRun ? "Would migrate" : "Migrated")} {migratedClubs.Count} clubs",
                    totalClubs = allClubs.Count,
                    migratedCount = migratedClubs.Count,
                    results = results,
                    migratedClubs = migratedClubs
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during clubUrl to aboutClub migration");
                return Json(new { success = false, message = "Migration failed: " + ex.Message });
            }
        }

        #endregion

        /// <summary>
        /// Format a last-active timestamp the same way as MemberAdminController.FormatLastActive
        /// — kept in sync so the club Members tab matches the admin Users tab visually.
        /// </summary>
        private static string FormatLastActive(DateTime? lastActive)
        {
            if (!lastActive.HasValue) return "Aldrig";

            var elapsed = DateTime.UtcNow - lastActive.Value;
            if (elapsed.TotalMinutes < 5) return "Just nu";
            if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes} min sedan";
            if (elapsed.TotalHours < 24) return $"{(int)elapsed.TotalHours}h sedan";
            if (elapsed.TotalDays < 7) return $"{(int)elapsed.TotalDays}d sedan";
            return SwedishTime.FromUtc(lastActive.Value).ToString("yyyy-MM-dd");
        }
    }
}
