using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Web.Website.Controllers;
using HpskSite.Services;
using HpskSite.CompetitionTypes.Precision.Controllers;
using HpskSite.CompetitionTypes.Precision.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Extensions;
using Newtonsoft.Json;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Handles all competition registration management operations for administrators.
    /// Extracted from AdminController as part of the controller refactoring.
    /// </summary>
    public class RegistrationAdminController : SurfaceController
    {
        /// <summary>De gamla fakturamapparna — EN väg dit (C3-planen F1). Ur RequestServices, så att
        /// konstruktorn inte ändras.</summary>
        private HpskSite.Services.LegacyInvoiceHubs InvoiceHubs =>
            HttpContext.RequestServices.GetRequiredService<HpskSite.Services.LegacyInvoiceHubs>();

        private readonly IMemberService _memberService;
        private readonly IMemberManager _memberManager;
        private readonly IContentService _contentService;
        private readonly AdminAuthorizationService _authService;
        private readonly ClubService _clubService;
        private readonly PaymentService _paymentService;
        private readonly InvoiceAuditService _auditService;
        private readonly DirektplaceringStartListService _dpStartListService;
        private readonly StartListHtmlRenderer _startListRenderer;
        private readonly UmbracoStartListRepository _startListRepository;
        private readonly CompetitionTeamService _teamService;
        private readonly ConsolidatedInvoiceService _consolidatedService;
        private readonly MemberClubService _memberClubService;
        private readonly RegistrationClubPropagationService _clubPropagationService;
        private readonly HpskSite.Services.StartListCoverage.StartListCoverageService _coverageService;
        private readonly HpskSite.Services.StartListCleanup.StartListCleanupService _startListCleanupService;
        private readonly ILogger<RegistrationAdminController> _logger;
        private readonly MemberNextOfKinService _nextOfKin;
        private readonly BrokenLaneService _brokenLanes;
        private readonly HpskSite.Services.Registrations.ICompetitionRegistrationStore _registrations;
        private readonly HpskSite.Services.StartLists.IStartListStore _startLists;

        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;
        private readonly HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReader _outOfCompetitionLock;
        private readonly HpskSite.CompetitionTypes.Common.OutOfCompetitionFlags _outOfCompetition;
        private readonly RegistrationClassChangeService _classChange;
        public RegistrationAdminController(
            IUmbracoContextAccessor umbracoContextAccessor,
            IUmbracoDatabaseFactory databaseFactory,
            ServiceContext services,
            AppCaches appCaches,
            IProfilingLogger profilingLogger,
            IPublishedUrlProvider publishedUrlProvider,
            IMemberService memberService,
            IMemberManager memberManager,
            IContentService contentService,
            AdminAuthorizationService authService,
            ClubService clubService,
            PaymentService paymentService,
            InvoiceAuditService auditService,
            DirektplaceringStartListService dpStartListService,
            StartListHtmlRenderer startListRenderer,
            UmbracoStartListRepository startListRepository,
            CompetitionTeamService teamService,
            ConsolidatedInvoiceService consolidatedService,
            MemberClubService memberClubService,
            RegistrationClubPropagationService clubPropagationService,
            HpskSite.Services.StartListCoverage.StartListCoverageService coverageService,
            HpskSite.Services.StartListCleanup.StartListCleanupService startListCleanupService,
            ILogger<RegistrationAdminController> logger,
            BrokenLaneService brokenLanes,
            HpskSite.Services.Registrations.ICompetitionRegistrationStore registrations,
            HpskSite.Services.StartLists.IStartListStore startLists,
            HpskSite.Services.Competitions.ICompetitionStore competitions,
            HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReader outOfCompetitionLock,
            MemberNextOfKinService nextOfKin,
            HpskSite.CompetitionTypes.Common.OutOfCompetitionFlags outOfCompetition,
            RegistrationClassChangeService classChange)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _outOfCompetition = outOfCompetition;
            _classChange = classChange;
            _nextOfKin = nextOfKin;
            _outOfCompetitionLock = outOfCompetitionLock;
            _competitions = competitions;
            _brokenLanes = brokenLanes;
            _registrations = registrations;
            _startLists = startLists;
            _memberClubService = memberClubService;
            _clubPropagationService = clubPropagationService;
            _logger = logger;
            _memberService = memberService;
            _memberManager = memberManager;
            _contentService = contentService;
            _authService = authService;
            _clubService = clubService;
            _paymentService = paymentService;
            _auditService = auditService;
            _dpStartListService = dpStartListService;
            _startListRenderer = startListRenderer;
            _startListRepository = startListRepository;
            _teamService = teamService;
            _consolidatedService = consolidatedService;
            _coverageService = coverageService;
            _startListCleanupService = startListCleanupService;
        }

        #region Registration Management

        /// <summary>
        /// Get all competition registrations or registrations for a specific competition
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetCompetitionRegistrations(int? competitionId = null)
        {
            if (!await _authService.IsCurrentUserAdminAsync())
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                // Via anmälningslagringen (sajtstrukturen fas 1a). Utan tävling: alla tävlingar som har
                // anmälningar — förut gick den här vägen hela innehållsträdet nod för nod.
                var competitionIds = competitionId.HasValue
                    ? new List<int> { competitionId.Value }
                    : _registrations.CountByCompetition().Keys.ToList();
                var allRegistrations = competitionIds
                    .SelectMany(id => _registrations.List(id))
                    .Select(reg =>
                    {
                        // Resolve club name from clubId
                        var clubId = reg.ClubId;
                        var clubName = clubId > 0 ? _clubService.GetClubNameById(clubId) : null;

                        // Fallback to memberClub for legacy data
                        if (string.IsNullOrEmpty(clubName))
                        {
                            var legacyClub = reg.LegacyClubText;
                            if (!string.IsNullOrEmpty(legacyClub) && int.TryParse(legacyClub, out var legacyId))
                            {
                                clubName = _clubService.GetClubNameById(legacyId);
                            }
                            else
                            {
                                clubName = legacyClub;
                            }
                        }

                        // Get payment status for this registration
                        var compId = reg.CompetitionId;
                        var paymentStatus = GetRegistrationPaymentStatus(reg.Id, compId);

                        return new
                        {
                            id = reg.Id,
                            competitionId = compId,
                            competitionName = GetCompetitionName(compId),
                            memberId = reg.MemberId,
                            memberName = reg.MemberName ?? "",
                            memberClub = clubName ?? "",
                            shootingClass = string.Join(", ", reg.ClassIds),
                            startPreference = reg.Classes.FirstOrDefault()?.StartPreference ?? "Inget",
                            registrationDate = reg.RegistrationDate,
                            registeredBy = reg.RegisteredBy ?? "",
                            isActive = reg.IsActive,
                            shooterNotes = reg.ShooterNotes ?? "",
                            paymentStatus = paymentStatus
                        };
                    })
                    .OrderByDescending(r => r.registrationDate);

                // Filter by competition if specified
                var registrations = competitionId.HasValue
                    ? allRegistrations.Where(r => r.competitionId == competitionId.Value).ToList()
                    : allRegistrations.ToList();

                // Calculate statistics
                var stats = new
                {
                    totalRegistrations = registrations.Count,
                    activeCompetitions = registrations.Select(r => r.competitionId).Distinct().Count(),
                    uniqueMembers = registrations.Select(r => r.memberId).Distinct().Count(),
                    popularClass = registrations.GroupBy(r => r.shootingClass)
                                              .OrderByDescending(g => g.Count())
                                              .FirstOrDefault()?.Key ?? "-"
                };

                return Json(new { success = true, registrations = registrations, statistics = stats });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Kunde inte läsa anmälningarna: " + ex.Message });
            }
        }

        /// <summary>
        /// Get list of all active competitions for dropdown/filtering.
        /// Site admins see every competition; regional admins see only competitions
        /// whose club belongs to one of their managed regions.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetActiveCompetitions()
        {
            bool isSiteAdmin = await _authService.IsCurrentUserAdminAsync();
            var managedRegions = isSiteAdmin ? new List<string>() : await _authService.GetManagedRegions();
            bool isRegionalAdmin = !isSiteAdmin && managedRegions.Any();

            if (!isSiteAdmin && !isRegionalAdmin)
            {
                return Json(new { success = false, message = "Access denied" });
            }

            try
            {
                var allContent = _contentService.GetRootContent().SelectMany(GetAllDescendants).ToList();

                // For regional admins, build clubId -> region lookup so we can filter
                Dictionary<int, string>? clubRegions = null;
                if (isRegionalAdmin)
                {
                    clubRegions = allContent
                        .Where(c => c.ContentType.Alias == "club")
                        .GroupBy(c => c.Id)
                        .ToDictionary(g => g.Key, g => g.First().GetValue<string>("regionalFederation") ?? "");
                }

                // Trädet (även opublicerade) avgör urvalet; fälten ur tävlingslagringen (C3-planen S3).
                // Tabelläget (C3-planen §5d): tabellen har inget publiceringsläge — List() är alla tävlingar.
                IEnumerable<HpskSite.Models.Competitions.CompetitionInfo> competitionsQuery;
                if (_competitions is HpskSite.Services.Competitions.SwitchingCompetitionStore { UsesTable: true })
                    competitionsQuery = _competitions.List();
                else
                {
                    var competitionIds = allContent.Where(c => c.ContentType.Alias == "competition").Select(c => c.Id).ToList(); // competitionstore-ok: nodläget tar även opublicerade tävlingar ur trädet (S6)
                    competitionsQuery = HpskSite.Services.Competitions.CompetitionStoreExtensions.GetManyIncludingUnpublished(_competitions, competitionIds).Values.AsEnumerable();
                }

                if (isRegionalAdmin && clubRegions != null)
                {
                    var managedRegionSet = new HashSet<string>(managedRegions, StringComparer.OrdinalIgnoreCase);
                    competitionsQuery = competitionsQuery.Where(comp =>
                    {
                        var clubId = comp.ClubId;
                        return clubId > 0
                            && clubRegions.TryGetValue(clubId, out var clubRegion)
                            && managedRegionSet.Contains(clubRegion);
                    });
                }

                var competitions = competitionsQuery
                    .Select(comp => new
                    {
                        id = comp.Id,
                        name = comp.Name
                    })
                    .OrderBy(c => c.name)
                    .ToList();

                return Json(new { success = true, competitions = competitions });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Kunde inte läsa tävlingarna: " + ex.Message });
            }
        }

        /// <summary>
        /// Update a registration's classes and/or start preference. Recomputes the linked
        /// invoice's totalAmount when classes change AND the invoice is still Pending; for
        /// already-Paid invoices the new fee is reported back for manual reconciliation.
        ///
        /// Auth: same four-tier rule as the rest of the per-competition surface (site admin /
        /// competition manager / club admin (incl. regional) / skjutledare for the comp's club).
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> UpdateCompetitionRegistration([FromBody] UpdateRegistrationRequest request)
        {
            try
            {
                // Via anmälningslagringen (sajtstrukturen fas 1a). Begäran bär bara anmälans id.
                var stored = _registrations.GetById(request.RegistrationId);
                if (stored == null)
                    return Json(new { success = false, message = "Anmälan hittades inte." });
                var registration = stored.Clone();

                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;

                // Four-tier auth — load competition first to find the club
                bool authorized = await _authService.IsCurrentUserAdminAsync()
                    || (competition != null && await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved));
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                // Build the new shootingClasses list. Three input shapes from the caller:
                //   1. ShootingClasses provided  → use it (per-class start prefs preferred,
                //      shared StartPreference applied as fallback when an entry omits one)
                //   2. Only StartPreference set → load existing classes, re-stamp every entry
                //   3. Neither                  → no class change (just touches save+publish)
                var existingClasses = stored.Classes;

                // When the caller passes a class list, preserve per-class state (StartPreference
                // and TeamNumber) for entries that were already on the registration. The Edit
                // modal in the management UI only sends explicit values for newly-added classes,
                // so the existing rows must keep what they had.
                var existingByClass = existingClasses
                    .GroupBy(c => c.Class.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var newClasses = request.ShootingClasses != null && request.ShootingClasses.Count > 0
                    ? request.ShootingClasses
                        .Where(c => !string.IsNullOrWhiteSpace(c.Class))
                        .Select(c =>
                        {
                            var key = c.Class.Trim();
                            existingByClass.TryGetValue(key, out var existing);
                            // Utgå från den befintliga posten så att varje fält som inte nämns bevaras (Copy bär alla fält).
                            var entry = existing?.Copy() ?? new HpskSite.Models.ShootingClassEntry();
                            entry.Class = key;
                            entry.StartPreference = c.StartPreference
                                ?? existing?.StartPreference
                                ?? request.StartPreference
                                ?? "Inget";
                            entry.TeamNumber = c.TeamNumber ?? existing?.TeamNumber;
                            return entry;
                        })
                        .ToList()
                    : existingClasses
                        .Select(c =>
                        {
                            var entry = c.Copy();
                            entry.StartPreference = request.StartPreference ?? c.StartPreference ?? "Inget";
                            return entry;
                        })
                        .ToList();

                if (newClasses.Count == 0)
                    return Json(new { success = false, message = "Anmälan måste ha minst en klass." });

                // Samma regel som anmälan — se ClassRegistrationRule.
                var classRuleError = (competition != null ? HpskSite.Services.Competitions.CompetitionClassMenu.Refusal(competition, newClasses.Select(c => c.Class)) : null)
                    ?? HpskSite.Models.ClassRegistrationRule.Conflict(
                    newClasses.Select(c => c.Class),
                    competition?.AllowDualCClassRegistration ?? false,
                    competition != null && HpskSite.Services.Competitions.NationalDisciplines.IsMagnumHost(competition.NationalSeasonId, competition.CompetitionType));
                if (classRuleError != null)
                    return Json(new { success = false, message = classRuleError });

                // ⚠️ KLASSBYTE: skyttens poäng och startplats följer med klassen. Resultatrader är nyckelade på (tävling, medlem, KLASS, serie) och
                // startlistan bär klassen som en kopierad sträng — att bara byta klass på anmälan lämnade poängen kvar under den gamla klassen,
                // där de syns i resultat- och serielistan men inte i resultatinmatningen (Hallandsserien, december 2026). Redigera anmälan skickar
                // en hel klasslista, så bytet härleds (ClassRenamePairing). Arrangören får bekräfta FÖRE sparningen när något ska flyttas.
                var renamePlan = HpskSite.Models.ClassRenamePairing.Pair(
                    existingClasses.Select(c => c.Class), newClasses.Select(c => c.Class));
                var classMoves = new List<(HpskSite.Models.ClassRename Rename, ClassChangeImpact Impact)>();
                var strandedClasses = new List<(string Class, ClassChangeImpact Impact)>();
                if (competition != null && registration.MemberId > 0)
                {
                    foreach (var rename in renamePlan.Renames)
                        classMoves.Add((rename, _classChange.Preview(competition, registration.MemberId, rename.From, rename.To)));

                    // Går inte att flytta utan att slå ihop två starter (samma unika nyckel som i resultatinmatningens klassbyte).
                    var collision = classMoves.FirstOrDefault(m => m.Impact.ConflictRows > 0);
                    if (collision.Rename != null)
                        return Json(new
                        {
                            success = false,
                            message = $"Skytten har redan resultat i {HpskSite.Models.ShootingClasses.DisplayName(collision.Rename.To)}, så resultaten i "
                                    + $"{HpskSite.Models.ShootingClasses.DisplayName(collision.Rename.From)} kan inte flyttas dit utan att två starter slås ihop. "
                                    + "Ta bort resultaten i den ena klassen från resultatinmatningen först."
                        });

                    // En klass som tas bort utan att ersättas flyttar inget — men arrangören ska veta att poängen blir kvar.
                    foreach (var removed in renamePlan.Removed)
                    {
                        var impact = _classChange.Preview(competition, registration.MemberId, removed, "");
                        if (impact.AnythingToMove) strandedClasses.Add((removed, impact));
                    }

                    if ((classMoves.Any(m => m.Impact.AnythingToMove) || strandedClasses.Count > 0) && !request.ConfirmClassChange)
                        return Json(new
                        {
                            success = false,
                            needsConfirm = true,
                            confirmMessage = ClassChangeConfirmation(classMoves, strandedClasses)
                        });
                }

                // Utanför mästerskapet följer SKYTTEN, inte klassnyckeln (expertgruppen K7): lagringen raderar beslutet när klassraden byts ut.
                // Läses FÖRE sparningen, stämplas på den nya klassen efter — som resultatinmatningens klassbyte.
                var carryOutside = new List<string>();
                if (competition != null && classMoves.Count > 0)
                {
                    var outsideRule = HpskSite.CompetitionTypes.Common.ChampionshipRule.For(competition);
                    if (outsideRule.OutOfCompetitionApplies)
                    {
                        var outside = _outOfCompetition.Load(competition, outsideRule);
                        foreach (var mv in classMoves)
                            if (outside.Contains(registration.MemberId, mv.Rename.From)) carryOutside.Add(mv.Rename.To);
                    }
                }

                // Capacity check: same rule as walk-in, but exclude this registration's existing
                // contribution so re-saving without changing slots doesn't trip the guard.
                var dpConfigEdit = competition != null
                    ? HpskSite.Models.DirektplaceringConfig.Parse(competition.DirektplaceringConfig)
                    : null;
                // ⚠️ Kontrollen och sparningen under samma lås som tävlingssidans anmälan (skalplanen D1) —
                // utan det kunde disken och en skytt boka samma sista plats samtidigt. Släpps efter sparningen;
                // `using` släpper det också vid en tidig retur.
                using var capacityLease = dpConfigEdit != null && newClasses.Any(c => c.TeamNumber.HasValue)
                    ? await _dpStartListService.TryLockCapacityAsync(competitionId) : null;
                if (dpConfigEdit != null && newClasses.Any(c => c.TeamNumber.HasValue))
                {
                    if (capacityLease == null)
                        return Json(new { success = false, message = DirektplaceringStartListService.CapacityBusyMessage });
                    var capacityError = ValidateCapacity(competitionId, dpConfigEdit, newClasses, request.RegistrationId);
                    if (capacityError != null)
                        return Json(new { success = false, message = capacityError });
                }

                // The class LIST is always written, as before (also for a legacy single-class row).
                registration.Classes = newClasses;
                registration.ClassesFromLegacyScalar = false;

                // Persist the deltävling opt-in. We need to know the previous stored value to
                // decide whether the fee changed when only this flag flipped (no class diff).
                bool previousIsSubCompetition = stored.IsSubCompetition;
                registration.IsSubCompetition = request.IsSubCompetition;

                // Club correction. A shooter who belongs to several clubs may compete for any of
                // them, and the club picked at registration is the one thing the organiser most
                // often has to fix afterwards ("Eva is primary at X but shoots this one for Y").
                //
                // Refused rather than silently ignored when the shooter is not a member of the
                // requested club: unlike the registration path — where the value arrives from a
                // picker that may legitimately be absent — here the operator has explicitly chosen
                // a club and must be told if it did not stick.
                var registrationMemberId = registration.MemberId;
                var previousClubId = registration.ClubId;
                string? newClubName = null;
                if (request.ClubId is > 0 && request.ClubId.Value != previousClubId)
                {
                    var shooter = registrationMemberId > 0 ? _memberService.GetById(registrationMemberId) : null;
                    if (shooter == null)
                        return Json(new { success = false, message = "Skytten kunde inte hittas." });

                    if (!_memberClubService.IsMemberOfClub(shooter, request.ClubId.Value))
                        return Json(new
                        {
                            success = false,
                            message = "Skytten är inte medlem i den valda klubben. "
                                    + "Lägg till klubben på medlemmen först (Klubbadmin → Medlemmar)."
                        });

                    newClubName = _clubService.GetClubNameById(request.ClubId.Value);
                    registration.ClubId = request.ClubId.Value;
                }

                // Sparas av lagringen — publiceras aldrig (sajtstrukturen fas 1a).
                _registrations.Save(registration);
                capacityLease?.Dispose();

                foreach (var movedTo in carryOutside)
                    _registrations.StampOutOfCompetition(competitionId, registration.Id, movedTo, "class-changed");

                // Flytta skyttens resultat och startplatser till den nya klassen (bekräftat ovan, eller inget att flytta).
                // Anmälan är redan sparad: ett steg som inte går berättas för arrangören, det fäller inte sparningen.
                var classChangeNotes = new List<string>();
                var classChangeWarned = false;
                if (competition != null)
                {
                    foreach (var mv in classMoves)
                    {
                        try
                        {
                            var outcome = await _classChange.ApplyAsync(competition, registration.MemberId, mv.Rename.From, mv.Rename.To);
                            classChangeNotes.AddRange(ClassChangeNotes(mv.Rename, outcome));
                            if (outcome.Warnings.Count > 0) classChangeWarned = true;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Class change propagation failed after updating registration {RegistrationId}", request.RegistrationId);
                            classChangeNotes.Add("Klassen ändrades på anmälan, men resultat och startlista kunde inte flyttas. Kontrollera resultatinmatningen och startlistan.");
                            classChangeWarned = true;
                        }
                    }
                }
                var classChangeNote = string.Join(" ", classChangeNotes);

                // Push the corrected club into every start list / patrol row that already
                // snapshotted the old one. Without this the Anmälningar table would show the new
                // club while the public start list and the result list kept the old one, with
                // nothing on screen saying so. Best-effort — the registration is already committed.
                var clubPropagationNote = "";
                if (!string.IsNullOrWhiteSpace(newClubName) && registrationMemberId > 0)
                {
                    try
                    {
                        var propagation = await _clubPropagationService
                            .PropagateAsync(competitionId, registrationMemberId, newClubName);
                        if (propagation.AnythingChanged)
                        {
                            var parts = new List<string>();
                            if (propagation.UpdatedStartLists.Count > 0)
                                parts.Add(propagation.UpdatedStartLists.Count == 1
                                    ? $"startlistan \"{propagation.UpdatedStartLists[0]}\""
                                    : $"{propagation.UpdatedStartLists.Count} startlistor");
                            if (propagation.UpdatedPatrolRows > 0)
                                parts.Add("patrullistan");
                            if (propagation.RegeneratedDirektplacering)
                                parts.Add("startlistan (omgenererad)");
                            clubPropagationNote = $"Klubben uppdaterades även i {string.Join(" och ", parts)}.";
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "Club propagation failed after updating registration {RegistrationId}", request.RegistrationId);
                        clubPropagationNote = "Klubben ändrades på anmälan, men kunde inte uppdateras i "
                                            + "startlistan. Kontrollera startlistan.";
                    }
                }

                // Direktplacering: any add/remove or slot reshuffle changes per-team occupancy,
                // so drop the availability cache and regenerate the auto-built start list so
                // both reflect the new state without operator action.
                bool teamAssignmentsChanged = newClasses.Any(c => c.TeamNumber.HasValue)
                    || existingClasses.Any(c => c.TeamNumber.HasValue)
                    || classMoves.Count > 0; // en klass som byts ändrar den automatbyggda listan (klassen står i den)
                if (teamAssignmentsChanged && competitionId > 0)
                {
                    AppCaches.RuntimeCache.ClearByKey($"dp_availability_{competitionId}");
                    if (dpConfigEdit != null && competition != null)
                    {
                        var frozenNote = TryRegenerateDirektplacering(competitionId, competition, dpConfigEdit);
                        if (frozenNote != null)
                            clubPropagationNote = string.IsNullOrEmpty(clubPropagationNote) ? frozenNote : clubPropagationNote + " " + frozenNote;
                    }
                }

                // Invoice fee re-compute. We consider ALL non-cancelled invoices for this
                // registration (a registration can have several after a couple of class
                // adds: e.g. original Paid 100 + Paid top-up 50 + Pending top-up 30). The
                // logic is:
                //   sumPaid          = total of every Paid invoice
                //   existingPending  = the (single) Pending invoice if one exists
                //   currentlyBilled  = sumPaid + existingPending?.totalAmount
                //   delta            = newFee - sumPaid       (what the shooter still owes)
                //
                // If delta > 0:
                //   - patch the existing Pending invoice's totalAmount to delta, OR
                //   - create a new Pending top-up invoice for delta
                // If delta == 0:
                //   - nothing to collect; cancel a leftover Pending invoice if one exists
                // If delta < 0:
                //   - refund situation; surface as a manual-handling note
                string? feeChangeNote = null;
                int? topUpInvoiceId = null;
                bool classesChanged = !ClassListEquivalent(existingClasses, newClasses);
                bool subCompetitionChanged = previousIsSubCompetition != request.IsSubCompetition;
                // ⚠️ Den nya modellen (P3/P4): ingen tilläggsfaktura — avgiften räknas om i liggaren
                //    (en obetald begäran ersätts, en betald får en ny rad för mellanskillnaden).
                if ((classesChanged || subCompetitionChanged) && competition != null
                    && _paymentService.IsLedgerModel(competitionId))
                {
                    _paymentService.SyncLedgerFees(competitionId, registrationId: request.RegistrationId);
                    feeChangeNote = "Avgiften räknades om.";
                }
                else if ((classesChanged || subCompetitionChanged) && competition != null)
                {
                    var classCodes = newClasses.Select(c => c.Class).ToList();
                    var newFee = HpskSite.Services.RegistrationFeeCalculator.Calculate(
                        competition, classCodes, request.IsSubCompetition);

                    var allInvoices = GetAllInvoicesForRegistration(competition, request.RegistrationId);
                    if (allInvoices.Count > 0)
                    {
                        decimal sumPaid = 0m;
                        IContent? existingPending = null;
                        foreach (var inv in allInvoices)
                        {
                            var s = (inv.GetValue<string>("paymentStatus") ?? "Pending").Trim().Trim('[', ']').Trim('"');
                            var amt = inv.GetValue<decimal>("totalAmount");
                            if (s == "Paid")
                            {
                                sumPaid += amt;
                            }
                            else if (s == "Pending" && existingPending == null)
                            {
                                existingPending = inv;
                            }
                        }

                        var delta = newFee - sumPaid;

                        if (delta > 0)
                        {
                            if (existingPending != null)
                            {
                                var oldPendingAmount = existingPending.GetValue<decimal>("totalAmount");
                                if (oldPendingAmount != delta)
                                {
                                    existingPending.SetValue("totalAmount", delta);
                                    _contentService.Save(existingPending);
                                    _contentService.Publish(existingPending, new[] { "*" }, -1);
                                    feeChangeNote = sumPaid > 0
                                        ? $"Tilläggsfaktura uppdaterad: {oldPendingAmount:0} kr → {delta:0} kr (totalt: {newFee:0} kr; redan betalt: {sumPaid:0} kr)."
                                        : $"Fakturabelopp uppdaterat: {oldPendingAmount:0} kr → {delta:0} kr.";
                                }
                            }
                            else
                            {
                                // Create a new Pending top-up invoice for the difference. The
                                // existing Paid invoices stay untouched as the historical
                                // record of what was actually paid, when, and by whom.
                                var memberId = registration.MemberId;
                                var memberName = registration.MemberName ?? "";
                                var topUp = await _paymentService.CreateInvoiceAsync(
                                    competitionId,
                                    memberId.ToString(),
                                    memberName,
                                    request.RegistrationId,
                                    delta,
                                    "Swish");
                                if (topUp != null)
                                {
                                    topUpInvoiceId = topUp.Id;
                                    feeChangeNote = $"Tilläggsfaktura skapad för {delta:0} kr (totalt: {newFee:0} kr; redan betalt: {sumPaid:0} kr).";
                                }
                                else
                                {
                                    feeChangeNote = $"Avgiften ökade till {newFee:0} kr men en tilläggsfaktura kunde inte skapas. Hantera manuellt.";
                                }
                            }
                        }
                        else if (delta == 0)
                        {
                            // Already fully covered. If there's a leftover Pending invoice
                            // (e.g. a previous top-up that's no longer needed because a class
                            // was removed), cancel it so the row stops nagging the operator.
                            // Not if a samlingsfaktura is still charging for it: the parent's total
                            // includes this invoice and is never recalculated, so silently cancelling it
                            // here would leave the paying club covering a fee that has been written off.
                            if (existingPending != null
                                && _paymentService.IsCoveredByOpenConsolidation(existingPending.Id, out var pendCover, out var pendPaid))
                            {
                                feeChangeNote = $"Klassändringen täcks av befintliga betalningar ({sumPaid:0} kr), "
                                    + $"men den väntande tilläggsfakturan ingår i samlingsfaktura {pendCover} och har "
                                    + (pendPaid ? "INTE makulerats — skapa en kreditfaktura." : "INTE makulerats.");
                            }
                            else if (existingPending != null)
                            {
                                existingPending.SetValue("paymentStatus", "Cancelled");
                                _contentService.Save(existingPending);
                                _contentService.Publish(existingPending, new[] { "*" }, -1);
                                feeChangeNote = $"Klassändringen täcks av befintliga betalningar ({sumPaid:0} kr). Tidigare väntande tilläggsfaktura har makulerats.";
                            }
                        }
                        else // delta < 0
                        {
                            feeChangeNote = $"Avgiften minskade till {newFee:0} kr men {sumPaid:0} kr är redan betalt. Hantera återbetalning manuellt.";
                        }
                    }
                }

                return Json(new
                {
                    success = true,
                    message = "Anmälan uppdaterad.",
                    feeChangeNote,
                    topUpInvoiceId,
                    clubPropagationNote,
                    classChangeNote,
                    classChangeWarned
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Kunde inte uppdatera anmälan: " + ex.Message });
            }
        }

        /// <summary>Texten arrangören bekräftar FÖRE ett klassbyte: vad som flyttas, och vad som blir kvar under en klass som tas bort.</summary>
        private static string ClassChangeConfirmation(
            List<(HpskSite.Models.ClassRename Rename, ClassChangeImpact Impact)> moves,
            List<(string Class, ClassChangeImpact Impact)> stranded)
        {
            string Name(string c) => HpskSite.Models.ShootingClasses.DisplayName(c);
            var lines = new List<string>();

            foreach (var (rename, impact) in moves.Where(m => m.Impact.AnythingToMove))
            {
                lines.Add($"Skytten byter klass från {Name(rename.From)} till {Name(rename.To)}. Det flyttar också:");
                if (impact.ResultRows > 0)
                    lines.Add($"• {impact.ResultRows} resultatrad(er) (alla serier) — de följer med till {Name(rename.To)}");
                foreach (var list in impact.StartLists)
                    lines.Add($"• startplatsen i startlistan \"{list}\"");
                foreach (var list in impact.FinalsLists)
                    lines.Add($"• OBS: finalstartlistan \"{list}\" ändras inte — skytten står kvar där i {Name(rename.From)}");
                if (impact.ResultRows > 0)
                    lines.Add("Resultatlistan och serien räknas om.");
                lines.Add("");
            }

            foreach (var (cls, impact) in stranded)
            {
                lines.Add($"OBS: {Name(cls)} tas bort från anmälan, men skytten har {(impact.ResultRows > 0 ? $"{impact.ResultRows} resultatrad(er)" : "en startplats")} där. "
                        + "De flyttas INTE och blir liggande under den klassen. Vill du flytta dem, byt klassen i stället för att ta bort den.");
                lines.Add("");
            }

            lines.Add("Vill du spara ändringen?");
            return string.Join("\n", lines);
        }

        /// <summary>Kvittot efter ett klassbyte: vad som flyttades, och det som inte gick.</summary>
        private static IEnumerable<string> ClassChangeNotes(HpskSite.Models.ClassRename rename, ClassChangeOutcome outcome)
        {
            if (outcome.AnythingChanged)
            {
                var parts = new List<string>();
                if (outcome.ResultRowsMoved > 0) parts.Add($"{outcome.ResultRowsMoved} resultatrad(er)");
                if (outcome.StartListsUpdated.Count == 1) parts.Add($"startlistan \"{outcome.StartListsUpdated[0]}\"");
                else if (outcome.StartListsUpdated.Count > 1) parts.Add($"{outcome.StartListsUpdated.Count} startlistor");
                var done = $"Flyttade även {string.Join(" och ", parts)} till {HpskSite.Models.ShootingClasses.DisplayName(rename.To)}.";
                if (outcome.ResultsRecalculated) done += " Resultatlistan räknades om.";
                yield return done;
            }
            foreach (var warning in outcome.Warnings) yield return warning;
        }

        /// <summary>
        /// True when two ShootingClassEntry lists describe the same set of class codes
        /// (order-independent). Used to skip the invoice re-compute when only e.g. start
        /// preference changed.
        /// </summary>
        private static bool ClassListEquivalent(
            List<HpskSite.Models.ShootingClassEntry> a,
            List<HpskSite.Models.ShootingClassEntry> b)
        {
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;
            var aSet = a.Select(x => x.Class?.Trim() ?? "").OrderBy(x => x).ToList();
            var bSet = b.Select(x => x.Class?.Trim() ?? "").OrderBy(x => x).ToList();
            return aSet.SequenceEqual(bSet);
        }

        /// <summary>
        /// Look up the registrationInvoice document for a registration id, scoped to the
        /// competition's invoicesHub. Matches both the new single-int registrationId field
        /// and the legacy relatedRegistrationIds JSON array. Returns null when no match.
        /// </summary>
        private IContent? FindInvoiceForRegistration(HpskSite.Models.Competitions.CompetitionInfo competition, int registrationId)
        {
            return GetAllInvoicesForRegistration(competition, registrationId).FirstOrDefault();
        }

        /// <summary>
        /// Return EVERY non-cancelled invoice linked to a registration id, newest first.
        /// A registration can have multiple invoices after one or more class adds (the
        /// original invoice + one or more Paid top-ups + at most one Pending top-up). The
        /// fee-recompute logic in UpdateCompetitionRegistration relies on summing across
        /// all of them, not just the most recent.
        /// </summary>
        private List<IContent> GetAllInvoicesForRegistration(HpskSite.Models.Competitions.CompetitionInfo competition, int registrationId)
        {
            var hub = InvoiceHubs.Hub(competition.Id);
            if (hub == null) return new List<IContent>();

            return _contentService.GetPagedChildren(hub.Id, 0, 1000, out _)
                .Where(c => c.ContentType.Alias == "registrationInvoice")
                .Where(c => c.GetValue<string>("paymentStatus") != "Cancelled")
                .Where(c =>
                {
                    if (c.GetValue<int>("registrationId") == registrationId) return true;
                    var related = c.GetValue<string>("relatedRegistrationIds") ?? "";
                    return !string.IsNullOrEmpty(related)
                        && ParseRegistrationIds(related).Contains(registrationId);
                })
                .OrderByDescending(c => c.Id)
                .ToList();
        }

        /// <summary>
        /// Delete a competition registration
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> DeleteCompetitionRegistration([FromBody] DeleteRegistrationRequest request)
        {
            try
            {
                var registration = _registrations.GetById(request.RegistrationId);
                if (registration == null)
                {
                    return Json(new { success = false, message = "Anmälan hittades inte." });
                }

                // Four-tier auth — same rule as the rest of the per-competition surface so the
                // cashier (club admin / competition manager / skjutledare) can delete from the
                // desk, not just site admins.
                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;
                bool authorized = await _authService.IsCurrentUserAdminAsync()
                    || (competition != null && await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved));
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                // Själva städflödet bor i RegistrationWithdrawalService — arrangörens och skyttens egen avanmälan går
                // genom SAMMA kod: makulera öppna fakturor (betalda rörs inte — pengarna är faktiskt inbetalda och
                // bokföringen ska se dem), ta bort anmälan, räkna om liggarens avgifter (pengar och fakturor rörs inte,
                // de syns som "för mycket betalt" tills arrangören ångrar eller krediterar) och ta skytten ur startlistor
                // och resultat (efteråt och best-effort: anmälan är redan borta; springskytte städar via klientanropet).
                var (actorId, actorName) = await GetCurrentActorAsync();
                var withdrawal = HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Registrations.RegistrationWithdrawalService>();
                var outcome = await withdrawal.DeleteRegistrationAsync(competition, registration, actorId, actorName);
                if (!outcome.Deleted)
                {
                    return Json(new { success = false, message = outcome.Error ?? "Kunde inte ta bort anmälan." });
                }
                var cleanup = outcome.Cleanup;

                var messages = new List<string> { "Anmälan borttagen." };
                if (cleanup.Regenerated)
                    messages.Add("Startlistan byggdes om.");
                else if (cleanup.SlotsFreed > 0)
                    messages.Add($"Frigjorde {cleanup.SlotsFreed} plats{(cleanup.SlotsFreed == 1 ? "" : "er")} på startlistan"
                               + (cleanup.PublishedListsUpdated > 0 ? " och uppdaterade den publicerade listan." : "."));
                if (cleanup.ResultRowsDeleted > 0)
                    messages.Add($"Tog bort {cleanup.ResultRowsDeleted} resultatrad{(cleanup.ResultRowsDeleted == 1 ? "" : "er")}.");

                return Json(new
                {
                    success = true,
                    message = string.Join(" ", messages),
                    // Warnings are surfaced separately: they are things the operator must ACT on
                    // (a stale cached list, a failed re-publish), not part of the success sentence.
                    warnings = cleanup.Warnings,
                    slotsFreed = cleanup.SlotsFreed,
                    resultRowsDeleted = cleanup.ResultRowsDeleted,
                    regenerated = cleanup.Regenerated
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Kunde inte ta bort anmälan: " + ex.Message });
            }
        }

        /// <summary>
        /// Rutan <b>"Ska få pengarna tillbaka"</b> i Anmälningar: skyttar som avanmält sig själva med betald (eller angiven)
        /// avgift, väntande först. Samma behörighet som övriga anmälningar — arrangören, inte skytten.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("CanManageRegistrationsAsync(tävlingen): arrangören")]
        public async Task<IActionResult> GetWithdrawals(int competitionId)
        {
            try
            {
                if (!await CanManageRegistrationsAsync(competitionId))
                    return Json(new { success = false, message = "Access denied" });

                var withdrawal = HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Registrations.RegistrationWithdrawalService>();
                var rows = withdrawal.ListForOrganiser(competitionId);
                return Json(new
                {
                    success = true,
                    items = rows.Select(r => new
                    {
                        id = r.Id,
                        memberName = r.MemberName,
                        clubName = r.ClubName,
                        classes = r.Classes,
                        withdrawnAt = r.WithdrawnAt.ToString("yyyy-MM-dd HH:mm"),
                        paidAmount = r.PaidAmount,
                        claimedAmount = r.ClaimedAmount,
                        ledger = r.PaymentModel == "ledger",
                        note = r.Note,
                        status = r.RefundStatus,
                        refundedAt = r.RefundedAt?.ToString("yyyy-MM-dd HH:mm"),
                        refundNote = r.RefundNote,
                        mailed = r.OrganiserMailedAt != null
                    }).ToList(),
                    pending = rows.Count(r => r.RefundStatus == HpskSite.Models.Registrations.RefundStatuses.Pending)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kunde inte läsa avanmälningar för tävling {CompetitionId}", competitionId);
                return Json(new { success = false, message = "Kunde inte läsa avanmälningarna." });
            }
        }

        /// <summary>Arrangören markerar en återbetalning som gjord — eller ångrar markeringen. Pengarna rörs inte här.</summary>
        [HttpPost]
        [HpskSite.Services.Security.InCodeAuth("CanManageRegistrationsAsync(tävlingen): arrangören")]
        public async Task<IActionResult> SetWithdrawalRefunded([FromBody] SetWithdrawalRefundedRequest request)
        {
            try
            {
                if (request == null || request.CompetitionId <= 0 || request.WithdrawalId <= 0)
                    return Json(new { success = false, message = "Ogiltig begäran." });
                if (!await CanManageRegistrationsAsync(request.CompetitionId))
                    return Json(new { success = false, message = "Access denied" });

                var (actorId, _) = await GetCurrentActorAsync();
                var withdrawal = HttpContext.RequestServices.GetRequiredService<HpskSite.Services.Registrations.RegistrationWithdrawalService>();
                var ok = withdrawal.SetRefunded(request.CompetitionId, request.WithdrawalId, request.Done, actorId, request.Note);
                return Json(ok
                    ? new { success = true, message = request.Done ? "Markerad som återbetald." : "Markeringen är borttagen." }
                    : new { success = false, message = "Raden finns inte eller har redan det läget." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kunde inte uppdatera återbetalningen {WithdrawalId}", request?.WithdrawalId);
                return Json(new { success = false, message = "Kunde inte spara." });
            }
        }

        public sealed class SetWithdrawalRefundedRequest
        {
            public int CompetitionId { get; set; }
            public int WithdrawalId { get; set; }
            public bool Done { get; set; }
            public string? Note { get; set; }
        }

        /// <summary>Samma behörighet som borttagning av en anmälan: sajtadmin eller funktionär på tävlingen.</summary>
        private async Task<bool> CanManageRegistrationsAsync(int competitionId)
            => await _authService.IsCurrentUserAdminAsync()
               || (competitionId > 0 && _competitions.GetSaved(competitionId) != null
                   && await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved));

        /// <summary>
        /// Add a late registration for a competition after results entry has started
        /// IDENTITY-BASED RESULTS: This is now safe! Results are tied to MemberId, not position.
        /// Start list can be regenerated without losing existing results.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> AddLateRegistration([FromBody] LateRegistrationRequest request)
        {
            try
            {
                // Validate competition exists
                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                {
                    return Json(new { success = false, message = "Tävling hittades inte." });
                }

                // Authorization: site admin / competition manager / club admin / skjutledare
                // for the competition's club. Same four-tier rule as the rest of the per-competition
                // surface — late/walk-in registrations are part of running the competition, not a
                // privileged operation that only site admins can do.
                bool authorized = await _authService.HasCompetitionStaffAccessAsync(request.CompetitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                {
                    return Json(new { success = false, message = "Access denied" });
                }

                // Validate member exists
                var member = _memberService.GetById(request.MemberId);
                if (member == null)
                {
                    return Json(new { success = false, message = "Skytten kunde inte hittas." });
                }

                // Check if member is already registered
                var existingRegistration = _registrations.FindForMember(request.CompetitionId, request.MemberId);
                if (existingRegistration != null)
                {
                    // Swedish, and it says what to do instead: the desk hits this after picking
                    // shooter + klass + starttid, so "already registered" alone leaves them stuck.
                    // Adding a second klass to an existing anmälan is Redigera anmälan, not a new one.
                    return Json(new { success = false, message = $"{member.Name} är redan anmäld till den här tävlingen. Använd Åtgärder → Redigera anmälan för att lägga till en klass eller ändra starttid." });
                }

                // Which club the shooter competes for. Defaults to their primary club; the desk can
                // pick another club the shooter belongs to (a member of two clubs may enter for
                // either). Anything they are not a member of falls back to primary.
                //
                // NB the old code here read primaryClubId with GetValue<int> on a STRING property,
                // which yields 0 — every walk-in registration was stored with clubId=0 and only
                // looked correct because the read paths fall back to the member's primary club.
                var clubId = _memberClubService.ResolveRegistrationClubId(member, request.ClubId);

                // Build the shooting-class list. Two input shapes:
                //   1. Multi-class:   request.Classes provided  → one entry per class with optional
                //                     per-class teamNumber (Egenbokning slot picker)
                //   2. Single-class:  legacy shape using ShootingClass / StartPreference / TeamNumber
                List<HpskSite.Models.ShootingClassEntry> classEntries;
                if (request.Classes != null && request.Classes.Count > 0)
                {
                    classEntries = request.Classes
                        .Where(c => !string.IsNullOrWhiteSpace(c.Class))
                        .Select(c => new HpskSite.Models.ShootingClassEntry
                        {
                            Class = c.Class.Trim(),
                            StartPreference = c.StartPreference ?? request.StartPreference ?? "Inget",
                            TeamNumber = c.TeamNumber,
                            JoinMemberId = c.JoinMemberId is > 0 ? c.JoinMemberId : null
                        })
                        .ToList();
                }
                else
                {
                    classEntries = new List<HpskSite.Models.ShootingClassEntry>
                    {
                        new()
                        {
                            Class = (request.ShootingClass ?? "").Trim(),
                            StartPreference = request.StartPreference ?? "Inget",
                            TeamNumber = request.TeamNumber
                        }
                    };
                }

                if (classEntries.Count == 0 || classEntries.Any(e => string.IsNullOrEmpty(e.Class)))
                {
                    return Json(new { success = false, message = "Anmälan måste ha minst en giltig klass." });
                }

                // Samma regel som anmälan — se ClassRegistrationRule. Bockrutorna i disken lät förut
                // C2 och C Vet Y stå ihop oavsett tävlingens inställning.
                var lateClassRuleError = HpskSite.Services.Competitions.CompetitionClassMenu.Refusal(competition, classEntries.Select(e => e.Class))
                    ?? HpskSite.Models.ClassRegistrationRule.Conflict(
                    classEntries.Select(e => e.Class),
                    competition.AllowDualCClassRegistration,
                    HpskSite.Services.Competitions.NationalDisciplines.IsMagnumHost(competition.NationalSeasonId, competition.CompetitionType));
                if (lateClassRuleError != null)
                    return Json(new { success = false, message = lateClassRuleError });

                // Capacity validation: refuse over-booking direktplacering slots. Compute
                // existing usage across all *other* registrations, then verify each picked
                // teamNumber still has remaining positions after this walk-in lands.
                var dpConfig = HpskSite.Models.DirektplaceringConfig.Parse(competition.DirektplaceringConfig);
                // ⚠️ Samma lås som tävlingssidans anmälan (skalplanen D1); släpps efter sparningen.
                using var capacityLease = dpConfig != null && classEntries.Any(e => e.TeamNumber.HasValue)
                    ? await _dpStartListService.TryLockCapacityAsync(competition.Id) : null;
                if (dpConfig != null && classEntries.Any(e => e.TeamNumber.HasValue))
                {
                    if (capacityLease == null)
                        return Json(new { success = false, message = DirektplaceringStartListService.CapacityBusyMessage });
                    var capacityError = ValidateCapacity(competition.Id, dpConfig, classEntries, excludeRegistrationId: null);
                    if (capacityError != null)
                        return Json(new { success = false, message = capacityError });
                }

                // Anmälan skapas av lagringen (sajtstrukturen fas 1a) — opublicerad, som alla andra.
                var registration = new HpskSite.Models.Registrations.RegistrationRecord
                {
                    CompetitionId = request.CompetitionId,
                    MemberId = request.MemberId,
                    MemberName = member.Name ?? "",
                    ClubId = clubId,
                    Classes = classEntries,
                    RegistrationDate = DateTime.Now,
                    RegisteredBy = "Admin (Late Registration)",
                    IsActive = true,
                    IsSubCompetition = request.IsSubCompetition
                };
                // Fältskytte: "gå i samma patrull som" prövas av samma regel som skyttens egen anmälan och adminens redigering, mot den anmäldas klubb.
                if (classEntries.Any(e => e.JoinMemberId.HasValue))
                {
                    if (!string.Equals(competition.CompetitionType, "Faltskytte", StringComparison.OrdinalIgnoreCase))
                        return Json(new { success = false, message = "Att gå i samma patrull som någon annan gäller bara fältskytte." });
                    int ClubOf(HpskSite.Models.Registrations.RegistrationRecord r) => r.ClubId > 0 ? r.ClubId : _memberClubService.GetPrimaryClubId(_memberService.GetById(r.MemberId));
                    string NameOf(int id) => _memberService.GetById(id)?.Name ?? "Den personen";
                    var allRegistrations = _registrations.List(request.CompetitionId);
                    foreach (var entry in classEntries.Where(e => e.JoinMemberId.HasValue))
                    {
                        var joinError = HpskSite.Models.Registrations.RegistrationJoinRule.Check(registration, entry.Class, entry.JoinMemberId!.Value, allRegistrations, ClubOf, NameOf);
                        if (joinError != null) return Json(new { success = false, message = joinError });
                    }
                }

                _registrations.Save(registration);
                capacityLease?.Dispose();

                // Eager invoice: create the Pending invoice now so the registration carries it
                // from the start (best-effort; a free registration just returns null).
                await _paymentService.EnsureRegistrationInvoiceAsync(request.CompetitionId, registration.Id);

                // Direktplacering: invalidate availability cache and regenerate the auto-built
                // start list so the new shooter shows up on the right team without the operator
                // having to click "Generera startlista". Mirrors what RegisterForCompetition does.
                string? frozenNote = null;
                if (dpConfig != null && classEntries.Any(e => e.TeamNumber.HasValue))
                {
                    AppCaches.RuntimeCache.ClearByKey($"dp_availability_{request.CompetitionId}");
                    frozenNote = TryRegenerateDirektplacering(request.CompetitionId, competition, dpConfig);
                }

                var classCodes = classEntries.Select(e => e.Class).ToList();
                return Json(new
                {
                    success = true,
                    message = frozenNote ?? $"Late registration created for {member.Name}. The start list can now be regenerated without losing existing results.",
                    startListPending = frozenNote != null,
                    registrationId = registration.Id,
                    memberName = member.Name,
                    shootingClasses = classCodes,
                    canRegenerateStartList = true,
                    note = "Thanks to identity-based results, regenerating the start list will preserve all existing scores!"
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Kunde inte skapa anmälan: " + ex.Message });
            }
        }

        /// <summary>
        /// Bygger om direktplaceringens startlista efter en ändrad anmälan. Under startlistornas frysning
        /// (underhållsfönstret) vägrar lagringen — men anmälan ÄR redan sparad, så det är inget fel: förut
        /// svarade efteranmälan "Kunde inte skapa anmälan" fast den fanns (genomgången 2026-10-13, C).
        /// Null = ombyggd; annars beskedet till funktionären.
        /// </summary>
        private string? TryRegenerateDirektplacering(int competitionId, HpskSite.Models.Competitions.CompetitionInfo competition, HpskSite.Models.DirektplaceringConfig dpConfig)
        {
            try
            {
                _dpStartListService.Regenerate(competitionId, competition, dpConfig);
                return null;
            }
            catch (HpskSite.Services.StartLists.StartListWriteFrozenException)
            {
                return "Anmälan är sparad. Startlistan kunde inte uppdateras just nu (underhåll pågår) — generera om den om några minuter.";
            }
        }

        /// <summary>
        /// Refuse over-booking when a walk-in / edit picks direktplacering slots. Returns null
        /// when capacity is OK; an error message otherwise. Existing usage is computed from
        /// every other registration (or all of them when excludeRegistrationId is null), then
        /// each picked team is checked against its configured Positions.
        /// </summary>
        private string? ValidateCapacity(
            int competitionId,
            HpskSite.Models.DirektplaceringConfig dpConfig,
            List<HpskSite.Models.ShootingClassEntry> proposedEntries,
            int? excludeRegistrationId)
        {
            var usage = _dpStartListService.GetTeamUsage(competitionId, excludeRegistrationId);

            // Bucket proposed assignments per team so a multi-class registration that puts two
            // shooters on the same team is checked against capacity once with the right count.
            var proposedPerTeam = proposedEntries
                .Where(e => e.TeamNumber.HasValue)
                .GroupBy(e => e.TeamNumber!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            foreach (var (teamNumber, addCount) in proposedPerTeam)
            {
                var team = dpConfig.Teams.FirstOrDefault(t => t.TeamNumber == teamNumber);
                if (team == null)
                    return $"Skjutlag {teamNumber} finns inte längre i tävlingens konfiguration.";

                var existing = usage.GetValueOrDefault(teamNumber);
                if (existing + addCount > team.Positions)
                {
                    var remaining = Math.Max(0, team.Positions - existing);
                    return remaining == 0
                        ? $"Skjutlag {teamNumber} är fullt ({team.Positions} platser)."
                        : $"Skjutlag {teamNumber} har bara {remaining} ledig(a) plats(er) kvar — du försöker boka {addCount}.";
                }
            }
            return null;
        }

        /// <summary>
        /// Walk-in helper for non-direktplacering precision competitions: returns the teams
        /// from the current precisionStartList document with capacity info, so the cashier
        /// can drop a late shooter onto a specific start team without regenerating the
        /// whole list. Empty `teams` (with hasStartList=false) means there's nothing to
        /// pick — frontend hides the picker in that case.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetWalkInStartListTeams(int competitionId)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized) return Json(new { success = false, message = "Access denied" });

                // Pick the most recent valid start list (matches GetOfficialStartList's rule).
                var startLists = _startListRepository.GetStartListsForCompetition(competitionId)
                    .Where(sl => !string.IsNullOrEmpty(sl.StartListContent) && !sl.StartListContent.Contains("System.Threading.Tasks.Task"))
                    .OrderByDescending(sl => sl.GeneratedDate ?? DateTime.MinValue)
                    .ToList();

                if (startLists.Count == 0)
                    return Json(new { success = true, hasStartList = false, teams = Array.Empty<object>() });

                var current = startLists.First();
                var configData = current.ConfigurationData;
                StartListConfiguration? config = null;
                try
                {
                    config = JsonConvert.DeserializeObject<StartListConfiguration>(configData);
                }
                catch { /* fall through to empty */ }

                if (config?.Teams == null || config.Teams.Count == 0)
                    return Json(new { success = true, hasStartList = true, teams = Array.Empty<object>(), startListId = current.Id });

                var maxPer = config.Settings?.MaxShootersPerTeam ?? 30;
                var teams = config.Teams.Select(t => new
                {
                    teamNumber = t.TeamNumber,
                    startTime = t.StartTime,
                    endTime = t.EndTime,
                    weaponClasses = t.WeaponClasses,
                    shooterCount = t.Shooters?.Count ?? 0,
                    positionsTotal = maxPer,
                    positionsRemaining = Math.Max(0, maxPer - (t.Shooters?.Count ?? 0)),
                    isFull = (t.Shooters?.Count ?? 0) >= maxPer
                }).ToList();

                return Json(new
                {
                    success = true,
                    hasStartList = true,
                    startListId = current.Id,
                    teams
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Walk-in helper for non-direktplacering precision competitions: appends the
        /// just-registered shooter to the chosen team in the precisionStartList, one row
        /// per class on the registration. The renderer rebuilds the HTML so the published
        /// page reflects the new placement immediately. Refuses when the chosen team is
        /// at MaxShootersPerTeam capacity to keep the cashier from over-booking.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> AssignWalkInToStartListTeam([FromBody] AssignWalkInToStartListTeamRequest request)
        {
            try
            {
                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(request.CompetitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized) return Json(new { success = false, message = "Access denied" });

                // Via anmälningslagringen — och anmälan måste höra till tävlingen i begäran.
                var registration = _registrations.Get(request.CompetitionId, request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte." });

                var classes = registration.Classes;
                if (classes.Count == 0)
                    return Json(new { success = false, message = "Anmälan saknar klass." });

                var memberId = registration.MemberId;
                var memberName = registration.MemberName ?? "";
                var clubIdReg = registration.ClubId;
                var clubName = clubIdReg > 0 ? (_clubService.GetClubNameById(clubIdReg) ?? "Okänd klubb") : "Okänd klubb";

                // Use the most recent valid start list, same pick rule as GetOfficialStartList.
                var startLists = _startListRepository.GetStartListsForCompetition(request.CompetitionId)
                    .Where(sl => !string.IsNullOrEmpty(sl.StartListContent) && !sl.StartListContent.Contains("System.Threading.Tasks.Task"))
                    .OrderByDescending(sl => sl.GeneratedDate ?? DateTime.MinValue)
                    .ToList();
                if (startLists.Count == 0)
                    return Json(new { success = false, message = "Ingen startlista finns för denna tävling." });

                var startList = startLists.First();
                var configData = startList.ConfigurationData;
                var config = JsonConvert.DeserializeObject<StartListConfiguration>(configData);
                if (config?.Teams == null)
                    return Json(new { success = false, message = "Startlistan har ingen konfigurationsdata." });

                var team = config.Teams.FirstOrDefault(t => t.TeamNumber == request.TeamNumber);
                if (team == null)
                    return Json(new { success = false, message = $"Skjutlag {request.TeamNumber} finns inte i startlistan." });

                team.Shooters ??= new List<StartListShooter>();

                var maxPer = config.Settings?.MaxShootersPerTeam ?? 30;
                // Trasiga banor tar platser ur kapaciteten och får aldrig få en skytt.
                var brokenLanes = _brokenLanes.Get(request.CompetitionId);
                var firstLane = Math.Max(1, config.Settings?.FirstLane ?? 1);
                var usablePer = StartListTeam.UsableLanes(maxPer, brokenLanes, firstLane);
                if (team.Shooters.Count + classes.Count > usablePer)
                {
                    var remaining = Math.Max(0, usablePer - team.Shooters.Count);
                    return Json(new
                    {
                        success = false,
                        message = remaining == 0
                            ? $"Skjutlag {request.TeamNumber} är fullt ({usablePer} platser)."
                            : $"Skjutlag {request.TeamNumber} har bara {remaining} ledig(a) plats(er) kvar — du försöker boka {classes.Count}."
                    });
                }

                // En rad per klass, på första lediga skjutplats — en lucka efter en skytt som
                // flyttats eller tagits bort, annars sist.
                //
                // ⚠️ Här numrerades tidigare HELA skjutlaget om 1..n "defensivt". Det stängde varje
                // lucka och flyttade alla skyttar efter den till en annan tavla, bara för att någon
                // efteranmäldes vid disken. Position är en skjutplats; se
                // StartListTeam.PlaceInFirstFreePosition.
                foreach (var entry in classes)
                {
                    if (string.IsNullOrEmpty(entry.Class)) continue;
                    team.PlaceInFirstFreePosition(new StartListShooter
                    {
                        Name = memberName,
                        Club = clubName,
                        WeaponClass = entry.Class,
                        MemberId = memberId
                    }, maxPer, brokenLanes, firstLane);

                    if (!team.WeaponClasses.Contains(entry.Class))
                        team.WeaponClasses.Add(entry.Class);
                }
                team.WeaponClasses = team.WeaponClasses.OrderBy(c => c).ToList();
                team.ShooterCount = team.Shooters.Count;

                var competitionName = competition.Name ?? "";
                var newConfig = JsonConvert.SerializeObject(config);
                var newHtml = await _startListRenderer.GenerateStartListHtml(config, competitionName);
                var saved = _startLists.Update(startList.Id, r =>
                {
                    r.ConfigurationData = newConfig;
                    r.StartListContent = newHtml;
                });
                if (saved == null)
                    return Json(new { success = false, message = "Kunde inte spara startlistan." });

                return Json(new
                {
                    success = true,
                    teamNumber = team.TeamNumber,
                    addedShooters = classes.Count
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Transfer a registration from one member to another. Used when shooter A can't make
        /// it and shooter B takes their spot at the desk. Updates the registration in-place
        /// (preserving its id, classes, and any results-entry data linked by registrationId)
        /// and re-points every linked invoice to the new member, so the cashier doesn't have
        /// to delete + recreate (which would orphan the original payment).
        ///
        /// Auth: same four-tier rule as the rest of the per-competition surface.
        /// Conflict: refuses if the target member already has their own registration.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> TransferRegistration([FromBody] TransferRegistrationRequest request)
        {
            try
            {
                if (request == null || request.RegistrationId <= 0 || request.ToMemberId <= 0)
                    return Json(new { success = false, message = "Ogiltiga parametrar." });

                var registration = _registrations.GetById(request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan kunde inte hittas." });

                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;
                if (competition == null)
                    return Json(new { success = false, message = "Tävlingen kunde inte hittas." });

                // Four-tier auth
                bool authorized = await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                // Resolve the new member
                var toMember = _memberService.GetById(request.ToMemberId);
                if (toMember == null)
                    return Json(new { success = false, message = "Mottagande medlem kunde inte hittas." });

                var fromMemberId = registration.MemberId;
                var fromMemberName = registration.MemberName ?? "";
                if (fromMemberId == request.ToMemberId)
                    return Json(new { success = false, message = "Anmälan är redan kopplad till denna medlem." });

                // Conflict guard: target member can't already be registered for this competition
                var existing = _registrations.FindForMember(competitionId, request.ToMemberId);
                if (existing != null && existing.Id != registration.Id)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"{toMember.Name} är redan anmäld till denna tävling. Slå ihop manuellt eller välj en annan mottagare."
                    });
                }

                // Resolve the new member's club for the registration's clubId field
                var toClubId = 0;
                var toClubIdStr = toMember.GetValue<string>("primaryClubId");
                if (!string.IsNullOrEmpty(toClubIdStr)) int.TryParse(toClubIdStr, out toClubId);
                var toClubName = toClubId > 0 ? _clubService.GetClubNameById(toClubId) : null;

                // Update the registration in-place. Don't touch shootingClasses or
                // registrationDate — the spot, classes, and date all transfer to the new
                // shooter as-is. (The storage renames the node after the new shooter.)
                // "Utanför mästerskapet" är ett beslut om DEN HÄR skytten, inte om platsen: det följer inte med till mottagaren. Rensas FÖRE
                // flytten så att beslutsloggen (Reason 'transferred') får den förra skytten som medlem.
                _registrations.ClearOutOfCompetition(registration.CompetitionId, registration.Id, "transferred");

                registration.MemberId = request.ToMemberId;
                registration.MemberName = toMember.Name ?? "";
                if (toClubId > 0) registration.ClubId = toClubId;
                _registrations.Save(registration);

                // Re-point every linked invoice. Each invoice's audit history gets a
                // Transferred row capturing both the from and to members so the trail
                // stays intact even after the invoice's own memberName/memberId are
                // overwritten.
                var (actorId, actorName) = await GetCurrentActorAsync();
                var invoices = GetAllInvoicesForRegistration(competition, request.RegistrationId);
                foreach (var inv in invoices)
                {
                    inv.SetValue("memberId", request.ToMemberId.ToString());
                    inv.SetValue("memberName", toMember.Name ?? "");
                    var saveInv = _contentService.Save(inv);
                    if (saveInv.Success)
                    {
                        _contentService.Publish(inv, new[] { "*" }, -1);
                        await _auditService.LogAsync(
                            invoiceId: inv.Id,
                            competitionId: competitionId,
                            eventType: HpskSite.Models.InvoicePaymentEventTypes.Transferred,
                            byMemberId: actorId,
                            byMemberName: actorName,
                            amount: inv.GetValue<decimal>("totalAmount"),
                            reference: inv.GetValue<string>("invoiceNumber"),
                            notes: $"Betalningsunderlag överfört från {fromMemberName} (id {fromMemberId}) till {toMember.Name} (id {request.ToMemberId})");
                    }
                }

                return Json(new
                {
                    success = true,
                    message = $"Anmälan överförd från {fromMemberName} till {toMember.Name}.",
                    registrationId = registration.Id,
                    invoicesUpdated = invoices.Count
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod vid överföring: " + ex.Message });
            }
        }

        /// <summary>
        /// Arrangörens beslut "Utanför mästerskapet" för EN klassrad (utanför-mästerskapet, S5). Enda skrivvägen —
        /// skytten kan aldrig skicka eller ta bort det, och <c>Save</c> rör det aldrig. Value null tar bort beslutet (då gäller
        /// förslaget). Svarar med skälet när det inte går:
        /// <list type="bullet">
        /// <item>tävlingen använder inte beteendet (inget mästerskap, inte fält/MagnumFält) — då skrivs ingenting, så att en
        /// tävling där flaggan inte har någon mening inte kan få flaggor;</item>
        /// <item>mästerskapet gäller inte klassens vapengrupp (där finns ingen mästerskapsplacering att stå utanför);</item>
        /// <item>listan är publicerad — den är fast och ändras bara via "Rätta listan";</item>
        /// <item>skytten ingår i ett lag (Stefan 2026-11-04: en skytt utanför mästerskapet får inte ingå i lag) — ta ur laget först.</item>
        /// </list>
        /// Prövas av arrangörens behörighet (inte bemanningens "Ge behörighet").
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("HasCompetitionOrganiserAccessAsync(tävlingen): arrangörens behörighet, inte bemanningens")]
        public async Task<IActionResult> SetOutOfCompetition([FromBody] SetOutOfCompetitionRequest request)
        {
            try
            {
                if (request == null || request.RegistrationId <= 0 || string.IsNullOrWhiteSpace(request.ClassKey))
                    return Json(new { success = false, message = "Ogiltig begäran." });

                var registration = _registrations.GetById(request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte." });

                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                if (!await _authService.HasCompetitionOrganiserAccessAsync(competitionId))
                    return Json(new { success = false, message = "Du har inte behörighet." });

                var rule = HpskSite.CompetitionTypes.Common.ChampionshipRule.For(competition);
                if (!rule.OutOfCompetitionApplies)
                    return Json(new { success = false, message = "Den här tävlingen använder inte \"Utanför mästerskapet\"." });
                if (!rule.AppliesToClass(request.ClassKey))
                    return Json(new { success = false, message = "Mästerskapet gäller inte den här vapengruppen, så det finns ingen mästerskapsplacering att stå utanför." });
                switch (_outOfCompetitionLock.Reason(competition))
                {
                    case HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReason.ResultsPublished:
                        // Rätta-flödet ("Flytta utanför mästerskapet") finns bara för fält; i precisionsfamiljen avpublicerar arrangören, ändrar och publicerar igen.
                        return Json(new
                        {
                            success = false,
                            message = HpskSite.CompetitionTypes.Common.OutOfCompetitionLock.IsPrecisionFamily(competition.TypeId)
                                ? "Resultatlistan är publicerad. Avpublicera den först på Resultat-fliken, ändra, och publicera igen."
                                : "Resultatlistan är publicerad och ändras bara via Resultat-fliken (Rätta listan, \"Flytta utanför mästerskapet\")."
                        });
                    case HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReason.FinalsBuilt:
                        return Json(new { success = false, message = "Finalstartlistan är redan byggd. En skytt utanför mästerskapet får inte stå i finalen, så vilka som är utanför kan inte ändras nu. Bygg om finalstartlistan först." });
                    case HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReason.QualifyingFrozen:
                        return Json(new { success = false, message = "En kvalgrupp är låst inför finalen. Lås upp gruppen först, så att finalisterna räknas om efter ändringen." });
                }

                if (request.Value == true)
                {
                    var team = (await _teamService.GetTeamsForCompetitionAsync(competitionId))
                        .FirstOrDefault(t => t.Members.Any(m => m.MemberId == registration.MemberId));
                    if (team != null)
                        return Json(new
                        {
                            success = false,
                            message = $"{registration.MemberName} ingår i laget {team.Team.TeamName}. Ta ur laget först — en skytt utanför mästerskapet får inte ingå i ett lag."
                        });
                }

                var currentMember = await _memberManager.GetCurrentMemberAsync();
                var decidedBy = currentMember == null ? (int?)null : _memberService.GetByEmail(currentMember.Email ?? "")?.Id;

                var outcome = _registrations.SetOutOfCompetition(competitionId, registration.Id, request.ClassKey, request.Value, decidedBy, "organiser");
                return outcome switch
                {
                    HpskSite.Services.Registrations.OutOfCompetitionOutcome.RegistrationNotFound =>
                        Json(new { success = false, message = "Anmälan hittades inte." }),
                    HpskSite.Services.Registrations.OutOfCompetitionOutcome.ClassNotFound =>
                        Json(new { success = false, message = "Anmälan har ingen sådan klass." }),
                    _ => Json(new { success = true, changed = outcome == HpskSite.Services.Registrations.OutOfCompetitionOutcome.Changed })
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SetOutOfCompetition failed for registration {RegistrationId}", request?.RegistrationId);
                return Json(new { success = false, message = "Ett fel uppstod." });
            }
        }

        /// <summary>
        /// Toggle the at-the-desk attendance state on a registration (item #9). The flag
        /// lives on the registration document so it persists across page reloads and is
        /// visible to anyone reading the registrations table — no SQL migration needed.
        /// Auth: same four-tier rule as the rest of the per-competition surface.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> SetCheckedIn([FromBody] SetCheckedInRequest request)
        {
            try
            {
                var registration = _registrations.GetById(request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte." });

                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                registration.IsCheckedIn = request.CheckedIn;
                _registrations.Save(registration);

                return Json(new { success = true, isCheckedIn = request.CheckedIn });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// The four-tier desk authorization used across the Anmälningar surface: site admin,
        /// competition manager, club admin/skjutledare of the hosting club, or — when the
        /// competition is REGION-hosted (clubId unset, the SM shape) — a regional admin of the
        /// organising krets. The region branch is not optional: without it an SM locks out the
        /// very krets running it, a bug that has been fixed piecemeal several times already.
        /// </summary>
        /// <remarks>C3-planen S2: personalregeln i <see cref="AdminAuthorizationService.HasCompetitionStaffAccessAsync"/>,
        /// på det sparade läget som ytan alltid läst. <paramref name="competition"/> behövs inte längre.</remarks>
        private Task<bool> CanManageCompetitionDeskAsync(HpskSite.Models.Competitions.CompetitionInfo competition, int competitionId) =>
            _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);

        /// <summary>
        /// Remove ONE orphaned start-list row: a shooter standing in a class they hold no
        /// registration for. Usually the registration's class was changed after the list was
        /// generated, so the old row stayed behind.
        ///
        /// This exists because the coverage panel NAMED those rows and offered no way to fix them.
        /// Visible-but-not-actionable is the same criticism we levelled at the old krets invoice
        /// page — and worse here, because the row could not be cleared by hand either: the start-list
        /// editor refuses to remove a shooter who has results, and those results are unreachable
        /// once the registration for that class is gone.
        ///
        /// ⚠️ Scoped to ONE class on purpose. A shooter can legitimately hold a place in C1 while
        /// their A1 row is the orphan; clearing the shooter wholesale would delete a start they are
        /// entitled to.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> RemoveOrphanStartListRow([FromBody] OrphanStartListRowRequest request)
        {
            try
            {
                if (request == null || request.CompetitionId <= 0 || request.MemberId <= 0
                    || string.IsNullOrWhiteSpace(request.ShootingClass))
                    return Json(new { success = false, message = "Ogiltig begäran." });

                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävlingen hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, request.CompetitionId))
                    return Json(new { success = false, message = "Du har inte behörighet." });

                // Re-derive the orphan status server-side. The client's list can be seconds stale,
                // and this DELETES: if a registration exists for that class the row is a legitimate
                // start and must not be removed by a button meant for cleaning up leftovers.
                var coverage = await _coverageService.BuildAsync(competition);
                var isOrphan = coverage.OnListWithoutRegistration.Any(o =>
                    o.MemberId == request.MemberId
                    && string.Equals(
                        HpskSite.Services.StartListCoverage.CoverageKeys.Canonical(o.ShootingClass),
                        HpskSite.Services.StartListCoverage.CoverageKeys.Canonical(request.ShootingClass),
                        StringComparison.OrdinalIgnoreCase));

                if (!isOrphan)
                    return Json(new
                    {
                        success = false,
                        message = "Raden hör till en giltig anmälan och togs inte bort. "
                                + "Ladda om sidan — täckningen kan ha ändrats sedan listan visades."
                    });

                var outcome = await _startListCleanupService.CleanupAsync(
                    competition, request.MemberId, request.ShootingClass);

                if (outcome.SlotsFreed == 0 && outcome.ResultRowsDeleted == 0 && !outcome.Regenerated)
                    return Json(new { success = false, message = "Ingenting kunde tas bort — kontrollera startlistan manuellt." });

                var parts = new List<string>();
                if (outcome.Regenerated) parts.Add("Startlistan byggdes om.");
                else if (outcome.SlotsFreed > 0) parts.Add($"Tog bort {outcome.SlotsFreed} rad{(outcome.SlotsFreed == 1 ? "" : "er")} från startlistan.");
                if (outcome.ResultRowsDeleted > 0) parts.Add($"Tog bort {outcome.ResultRowsDeleted} resultatrad{(outcome.ResultRowsDeleted == 1 ? "" : "er")}.");

                return Json(new
                {
                    success = true,
                    message = string.Join(" ", parts),
                    warnings = outcome.Warnings,
                    slotsFreed = outcome.SlotsFreed,
                    resultRowsDeleted = outcome.ResultRowsDeleted
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing orphan start-list row for competition {CompetitionId} member {MemberId}", request?.CompetitionId, request?.MemberId);
                return Json(new { success = false, message = "Ett fel uppstod." });
            }
        }

        /// <summary>
        /// Where a shooter currently stands on the start list, for the delete-confirmation warning.
        ///
        /// The point is that the confirm dialog can say what deleting will actually do. A bare "är du
        /// säker?" hides the consequence that matters: a published start list is about to change, and
        /// results already entered for this shooter are about to go.
        ///
        /// Read-only. Springskytte has its own equivalent (`Springskytte/GetStartListMembership`).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetRegistrationPlacement(int competitionId, int memberId)
        {
            try
            {
                if (competitionId <= 0 || memberId <= 0)
                    return Json(new { success = false, message = "Ogiltig begäran." });

                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävlingen hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, competitionId))
                    return Json(new { success = false, message = "Du har inte behörighet." });

                var placements = await _startListCleanupService.DescribePlacementsAsync(competition, memberId);

                return Json(new
                {
                    success = true,
                    placements = placements.Select(pl => new
                    {
                        listName = pl.ListName,
                        where = pl.Where,
                        startTime = pl.StartTime,
                        shootingClass = pl.ShootingClass,
                        isPublished = pl.IsPublished
                    }),
                    anyPublished = placements.Any(pl => pl.IsPublished)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading start-list placement for competition {CompetitionId} member {MemberId}", competitionId, memberId);
                return Json(new { success = false, message = "Ett fel uppstod." });
            }
        }

        /// <summary>
        /// Start-list COVERAGE: which registered starts have nowhere to start from.
        ///
        /// This exists because nothing on the precision family or Fältskytte ever said so. A shooter
        /// could be registered, invoiced and completely absent from the start list, and the first
        /// person to notice was the shooter, on the day. Springskytte got this after the 2026-08-05
        /// desk run found 43 A-starts without a start time behind a screen that looked finished;
        /// the same silence was left everywhere else.
        ///
        /// Read-only and safe to poll. Discipline dispatch lives in StartListCoverageService — do not
        /// branch on competitionType here.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetStartListCoverage(int competitionId)
        {
            try
            {
                if (competitionId <= 0) return Json(new { success = false, message = "Ogiltig begäran." });

                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävlingen hittades inte." });

                // Goes through the shared desk check, which carries the club-vs-region host rule —
                // an SM is region-hosted (clubId unset) and a hand-written clubId check locks the
                // organising krets out of its own competition.
                if (!await CanManageCompetitionDeskAsync(competition, competitionId))
                    return Json(new { success = false, message = "Du har inte behörighet att se startlistans täckning." });

                var coverage = await _coverageService.BuildAsync(competition);

                return Json(new
                {
                    success = true,
                    supported = coverage.Supported,
                    unitLabel = coverage.UnitLabel,
                    hasAnyStartList = coverage.HasAnyStartList,
                    individuals = new
                    {
                        total = coverage.Total,
                        placed = coverage.Placed,
                        missing = coverage.Missing,
                        byWeapon = coverage.ByWeapon.Select(g => new
                        {
                            weaponClass = g.WeaponClass,
                            total = g.Total,
                            placed = g.Placed,
                            missing = g.Missing.Select(m => new
                            {
                                memberId = m.MemberId,
                                name = m.Name,
                                club = m.Club,
                                shootingClass = m.ShootingClass
                            })
                        })
                    },
                    // The mirror fault. Reporting only unplaced starts made these invisible: the
                    // organiser finds the shooter ON the list (under another class) and writes the
                    // warning off as wrong.
                    onListWithoutRegistration = coverage.OnListWithoutRegistration.Select(m => new
                    {
                        memberId = m.MemberId,
                        name = m.Name,
                        club = m.Club,
                        shootingClass = m.ShootingClass
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error building start-list coverage for competition {CompetitionId}", competitionId);
                return Json(new { success = false, message = "Ett fel uppstod." });
            }
        }

        /// <summary>
        /// Contact + context card for one registered shooter, opened from the row's Åtgärder
        /// menu. Answers the two questions the desk actually asks: "how do I reach this person"
        /// and "why is this row not settled". Deliberately narrow — the Anmälningar row payload
        /// already carries payment/reminder/class state client-side, so this returns only what
        /// the browser cannot already see: member contact details plus the two registration
        /// fields the list endpoint omits (registeredBy, shooterNotes).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetShooterInfo(int competitionId, int registrationId)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, competitionId))
                    return Json(new { success = false, message = "Du har inte behörighet att se skyttens uppgifter." });

                // A registrationId belonging to some other competition must not be readable
                // through a competitionId this user happens to be authorized for — the store's
                // Get(competition, id) answers null for exactly that.
                var registration = _registrations.Get(competitionId, registrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte i denna tävling." });

                var memberId = registration.MemberId;
                var member = memberId > 0 ? _memberService.GetById(memberId) : null;

                string Val(string alias) =>
                    member != null && member.HasProperty(alias)
                        ? (member.GetValue<string>(alias) ?? "").Trim()
                        : "";

                // Club: the registration's own clubId wins (a shooter may enter for a club other
                // than their primary one); fall back to the member's primary club.
                var clubName = "";
                var clubId = 0;
                var regClubId = registration.ClubId;
                if (regClubId > 0)
                {
                    clubName = _clubService.GetClubNameById(regClubId) ?? "";
                    if (!string.IsNullOrEmpty(clubName)) clubId = regClubId;
                }
                if (string.IsNullOrEmpty(clubName))
                {
                    var primary = Val("primaryClubId");
                    if (!string.IsNullOrEmpty(primary) && int.TryParse(primary, out var pcid))
                    {
                        clubName = _clubService.GetClubNameById(pcid) ?? "";
                        if (!string.IsNullOrEmpty(clubName)) clubId = pcid;
                    }
                }

                // Links to the club's and its krets's pages, so the desk can jump straight to
                // contact details or the krets's own page. The tree IS the region — clubs live at
                // regionalPage > clubsPage > club — so the grandparent gives the krets without
                // going via the regionalFederation code. Unpublished/moved clubs simply yield no
                // link and the name renders as plain text.
                string clubUrl = "", regionName = "", regionUrl = "";
                try
                {
                    var clubNode = clubId > 0 ? UmbracoContext.Content?.GetById(clubId) : null;
                    if (clubNode != null && clubNode.ContentType.Alias == "club")
                    {
                        clubUrl = clubNode.Url();

                        var regionNode = clubNode.Parent?.Parent;
                        if (regionNode != null && regionNode.ContentType.Alias == "regionalPage")
                        {
                            regionName = regionNode.Value<string>("regionName") ?? regionNode.Name ?? "";
                            regionUrl = regionNode.Url();
                        }
                    }
                }
                catch { /* links are a convenience; the names still render without them */ }

                return Json(new
                {
                    success = true,
                    shooter = new
                    {
                        memberId,
                        name = string.IsNullOrEmpty(registration.MemberName) ? member?.Name ?? "" : registration.MemberName,
                        email = member?.Email ?? "",
                        phone = Val("phoneNumber"),
                        clubName,
                        clubUrl,
                        regionName,
                        regionUrl,
                        // Anhörig och målsman följer INTE med här — de hämtas bakom en knapp
                        // (GetShooterNextOfKin), så att varje läsning är ett val och loggas.
                        memberMissing = member == null
                    },
                    registration = new
                    {
                        id = registration.Id,
                        registeredBy = registration.RegisteredBy ?? "",
                        shooterNotes = registration.ShooterNotes ?? ""
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Närmast anhörig och målsman för en anmäld skytt — bakom knappen "Visa anhörig och
        /// målsman" på skyttens kort. Tävlingens funktionärer (samma behörighet som kortet), och
        /// bara för den som anmälan faktiskt gäller. Varje läsning loggas.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("tävlingens sekretariat: CanManageCompetitionDeskAsync prövas först, anmälan prövas mot tävlingen")]
        public async Task<IActionResult> GetShooterNextOfKin(int competitionId, int registrationId)
        {
            var competition = _competitions.GetSaved(competitionId);
            if (competition == null || !await CanManageCompetitionDeskAsync(competition, competitionId))
                return Json(new { success = false, message = "Du har inte behörighet att se de här uppgifterna." });

            // Ett anmälnings-id i en annan tävling ger null — samma skydd som i GetShooterInfo.
            var registration = _registrations.Get(competitionId, registrationId);
            if (registration == null || registration.MemberId <= 0)
                return Json(new { success = false, message = "Anmälan hittades inte i denna tävling." });

            var info = await _nextOfKin.ReadForCompetition(registration.MemberId, competitionId);
            if (info == null)
                return Json(new { success = false, message = "Medlemsposten kunde inte hittas." });

            return Json(new { success = true, data = info });
        }

        /// <summary>
        /// Record the shooter's wish for an early/late start, per class. Opened from the row's
        /// Åtgärder menu, because the wishes arrive one shooter at a time by mail.
        ///
        /// <para>Deliberately its OWN endpoint rather than a field on UpdateCompetitionRegistration:
        /// that one recomputes the fee, patches or creates a top-up invoice and runs capacity/slot
        /// validation. Recording a harmless wish must not put the organiser one Spara away from
        /// issuing an invoice. This writes StartPreference and nothing else.</para>
        ///
        /// <para>The wish is consumed when a start list is GENERATED (see the Springskytte
        /// generator's sort). It never moves a shooter who already has a start time — the caller
        /// is told as much so the organiser can decide about regenerating.</para>
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetStartPreference([FromBody] SetStartPreferenceRequest request)
        {
            try
            {
                if (request == null || request.RegistrationId <= 0)
                    return Json(new { success = false, message = "Ogiltig begäran." });

                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, request.CompetitionId))
                    return Json(new { success = false, message = "Du har inte behörighet att ändra önskemål om starttid." });

                // Same guard as GetShooterInfo: a registration belonging to another competition
                // must not be writable through a competitionId this user happens to be authorized for.
                var registration = _registrations.Get(request.CompetitionId, request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte i denna tävling." });

                var wanted = (request.Preferences ?? new List<StartPreferenceEntry>())
                    .Where(p => !string.IsNullOrWhiteSpace(p.Class))
                    .GroupBy(p => p.Class!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        g => g.Key,
                        g => HpskSite.Models.StartPreference.Normalize(g.First().Preference),
                        StringComparer.OrdinalIgnoreCase);

                if (wanted.Count == 0)
                    return Json(new { success = false, message = "Inga klasser angavs." });

                // The store reads every stored form. A legacy single-class registration comes back
                // with ClassesFromLegacyScalar set and is written back in that same scalar form, so
                // the shape of an old registration is not silently changed by recording a wish.
                var existing = registration.Classes;
                if (existing.Count == 0)
                    return Json(new { success = false, message = "Anmälan saknar klass." });

                {
                    // Only StartPreference is touched. Class and TeamNumber are carried through
                    // untouched so this can never reshuffle a direktplacering slot.
                    var unknown = wanted.Keys
                        .Where(k => !existing.Any(c => string.Equals(c.Class?.Trim(), k, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    if (unknown.Count > 0)
                        return Json(new { success = false, message = $"Anmälan saknar klassen {string.Join(", ", unknown.Select(HpskSite.Models.ShootingClasses.DisplayName))}." });

                    foreach (var entry in existing)
                    {
                        if (wanted.TryGetValue(entry.Class?.Trim() ?? "", out var pref))
                            entry.StartPreference = pref;
                    }
                }

                _registrations.Save(registration);

                return Json(new
                {
                    success = true,
                    preferences = wanted.Select(kv => new { @class = kv.Key, preference = kv.Value })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Fältskytte: sätt eller ta bort "måste gå i samma patrull som" per klass (en klubbkamrat). Eget smalt endpoint av samma skäl som SetStartPreference:
        /// det skriver JoinMemberId och inget annat, och kan aldrig ändra avgift, plats eller klasser. Reglerna prövas av <see cref="HpskSite.Models.Registrations.RegistrationJoinRule"/>
        /// mot den ANMÄLDAS klubb (inte administratörens). Gäller vid nästa nybygge av startlistan.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetJoinWith([FromBody] SetJoinWithRequest request)
        {
            try
            {
                if (request == null || request.RegistrationId <= 0)
                    return Json(new { success = false, message = "Ogiltig begäran." });
                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });
                if (!string.Equals(competition.CompetitionType, "Faltskytte", StringComparison.OrdinalIgnoreCase))
                    return Json(new { success = false, message = "Att gå i samma patrull som någon annan gäller bara fältskytte." });
                if (!await CanManageCompetitionDeskAsync(competition, request.CompetitionId))
                    return Json(new { success = false, message = "Du har inte behörighet att ändra vem skytten ska gå med." });
                var registration = _registrations.Get(request.CompetitionId, request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte i denna tävling." });

                var wanted = (request.Joins ?? new List<JoinWithEntry>())
                    .Where(j => !string.IsNullOrWhiteSpace(j.Class))
                    .GroupBy(j => j.Class!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().MemberId, StringComparer.OrdinalIgnoreCase);
                if (wanted.Count == 0) return Json(new { success = false, message = "Inga klasser angavs." });

                var unknown = wanted.Keys.Where(k => !registration.Classes.Any(c => string.Equals(c.Class?.Trim(), k, StringComparison.OrdinalIgnoreCase))).ToList();
                if (unknown.Count > 0)
                    return Json(new { success = false, message = $"Anmälan saknar klassen {string.Join(", ", unknown.Select(HpskSite.Models.ShootingClasses.DisplayName))}." });

                int ClubOf(HpskSite.Models.Registrations.RegistrationRecord r) => r.ClubId > 0 ? r.ClubId : _memberClubService.GetPrimaryClubId(_memberService.GetById(r.MemberId));
                string NameOf(int id) => _memberService.GetById(id)?.Name ?? "Den personen";
                var all = _registrations.List(request.CompetitionId);
                foreach (var entry in registration.Classes)
                {
                    if (!wanted.TryGetValue(entry.Class?.Trim() ?? "", out var memberId)) continue;
                    if (memberId <= 0) { entry.JoinMemberId = null; continue; }
                    var error = HpskSite.Models.Registrations.RegistrationJoinRule.Check(registration, entry.Class ?? "", memberId, all, ClubOf, NameOf);
                    if (error != null) return Json(new { success = false, message = error });
                    entry.JoinMemberId = memberId;
                }
                _registrations.Save(registration);
                return Json(new { success = true, joins = registration.Classes.Select(c => new { @class = c.Class, memberId = c.JoinMemberId }) });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Resolve a payment reference from a bank statement to something on the Anmälningar tab.
        ///
        /// Individual invoices are numbered "{competitionId}-{memberId}-{seq}" and appear on the
        /// registration row, so the plain text search finds them. A SAMLINGSFAKTURA is numbered
        /// "{competitionId}-club-{clubId}-{seq}" and belongs to a PARENT invoice that is not a
        /// registration at all — the rows underneath it carry their own child numbers. So the club
        /// reference the cashier reads off the bank receipt matches literally nothing in the table,
        /// which is what she reported: the search silently returns no rows.
        ///
        /// This resolves the reference server-side and hands back the registrations the payment
        /// covers, so pasting the bank reference lands her on exactly the rows it settles.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> LookupPaymentReference(int competitionId, string reference)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, competitionId))
                    return Json(new { success = false, message = "Du har inte behörighet." });

                var wanted = (reference ?? "").Trim();
                if (wanted.Length < 3)
                    return Json(new { success = true, kind = "notfound" });

                // A reference always starts with the competition id. When it starts with a DIFFERENT
                // one the cashier is looking at another competition's payment — say which, rather than
                // letting her conclude the payment has vanished.
                var leading = wanted.Split('-').FirstOrDefault() ?? "";
                if (int.TryParse(leading, out var refCompId) && refCompId != competitionId)
                {
                    var other = _contentService.GetById(refCompId);
                    return Json(new
                    {
                        success = true,
                        kind = "othercompetition",
                        reference = wanted,
                        otherCompetitionId = refCompId,
                        otherCompetitionName = other?.Name ?? "",
                        message = other != null
                            ? $"Referensen gäller tävlingen \"{other.Name}\", inte den här."
                            : $"Referensen gäller tävling {refCompId}, inte den här."
                    });
                }

                var invoicesHub = InvoiceHubs.Hub(competitionId);
                if (invoicesHub == null)
                    return Json(new { success = true, kind = "notfound" });

                var invoices = _contentService.GetPagedChildren(invoicesHub.Id, 0, 1000, out _)
                    .Where(x => x.ContentType.Alias == "registrationInvoice")
                    .ToList();

                var match = invoices.FirstOrDefault(x =>
                    string.Equals((x.GetValue<string>("invoiceNumber") ?? "").Trim(), wanted,
                        StringComparison.OrdinalIgnoreCase));

                if (match == null)
                {
                    // Before reporting nothing, look in the recycle bin. Cancelling a samlingsfaktura
                    // only sets paymentStatus=Cancelled (CancelUnpaidParent) and leaves it under the
                    // hub, so a trashed invoice got there by a manual delete in the backoffice. The
                    // club has still paid against that reference, so "fakturan har raderats" is a far
                    // more useful answer than "hittade ingen faktura" — and it is recoverable.
                    var trashed = FindTrashedInvoiceByNumber(wanted);
                    if (trashed != null)
                    {
                        return Json(new
                        {
                            success = true,
                            kind = "trashed",
                            invoiceId = trashed.Id,
                            reference = wanted,
                            payerName = trashed.GetValue<string>("memberName") ?? "",
                            totalAmount = trashed.GetValue<decimal>("totalAmount"),
                            paymentStatus = (trashed.GetValue<string>("paymentStatus") ?? "").Trim(),
                            isConsolidated = string.Equals(
                                (trashed.GetValue<string>("invoiceKind") ?? "").Trim(), "consolidated",
                                StringComparison.OrdinalIgnoreCase)
                        });
                    }

                    return Json(new { success = true, kind = "notfound" });
                }

                var kind = (match.GetValue<string>("invoiceKind") ?? "").Trim();
                var status = (match.GetValue<string>("paymentStatus") ?? "").Trim();

                if (!string.Equals(kind, "consolidated", StringComparison.OrdinalIgnoreCase))
                {
                    // An ordinary invoice — the row is already in the table; hand back its
                    // registration so the client can highlight rather than report nothing found.
                    return Json(new
                    {
                        success = true,
                        kind = "individual",
                        invoiceId = match.Id,
                        reference = wanted,
                        memberName = match.GetValue<string>("memberName") ?? "",
                        registrationId = match.GetValue<int>("registrationId"),
                        paymentStatus = status,
                        totalAmount = match.GetValue<decimal>("totalAmount")
                    });
                }

                // Samlingsfaktura: walk parent → covered child invoices → what each one settles.
                //
                // A child is NOT necessarily an individual registration. Team/stafett invoices carry
                // memberId "team-{teamId}" and live in the Lag card, not the individuals table — a real
                // samlingsfaktura on the SM seed covers seven of them and zero registrations. Splitting
                // the ids here is what stops the client claiming "shows the 7 anmälningar" over an
                // empty table. `registrationId` alone can't be trusted for this: team invoices carry a
                // non-zero value in it that is not a registration node id.
                var coveredInvoiceIds = _consolidatedService.ReadCoveredIds(match);
                var byId = invoices.ToDictionary(x => x.Id);
                var registrationIds = new List<int>();
                var teamIds = new List<int>();
                var otherCount = 0;
                var children = new List<object>();
                foreach (var childId in coveredInvoiceIds)
                {
                    if (!byId.TryGetValue(childId, out var child)) continue;

                    var childMemberId = (child.GetValue<string>("memberId") ?? "").Trim();
                    var regId = child.GetValue<int>("registrationId");
                    string target;
                    int teamId = 0;

                    if (childMemberId.StartsWith("team-", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(childMemberId.Substring(5), out teamId) && teamId > 0)
                    {
                        target = "team";
                        teamIds.Add(teamId);
                    }
                    else if (regId > 0)
                    {
                        target = "registration";
                        registrationIds.Add(regId);
                    }
                    else
                    {
                        target = "other";
                        otherCount++;
                    }

                    children.Add(new
                    {
                        invoiceId = child.Id,
                        invoiceNumber = child.GetValue<string>("invoiceNumber") ?? "",
                        memberName = child.GetValue<string>("memberName") ?? "",
                        target,
                        registrationId = target == "registration" ? regId : 0,
                        teamId,
                        amount = child.GetValue<decimal>("totalAmount"),
                        paymentStatus = (child.GetValue<string>("paymentStatus") ?? "").Trim()
                    });
                }

                return Json(new
                {
                    success = true,
                    kind = "consolidated",
                    invoiceId = match.Id,
                    reference = wanted,
                    payerName = match.GetValue<string>("memberName") ?? "",
                    payerClubId = match.GetValue<string>("payerClubId") ?? "",
                    totalAmount = match.GetValue<decimal>("totalAmount"),
                    paymentStatus = status,
                    coveredCount = coveredInvoiceIds.Count,
                    registrationIds,
                    teamIds,
                    otherCount,
                    children
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Find a deleted invoice by its number in the recycle bin. Only ever called on the
        /// not-found path, so the bin scan costs nothing on the normal lookup. Capped, and
        /// swallowing failures, because this is a nicety on top of an already-answered question.
        /// </summary>
        private IContent? FindTrashedInvoiceByNumber(string invoiceNumber)
        {
            bool Matches(IContent x) =>
                x.ContentType.Alias == "registrationInvoice"
                && string.Equals((x.GetValue<string>("invoiceNumber") ?? "").Trim(), invoiceNumber,
                    StringComparison.OrdinalIgnoreCase);

            try
            {
                // Deleted content sits directly under the recycle-bin root, and GetPagedDescendants
                // does NOT resolve against that system node — it returns nothing. GetPagedChildren
                // does. Descendants is still worth a second pass for the nested case (a deleted
                // invoice HUB carries its invoices down with it, one level deeper).
                var binned = _contentService.GetPagedChildren(
                    Umbraco.Cms.Core.Constants.System.RecycleBinContent, 0, 2000, out _);
                var hit = binned.FirstOrDefault(Matches);
                if (hit != null) return hit;

                foreach (var node in binned.Where(n => n.ContentType.Alias != "registrationInvoice"))
                {
                    var nested = _contentService.GetPagedChildren(node.Id, 0, 2000, out _)
                        .FirstOrDefault(Matches);
                    if (nested != null) return nested;
                }
                return null;
            }
            catch (Exception ex)
            {
                // No logger on this controller; the caller already has a correct answer either way.
                return null;
            }
        }

        /// <summary>
        /// Restore a deleted invoice back under its competition's invoice hub, so a payment that
        /// arrived against a since-deleted reference can be settled instead of re-keyed by hand.
        ///
        /// Deliberately narrow: the invoice must be in the recycle bin AND its number must belong to
        /// the competition the caller is authorised for, so this can never be used to pull arbitrary
        /// content out of the bin.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RestoreDeletedInvoice([FromBody] RestoreInvoiceRequest request)
        {
            try
            {
                if (request == null || request.CompetitionId <= 0 || request.InvoiceId <= 0)
                    return Json(new { success = false, message = "Ogiltig begäran." });

                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                if (!await CanManageCompetitionDeskAsync(competition, request.CompetitionId))
                    return Json(new { success = false, message = "Du har inte behörighet." });

                var invoice = _contentService.GetById(request.InvoiceId);
                if (invoice == null || invoice.ContentType.Alias != "registrationInvoice")
                    return Json(new { success = false, message = "Fakturan hittades inte." });

                if (!invoice.Trashed)
                    return Json(new { success = false, message = "Fakturan ligger inte i papperskorgen." });

                // The invoice number carries the competition it belongs to. Without this check the
                // endpoint would restore any deleted invoice to any competition the caller manages.
                var number = (invoice.GetValue<string>("invoiceNumber") ?? "").Trim();
                if (!number.StartsWith($"{request.CompetitionId}-", StringComparison.OrdinalIgnoreCase))
                    return Json(new { success = false, message = "Fakturan hör inte till den här tävlingen." });

                var hub = InvoiceHubs.Hub(request.CompetitionId);
                if (hub == null)
                    return Json(new { success = false, message = "Tävlingen saknar fakturamapp att återställa till." });

                var moved = _contentService.Move(invoice, hub.Id);
                if (!moved.Success)
                    return Json(new { success = false, message = "Kunde inte återställa fakturan." });

                var (actorId, actorName) = (0, "");
                try
                {
                    var current = await _memberManager.GetCurrentMemberAsync();
                    var md = current != null ? _memberService.GetByEmail(current.Email ?? "") : null;
                    if (md != null) { actorId = md.Id; actorName = md.Name ?? ""; }
                }
                catch { /* attribution is best-effort */ }

                _ = _auditService.LogAsync(
                    invoiceId: invoice.Id,
                    competitionId: request.CompetitionId,
                    eventType: HpskSite.Models.InvoicePaymentEventTypes.StatusChanged,
                    byMemberId: actorId,
                    byMemberName: actorName,
                    paymentMethod: null,
                    amount: null,
                    reference: number,
                    notes: "Fakturan återställd från papperskorgen");

                return Json(new { success = true, invoiceNumber = number });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        public class RestoreInvoiceRequest
        {
            public int CompetitionId { get; set; }
            public int InvoiceId { get; set; }
        }

        /// <summary>
        /// List the teams and relays (stafett) registered for a competition, with each one's
        /// payment status, for the "Lag" section of the Anmälningar tab. Discipline-agnostic —
        /// any competition with teams/relay enabled. Team invoices use memberId "team-{teamId}".
        /// Auth: same four-tier rule as the rest of the per-competition desk surface.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetCompetitionTeams(int competitionId)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                var teams = await _teamService.GetTeamsForCompetitionAsync(competitionId);

                // Pre-load team invoices (memberId "team-{id}"). Two different things are read
                // from them, and conflating the two is what made the heading above the lists
                // disagree with the Lag list under it:
                //   • the ACTIONABLE invoice — newest non-cancelled — which the row's status,
                //     amount and buttons refer to, and
                //   • the sum of what has actually been PAID against the team, across every
                //     non-cancelled invoice, which is what the team still owes is measured from.
                // A team with a duplicate invoice (one Paid, one stale Pending — SM Springskytte
                // 2026-08-20) has one of each, so reading only the newest gets the debt wrong in
                // whichever direction the ids happened to fall.
                var teamInvoices = new Dictionary<string, IContent>();
                var teamPaidBilled = new Dictionary<string, decimal>();
                var invoicesHub = InvoiceHubs.Hub(competition.Id);
                if (invoicesHub != null)
                {
                    foreach (var inv in _contentService.GetPagedChildren(invoicesHub.Id, 0, 1000, out _)
                        .Where(c => c.ContentType.Alias == "registrationInvoice")
                        .OrderByDescending(c => c.Id))
                    {
                        var mid = inv.GetValue<string>("memberId") ?? "";
                        if (!mid.StartsWith("team-")) continue;

                        var invStatus = CleanPaymentStatus(inv.GetValue<string>("paymentStatus") ?? "");
                        if (invStatus == "Cancelled") continue;

                        if (!teamInvoices.ContainsKey(mid))
                            teamInvoices[mid] = inv;

                        // BILLED total of the paid invoices, not actualPaidAmount — a cash-rounding
                        // variance is not a debt. Same rule as the individual side
                        // (paidBilledMap in CompetitionController).
                        if (invStatus == "Paid")
                        {
                            teamPaidBilled[mid] = teamPaidBilled.GetValueOrDefault(mid)
                                + inv.GetValue<decimal>("totalAmount");
                        }
                    }
                }

                decimal.TryParse(competition.TeamRegistrationFee ?? "0", out var teamFee);
                decimal.TryParse(competition.StafettRegistrationFee ?? "0", out var stafettFee);

                // Den nya modellen (P3/P4): lagets läge ur liggaren, som anmälningarnas.
                var ledgerTeams = new Dictionary<int, HpskSite.Services.CompetitionFees.FeeItemStatus>();
                var paymentModel = "legacy";
                var feeModels = HttpContext.RequestServices.GetService(typeof(HpskSite.Services.CompetitionFees.CompetitionPaymentModelService))
                    as HpskSite.Services.CompetitionFees.CompetitionPaymentModelService;
                var feeService = HttpContext.RequestServices.GetService(typeof(HpskSite.Services.CompetitionFees.CompetitionFeeService))
                    as HpskSite.Services.CompetitionFees.CompetitionFeeService;
                if (feeModels != null && feeService != null && feeModels.IsLedger(competitionId))
                {
                    paymentModel = "ledger";
                    foreach (var item in feeService.BuildOverview(competitionId).Items
                                 .Where(i => i.ItemType == HpskSite.Models.Ledger.LedgerSourceType.TeamFee))
                        ledgerTeams[item.ItemId] = item.Status;
                }

                var result = teams.Select(t =>
                {
                    var invoiceKey = $"team-{t.Team.Id}";
                    teamInvoices.TryGetValue(invoiceKey, out var inv);
                    var fee = t.Team.IsRelay ? stafettFee : teamFee;
                    string status = inv != null
                        ? CleanPaymentStatus(inv.GetValue<string>("paymentStatus") ?? "Unknown")
                        : (fee > 0 ? "No Invoice" : "No Fee");

                    // What the LAG still owes, defined exactly as for an individual registration:
                    // its fee minus what has been paid against it — never the sum of its Pending
                    // invoice rows. The fee is the debt base; only when the competition carries no
                    // fee for this kind of team do we fall back to what the team was actually
                    // billed, so a legacy team whose fee was later cleared stays collectable
                    // instead of silently reading 0 kr owed.
                    var invoiceAmount = inv?.GetValue<decimal>("totalAmount") ?? 0m;
                    var feeBase = fee > 0 ? fee : invoiceAmount;
                    var paidBilled = teamPaidBilled.GetValueOrDefault(invoiceKey);
                    var outstanding = Math.Max(0m, feeBase - paidBilled);
                    string? feeStatusKey = null, feeStatusLabel = null;
                    if (paymentModel == "ledger" && ledgerTeams.TryGetValue(t.Team.Id, out var fs))
                    {
                        feeStatusKey = fs.Key;
                        feeStatusLabel = HpskSite.Services.CompetitionFees.FeeStatusKeys.Label(fs.Key);
                        status = fs.Key switch
                        {
                            HpskSite.Services.CompetitionFees.FeeStatusKeys.Paid => "Paid",
                            HpskSite.Services.CompetitionFees.FeeStatusKeys.Overpaid => "Paid",
                            HpskSite.Services.CompetitionFees.FeeStatusKeys.Invoiced => "Invoiced",
                            HpskSite.Services.CompetitionFees.FeeStatusKeys.NoFee => "No Fee",
                            _ => "Pending"
                        };
                        paidBilled = fs.Paid + fs.InvoicePaid;
                        outstanding = Math.Max(0m, fs.Fee - paidBilled);
                        inv = null;
                    }

                    return new
                    {
                        id = t.Team.Id,
                        teamName = t.Team.TeamName,
                        teamClass = t.Team.TeamClass,
                        isRelay = t.Team.IsRelay,
                        // clubId (not just the display name) — the desk's roster editor needs it to
                        // pull the club's members for the deltagare picker.
                        clubId = t.Team.ClubId,
                        clubName = t.ClubName ?? "",
                        members = t.Members.Select(m => new { memberId = m.MemberId, name = m.Name, isSpare = m.IsSpare }),
                        memberCount = t.Members.Count,
                        paymentStatus = status,
                        invoiceId = inv?.Id ?? 0,
                        invoiceNumber = inv?.GetValue<string>("invoiceNumber") ?? "",
                        amount = inv != null ? invoiceAmount : fee,
                        // The two figures the summary cards above the lists are built from. Named
                        // like the individual rows' fields and meaning the same thing, so the
                        // client can total both kinds with one rule.
                        paidAmount = paidBilled,
                        outstandingAmount = outstanding,
                        feeStatusKey,
                        feeStatusLabel
                    };
                }).ToList();

                var allTeams = new List<object>(result);
                allTeams.AddRange(NationalDeskTeams(competitionId));
                return Json(new { success = true, teams = allTeams, paymentModel });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Hemortens: värdklubbens föranmälda lag (rikstävlingens <c>NationalTeam</c>) som rader i Lag-kortet på Anmälningar, så att
        /// de syns som lagen på en vanlig tävling. De är NATIONELLA och har ingen faktura: lagavgiften är en lagstart i "Att betala
        /// till förbundet". Radens id är textsorten <c>nat-{id}</c> (aldrig ett tal) så att den inte kan förväxlas med ett vanligt lags id.
        /// Tom lista när tävlingen inte är en rikstävlingsvärd.
        /// </summary>
        private List<object> NationalDeskTeams(int competitionId)
        {
            using var db = DatabaseFactory.CreateDatabase();
            var hostNationalId = db.ExecuteScalar<int>("SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0", competitionId);   // competition-sql-ok: värdtävling, aldrig utkast här
            if (hostNationalId <= 0) return new List<object>();
            var hostClubId = db.ExecuteScalar<int>("SELECT ClubId FROM dbo.Competition WHERE Id = @0", competitionId);   // competition-sql-ok: värdtävling
            var national = HpskSite.Services.Competitions.NationalHostRows.GetCompetition(db, hostNationalId);
            var teams = HpskSite.Services.Competitions.NationalTeamRows.Teams(db, hostNationalId, hostClubId);
            if (teams.Count == 0) return new List<object>();
            var members = HpskSite.Services.Competitions.NationalTeamRows.Members(db, teams.Select(t => t.Id).ToList()).ToLookup(m => m.TeamId);
            var memberIds = members.SelectMany(g => g).Select(m => m.MemberId).Distinct().ToArray();
            var names = memberIds.Length == 0 ? new Dictionary<int, string>() : _memberService.GetAllMembers(memberIds).ToDictionary(m => m.Id, m => m.Name ?? "");
            var clubName = HpskSite.Helpers.ClubNameHelper.Shorten(_clubService.GetClubNameById(hostClubId) ?? $"Klubb {hostClubId}");
            var rows = new List<object>();
            foreach (var t in teams)
            {
                var kind = HpskSite.Services.Competitions.NationalTeamRules.Kind(national?.Discipline, t.TeamKind);
                if (kind == null) continue;
                rows.Add(new
                {
                    id = $"nat-{t.Id}",
                    national = true,
                    named = kind.Named,
                    teamName = HpskSite.Services.Competitions.NationalTeamRules.DisplayName(clubName, kind, t.TeamName),
                    teamClass = kind.Label,
                    isRelay = false,
                    clubId = t.ClubId,
                    clubName,
                    members = members[t.Id].OrderBy(m => m.SortOrder).Select(m => new { memberId = m.MemberId, name = names.GetValueOrDefault(m.MemberId, ""), isSpare = m.IsSpare }).ToList(),
                    memberCount = members[t.Id].Count(),
                    paymentStatus = "National",
                    invoiceId = 0,
                    invoiceNumber = "",
                    amount = (decimal)(national?.FeePerTeam ?? 0),
                    paidAmount = 0m,
                    outstandingAmount = 0m,
                    feeStatusKey = (string?)null,
                    feeStatusLabel = (string?)null
                });
            }
            return rows;
        }

        /// <summary>
        /// Ensure a team/relay has its Pending fee invoice so the cashier can mark it paid
        /// (covers teams created before eager invoicing or with "Betala senare"). Idempotent.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> EnsureTeamInvoice([FromBody] EnsureTeamInvoiceRequest request)
        {
            try
            {
                if (request == null || request.TeamId <= 0 || request.CompetitionId <= 0)
                    return Json(new { success = false, message = "competitionId och teamId krävs." });

                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(request.CompetitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                var invoiceId = await _teamService.EnsureTeamInvoiceAsync(request.CompetitionId, request.TeamId);
                if (invoiceId == 0)
                    return Json(new { success = false, message = "Ingen lagavgift är konfigurerad för denna tävling." });

                var invoice = _contentService.GetById(invoiceId);
                return Json(new
                {
                    success = true,
                    invoiceId,
                    invoiceNumber = invoice?.GetValue<string>("invoiceNumber") ?? invoiceId.ToString(),
                    amount = invoice?.GetValue<decimal>("totalAmount") ?? 0m
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Ensure a registration has an invoice so the cashier can record a payment
        /// (cash/bankgiro/Swish-via-app/etc.) — WITHOUT requiring a Swish number on the
        /// competition. The old desk flow lazily created the invoice via
        /// Swish/GeneratePaymentQR, which bails with "Ingen Swish-nummer är konfigurerad"
        /// when Swish isn't set up, blocking the entirely Swish-independent "Registrera
        /// betalning" action. This endpoint computes the fee via RegistrationFeeCalculator
        /// (single source of truth) and creates the invoice directly.
        ///
        /// Idempotent: if a non-cancelled invoice already exists for the registration it's
        /// returned as-is rather than creating a duplicate.
        /// Auth: same four-tier rule as the rest of the per-competition surface.
        /// </summary>
        /// <summary>
        /// Find every registration on a competition that SHOULD have an invoice but doesn't, and mint
        /// the missing ones. Idempotent — it calls the same single source of truth as
        /// <see cref="EnsureInvoice"/> per registration, so re-running it is harmless.
        ///
        /// Why this needs to exist: the eager invoice for a new registration is created by a BACKGROUND
        /// job (CompetitionController enqueues it ~12 s after the registration publishes) and it is
        /// best-effort — if the app pool recycles inside that window, or content locks are contended
        /// during a registration burst, the job is lost silently. Re-registering does NOT retry it: an
        /// update only reconciles the invoice when the FEE changed, so a registration that lost its
        /// invoice stays without one permanently. Such a registration cannot be paid at all — not
        /// individually and not through a samlingsfaktura, because there is no invoice to select.
        ///
        /// Observed on dev while testing the SM flow: five Springskytte registrations reported their fee
        /// but ended up with no invoice, and no amount of re-registering fixed them.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> EnsureMissingInvoices([FromBody] EnsureMissingInvoicesRequest request)
        {
            try
            {
                if (request == null || request.CompetitionId <= 0)
                    return Json(new { success = false, message = "competitionId krävs." });

                var competition = _competitions.GetSaved(request.CompetitionId);
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                // Same four-tier rule as the rest of the per-competition surface, plus the region path
                // (a region-hosted competition's organiser is the krets).
                bool authorized = await _authService.HasCompetitionStaffAccessAsync(request.CompetitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized) return Json(new { success = false, message = "Access denied" });

                var children = _contentService.GetPagedChildren(request.CompetitionId, 0, 200, out _).ToList();
                var invoicesHub = InvoiceHubs.Hub(request.CompetitionId);

                // Anmälningarna via anmälningslagringen (sajtstrukturen fas 1a).
                var registrations = _registrations.List(request.CompetitionId);

                // A registration counts as covered when ANY non-cancelled invoice references it, either
                // by registrationId or via the legacy relatedRegistrationIds list.
                var covered = new HashSet<int>();
                if (invoicesHub != null)
                {
                    foreach (var inv in _contentService.GetPagedChildren(invoicesHub.Id, 0, 5000, out _)
                                 .Where(c => c.ContentType.Alias == "registrationInvoice"))
                    {
                        var status = (inv.GetValue<string>("paymentStatus") ?? "").Trim().Trim('[', ']').Trim('"');
                        if (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase)) continue;

                        var rid = inv.GetValue<int>("registrationId");
                        if (rid > 0) covered.Add(rid);

                        var related = inv.GetValue<string>("relatedRegistrationIds") ?? "";
                        foreach (System.Text.RegularExpressions.Match m in
                                 System.Text.RegularExpressions.Regex.Matches(related, @"\d+"))
                            if (int.TryParse(m.Value, out var legacyId)) covered.Add(legacyId);
                    }
                }

                int created = 0, alreadyOk = 0, noFee = 0, failed = 0;
                var createdList = new List<object>();
                foreach (var reg in registrations)
                {
                    if (covered.Contains(reg.Id)) { alreadyOk++; continue; }
                    try
                    {
                        var invoice = await _paymentService.EnsureRegistrationInvoiceAsync(request.CompetitionId, reg.Id);
                        if (invoice == null) { noFee++; continue; }   // free registration — nothing owed
                        created++;
                        createdList.Add(new
                        {
                            registrationId = reg.Id,
                            memberName = reg.MemberName ?? "",
                            invoiceNumber = invoice.GetValue<string>("invoiceNumber") ?? "",
                            amount = invoice.GetValue<decimal>("totalAmount")
                        });
                    }
                    catch (Exception ex)
                    {
                        // No ILogger on this controller; the count is reported to the caller instead so a
                        // partial repair is never silent.
                        Console.WriteLine($"EnsureMissingInvoices: registration {reg.Id} failed: {ex.Message}");
                        failed++;
                    }
                }

                InvalidateInvoiceCachesForCompetition();

                var msg = created == 0
                    ? (failed > 0
                        ? $"Inga fakturor kunde skapas ({failed} misslyckades)."
                        : $"Alla anmälningar har redan faktura ({alreadyOk} st"
                          + (noFee > 0 ? $", {noFee} avgiftsfria" : "") + ").")
                    : $"{created} saknad(e) faktura(or) skapades."
                      + (alreadyOk > 0 ? $" {alreadyOk} hade redan." : "")
                      + (noFee > 0 ? $" {noFee} är avgiftsfria." : "")
                      + (failed > 0 ? $" {failed} MISSLYCKADES." : "");

                return Json(new
                {
                    success = true, message = msg,
                    registrations = registrations.Count,
                    created, alreadyOk, noFee, failed,
                    createdInvoices = createdList
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>Drop the admin invoice-list cache so a repaired competition shows up at once.</summary>
        private void InvalidateInvoiceCachesForCompetition()
        {
            try { AppCaches.RuntimeCache.ClearByRegex("^admin_invoices_"); } catch { }
            HpskSite.Services.Hosting.CacheSignals.Notify(HpskSite.Services.Hosting.CacheSignals.Invoices);
        }

        [HttpPost]
        public async Task<IActionResult> EnsureInvoice([FromBody] EnsureInvoiceRequest request)
        {
            try
            {
                if (request == null || request.RegistrationId <= 0)
                    return Json(new { success = false, message = "registrationId krävs." });

                var registration = _registrations.GetById(request.RegistrationId);
                if (registration == null)
                    return Json(new { success = false, message = "Anmälan hittades inte." });

                var competitionId = registration.CompetitionId;
                var competition = competitionId > 0 ? _competitions.GetSaved(competitionId) : null;
                if (competition == null)
                    return Json(new { success = false, message = "Tävling hittades inte." });

                bool authorized = await _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);
                if (!authorized)
                    return Json(new { success = false, message = "Access denied" });

                // Single source of truth — idempotently creates the Pending invoice (or returns
                // the existing one). Returns null only for free registrations / external comps.
                var invoice = await _paymentService.EnsureRegistrationInvoiceAsync(competitionId, request.RegistrationId);
                if (invoice == null)
                    return Json(new { success = false, message = "Ingen anmälningsavgift är konfigurerad för denna tävling." });

                return Json(new
                {
                    success = true,
                    invoiceId = invoice.Id,
                    invoiceNumber = invoice.GetValue<string>("invoiceNumber") ?? invoice.Id.ToString(),
                    amount = invoice.GetValue<decimal>("totalAmount")
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Ett fel uppstod: " + ex.Message });
            }
        }

        /// <summary>
        /// Resolve the current logged-in member to (id, name) for stamping audit rows.
        /// Returns (null, null) when no member is logged in or the lookup fails.
        /// </summary>
        private async Task<(int? id, string? name)> GetCurrentActorAsync()
        {
            try
            {
                var current = await _memberManager.GetCurrentMemberAsync();
                if (current == null) return (null, null);
                var data = _memberService.GetByEmail(current.Email ?? string.Empty);
                if (data == null) return (null, current.Name);
                return (data.Id, data.Name ?? current.Name);
            }
            catch
            {
                return (null, null);
            }
        }

        /// <summary>
        /// The organiser-side gate for a competition's registration data: site admin OR competition
        /// manager OR club admin/skjutledare of the hosting club OR — when the competition is
        /// region-hosted (clubId unset, the SM shape) — a regional admin of that region.
        /// <para>Extracted so the club-vs-region host shape is decided in ONE place. Written out
        /// per-endpoint it has been got wrong repeatedly, always the same way: checking only clubId and
        /// thereby locking the krets out of its own championship.</para>
        /// </summary>
        /// <remarks>C3-planen S2: samma personalregel, se <see cref="CanManageCompetitionDeskAsync"/>.</remarks>
        private Task<bool> CanManageRegistrationsAsync(HpskSite.Models.Competitions.CompetitionInfo competition, int competitionId) =>
            _authService.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);

        /// <summary>
        /// Every e-mail address for a competition's participants, so the organiser can write to them
        /// from their OWN mail program. Deliberately a separate call rather than a column on
        /// GetCompetitionRegistrations: that payload is a hot path rendered on every filter change, and
        /// this needs a member lookup per person that is only wanted when someone asks for it.
        /// <para>Team members are included — on a relay or lag competition they are participants who may
        /// never appear as an individual registration, and leaving them out yields a list that looks
        /// complete and isn't.</para>
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetParticipantEmails(int competitionId)
        {
            if (competitionId <= 0) return Json(new { success = false, message = "competitionId krävs" });
            var competition = _competitions.GetSaved(competitionId);
            if (competition == null) return Json(new { success = false, message = "Tävlingen hittades inte" });
            if (!await CanManageRegistrationsAsync(competition, competitionId))
                return Json(new { success = false, message = "Ingen behörighet" });

            try
            {
                var seenMember = new HashSet<int>();
                var people = new List<object>();
                var missing = new List<object>();

                void Add(int memberId, string name, string club, string source)
                {
                    if (memberId > 0 && !seenMember.Add(memberId)) return;
                    var email = (memberId > 0 ? _memberService.GetById(memberId)?.Email : null) ?? "";
                    if (string.IsNullOrWhiteSpace(email))
                        missing.Add(new { name, clubName = club, source });
                    else
                        people.Add(new { name, clubName = club, email, source });
                }

                foreach (var reg in _registrations.List(competitionId))
                {
                    // Cancelled registrations are not participants; mailing them is a mistake the
                    // organiser cannot see in a pasted address list.
                    if (!reg.IsActive) continue;

                    Add(reg.MemberId,
                        reg.MemberName ?? "",
                        reg.ClubId > 0 ? (_clubService.GetClubNameById(reg.ClubId) ?? "") : "",
                        "Anmäld");
                }

                foreach (var team in await _teamService.GetTeamsForCompetitionAsync(competitionId))
                    foreach (var m in team.Members)
                        Add(m.MemberId, m.Name ?? "", team.Team.TeamName ?? "", "Lag");

                return Json(new { success = true, people, missing });
            }
            catch (Exception)
            {
                // No ILogger on this controller — the caller is told plainly instead of getting a
                // half-filled list it would mistake for the whole thing.
                return Json(new { success = false, message = "Kunde inte läsa e-postadresserna." });
            }
        }

        /// <summary>
        /// Export all registrations for a single competition as a CSV (semicolon-separated,
        /// UTF-8 with BOM so Excel opens it correctly with Swedish characters). Includes
        /// payment columns so the treasurer can reconcile against bank/Swish statements.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> ExportCompetitionRegistrations(int competitionId)
        {
            // Same four-tier auth as the per-competition registration view:
            // site admin OR competition manager OR club admin (incl. regional) OR skjutledare.
            if (competitionId <= 0)
                return BadRequest("competitionId is required");

            var competition = _competitions.GetSaved(competitionId);
            if (competition == null)
                return NotFound("Competition not found");

            if (!await CanManageRegistrationsAsync(competition, competitionId)) return Forbid();

            try
            {
                // Load registrations + invoices in one pass
                var competitionChildren = _contentService.GetPagedChildren(competitionId, 0, 100, out _).ToList();
                var registrations = _registrations.List(competitionId);

                // Build invoice lookup keyed by registrationId. A registration may match either
                // via the new invoice.registrationId int field or via the legacy
                // relatedRegistrationIds JSON array.
                var invoicesHub = InvoiceHubs.Hub(competitionId);
                var invoiceByRegId = new Dictionary<int, IContent>();
                if (invoicesHub != null)
                {
                    var invoices = _contentService.GetPagedChildren(invoicesHub.Id, 0, 1000, out _)
                        .Where(x => x.ContentType.Alias == "registrationInvoice")
                        .OrderByDescending(x => x.Id) // most recent invoice wins on collisions
                        .ToList();

                    foreach (var inv in invoices)
                    {
                        var single = inv.GetValue<int>("registrationId");
                        if (single > 0 && !invoiceByRegId.ContainsKey(single))
                            invoiceByRegId[single] = inv;

                        var relatedJson = inv.GetValue<string>("relatedRegistrationIds") ?? "";
                        foreach (var regId in ParseRegistrationIds(relatedJson))
                        {
                            if (!invoiceByRegId.ContainsKey(regId))
                                invoiceByRegId[regId] = inv;
                        }
                    }
                }

                var competitionName = competition.DisplayName ?? "";

                // Build CSV using ; separator (Swedish Excel default) and quote every field
                // so commas and embedded line breaks in notes don't break parsing.
                var csv = new System.Text.StringBuilder();
                csv.Append('﻿'); // BOM so Excel detects UTF-8
                csv.AppendLine(string.Join(";", new[]
                {
                    "Tävling", "Skytt", "Klubb", "Klasser", "Startpreferenser",
                    "Anmälningsdatum", "Anmäld av", "Aktiv", "Skytt-anteckning",
                    "Fakturanummer", "Belopp", "Betalstatus", "Betalningsmetod",
                    "Betaldatum", "Transaktions-ID", "Faktura-anteckning"
                }.Select(QuoteCsv)));

                foreach (var reg in registrations.OrderBy(r => r.MemberName ?? ""))
                {
                    var clubId = reg.ClubId;
                    var clubName = clubId > 0 ? (_clubService.GetClubNameById(clubId) ?? "") : "";
                    if (string.IsNullOrEmpty(clubName))
                    {
                        var legacy = reg.LegacyClubText ?? "";
                        clubName = int.TryParse(legacy, out var legacyId) ? (_clubService.GetClubNameById(legacyId) ?? "") : legacy;
                    }

                    // One cell per kind; multi-class registrations get pipe-separated lists. The
                    // store has already read every stored form (legacy single class included).
                    var classEntries = reg.Classes;
                    var classes = string.Join(" | ", classEntries.Select(c => HpskSite.Models.ShootingClasses.DisplayName(c.Class)));
                    var preferences = classEntries.Count > 0
                        ? string.Join(" | ", classEntries.Select(c => c.StartPreference ?? "Inget"))
                        : "Inget";

                    invoiceByRegId.TryGetValue(reg.Id, out var invoice);
                    var invoiceNumber = invoice?.GetValue<string>("invoiceNumber") ?? "";
                    var amount = invoice?.GetValue<decimal>("totalAmount") ?? 0m;
                    var paymentStatus = CleanPaymentStatus(invoice?.GetValue<string>("paymentStatus") ?? "No Invoice");
                    var paymentMethod = invoice?.GetValue<string>("paymentMethod") ?? "";
                    var paymentDate = invoice?.GetValue<DateTime?>("paymentDate");
                    var transactionId = invoice?.GetValue<string>("transactionId") ?? "";
                    var invoiceNotes = invoice?.GetValue<string>("notes") ?? "";

                    csv.AppendLine(string.Join(";", new[]
                    {
                        QuoteCsv(competitionName),
                        QuoteCsv(reg.MemberName ?? ""),
                        QuoteCsv(clubName),
                        QuoteCsv(classes),
                        QuoteCsv(preferences),
                        QuoteCsv(reg.RegistrationDate.ToString("yyyy-MM-dd HH:mm")),
                        QuoteCsv(reg.RegisteredBy ?? ""),
                        QuoteCsv(reg.IsActive ? "Ja" : "Nej"),
                        QuoteCsv(reg.ShooterNotes ?? ""),
                        QuoteCsv(invoiceNumber),
                        QuoteCsv(amount > 0 ? amount.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : ""),
                        QuoteCsv(paymentStatus),
                        QuoteCsv(paymentMethod),
                        QuoteCsv(paymentDate?.ToString("yyyy-MM-dd") ?? ""),
                        QuoteCsv(transactionId),
                        QuoteCsv(invoiceNotes)
                    }));
                }

                var safeName = System.Text.RegularExpressions.Regex.Replace(competitionName, @"[^\w\-]", "_");
                if (string.IsNullOrEmpty(safeName)) safeName = $"comp_{competitionId}";
                var fileName = $"Anmalningar_{safeName}_{DateTime.Now:yyyy-MM-dd}.csv";

                return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", fileName);
            }
            catch (Exception ex)
            {
                return BadRequest("Error exporting registrations: " + ex.Message);
            }
        }

        /// <summary>
        /// Wrap a CSV cell in double quotes and escape embedded quotes by doubling them.
        /// </summary>
        private static string QuoteCsv(string value)
        {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Recursively gets all descendants of a content node
        /// </summary>
        private IEnumerable<IContent> GetAllDescendants(IContent content)
        {
            yield return content;

            var children = _contentService.GetPagedChildren(content.Id, 0, int.MaxValue, out var totalRecords);
            foreach (var child in children)
            {
                foreach (var descendant in GetAllDescendants(child))
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>
        /// Gets the name of a competition by its ID
        /// </summary>
        private string GetCompetitionName(int competitionId)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                return competition?.Name ?? "Unknown Competition";
            }
            catch
            {
                return "Unknown Competition";
            }
        }

        /// <summary>
        /// Gets the payment status for a registration by checking invoices
        /// </summary>
        private string GetRegistrationPaymentStatus(int registrationId, int competitionId)
        {
            try
            {
                // Get the competition
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null) return "No Invoice";

                // Find the "Betalningar" (invoices) hub under the competition
                var invoicesHub = InvoiceHubs.Hub(competition.Id);

                if (invoicesHub == null) return NoInvoiceOrNoFee(competition, registrationId);

                // Get all invoices under the hub - filter out cancelled and sort by most recent
                var allInvoices = _contentService.GetPagedChildren(invoicesHub.Id, 0, int.MaxValue, out _)
                    .Where(x => x.ContentType.Alias == "registrationInvoice")
                    .Where(x => x.GetValue<string>("paymentStatus") != "Cancelled")
                    .OrderByDescending(x => x.Id)
                    .ToList();

                // Match the invoice by the registration's own id (the field CreateInvoiceAsync
                // writes) OR the legacy relatedRegistrationIds array. Matching only the latter
                // used to miss every invoice created via CreateInvoiceAsync.
                foreach (var invoice in allInvoices)
                {
                    var single = invoice.GetValue<int>("registrationId");
                    var relatedIds = ParseRegistrationIds(invoice.GetValue<string>("relatedRegistrationIds") ?? "");
                    if (single == registrationId || relatedIds.Contains(registrationId))
                    {
                        // Clean up if it's in JSON array format like ["Paid"]
                        return CleanPaymentStatus(invoice.GetValue<string>("paymentStatus") ?? "Unknown");
                    }
                }

                return NoInvoiceOrNoFee(competition, registrationId);
            }
            catch
            {
                return "Unknown";
            }
        }

        /// <summary>
        /// When a registration has no invoice, distinguish a free registration ("No Fee" →
        /// "Ingen avgift") from a fee-bearing one that's missing its invoice ("No Invoice" →
        /// "Saknar Faktura", the error/edge case now that invoices are created eagerly).
        /// </summary>
        private string NoInvoiceOrNoFee(HpskSite.Models.Competitions.CompetitionInfo competition, int registrationId)
        {
            try
            {
                var reg = _registrations.Get(competition.Id, registrationId);
                if (reg == null) return "No Invoice";
                var codes = reg.ClassIds;
                var isSub = reg.IsSubCompetition;
                var classesForCalc = codes.Count > 0
                    ? (IReadOnlyCollection<string>)codes
                    : new[] { string.Empty };
                var fee = HpskSite.Services.RegistrationFeeCalculator.Calculate(competition, classesForCalc, isSub);
                return fee > 0 ? "No Invoice" : "No Fee";
            }
            catch
            {
                return "No Invoice";
            }
        }

        /// <summary>
        /// Parses a JSON array of registration IDs from string format: "[123, 124, 125]"
        /// </summary>
        private List<int> ParseRegistrationIds(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<int>();

            try
            {
                // Remove brackets and whitespace
                var trimmed = json.Trim().Trim('[', ']');
                if (string.IsNullOrWhiteSpace(trimmed)) return new List<int>();

                // Split by comma and parse each ID
                return trimmed.Split(',')
                    .Select(id => id.Trim())
                    .Where(id => int.TryParse(id, out _))
                    .Select(int.Parse)
                    .ToList();
            }
            catch
            {
                return new List<int>();
            }
        }

        /// <summary>
        /// Cleans payment status string, removing JSON array formatting if present
        /// Converts: ["Paid"] -> Paid, or ["Pending"] -> Pending
        /// </summary>
        private string CleanPaymentStatus(string status)
        {
            if (string.IsNullOrWhiteSpace(status)) return "Unknown";

            // Remove JSON array brackets and quotes
            var cleaned = status.Trim().Trim('[', ']').Trim('"', '\'').Trim();

            return string.IsNullOrWhiteSpace(cleaned) ? "Unknown" : cleaned;
        }

        #endregion

        #region Request Models

        /// <summary>
        /// Request model for updating a registration. ShootingClasses (when present) overwrites
        /// the registration's class list and triggers a re-compute of the linked invoice's fee
        /// for Pending invoices. StartPreference (when present) is applied to every class on
        /// the registration. Either field may be omitted to leave the corresponding state alone.
        /// </summary>
        public class UpdateRegistrationRequest
        {
            public int RegistrationId { get; set; }
            public string? StartPreference { get; set; }
            public List<UpdateRegistrationClass>? ShootingClasses { get; set; }
            public bool IsSubCompetition { get; set; } // mirrors the registration's existing flag
            /// <summary>
            /// Which of the shooter's clubs this registration is filed under. Omit to leave the
            /// club alone. Only honoured when the shooter belongs to it — a stale id from an old
            /// page must not silently move a registration to a club the shooter has left.
            /// </summary>
            public int? ClubId { get; set; }

            /// <summary>
            /// Arrangören har bekräftat att skyttens resultat och startplatser flyttas med när klassen byts. Utan den svarar servern med
            /// <c>needsConfirm</c> och en text, och sparar ingenting, så länge det finns något att flytta (eller lämna kvar).
            /// </summary>
            public bool ConfirmClassChange { get; set; }
        }

        /// <summary>One class entry in an UpdateRegistrationRequest.</summary>
        public class UpdateRegistrationClass
        {
            public string Class { get; set; } = "";
            public string? StartPreference { get; set; }
            /// <summary>Direktplacering team/slot for this class. When omitted on a class
            /// the registration already had, the existing entry's team is preserved.</summary>
            public int? TeamNumber { get; set; }
            /// <summary>Fältskytte, efteranmälan: medlemmen skytten ska gå i samma patrull som i den här klassen. Prövas av RegistrationJoinRule.</summary>
            public int? JoinMemberId { get; set; }
        }

        /// <summary>
        /// Request model for SetStartPreference. Carries only the class → wish pairs; nothing
        /// about fees, slots or classes, because that endpoint writes nothing else.
        /// </summary>
        public class SetStartPreferenceRequest
        {
            public int CompetitionId { get; set; }
            public int RegistrationId { get; set; }
            public List<StartPreferenceEntry>? Preferences { get; set; }
        }

        public class SetJoinWithRequest
        {
            public int CompetitionId { get; set; }
            public int RegistrationId { get; set; }
            public List<JoinWithEntry>? Joins { get; set; }
        }

        /// <summary>En klass och vilken medlem den ska gå i samma patrull som (0 = ta bort valet).</summary>
        public class JoinWithEntry
        {
            public string? Class { get; set; }
            public int MemberId { get; set; }
        }

        /// <summary>One class's start wish. Preference is normalized server-side, so any of the
        /// historical spellings is accepted and an unreadable one becomes "Inget".</summary>
        public class StartPreferenceEntry
        {
            public string? Class { get; set; }
            public string? Preference { get; set; }
        }

        /// <summary>
        /// Request model for deleting registration
        /// </summary>
        public class DeleteRegistrationRequest
        {
            public int RegistrationId { get; set; }
        }

        public class OrphanStartListRowRequest
        {
            public int CompetitionId { get; set; }
            public int MemberId { get; set; }
            /// <summary>The class the ORPHANED ROW carries, not the shooter's registered class.</summary>
            public string ShootingClass { get; set; } = "";
        }

        /// <summary>
        /// Request model for adding late registration
        /// </summary>
        public class LateRegistrationRequest
        {
            public int CompetitionId { get; set; }
            public int MemberId { get; set; }
            /// <summary>Single-class shorthand. Used when Classes is null/empty so the legacy
            /// callers (and the rolling-start-only path) keep working unchanged.</summary>
            public string ShootingClass { get; set; } = "";
            public string? StartPreference { get; set; }
            public string? Notes { get; set; }
            /// <summary>Direktplacering single-class shorthand: applies to ShootingClass when
            /// the multi-class Classes field is not provided.</summary>
            public int? TeamNumber { get; set; }
            /// <summary>Multi-class walk-in. When set, ShootingClass / StartPreference /
            /// TeamNumber are ignored. Each entry can carry its own slot in direktplacering
            /// competitions, so a shooter walking up to register A + C with different start
            /// times completes in one round trip.</summary>
            public List<UpdateRegistrationClass>? Classes { get; set; }
            /// <summary>Opt-in to the competition's deltävling (sub-competition). Persisted on
            /// the registration so subsequent fee recomputes via RegistrationFeeCalculator add
            /// the surcharge consistently. Defaults to false when the cashier doesn't tick it.</summary>
            public bool IsSubCompetition { get; set; }
            /// <summary>Which of the shooter's clubs they compete for. Null / not one of their
            /// clubs → their primary club. The desk only shows the picker for multi-club shooters,
            /// so null is the normal case.</summary>
            public int? ClubId { get; set; }
        }

        /// <summary>
        /// Request model for transferring an existing registration to a different member.
        /// FromMemberId is informational — the source is the registration's current owner.
        /// </summary>
        public class TransferRegistrationRequest
        {
            public int RegistrationId { get; set; }
            public int ToMemberId { get; set; }
        }

        public class SetOutOfCompetitionRequest
        {
            public int RegistrationId { get; set; }
            /// <summary>Klassen, i valfri form (Id eller visningsnamn).</summary>
            public string ClassKey { get; set; } = "";
            /// <summary>true = utanför mästerskapet, false = i mästerskapet (arrangörens beslut), null = ta bort beslutet (förslaget gäller).</summary>
            public bool? Value { get; set; }
        }

        /// <summary>
        /// Request model for the at-the-desk check-in toggle (item #9).
        /// </summary>
        public class SetCheckedInRequest
        {
            public int RegistrationId { get; set; }
            public bool CheckedIn { get; set; }
        }

        /// <summary>
        /// Request model for ensuring a registration has an invoice (Swish-independent
        /// payment recording).
        /// </summary>
        /// <summary>Repair every registration on a competition that lost its eager invoice.</summary>
        public class EnsureMissingInvoicesRequest
        {
            public int CompetitionId { get; set; }
        }

        public class EnsureInvoiceRequest
        {
            public int RegistrationId { get; set; }
        }

        /// <summary>Request model for ensuring a team/relay has its fee invoice.</summary>
        public class EnsureTeamInvoiceRequest
        {
            public int CompetitionId { get; set; }
            public int TeamId { get; set; }
        }

        /// <summary>
        /// Walk-in helper request: drop a just-registered shooter onto a specific start
        /// team in a non-direktplacering precision competition.
        /// </summary>
        public class AssignWalkInToStartListTeamRequest
        {
            public int CompetitionId { get; set; }
            public int RegistrationId { get; set; }
            public int TeamNumber { get; set; }
        }

        #endregion
    }
}
