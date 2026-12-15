using HpskSite.Models;
using HpskSite.Services;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Web.Website.Controllers;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>
    /// API surface for the Shooting Range Database (Skjutbanedatabas), Phase 0.
    /// Members-only throughout. Reads of the directory tier are open to any logged-in member; writes
    /// to a range's private data require stewardship (or site admin). Claiming requires club-admin.
    /// See Documentation/SHOOTING_RANGE_DATABASE.md.
    /// </summary>
    public class ShootingRangeController : SurfaceController
    {
        private readonly ShootingRangeService _rangeService;
        private readonly AdminAuthorizationService _authService;
        private readonly IMemberService _memberService;
        private readonly ClubService _clubService;
        private readonly IContentService _contentService;
        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;
        private readonly RangeDocumentStorage _docStorage;
        private readonly MemberClubService _memberClubs;
        private readonly RangeCalendarService _calendar;
        private readonly ClubEventParticipationService _participation;
        private readonly ILogger<ShootingRangeController> _logger;
        private readonly HpskSite.Services.MemberDirectoryService _directory;

        public ShootingRangeController(
            IUmbracoContextAccessor umbracoContextAccessor,
            IUmbracoDatabaseFactory umbracoDatabaseFactory,
            ServiceContext services,
            AppCaches appCaches,
            IProfilingLogger profilingLogger,
            IPublishedUrlProvider publishedUrlProvider,
            ShootingRangeService rangeService,
            AdminAuthorizationService authService,
            IMemberService memberService,
            ClubService clubService,
            IContentService contentService,
            RangeDocumentStorage docStorage,
            MemberClubService memberClubs,
            RangeCalendarService calendar,
            ClubEventParticipationService participation,
            ILogger<ShootingRangeController> logger,
            HpskSite.Services.Competitions.ICompetitionStore competitions,
            HpskSite.Services.MemberDirectoryService directory)
            : base(umbracoContextAccessor, umbracoDatabaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _directory = directory;
            _calendar = calendar;
            _competitions = competitions;
            _participation = participation;
            _rangeService = rangeService;
            _authService = authService;
            _memberService = memberService;
            _clubService = clubService;
            _contentService = contentService;
            _docStorage = docStorage;
            _memberClubs = memberClubs;
            _logger = logger;
        }

        // ── Reads ─────────────────────────────────────────────────────────────

        /// <summary>Members-only list of all ranges (summary), flagging which the caller can manage.</summary>
        [HttpGet]
        public async Task<IActionResult> GetRanges()
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                bool isSiteAdmin = await _rangeService.IsSiteAdminAsync();
                var stewarded = await _rangeService.GetStewardedRangeIdsAsync(memberId.Value);
                // Club admins (incl. regional admins, via GetManagedClubIds) and site admins may
                // create ranges and edit unclaimed ones — gates the "Ny skjutbana" / placement buttons.
                bool canCreate = isSiteAdmin || (await _authService.GetManagedClubIds()).Count > 0;
                var ranges = await _rangeService.ListAsync();

                // Katalogen visar "dina klubbars banor" först (2026-10-11) och hur många klubbar som
                // delar varje bana. EN läsning av alla kopplingar i stället för en per bana.
                var myClubs = _memberClubs.GetAllClubIds(_memberService.GetById(memberId.Value)).ToHashSet();
                var links = await _rangeService.GetAllLinksAsync();
                var linksByRange = links.GroupBy(l => l.RangeId).ToDictionary(g => g.Key, g => g.ToList());

                var items = ranges.Select(r =>
                {
                    bool canManage = isSiteAdmin || stewarded.Contains(r.Id);
                    // Restricted ranges hide coords from non-managers (military/discreet).
                    bool showCoords = r.LocationSensitivity != RangeConstants.SensRestricted || canManage;
                    var rl = linksByRange.GetValueOrDefault(r.Id) ?? new List<ClubRangeLink>();
                    return new
                    {
                        id = r.Id,
                        name = r.Name,
                        city = r.City,
                        municipality = r.Municipality,
                        county = r.County,
                        status = r.Status,
                        source = r.Source,
                        huvudmanName = HuvudmanDisplay(r),
                        latitude = showCoords ? r.Latitude : null,
                        longitude = showCoords ? r.Longitude : null,
                        hasCoords = showCoords && r.Latitude.HasValue && r.Longitude.HasValue,
                        canManage,
                        clubCount = rl.Select(l => l.ClubId).Distinct().Count(),
                        mine = rl.Any(l => myClubs.Contains(l.ClubId))
                    };
                }).ToList();

                return Json(new { success = true, isSiteAdmin, canCreate, hasMine = items.Any(i => i.mine), ranges = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error listing shooting ranges");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Full detail for one range: core, sections, linked clubs (+ their allocations), stewards.</summary>
        [HttpGet]
        public async Task<IActionResult> GetRange(int id)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var range = await _rangeService.GetByIdAsync(id);
                if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });

                bool isSiteAdmin = await _rangeService.IsSiteAdminAsync();
                bool canManage = isSiteAdmin || await _rangeService.CanManageRangeAsync(id, memberId);
                // An unclaimed range can have its name + data edited by any club/regional admin even
                // before it's claimed (claiming assigns a steward; editing basic data doesn't need one).
                bool isClubOrRegionalAdmin = isSiteAdmin || (await _authService.GetManagedClubIds()).Count > 0;
                bool canEdit = canManage || (range.Status == RangeConstants.StatusUnclaimedSeed && isClubOrRegionalAdmin);

                var sections = await _rangeService.GetSectionsAsync(id);
                var links = await _rangeService.GetLinksAsync(id);
                var allocations = await _rangeService.GetAllocationsForRangeAsync(id);
                var stewards = await _rangeService.GetStewardsAsync(id);

                // Advisory: the permitted shooting window (union across permits), so the UI can flag
                // club allocations that fall outside it. Manager-only (private tier).
                var allowedWindows = new List<object>();
                if (canManage)
                {
                    foreach (var p in await _rangeService.GetPermitsAsync(id))
                        allowedWindows.AddRange(ParseWindows(p.AllowedWindows));
                }

                var clubs = links.Select(l => new
                {
                    linkId = l.Id,
                    clubId = l.ClubId,
                    clubName = _clubService.GetClubNameById(l.ClubId) ?? $"Klubb {l.ClubId}",
                    relationType = l.RelationType,
                    allocations = allocations
                        .Where(a => a.ClubRangeLinkId == l.Id)
                        .Select(a => new
                        {
                            id = a.Id,
                            rangeSectionId = a.RangeSectionId,
                            dayOfWeek = a.DayOfWeek,
                            startTime = a.StartTime.ToString(@"hh\:mm"),
                            endTime = a.EndTime.ToString(@"hh\:mm"),
                            // Tiden gäller bara mellan dessa datum ("yyyy-MM-dd"); null = hela året.
                            validFrom = a.ValidFrom?.ToString("yyyy-MM-dd"),
                            validTo = a.ValidTo?.ToString("yyyy-MM-dd"),
                            note = a.Note
                        }).ToList()
                }).ToList();

                bool sensitiveHidden = range.LocationSensitivity == RangeConstants.SensRestricted && !canManage;

                // Vem tittar? Banans sida skriver rollen i vänsterkortet och visar de egna klubbarnas
                // tider först (2026-10-11).
                bool isSteward = await _rangeService.IsStewardAsync(id, memberId.Value);
                var myClubIds = _memberClubs.GetAllClubIds(_memberService.GetById(memberId.Value));
                var myLinked = links.Where(l => myClubIds.Contains(l.ClubId)).Select(l => l.ClubId).Distinct().ToList();

                return Json(new
                {
                    success = true,
                    canManage,
                    canEdit,
                    canDelete = isSiteAdmin, // only site admins may delete a range
                    isSiteAdmin,
                    isSteward,
                    canClaim = range.Status == RangeConstants.StatusUnclaimedSeed && isClubOrRegionalAdmin,
                    myClubIds = myLinked,
                    range = new
                    {
                        id = range.Id,
                        name = range.Name,
                        latitude = sensitiveHidden ? null : range.Latitude,
                        longitude = sensitiveHidden ? null : range.Longitude,
                        locationSensitivity = range.LocationSensitivity,
                        address = range.Address,
                        postcode = range.Postcode,
                        city = range.City,
                        municipality = range.Municipality,
                        county = range.County,
                        huvudmanType = range.HuvudmanType,
                        huvudmanClubId = range.HuvudmanClubId,
                        huvudmanName = range.HuvudmanName,
                        huvudmanClubName = range.HuvudmanClubId is > 0 ? _clubService.GetClubNameById(range.HuvudmanClubId.Value) : null,
                        skjutbanechefName = range.SkjutbanechefName,
                        skjutbanechefContact = range.SkjutbanechefContact,
                        description = range.Description,
                        defaultShotCount = range.DefaultShotCount,
                        status = range.Status,
                        source = range.Source,
                        osmRef = range.OsmRef
                    },
                    sections = sections.Select(s =>
                    {
                        // Vallens plats följer skjutbanans sekretess (Restricted + inte förvaltare = inget läge).
                        var pos = RangeSectionRules.VisiblePosition(s, range.LocationSensitivity, canManage);
                        return new
                        {
                            id = s.Id,
                            label = s.Label,
                            banaType = s.BanaType,
                            distanceMeters = s.DistanceMeters,
                            directionDegrees = s.DirectionDegrees,
                            firingPoints = s.FiringPoints,
                            kulfangSpec = s.KulfangSpec,
                            allowedWeaponsCalibers = s.AllowedWeaponsCalibers,
                            notes = s.Notes,
                            latitude = pos.Latitude,
                            longitude = pos.Longitude
                        };
                    }).ToList(),
                    clubs,
                    stewards = stewards.Select(s => new
                    {
                        memberId = s.MemberId,
                        memberName = ResolveMemberName(s.MemberId)
                    }).ToList(),
                    allowedWindows
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading shooting range {Id}", id);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Coordinates for a set of range ids (comma-separated) — for the /competitions map
        /// view. Members-only; Restricted ranges' coords hidden from non-managers. Batched (one query).</summary>
        [HttpGet]
        public async Task<IActionResult> GetRangeLocations(string? ids)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var idList = (ids ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => int.TryParse(s, out var n) ? n : 0)
                    .Where(n => n > 0).Distinct().ToList();
                if (idList.Count == 0) return Json(new { success = true, ranges = new List<object>() });

                bool isSiteAdmin = await _rangeService.IsSiteAdminAsync();
                var stewarded = await _rangeService.GetStewardedRangeIdsAsync(memberId.Value);
                var ranges = await _rangeService.GetByIdsAsync(idList);

                var items = ranges
                    .Where(r => r.Latitude.HasValue && r.Longitude.HasValue)
                    .Where(r => r.LocationSensitivity != RangeConstants.SensRestricted || isSiteAdmin || stewarded.Contains(r.Id))
                    .Select(r => new { id = r.Id, name = r.Name, latitude = r.Latitude, longitude = r.Longitude })
                    .ToList();
                return Json(new { success = true, ranges = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading range locations");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Clubs the current user may administer — for the claim / link-club pickers.</summary>
        [HttpGet]
        public async Task<IActionResult> GetMyAdminClubs()
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var clubIds = await _authService.GetManagedClubIds();
                var clubs = clubIds
                    .Select(cid => new { clubId = cid, clubName = _clubService.GetClubNameById(cid) ?? $"Klubb {cid}" })
                    .OrderBy(c => c.clubName)
                    .ToList();
                return Json(new { success = true, clubs });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error listing managed clubs");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Member search (any logged-in user) for the steward picker. Up to 20 matches.</summary>
        [HttpGet]
        public async Task<IActionResult> SearchMembers(string query)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
                    return Json(new { success = true, members = new List<object>() });

                // Sökningen i SQL (skalplanen B) — förut byggdes hela registret för att svara med 20 rader.
                var members = _directory.Search(query, 20)
                    .Select(m => new { memberId = m.MemberId, memberName = ResolveMemberName(m.MemberId) })
                    .ToList();
                return Json(new { success = true, members });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching members");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Range create / update / delete ──────────────────────────────────

        /// <summary>Create (id == 0) or update a range. Create: any club admin or site admin (and the
        /// creator becomes a steward). Update: steward or site admin.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveRange([FromBody] SaveRangeRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                bool isSiteAdmin = await _rangeService.IsSiteAdminAsync();
                if (string.IsNullOrWhiteSpace(req.Name))
                    return Json(new { success = false, message = "Namn krävs." });

                if (req.Id > 0)
                {
                    var range = await _rangeService.GetByIdAsync(req.Id);
                    if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });
                    // Stewards + site admins may always edit. Unclaimed ranges may additionally be edited
                    // by any club/regional admin so name + data can be filled in before the range is claimed.
                    bool isUnclaimed = range.Status == RangeConstants.StatusUnclaimedSeed;
                    bool isClubOrRegionalAdmin = (await _authService.GetManagedClubIds()).Count > 0;
                    bool canEdit = isSiteAdmin
                        || await _rangeService.IsStewardAsync(req.Id, memberId.Value)
                        || (isUnclaimed && isClubOrRegionalAdmin);
                    if (!canEdit)
                        return Json(new { success = false, message = "Endast förvaltare eller administratör kan ändra skjutbanan." });

                    ApplyFields(range, req);
                    await _rangeService.UpdateAsync(range);
                    return Json(new { success = true, id = range.Id });
                }
                else
                {
                    // Create — must be a club admin somewhere (or site admin). The creator becomes a steward.
                    var managed = await _authService.GetManagedClubIds();
                    if (!isSiteAdmin && managed.Count == 0)
                        return Json(new { success = false, message = "Endast klubb- eller webbadministratörer kan skapa skjutbanor." });

                    var range = new ShootingRange
                    {
                        Status = RangeConstants.StatusActive,
                        Source = RangeConstants.SourceManual,
                        CreatedByMemberId = memberId
                    };
                    ApplyFields(range, req);
                    var newId = await _rangeService.CreateAsync(range);
                    await _rangeService.AddStewardAsync(newId, memberId.Value, memberId);
                    return Json(new { success = true, id = newId });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving shooting range");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteRange(int id)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.IsSiteAdminAsync())
                    return Json(new { success = false, message = "Endast administratör kan ta bort skjutbanan." });

                await _rangeService.DeleteAsync(id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting shooting range {Id}", id);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Claim an unclaimed range for a club the caller administers.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClaimRange([FromBody] ClaimRangeRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                bool isSiteAdmin = await _rangeService.IsSiteAdminAsync();
                if (!isSiteAdmin && !await _authService.IsClubAdminForClub(req.ClubId))
                    return Json(new { success = false, message = "Du är inte administratör för den valda klubben." });

                await _rangeService.ClaimAsync(req.RangeId, req.ClubId, memberId.Value, isSiteAdmin);
                return Json(new { success = true });
            }
            catch (InvalidOperationException ex)
            {
                // Förutsebara nekanden ("har redan en förvaltare") visas som de är.
                return Json(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error claiming shooting range");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Sections ──────────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSection([FromBody] SaveSectionRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                if (string.IsNullOrWhiteSpace(req.Label))
                    return Json(new { success = false, message = "Etikett krävs." });
                if (!RangeSectionRules.IsValidPosition(req.Latitude, req.Longitude))
                    return Json(new { success = false, message = "Platsen på kartan är ogiltig. Peka ut vallen igen." });

                if (req.Id > 0)
                {
                    var sections = await _rangeService.GetSectionsAsync(req.RangeId);
                    var section = sections.FirstOrDefault(s => s.Id == req.Id);
                    if (section == null) return Json(new { success = false, message = "Sektionen hittades inte." });
                    ApplySectionFields(section, req);
                    await _rangeService.UpdateSectionAsync(section);
                    return Json(new { success = true, id = section.Id });
                }
                else
                {
                    var section = new RangeSection { RangeId = req.RangeId };
                    ApplySectionFields(section, req);
                    var newId = await _rangeService.AddSectionAsync(section);
                    return Json(new { success = true, id = newId });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving range section");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSection([FromBody] DeleteSectionRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                // Vallen tas bara bort genom SIN bana (K1): behörigheten ovan gäller req.RangeId, så vallen måste höra dit.
                var result = await _rangeService.DeleteSectionAsync(req.RangeId, req.Id, req.Force);
                if (result.NotFound)
                    return Json(new { success = false, message = "Vallen hittades inte." });
                if (!result.Deleted)
                    return Json(new
                    {
                        success = false,
                        inUse = true,
                        usage = result.Usage.Describe(),
                        message = $"Vallen används av {result.Usage.Describe()}. De blir \"hela banan\" om vallen tas bort."
                    });

                // Tävlingarna skrivs genom tävlingslagringen (cache, ändringslogg): ta bort vallen ur deras lista.
                foreach (var competitionId in result.Usage.CompetitionIds)
                {
                    try
                    {
                        _competitions.Update(competitionId, null, c =>
                            c.RangeSectionIds = HpskSite.Models.RangeSectionIds.Format(
                                HpskSite.Models.RangeSectionIds.Parse(c.RangeSectionIds).Where(i => i != req.Id)));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Kunde inte ta bort vall {SectionId} ur tävling {CompetitionId}", req.Id, competitionId);
                    }
                }
                if (result.Usage.CompetitionIds.Count > 0)
                    AppCaches.RuntimeCache.Clear(RangeCalendarService.CompetitionIndexKey);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting range section");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Club links ──────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddClubLink([FromBody] AddClubLinkRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                var relation = string.IsNullOrWhiteSpace(req.RelationType) ? RangeConstants.RelationUser : req.RelationType!;
                var linkId = await _rangeService.AddLinkAsync(req.RangeId, req.ClubId, relation, memberId);
                return Json(new { success = true, linkId });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding club link");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveClubLink([FromBody] LinkIdRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var link = await _rangeService.GetLinkAsync(req.LinkId);
                if (link == null) return Json(new { success = false, message = "Kopplingen hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(link.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                await _rangeService.RemoveLinkAsync(req.LinkId);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing club link");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Allocations ───────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddAllocation([FromBody] AddAllocationRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var link = await _rangeService.GetLinkAsync(req.ClubRangeLinkId);
                if (link == null) return Json(new { success = false, message = "Klubbkopplingen hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(link.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                if (req.DayOfWeek < 1 || req.DayOfWeek > 7)
                    return Json(new { success = false, message = "Ogiltig veckodag." });
                // ClockTime, inte TimeSpan.TryParse — den läser "18" som arton DAGAR.
                if (ClockTime.ToTimeSpan(req.StartTime) is not TimeSpan start || ClockTime.ToTimeSpan(req.EndTime) is not TimeSpan end)
                    return Json(new { success = false, message = "Tiderna går inte att läsa. Skriv till exempel 18 eller 18:30." });
                if (end <= start)
                    return Json(new { success = false, message = "Sluttiden måste vara efter starttiden." });
                // Gäller från/till (valfria): tiden gäller bara mellan datumen, till exempel juni–augusti. Tomt = hela året.
                var (validFrom, validTo, validityError) = RangeAllocationValidity.Parse(req.ValidFrom, req.ValidTo);
                if (validityError != null) return Json(new { success = false, message = validityError });

                // A section-scoped slot must reference a section that belongs to this link's range.
                if (req.RangeSectionId.HasValue)
                {
                    var sections = await _rangeService.GetSectionsAsync(link.RangeId);
                    if (sections.All(s => s.Id != req.RangeSectionId.Value))
                        return Json(new { success = false, message = "Vald bana/vall tillhör inte skjutbanan." });
                }

                // Id > 0 = ändra en befintlig tid (banans sida, 2026-10-11). Tiden måste höra till SAMMA
                // klubbkoppling — en ändring flyttar aldrig en tid till en annan klubb.
                if (req.Id > 0)
                {
                    var existing = await _rangeService.GetAllocationAsync(req.Id);
                    if (existing == null || existing.ClubRangeLinkId != req.ClubRangeLinkId)
                        return Json(new { success = false, message = "Tiden hittades inte." });
                    existing.RangeSectionId = req.RangeSectionId;
                    existing.DayOfWeek = (byte)req.DayOfWeek;
                    existing.StartTime = start;
                    existing.EndTime = end;
                    existing.Note = req.Note;
                    existing.ValidFrom = validFrom;
                    existing.ValidTo = validTo;
                    await _rangeService.UpdateAllocationAsync(existing);
                    return Json(new { success = true, id = existing.Id });
                }

                var id = await _rangeService.AddAllocationAsync(new ClubRangeAllocation
                {
                    ClubRangeLinkId = req.ClubRangeLinkId,
                    RangeSectionId = req.RangeSectionId,
                    DayOfWeek = (byte)req.DayOfWeek,
                    StartTime = start,
                    EndTime = end,
                    Note = req.Note,
                    ValidFrom = validFrom,
                    ValidTo = validTo,
                    CreatedByMemberId = memberId
                });
                return Json(new { success = true, id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding allocation");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteAllocation([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var rangeId = await _rangeService.GetRangeIdForAllocationAsync(req.Id);
                if (rangeId == null) return Json(new { success = false, message = "Tiden hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(rangeId.Value, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                await _rangeService.DeleteAllocationAsync(req.Id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting allocation");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Stewards ──────────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddSteward([FromBody] StewardRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                await _rangeService.AddStewardAsync(req.RangeId, req.MemberId, memberId);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding steward");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveSteward([FromBody] StewardRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                // Don't allow removing the last steward (would orphan the range from non-admins).
                if (await _rangeService.CountStewardsAsync(req.RangeId) <= 1)
                    return Json(new { success = false, message = "Kan inte ta bort den sista förvaltaren. Lägg till en annan först." });

                await _rangeService.RemoveStewardAsync(req.RangeId, req.MemberId);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing steward");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── OSM seed import (site admin) ───────────────────────────────────────

        /// <summary>Imports an overpass-turbo GeoJSON FeatureCollection as UnclaimedSeed ranges. Site
        /// admin only. Accepts a multipart file upload (field "file") or a raw JSON body field "geoJson".</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportOsm([FromForm] IFormFile? file, [FromForm] string? geoJson)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.IsSiteAdminAsync())
                    return Json(new { success = false, message = "Endast webbadministratörer kan importera OSM-data." });

                string? json = geoJson;
                if (file != null && file.Length > 0)
                {
                    using var reader = new StreamReader(file.OpenReadStream());
                    json = await reader.ReadToEndAsync();
                }
                if (string.IsNullOrWhiteSpace(json))
                    return Json(new { success = false, message = "Ingen GeoJSON mottagen." });

                var (imported, skipped) = await _rangeService.ImportOsmAsync(json, memberId);
                return Json(new { success = true, imported, skipped });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error importing OSM ranges");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Competition ↔ range linking (Phase 1) ─────────────────────────────

        /// <summary>Typeahead search for the competition range-picker (any logged-in member). Prefers
        /// claimed/active ranges. Up to 20 matches.</summary>
        [HttpGet]
        public async Task<IActionResult> GetRangePicker(string? query)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var ranges = await _rangeService.ListAsync();
                var q = (query ?? "").Trim();
                if (q.Length >= 2)
                    ranges = ranges.Where(r =>
                        (r.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (r.City ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (r.Municipality ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

                var items = ranges
                    .OrderByDescending(r => r.Status == RangeConstants.StatusActive)
                    .ThenBy(r => r.Name)
                    .Take(20)
                    .Select(r => new
                    {
                        id = r.Id,
                        name = r.Name,
                        city = r.City,
                        municipality = r.Municipality,
                        status = r.Status
                    }).ToList();
                return Json(new { success = true, ranges = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in range picker search");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>The range linked to a competition (for the admin card + the public "var det hålls"
        /// block). Members-only. Returns hasRange=false when none is set.</summary>
        [HttpGet]
        public async Task<IActionResult> GetRangeForCompetition(int competitionId)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                var comp = _competitions.GetSaved(competitionId); // C3-planen §5d: lagringen, inte noden
                if (comp == null) return Json(new { success = false, message = "Tävlingen hittades inte." });

                int rangeId = comp.RangeId;
                if (rangeId <= 0) return Json(new { success = true, hasRange = false });

                var range = await _rangeService.GetByIdAsync(rangeId);
                if (range == null) return Json(new { success = true, hasRange = false });

                bool canManage = await _rangeService.CanManageRangeAsync(rangeId, memberId);
                bool showCoords = range.LocationSensitivity != RangeConstants.SensRestricted || canManage;
                var sections = await _rangeService.GetSectionsAsync(rangeId);

                return Json(new
                {
                    success = true,
                    hasRange = true,
                    // Valda banor/vallar på skjutbanan (Competition.RangeSectionIds); tom = hela skjutbanan.
                    sectionIds = HpskSite.Models.RangeSectionIds.Parse(comp.RangeSectionIds),
                    // Tiden tävlingen upptar banan ("HH:mm"); båda null = hela dagen.
                    startTime = HpskSite.Models.CompetitionRangeTimes.Window(comp.RangeStartTime, comp.RangeEndTime).Start,
                    endTime = HpskSite.Models.CompetitionRangeTimes.Window(comp.RangeStartTime, comp.RangeEndTime).End,
                    // Skjutbanans vallar med plats (efter sekretessen) — tävlingssidans karta ritar de valda som framhävda prickar.
                    sections = sections.Select(s => RangeSectionRules.View(s, range, canManage)),
                    range = new
                    {
                        id = range.Id,
                        name = range.Name,
                        address = range.Address,
                        postcode = range.Postcode,
                        city = range.City,
                        municipality = range.Municipality,
                        latitude = showCoords ? range.Latitude : null,
                        longitude = showCoords ? range.Longitude : null
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading competition range {CompetitionId}", competitionId);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Set (rangeId &gt; 0) or clear (rangeId == 0) a competition's linked range. Auth:
        /// site admin / competition manager / club admin for the hosting club.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetCompetitionRange([FromBody] SetCompetitionRangeRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                if (_competitions.GetSaved(req.CompetitionId) == null)
                    return Json(new { success = false, message = "Tävlingen hittades inte." });

                // Redigeringsregeln (C3-planen S2) — förut en handskriven kontroll som bara läste clubId och
                // därmed låste ute kretsen från en kretsvärdad tävling.
                if (!await _authService.CanEditCompetitionAsync(req.CompetitionId, AdminAuthorizationService.CompetitionRead.Saved))
                    return Json(new { success = false, message = "Behörighet saknas." });

                // Genom tävlingslagringen (C3-planen S5); en saknad doktypsegenskap kastar där.
                HpskSite.Services.Competitions.CompetitionUpdateResult<HpskSite.Models.Competitions.CompetitionInfo> saved;
                // Byter tävlingen skjutbana gäller de gamla vallarna inte längre — annars blir de tyst "hela banan" (Expertgruppen 2026-12-14).
                try { saved = _competitions.Update(req.CompetitionId, null, c =>
                    {
                        var newRangeId = req.RangeId > 0 ? req.RangeId : 0;
                        if (c.RangeId != newRangeId) c.RangeSectionIds = null;
                        // Utan skjutbana finns ingen tid att hålla fast vid.
                        if (newRangeId == 0) { c.RangeStartTime = null; c.RangeEndTime = null; }
                        c.RangeId = newRangeId;
                    }); }
                catch (InvalidOperationException)
                {
                    return Json(new { success = false, message = "Egenskapen 'rangeId' saknas på tävlingsdoctypen. Lägg till den i backoffice." });
                }
                if (saved.PublishProblem != null)
                    return Json(new { success = false, message = saved.PublishProblem });
                // Banans kalender läser tävlingarna ur ett index som annars lever två minuter.
                AppCaches.RuntimeCache.Clear(RangeCalendarService.CompetitionIndexKey);

                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting competition range");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>A club's linked ranges + that club's time slots at each — for the club page
        /// "Våra skjutbanor" section. Members-only.</summary>
        [HttpGet]
        public async Task<IActionResult> GetClubRanges(int clubId)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                // "Visa publikt": en utloggad får banorna bara när klubben publicerat panelen Banor för alla. Då visas aldrig en bana med begränsad plats.
                var publicView = memberId == null;
                if (publicView && !HttpContext.RequestServices.GetRequiredService<HpskSite.Services.SitePages.SitePaneGate>().IsPublic(HpskSite.Services.SitePages.SiteTemplates.Club, clubId, "ranges", "ranges"))
                    return Json(new { success = false, message = "Inloggning krävs." });

                bool isSiteAdmin = !publicView && await _rangeService.IsSiteAdminAsync();
                var stewarded = publicView ? new HashSet<int>() : await _rangeService.GetStewardedRangeIdsAsync(memberId!.Value);
                var ranges = (await _rangeService.GetRangesForClubAsync(clubId)).Where(r => !publicView || r.LocationSensitivity != RangeConstants.SensRestricted).ToList();

                // Batch: one query for the club's links + one for all their allocations (avoids an
                // allocation query per range).
                var links = await _rangeService.GetClubLinksAsync(clubId);
                var linkIdByRange = links.GroupBy(l => l.RangeId).ToDictionary(g => g.Key, g => g.First().Id);
                var allocsByLink = (await _rangeService.GetAllocationsByLinkIdsAsync(links.Select(l => l.Id)))
                    .GroupBy(a => a.ClubRangeLinkId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                // Vallarna ritas på bankortets karta (2026-12-14). Ett fåtal banor per klubb, så en läsning per bana.
                var sectionsByRange = new Dictionary<int, List<RangeSection>>();
                foreach (var r in ranges) sectionsByRange[r.Id] = await _rangeService.GetSectionsAsync(r.Id);

                var items = ranges.Select(r =>
                {
                    bool canManage = isSiteAdmin || stewarded.Contains(r.Id);
                    bool showCoords = r.LocationSensitivity != RangeConstants.SensRestricted || canManage;
                    var allocs = linkIdByRange.TryGetValue(r.Id, out var lid) && allocsByLink.TryGetValue(lid, out var la)
                        ? la : new List<ClubRangeAllocation>();
                    return new
                    {
                        id = r.Id,
                        name = r.Name,
                        address = r.Address,
                        postcode = r.Postcode,
                        city = r.City,
                        municipality = r.Municipality,
                        relationType = links.FirstOrDefault(l => l.RangeId == r.Id)?.RelationType,
                        latitude = showCoords ? r.Latitude : null,
                        longitude = showCoords ? r.Longitude : null,
                        // Vallens plats följer skjutbanans sekretess, som på banans egen sida.
                        sections = sectionsByRange[r.Id].Select(s =>
                        {
                            var pos = RangeSectionRules.VisiblePosition(s, r.LocationSensitivity, canManage);
                            return new { id = s.Id, label = s.Label, latitude = pos.Latitude, longitude = pos.Longitude };
                        }).ToList(),
                        allocations = allocs.Select(a => new
                        {
                            dayOfWeek = a.DayOfWeek,
                            startTime = a.StartTime.ToString(@"hh\:mm"),
                            endTime = a.EndTime.ToString(@"hh\:mm"),
                            validFrom = a.ValidFrom?.ToString("yyyy-MM-dd"),
                            validTo = a.ValidTo?.ToString("yyyy-MM-dd"),
                            note = a.Note
                        }).ToList()
                    };
                }).ToList();
                return Json(new { success = true, ranges = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading club ranges for {ClubId}", clubId);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Compliance dossier: permits + documents (Phase 2) ─────────────────

        /// <summary>Permits + documents for a range. Private tier — steward/site-admin only.</summary>
        [HttpGet]
        public async Task<IActionResult> GetDossier(int rangeId)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(rangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                var permits = await _rangeService.GetPermitsAsync(rangeId);
                var docs = await _rangeService.GetDocumentsAsync(rangeId);
                var range = await _rangeService.GetByIdAsync(rangeId);
                List<RangeInspection> inspections;
                try { inspections = await _rangeService.GetInspectionsAsync(rangeId); }
                catch (Exception ex) { _logger.LogWarning(ex, "Besiktningarna kunde inte läsas för bana {RangeId}", rangeId); inspections = new(); }
                var docTitle = docs.ToDictionary(d => d.Id, d => d.Title);
                return Json(new
                {
                    success = true,
                    inspectionIntervalYears = range?.InspectionIntervalYears,
                    inspections = inspections.Select(i => new
                    {
                        id = i.Id,
                        inspectedOn = i.InspectedOn.ToString("yyyy-MM-dd"),
                        nextDueOn = i.NextDueOn?.ToString("yyyy-MM-dd"),
                        documentId = i.DocumentId,
                        documentTitle = i.DocumentId.HasValue && docTitle.TryGetValue(i.DocumentId.Value, out var t) ? t : null,
                        notes = i.Notes
                    }).ToList(),
                    permits = permits.Select(p => new
                    {
                        id = p.Id,
                        permitType = p.PermitType,
                        issuingAuthority = p.IssuingAuthority,
                        referenceNumber = p.ReferenceNumber,
                        issuedDate = p.IssuedDate?.ToString("yyyy-MM-dd"),
                        expiryDate = p.ExpiryDate?.ToString("yyyy-MM-dd"),
                        maxShotsPerYear = p.MaxShotsPerYear,
                        allowedWindows = ParseWindows(p.AllowedWindows).ToList(),
                        conditions = p.Conditions,
                        status = p.Status
                    }).ToList(),
                    documents = docs.Select(d => new
                    {
                        id = d.Id,
                        docType = d.DocType,
                        title = d.Title,
                        issuedDate = d.IssuedDate?.ToString("yyyy-MM-dd"),
                        validUntil = d.ValidUntil?.ToString("yyyy-MM-dd"),
                        uploadedAt = d.UploadedAt.ToString("yyyy-MM-dd")
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dossier for range {RangeId}", rangeId);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>
        /// Rutan "Att göra" på banans översikt (2026-10-11): det banan väntar på, räknat på servern ur
        /// tillstånd, dokument, klubbarnas tider och årets skott. Förvaltare och sajtadmin — det är
        /// samma krets som får åtgärda det. Reglerna bor i <see cref="RangeTodoRules"/>.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRangeTodo(int rangeId)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(rangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                var range = await _rangeService.GetByIdAsync(rangeId);
                if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });

                var permits = await _rangeService.GetPermitsAsync(rangeId);
                var docs = await _rangeService.GetDocumentsAsync(rangeId);
                var links = await _rangeService.GetLinksAsync(rangeId);
                var allocs = await _rangeService.GetAllocationsForRangeAsync(rangeId);
                var sections = await _rangeService.GetSectionsAsync(rangeId);
                int shots = 0;
                try { shots = (await _rangeService.GetSessionsForYearAsync(rangeId, DateTime.Today.Year)).Sum(s => s.ShotCount); }
                catch (Exception ex) { _logger.LogWarning(ex, "Årets skott kunde inte läsas för bana {RangeId}", rangeId); }

                List<RangeInspection> inspections;
                try { inspections = await _rangeService.GetInspectionsAsync(rangeId); }
                catch (Exception ex) { _logger.LogWarning(ex, "Besiktningarna kunde inte läsas för bana {RangeId}", rangeId); inspections = new(); }
                var latest = RangeInspectionRules.Latest(inspections);
                // Ett protokoll som hör till en registrerad besiktning varnas genom besiktningen, inte en gång till.
                var linkedDocIds = inspections.Where(x => x.DocumentId.HasValue).Select(x => x.DocumentId!.Value).ToHashSet();

                var windows = permits.SelectMany(p => ParseWindowRecords(p.AllowedWindows)).ToList();
                var input = new RangeTodoInput
                {
                    Today = DateTime.Today,
                    Permits = permits.Select(p => new RangeTodoDated(PermitLabel(p.PermitType), p.ExpiryDate, p.MaxShotsPerYear)).ToList(),
                    Documents = docs.Where(d => !linkedDocIds.Contains(d.Id))
                        .Select(d => new RangeTodoDatedDoc(string.IsNullOrWhiteSpace(d.Title) ? DocLabel(d.DocType) : d.Title, d.ValidUntil)).ToList(),
                    InspectionIntervalYears = range.InspectionIntervalYears,
                    HasInspection = latest != null,
                    NextInspectionDue = latest?.NextDueOn,
                    Clubs = links.GroupBy(l => l.ClubId).Select(g => new RangeTodoClub(
                        _clubService.GetClubNameById(g.Key) ?? $"Klubb {g.Key}",
                        allocs.Count(a => g.Any(l => l.Id == a.ClubRangeLinkId)))).ToList(),
                    AllocationsOutsideWindow = allocs.Count(a => RangeTodoRules.IsOutsideWindows(a.DayOfWeek, a.StartTime, a.EndTime, windows)),
                    ShotsThisYear = shots,
                    HasSkjutbanechef = !string.IsNullOrWhiteSpace(range.SkjutbanechefName),
                    HasPosition = range.Latitude.HasValue && range.Longitude.HasValue,
                    SectionCount = sections.Count,
                    SectionsWithoutPosition = sections.Count(x => !x.Latitude.HasValue || !x.Longitude.HasValue)
                };
                var items = RangeTodoRules.Build(input);
                return Json(new
                {
                    success = true,
                    items = items.Select(t => new { severity = t.Severity, text = t.Text, goTo = t.GoTo })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error building range todo {RangeId}", rangeId);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        private static IEnumerable<RangeTodoWindow> ParseWindowRecords(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) yield break;
            List<AllowedWindowDto>? list = null;
            try { list = System.Text.Json.JsonSerializer.Deserialize<List<AllowedWindowDto>>(json, _jsonCI); } catch { }
            if (list == null) yield break;
            foreach (var w in list)
                if (ClockTime.ToTimeSpan(w.Start) is TimeSpan s && ClockTime.ToTimeSpan(w.End) is TimeSpan e)
                    yield return new RangeTodoWindow(w.Day, s, e);
        }

        private static string PermitLabel(string? type) => RangeLabels.Permit(type);

        private static string DocLabel(string? type) => type switch
        {
            RangeConstants.DocPoliceTillstand => "Polistillståndet",
            RangeConstants.DocBesiktningsprotokoll => "Besiktningsprotokollet",
            RangeConstants.DocSkjutbaneinstruktion => "Skjutbaneinstruktionen",
            RangeConstants.DocInsurance => "Försäkringen",
            _ => "Dokumentet"
        };

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SavePermit([FromBody] SavePermitRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                // Skjuttiderna sparas som "HH:mm" — "17" och "1700" räcker att skriva (ClockTime).
                foreach (var w in req.AllowedWindows ?? new List<AllowedWindowDto>())
                {
                    if (!ClockTime.TryNormalize(w.Start, out var ws) || !ClockTime.TryNormalize(w.End, out var we) || ws == null || we == null)
                        return Json(new { success = false, message = "En skjuttid går inte att läsa. Skriv till exempel 17 eller 17:30." });
                    if (string.CompareOrdinal(we, ws) <= 0)
                        return Json(new { success = false, message = $"Skjuttiden {ws}–{we} slutar inte efter att den börjar." });
                    w.Start = ws; w.End = we;
                }
                string? windowsJson = (req.AllowedWindows != null && req.AllowedWindows.Count > 0)
                    ? System.Text.Json.JsonSerializer.Serialize(req.AllowedWindows)
                    : null;

                if (req.Id > 0)
                {
                    var p = await _rangeService.GetPermitAsync(req.Id);
                    if (p == null || p.RangeId != req.RangeId) return Json(new { success = false, message = "Tillståndet hittades inte." });
                    ApplyPermit(p, req, windowsJson);
                    await _rangeService.UpdatePermitAsync(p);
                    return Json(new { success = true, id = p.Id });
                }
                else
                {
                    var p = new RangePermit { RangeId = req.RangeId };
                    ApplyPermit(p, req, windowsJson);
                    var id = await _rangeService.AddPermitAsync(p);
                    return Json(new { success = true, id });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving permit");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Besiktning (2026-10-21) — förvaltare och sajtadmin, samma grind som tillstånden ──

        /// <summary>Registrera en besiktning. Ingen fil krävs; ett protokoll som redan laddats upp kan kopplas.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveInspection([FromBody] SaveInspectionRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                var inspected = ParseDate(req.InspectedOn);
                if (inspected == null) return Json(new { success = false, message = "Ange vilken dag banan besiktades." });
                var next = ParseDate(req.NextDueOn);
                if (!string.IsNullOrWhiteSpace(req.NextDueOn) && next == null)
                    return Json(new { success = false, message = "Datumet för nästa besiktning går inte att läsa." });
                var error = RangeInspectionRules.Validate(inspected.Value, next, DateTime.Today);
                if (error != null) return Json(new { success = false, message = error });
                if (req.DocumentId is > 0)
                {
                    var doc = await _rangeService.GetDocumentAsync(req.DocumentId.Value);
                    if (doc == null || doc.RangeId != req.RangeId)
                        return Json(new { success = false, message = "Protokollet hör inte till den här banan." });
                }
                var id = await _rangeService.AddInspectionAsync(new RangeInspection
                {
                    RangeId = req.RangeId, InspectedOn = inspected.Value, NextDueOn = next,
                    DocumentId = req.DocumentId is > 0 ? req.DocumentId : null,
                    Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
                    CreatedBy = memberId
                });
                return Json(new { success = true, id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving inspection for range {RangeId}", req.RangeId);
                return Json(new { success = false, message = "Besiktningen kunde inte sparas." });
            }
        }

        /// <summary>Ta bort en felregistrerad besiktning (göms, raderas inte).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteInspection([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var x = await _rangeService.GetInspectionAsync(req.Id);
                if (x == null) return Json(new { success = false, message = "Besiktningen hittades inte." });
                // Behörigheten prövas mot BESIKTNINGENS bana, aldrig ett id klienten skickar.
                if (!await _rangeService.CanManageRangeAsync(x.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                await _rangeService.HideInspectionAsync(req.Id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting inspection {Id}", req.Id);
                return Json(new { success = false, message = "Besiktningen kunde inte tas bort." });
            }
        }

        /// <summary>Banans besiktningsintervall i hela år; tomt = inget intervall.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveInspectionInterval([FromBody] InspectionIntervalRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                if (req.IntervalYears.HasValue && (req.IntervalYears < 1 || req.IntervalYears > RangeInspectionRules.MaxIntervalYears))
                    return Json(new { success = false, message = $"Intervallet måste vara mellan 1 och {RangeInspectionRules.MaxIntervalYears} år." });
                await _rangeService.SetInspectionIntervalAsync(req.RangeId, req.IntervalYears);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving inspection interval for range {RangeId}", req.RangeId);
                return Json(new { success = false, message = "Intervallet kunde inte sparas." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePermit([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var p = await _rangeService.GetPermitAsync(req.Id);
                if (p == null) return Json(new { success = false, message = "Tillståndet hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(p.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                await _rangeService.DeletePermitAsync(req.Id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting permit");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadDocument([FromForm] IFormFile? file, [FromForm] int rangeId,
            [FromForm] string? docType, [FromForm] string? title, [FromForm] string? issuedDate, [FromForm] string? validUntil)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(rangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                if (file == null || file.Length == 0) return Json(new { success = false, message = "Ingen fil mottagen." });

                var (ok, err) = _docStorage.Validate(file.FileName, file.Length);
                if (!ok) return Json(new { success = false, message = err });

                string stored;
                using (var s = file.OpenReadStream()) stored = await _docStorage.SaveAsync(s, file.FileName);

                var docId = await _rangeService.AddDocumentAsync(new RangeDocument
                {
                    RangeId = rangeId,
                    DocType = string.IsNullOrWhiteSpace(docType) ? RangeConstants.DocOther : docType!,
                    Title = string.IsNullOrWhiteSpace(title) ? file.FileName : title!.Trim(),
                    FileRef = stored,
                    IssuedDate = ParseDate(issuedDate),
                    ValidUntil = ParseDate(validUntil),
                    UploadedByMemberId = memberId
                });
                return Json(new { success = true, id = docId });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading range document");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>Streams a stored document inline. Steward/site-admin only.</summary>
        [HttpGet]
        public async Task<IActionResult> GetDocument(int id)
        {
            var memberId = await _rangeService.GetCurrentMemberIdAsync();
            if (memberId == null) return Forbid();
            var doc = await _rangeService.GetDocumentAsync(id);
            if (doc == null) return NotFound();
            if (!await _rangeService.CanManageRangeAsync(doc.RangeId, memberId)) return Forbid();
            var stream = await _docStorage.OpenReadAsync(doc.FileRef);
            if (stream == null) return NotFound();
            return File(stream, RangeDocumentStorage.ContentTypeFor(doc.FileRef), enableRangeProcessing: true);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteDocument([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var doc = await _rangeService.GetDocumentAsync(req.Id);
                if (doc == null) return Json(new { success = false, message = "Dokumentet hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(doc.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                await _docStorage.DeleteAsync(doc.FileRef);
                await _rangeService.DeleteDocumentAsync(req.Id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting range document");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Activity report + manual entry (Phase 3) — manager-only ───────────

        [HttpGet]
        public async Task<IActionResult> GetActivityReport(int rangeId, int? year)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(rangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                int yr = year ?? DateTime.Now.Year;
                var years = await _rangeService.GetActivityYearsAsync(rangeId);
                if (!years.Contains(DateTime.Now.Year)) years.Insert(0, DateTime.Now.Year);
                if (!years.Contains(yr)) years.Add(yr);

                var sessions = await _rangeService.GetSessionsForYearAsync(rangeId, yr);
                int total = sessions.Sum(s => s.ShotCount);
                var bySource = sessions
                    .GroupBy(s => s.ShotCountSource)
                    .ToDictionary(g => g.Key, g => g.Sum(s => s.ShotCount));
                int days = sessions.Select(s => s.Date.Date).Distinct().Count();
                var byHour = new int[24];
                foreach (var s in sessions.Where(s => s.StartTime.HasValue))
                    byHour[s.StartTime!.Value.Hours] += s.ShotCount;

                int? cap = await _rangeService.GetMaxShotsPerYearAsync(rangeId);

                return Json(new
                {
                    success = true,
                    year = yr,
                    years = years.OrderByDescending(y => y).ToList(),
                    cap,
                    total,
                    bySource,
                    days,
                    byHour,
                    sessions = sessions.Select(s => new
                    {
                        id = s.Id,
                        date = s.Date.ToString("yyyy-MM-dd"),
                        startTime = s.StartTime?.ToString(@"hh\:mm"),
                        endTime = s.EndTime?.ToString(@"hh\:mm"),
                        shotCount = s.ShotCount,
                        shooterCount = s.ShooterCount,
                        source = s.ShotCountSource,
                        note = s.Note
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error building activity report for range {RangeId}", rangeId);
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddManualActivity([FromBody] AddActivityRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (!await _rangeService.CanManageRangeAsync(req.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });

                var date = ParseDate(req.Date);
                if (date == null) return Json(new { success = false, message = "Ogiltigt datum." });
                if (req.ShotCount < 0) return Json(new { success = false, message = "Antal skott kan inte vara negativt." });

                var id = await _rangeService.AddSessionAsync(new RangeActivitySession
                {
                    RangeId = req.RangeId,
                    Date = date.Value,
                    StartTime = ParseTime(req.StartTime),
                    EndTime = ParseTime(req.EndTime),
                    ShotCount = req.ShotCount,
                    ShooterCount = req.ShooterCount <= 0 ? 1 : req.ShooterCount,
                    ShotCountSource = RangeConstants.ShotSourceManual,
                    ClubId = req.ClubId,
                    Note = Trim(req.Note),
                    EnteredByMemberId = memberId
                });
                return Json(new { success = true, id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding manual activity");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteActivity([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var s = await _rangeService.GetSessionAsync(req.Id);
                if (s == null) return Json(new { success = false, message = "Posten hittades inte." });
                if (!await _rangeService.CanManageRangeAsync(s.RangeId, memberId))
                    return Json(new { success = false, message = "Behörighet saknas." });
                await _rangeService.DeleteSessionAsync(req.Id);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting activity session");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>CSV of a year's activity (semicolon + UTF-8 BOM for Swedish Excel). Manager-only.</summary>
        [HttpGet]
        public async Task<IActionResult> ExportActivity(int rangeId, int year)
        {
            var memberId = await _rangeService.GetCurrentMemberIdAsync();
            if (memberId == null) return Forbid();
            if (!await _rangeService.CanManageRangeAsync(rangeId, memberId)) return Forbid();

            var sessions = await _rangeService.GetSessionsForYearAsync(rangeId, year);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Datum;Starttid;Sluttid;Antal skott;Antal skyttar;Källa;Notering");
            foreach (var s in sessions.OrderBy(s => s.Date))
            {
                string note = (s.Note ?? "").Replace(";", ",").Replace("\r", " ").Replace("\n", " ");
                sb.AppendLine($"{s.Date:yyyy-MM-dd};{s.StartTime?.ToString(@"hh\:mm")};{s.EndTime?.ToString(@"hh\:mm")};{s.ShotCount};{s.ShooterCount};{s.ShotCountSource};{note}");
            }
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv", $"skjutbana-aktivitet-{rangeId}-{year}.csv");
        }

        // ── QR check-in / check-out (Phase 3) — any logged-in member ───────────

        [HttpGet]
        public async Task<IActionResult> CheckInStatus(int rangeId)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, needLogin = true, message = "Inloggning krävs." });
                var range = await _rangeService.GetByIdAsync(rangeId);
                if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });
                var open = await _rangeService.GetOpenSessionAsync(rangeId, memberId.Value);
                return Json(new
                {
                    success = true,
                    rangeName = range.Name,
                    checkedIn = open != null,
                    sessionId = open?.Id,
                    since = open?.StartTime?.ToString(@"hh\:mm"),
                    // Den som skannar igen ska se vad incheckningen gav närvaro på — och kunna välja
                    // när flera aktiviteter pågår samtidigt.
                    activities = open == null ? null : (await OngoingActivitiesAsync(rangeId, memberId.Value))
                        .Select(a => new { id = a.Id, occasionKind = a.OccasionKind, name = a.Name, owner = a.Owner, start = a.Start, end = a.End, present = a.Present })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in check-in status");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckIn([FromBody] IdOnlyRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var range = await _rangeService.GetByIdAsync(req.Id);
                if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });

                var open = await _rangeService.GetOpenSessionAsync(req.Id, memberId.Value);
                if (open != null) return Json(new { success = true, sessionId = open.Id, already = true });

                var now = DateTime.Now;
                var id = await _rangeService.AddSessionAsync(new RangeActivitySession
                {
                    RangeId = req.Id,
                    MemberId = memberId,
                    ClubId = ResolvePrimaryClubId(memberId.Value),
                    Date = now.Date,
                    StartTime = new TimeSpan(now.Hour, now.Minute, 0),
                    ShotCountSource = RangeConstants.ShotSourceQr,
                    ShooterCount = 1,
                    EnteredByMemberId = memberId
                });

                // Närvaro på aktiviteten som pågår på banan. EN aktivitet medlemmen får delta i →
                // registreras direkt: "Checka in" är redan ett aktivt tryck, inte en kamera som
                // råkade öppna sidan. Flera → medlemmen väljer på sidan; vi gissar aldrig.
                string? attended = null;
                try
                {
                    var ongoing = await OngoingActivitiesAsync(req.Id, memberId.Value);
                    if (ongoing.Count == 1 && !ongoing[0].Present)
                    {
                        var a = ongoing[0];
                        var (ok, _) = await _participation.SetAttendanceAsync(
                            a.Id, memberId.Value, ClubEvents.AttendancePresent, null, memberId.Value, null, a.OccasionKind);
                        if (ok) attended = a.Name;
                    }
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Närvaro från incheckning på bana {RangeId} misslyckades", req.Id); }

                return Json(new { success = true, sessionId = id, attended });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking in");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckOut([FromBody] CheckOutRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                var s = await _rangeService.GetSessionAsync(req.SessionId);
                if (s == null) return Json(new { success = false, message = "Passet hittades inte." });
                if (s.MemberId != memberId) return Json(new { success = false, message = "Det här passet tillhör någon annan." });

                var now = DateTime.Now;
                s.EndTime = new TimeSpan(now.Hour, now.Minute, 0);
                s.ShotCount = req.ShotCount < 0 ? 0 : req.ShotCount;
                await _rangeService.UpdateSessionAsync(s);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking out");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>En aktivitet på banan som en incheckning kan ge närvaro på.</summary>
        public record RangeOngoingActivity(int Id, string OccasionKind, string Name, string Owner, string? Start, string? End, bool Present);

        /// <summary>
        /// Träningar och händelser som pågår på banan NU och som medlemmen får delta i
        /// (<see cref="RangeCalendarRules.OngoingForCheckIn"/> + aktivitetens egen behörighet). En annan
        /// klubbs träning på samma bana syns alltså inte — den har inget med medlemmen att göra.
        /// </summary>
        private async Task<List<RangeOngoingActivity>> OngoingActivitiesAsync(int rangeId, int memberId)
        {
            var result = new List<RangeOngoingActivity>();
            var now = DateTime.Now;
            var member = _memberService.GetById(memberId);
            foreach (var i in RangeCalendarRules.OngoingForCheckIn(_calendar.Build(rangeId, now, now, await HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Events.EventViewerFactory>().CurrentAsync()), now))
            {
                var kind = i.Kind == RangeCalendarKind.Training ? ClubEvents.OccasionTraining : ClubEvents.OccasionEvent;
                var ctx = _participation.GetContext(i.SourceId, kind);
                if (ctx == null || !_participation.IsEligible(ctx, member)) continue;
                var row = await _participation.GetParticipantAsync(ctx.EventId, memberId, ctx.OccasionKind);
                result.Add(new RangeOngoingActivity(ctx.EventId, ctx.OccasionKind, i.Title, i.OwnerName, i.Start, i.End,
                    row?.AttendanceStatus == ClubEvents.AttendancePresent));
            }
            return result;
        }

        /// <summary>
        /// Medlemmen väljer vilken av flera pågående aktiviteter incheckningen gäller.
        /// ⚠️ Kräver en incheckning på SAMMA bana i dag — banans QR är beviset, inte knappen. Utan det
        /// hade vem som helst kunnat pricka av sig själv på en träning hen inte var på.
        /// POST /umbraco/surface/ShootingRange/RangeAttendance { rangeId, id, kind }
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RangeAttendance([FromBody] RangeAttendanceRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });
                if (await _rangeService.GetOpenSessionAsync(req.RangeId, memberId.Value) == null)
                    return Json(new { success = false, message = "Checka in på banan först." });

                var a = (await OngoingActivitiesAsync(req.RangeId, memberId.Value))
                    .FirstOrDefault(x => x.Id == req.Id && x.OccasionKind == ClubEvents.NormaliseOccasionKind(req.Kind));
                if (a == null) return Json(new { success = false, message = "Aktiviteten pågår inte på banan just nu." });
                if (a.Present) return Json(new { success = true, attended = a.Name });

                var (ok, msg) = await _participation.SetAttendanceAsync(
                    a.Id, memberId.Value, ClubEvents.AttendancePresent, null, memberId.Value, null, a.OccasionKind);
                return Json(new { success = ok, attended = ok ? a.Name : null, message = ok ? null : msg });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error registering range attendance");
                return Json(new { success = false, message = "Närvaron kunde inte registreras." });
            }
        }

        public class RangeAttendanceRequest { public int RangeId { get; set; } public int Id { get; set; } public string? Kind { get; set; } }

        /// <summary>
        /// End-of-day auto-checkout for forgotten check-ins. Called opportunistically on page
        /// load (range hub + check-in page), mirroring TrainingMatch.AutoCloseStaleMatches.
        /// Closes any session still open from a previous day with the range's DefaultShotCount.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> AutoCloseStaleCheckIns()
        {
            try
            {
                var closedCount = await _rangeService.AutoCloseStaleCheckInsAsync();
                return Json(new { success = true, closedCount });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error auto-closing stale check-ins");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        /// <summary>
        /// Saves just the per-range DefaultShotCount (the Aktivitet tab setting). Manager-gated.
        /// Kept separate from SaveRange so the Aktivitet tab doesn't need the full range form.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetRangeDefaultShotCount([FromBody] SetDefaultShotCountRequest req)
        {
            try
            {
                var memberId = await _rangeService.GetCurrentMemberIdAsync();
                if (memberId == null) return Json(new { success = false, message = "Inloggning krävs." });

                bool canManage = await _rangeService.IsSiteAdminAsync()
                    || await _rangeService.CanManageRangeAsync(req.RangeId, memberId);
                if (!canManage) return Json(new { success = false, message = "Behörighet saknas." });

                var range = await _rangeService.GetByIdAsync(req.RangeId);
                if (range == null) return Json(new { success = false, message = "Skjutbanan hittades inte." });

                range.DefaultShotCount = NormalizeDefaultShotCount(req.DefaultShotCount);
                await _rangeService.UpdateAsync(range);
                return Json(new { success = true, defaultShotCount = range.DefaultShotCount });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving default shot count");
                return Json(new { success = false, message = "Fel: " + ex.Message });
            }
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private static readonly System.Text.Json.JsonSerializerOptions _jsonCI = new() { PropertyNameCaseInsensitive = true };

        private static TimeSpan? ParseTime(string? s) => ClockTime.ToTimeSpan(s);

        private int? ResolvePrimaryClubId(int memberId)
        {
            var m = _memberService.GetById(memberId);
            if (m == null || !m.HasProperty("primaryClubId")) return null;
            var v = m.GetValue<string>("primaryClubId");
            return int.TryParse(v, out var cid) && cid > 0 ? cid : (int?)null;
        }

        private static IEnumerable<object> ParseWindows(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) yield break;
            List<AllowedWindowDto>? list = null;
            try { list = System.Text.Json.JsonSerializer.Deserialize<List<AllowedWindowDto>>(json, _jsonCI); } catch { }
            if (list == null) yield break;
            foreach (var w in list)
                yield return new { day = w.Day, start = w.Start, end = w.End };
        }

        private static DateTime? ParseDate(string? s) =>
            DateTime.TryParse(s, out var d) ? d.Date : (DateTime?)null;

        private static void ApplyPermit(RangePermit p, SavePermitRequest req, string? windowsJson)
        {
            p.PermitType = string.IsNullOrWhiteSpace(req.PermitType) ? RangeConstants.PermitPolice : req.PermitType!;
            p.IssuingAuthority = Trim(req.IssuingAuthority);
            p.ReferenceNumber = Trim(req.ReferenceNumber);
            p.IssuedDate = ParseDate(req.IssuedDate);
            p.ExpiryDate = ParseDate(req.ExpiryDate);
            p.MaxShotsPerYear = req.MaxShotsPerYear;
            p.AllowedWindows = windowsJson;
            p.Conditions = Trim(req.Conditions);
            if (!string.IsNullOrWhiteSpace(req.Status)) p.Status = req.Status!;
        }

        private static void ApplyFields(ShootingRange range, SaveRangeRequest req)
        {
            range.Name = req.Name!.Trim();
            range.Latitude = req.Latitude;
            range.Longitude = req.Longitude;
            range.Address = Trim(req.Address);
            range.Postcode = Trim(req.Postcode);
            range.City = Trim(req.City);
            range.Municipality = Trim(req.Municipality);
            range.County = Trim(req.County);
            range.HuvudmanType = Trim(req.HuvudmanType);
            range.HuvudmanClubId = req.HuvudmanClubId;
            range.HuvudmanName = Trim(req.HuvudmanName);
            range.SkjutbanechefName = Trim(req.SkjutbanechefName);
            range.SkjutbanechefContact = Trim(req.SkjutbanechefContact);
            range.Description = Trim(req.Description);
            range.DefaultShotCount = NormalizeDefaultShotCount(req.DefaultShotCount);
            if (!string.IsNullOrWhiteSpace(req.LocationSensitivity))
                range.LocationSensitivity = req.LocationSensitivity!;
            if (!string.IsNullOrWhiteSpace(req.Status))
                range.Status = req.Status!;
        }

        private static void ApplySectionFields(RangeSection s, SaveSectionRequest req)
        {
            s.Label = req.Label!.Trim();
            s.BanaType = Trim(req.BanaType);
            s.DistanceMeters = req.DistanceMeters;
            s.DirectionDegrees = req.DirectionDegrees;
            s.FiringPoints = req.FiringPoints;
            s.KulfangSpec = Trim(req.KulfangSpec);
            s.AllowedWeaponsCalibers = Trim(req.AllowedWeaponsCalibers);
            s.Notes = Trim(req.Notes);
            // Läget: dialogen skickar alltid båda eller ingen (ingen = lämnar vallen vid skjutbanans punkt). Validerat i SaveSection.
            s.Latitude = req.Latitude;
            s.Longitude = req.Longitude;
        }

        private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>A positive shot count, else null (0/negative/unset are stored as null).</summary>
        private static int? NormalizeDefaultShotCount(int? value) =>
            (value.HasValue && value.Value > 0) ? value : null;

        private static string HuvudmanDisplay(ShootingRange r) =>
            !string.IsNullOrWhiteSpace(r.HuvudmanName) ? r.HuvudmanName! : "";

        private string ResolveMemberName(int memberId)
        {
            var m = _memberService.GetById(memberId);
            if (m == null) return $"Medlem {memberId}";
            var first = m.GetValue<string>("firstName");
            var last = m.GetValue<string>("lastName");
            var full = $"{first} {last}".Trim();
            return string.IsNullOrWhiteSpace(full) ? (m.Name ?? $"Medlem {memberId}") : full;
        }

        // ── Request DTOs ──────────────────────────────────────────────────────

        public class SaveRangeRequest
        {
            public int Id { get; set; }
            public string? Name { get; set; }
            public double? Latitude { get; set; }
            public double? Longitude { get; set; }
            public string? Address { get; set; }
            public string? Postcode { get; set; }
            public string? City { get; set; }
            public string? Municipality { get; set; }
            public string? County { get; set; }
            public string? LocationSensitivity { get; set; }
            public string? HuvudmanType { get; set; }
            public int? HuvudmanClubId { get; set; }
            public string? HuvudmanName { get; set; }
            public string? SkjutbanechefName { get; set; }
            public string? SkjutbanechefContact { get; set; }
            public string? Description { get; set; }
            public int? DefaultShotCount { get; set; }
            public string? Status { get; set; }
        }

        public class SetDefaultShotCountRequest
        {
            public int RangeId { get; set; }
            public int? DefaultShotCount { get; set; }
        }

        public class SaveSectionRequest
        {
            public int Id { get; set; }
            public int RangeId { get; set; }
            public string? Label { get; set; }
            public string? BanaType { get; set; }
            public int? DistanceMeters { get; set; }
            public int? DirectionDegrees { get; set; }
            public int? FiringPoints { get; set; }
            public string? KulfangSpec { get; set; }
            public string? AllowedWeaponsCalibers { get; set; }
            public string? Notes { get; set; }
            public double? Latitude { get; set; }
            public double? Longitude { get; set; }
        }

        public class ClaimRangeRequest { public int RangeId { get; set; } public int ClubId { get; set; } }
        public class AddClubLinkRequest { public int RangeId { get; set; } public int ClubId { get; set; } public string? RelationType { get; set; } }
        public class LinkIdRequest { public int LinkId { get; set; } }
        public class IdRangeRequest { public int Id { get; set; } public int RangeId { get; set; } }
        public class DeleteSectionRequest { public int Id { get; set; } public int RangeId { get; set; } public bool Force { get; set; } }
        public class IdOnlyRequest { public int Id { get; set; } }
        public class SaveInspectionRequest
        {
            public int RangeId { get; set; }
            public string? InspectedOn { get; set; }
            public string? NextDueOn { get; set; }
            public int? DocumentId { get; set; }
            public string? Notes { get; set; }
        }
        public class InspectionIntervalRequest { public int RangeId { get; set; } public int? IntervalYears { get; set; } }
        public class StewardRequest { public int RangeId { get; set; } public int MemberId { get; set; } }
        public class SetCompetitionRangeRequest { public int CompetitionId { get; set; } public int RangeId { get; set; } }

        public class AllowedWindowDto
        {
            public byte Day { get; set; }       // 1=Mon … 7=Sun
            public string Start { get; set; } = "";
            public string End { get; set; } = "";
        }

        public class SavePermitRequest
        {
            public int Id { get; set; }
            public int RangeId { get; set; }
            public string? PermitType { get; set; }
            public string? IssuingAuthority { get; set; }
            public string? ReferenceNumber { get; set; }
            public string? IssuedDate { get; set; }
            public string? ExpiryDate { get; set; }
            public int? MaxShotsPerYear { get; set; }
            public List<AllowedWindowDto>? AllowedWindows { get; set; }
            public string? Conditions { get; set; }
            public string? Status { get; set; }
        }

        public class AddActivityRequest
        {
            public int RangeId { get; set; }
            public string? Date { get; set; }
            public string? StartTime { get; set; }
            public string? EndTime { get; set; }
            public int ShotCount { get; set; }
            public int ShooterCount { get; set; }
            public int? ClubId { get; set; }
            public string? Note { get; set; }
        }

        public class CheckOutRequest { public int SessionId { get; set; } public int ShotCount { get; set; } }

        public class AddAllocationRequest
        {
            /// <summary>0 = ny tid, annars tiden som ändras.</summary>
            public int Id { get; set; }
            public int ClubRangeLinkId { get; set; }
            public int? RangeSectionId { get; set; }
            public int DayOfWeek { get; set; }
            public string? StartTime { get; set; }
            public string? EndTime { get; set; }
            public string? Note { get; set; }
            /// <summary>"yyyy-MM-dd"; tomt = ingen gräns. Tiden gäller bara mellan datumen (båda inräknade).</summary>
            public string? ValidFrom { get; set; }
            public string? ValidTo { get; set; }
        }
    }
}
