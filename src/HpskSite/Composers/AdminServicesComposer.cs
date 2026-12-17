using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using HpskSite.Services;
using HpskSite.Models.Configuration;
using HpskSite.CompetitionTypes.Common.SeriesCalculation.ScoreSources;
using HpskSite.CompetitionTypes.Faltskytte.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HpskSite.Composers
{
    /// <summary>
    /// Registers admin-related services for dependency injection
    /// </summary>
    public class AdminServicesComposer : IComposer
    {
        public void Compose(IUmbracoBuilder builder)
        {
            // Register AdminAuthorizationService as scoped (required because IMemberManager is scoped)
            builder.Services.AddScoped<AdminAuthorizationService>();

            // Register UnifiedResultsService as scoped for aggregating results from multiple sources
            builder.Services.AddScoped<UnifiedResultsService>();
            builder.Services.AddScoped<HpskSite.Services.Media.ImageMediaService>(); // C3-planen S7: klubbens och seriens bilder

            // Register MemberActivityService as scoped (static cache still shared, but avoids DI lifetime issues)
            builder.Services.AddScoped<MemberActivityService>();

            // Configure member activity options from appsettings.json
            builder.Services.Configure<MemberActivityOptions>(
                builder.Config.GetSection("MemberActivity"));

            // Register TrainingGroupService as scoped
            builder.Services.AddScoped<TrainingGroupService>();

            // Credits Skyttetrappan levels 1-3 from a Pistolskyttemarke the member already holds
            builder.Services.AddScoped<TrainingBadgeCreditService>();

            // Register DocumentService as scoped (uses IScopeProvider)
            builder.Services.AddScoped<DocumentService>();

            // Register SeriesCalculationService as scoped, plus the per-discipline score sources it
            // dispatches over. A new discipline gets series standings by adding an ISeriesScoreSource
            // here — the calculation strategies themselves are discipline-agnostic.
            builder.Services.AddScoped<SeriesCalculationService>();
            builder.Services.AddScoped<ISeriesScoreSource, PrecisionFamilySeriesScoreSource>();
            builder.Services.AddScoped<ISeriesScoreSource, FaltskytteSeriesScoreSource>();

            // "Is every registered start actually placed?" — same seam, one source per discipline.
            builder.Services.AddScoped<HpskSite.Services.StartListCoverage.StartListCoverageService>();
            builder.Services.AddScoped<HpskSite.Services.StartListCoverage.IStartListCoverageSource, HpskSite.Services.StartListCoverage.FaltskytteStartListCoverageSource>();
            // Precision LAST: it claims the empty/unknown competitionType as a legacy fallback, so
            // every named discipline must get to answer first.
            builder.Services.AddScoped<HpskSite.Services.StartListCoverage.IStartListCoverageSource, HpskSite.Services.StartListCoverage.PrecisionFamilyStartListCoverageSource>();

            // Coverage makes an unplaced shooter visible; cleanup removes a DELETED one from the
            // list instead of leaving them on it with orphaned result rows. Same precision-LAST rule.
            builder.Services.AddScoped<HpskSite.Services.StartListCleanup.StartListCleanupService>();
            builder.Services.AddScoped<HpskSite.Services.StartListCleanup.IStartListCleanupSource, HpskSite.Services.StartListCleanup.FaltskytteStartListCleanupSource>();
            builder.Services.AddScoped<HpskSite.Services.StartListCleanup.IStartListCleanupSource, HpskSite.Services.StartListCleanup.PrecisionFamilyStartListCleanupSource>();

            // Avanmälan — EN väg för både arrangörens och skyttens egen (2026-11-16). Springskyttens städning för
            // skyttens egen avanmälan är en egen klass; arrangörens springborttagning städar fortfarande via klientanropet.
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Springskytte.Services.SpringskytteWithdrawalCleanup>();
            builder.Services.AddScoped<HpskSite.Services.Registrations.RegistrationWithdrawalService>();
            builder.Services.AddHostedService<HpskSite.Services.CompetitionWithdrawalSchemaGuardHostedService>();

            // "Är självanmälan stängd för att startlistan är publicerad?" — asked by the public
            // competition page AND by RegisterForCompetition, so both must ask the same object.
            // No per-discipline sources: the question is answered by two published flags, not by
            // walking a start list.
            builder.Services.AddScoped<HpskSite.Services.RegistrationGate.StartListRegistrationGate>();

            // Register CompetitionTeamService as scoped
            builder.Services.AddScoped<CompetitionTeamService>();

            // Prisutdelningsvyn. Laser den SPARADE resultatartefakten och rankar aldrig om
            // nagot - medaljorerna kommer ur artefaktens MedalAwards, som byggs dar hela
            // kontexten finns (CalculateFinalResults). Beror pa CompetitionTeamService for
            // lagmedaljerna, sa den maste registreras efter den.
            builder.Services.AddScoped<PrizeGivingService>();

            // Arsmotets medaljlista. Samlar arets masterskapsmedaljer for en klubb eller en
            // krets genom PrizeGivingService - alltsa ur den sparade artefakten, aldrig en ny
            // rankning - sa den maste registreras efter den.
            builder.Services.AddScoped<MedalHandoutService>();

            // Register BoardRoleService as scoped
            builder.Services.AddScoped<BoardRoleService>();
            // Närmast anhörig och målsman: vem som får läsa dem, och loggen över läsningar.
            builder.Services.AddScoped<MemberNextOfKinService>();
            // Kretsens uppdrag (kretsgranskning fas 1) - enda svaret pa "har medlemmen uppdraget".
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.KretsUppdragService>();
            builder.Services.AddSingleton<HpskSite.Services.Kretsgranskning.KretsLinkTokenService>();
            // Tavlingsansokan (fas 4). Startkontrollen larmar om tabellerna saknas - en okord
            // migrering gor annars varje ansokan tyst dod.
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.CompetitionApplicationService>();
            builder.Services.AddHostedService<HpskSite.Services.Kretsgranskning.CompetitionApplicationSchemaGuardHostedService>();
            // Kretsutlysningen F2: kretsen utlyser, klubbar önskar, kretsen utser.
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionCallService>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionCallAccess>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionCallReminderService>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionCallNotifier>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionCallDateGuard>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Faltskytte.Services.StationPrintOptionService>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionManagerService>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionCalls.CompetitionManagerNotifier>();
            builder.Services.AddSingleton<HpskSite.Services.CompetitionCalls.CompetitionManagerLinkService>();
            builder.Services.AddHostedService<HpskSite.Services.CompetitionCalls.CompetitionCallSchemaGuardHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Chat.ChatSchemaGuardHostedService>();
            // Förfrågan om klubbadmin (2026-12-16): en medlem i en klubb utan aktiv admin ber om rollen.
            builder.Services.AddScoped<HpskSite.Services.ClubAdminRequests.ClubAdminRequestService>();
            builder.Services.AddScoped<HpskSite.Services.ClubAdminRequests.ClubAdminRequestNotifier>();
            builder.Services.AddHostedService<HpskSite.Services.ClubAdminRequests.ClubAdminRequestSchemaGuardHostedService>();
            // Tillfällig första klubbadmin: 30 dagar tills personen bekräftar; dagligt svep påminner och tar bort en obekräftad roll.
            builder.Services.AddScoped<HpskSite.Services.ClubAdminRequests.ClubAdminProvisionalService>();
            builder.Services.AddHostedService<HpskSite.Services.ClubAdminRequests.ClubAdminProvisionalHostedService>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.KretsCalendarService>();
            builder.Services.AddHostedService<HpskSite.Services.Kretsgranskning.CompetitionApplicationReminderHostedService>();
            // Resultatgranskning (fas 2): stampel, och grind bara i kretsar som valt den.
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.ResultReviewService>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.ResultReviewGate>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.ResultReviewHooks>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.ResultReviewReminderService>();
            // Bangranskning (fas 3): stampel, kravs vid nationell och nar kretsen kraver den.
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.CourseReviewService>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.CourseReviewChecklist>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.CourseReviewAccess>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.CourseReviewReminderService>();
            // Fas 4, resten: Forbundets stomprogram och kretsens arrangorschecklista.
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.StomprogramService>();
            builder.Services.AddScoped<HpskSite.Services.Kretsgranskning.KretsPlanningService>();
            // Member-database expansion (see Documentation/MEMBER_DATABASE.md)
            builder.Services.AddScoped<ClubMembershipService>();
            builder.Services.AddScoped<MemberAccessKeyService>();
            builder.Services.AddScoped<ForeningsintygService>();
            // Bygger utkastet till Polisens blankett PM 551.24 genom att fylla i REGISTERFÄLTEN.
            // Kryssar ingenting — §5/§6 och vapenuppgifterna är styrelsens intygande.
            builder.Services.AddScoped<ForeningsintygDocumentService>();
            builder.Services.AddScoped<MembershipFeeService>();
            builder.Services.AddScoped<ClubFeeInputService>();
            builder.Services.AddScoped<MembershipTypeCatalog>();
            builder.Services.AddScoped<ClubFeeSettingsService>();
            builder.Services.AddScoped<ClubFeeChangeLogService>();
            builder.Services.AddScoped<MembershipAgeLimits>();           // steg 3b: åldersgränser per medlemstyp
            builder.Services.AddScoped<MembershipAgeProposalService>();  // steg 3b: förslagslista, godkännande, behåll typen, ångra
            builder.Services.AddHostedService<MembershipFeeSchemaGuardHostedService>();
            // Kretsavgiftens tävlingar: vilka som ingår, och varje klubbs starter i dem.
            builder.Services.AddScoped<RegionFeeCompetitionService>();
            // Hard-delete purge of a member's subject-owned rows across all custom DB tables.
            builder.Services.AddScoped<MemberDataPurgeService>();
            builder.Services.AddScoped<MemberMergeService>();

            // Board work: meeting lifecycle (meetings + agenda + attendance/quorum + protokoll + actions).
            // Run create-board-meeting-tables.sql. See BOARD_WORK_PHASE2_MEETINGS.md.
            builder.Services.AddScoped<BoardMeetingService>();

            // Board work: club/region-editable agenda templates per meeting type (typed items).
            // Run add-typed-agenda-items-and-templates.sql.
            builder.Services.AddScoped<BoardMeetingTemplateService>();

            // Board work Phase 3: Årshjul (annual cycle checklist) + Valberedning (nominations).
            builder.Services.AddScoped<BoardGovernanceService>();

            // Styrelsearbete 2026-10-08: ärendekön, underpunkter och motioner.
            // Run create-board-issues-and-motions.sql FÖRE deploy.
            builder.Services.AddScoped<BoardWorkService>();
            builder.Services.AddScoped<BoardWorkAccess>();
            builder.Services.AddScoped<BoardWorkNotifier>();
            builder.Services.AddHostedService<BoardWorkSchemaGuardHostedService>();

            // Tävlingsplaneringen, P1 (2026-10-21): planeringen, deltagarna, meddelandena och mötena.
            builder.Services.AddScoped<HpskSite.Services.Planning.PlanningService>();
            builder.Services.AddScoped<HpskSite.Services.Planning.PlanningApplicationLink>();
            builder.Services.AddSingleton<HpskSite.Services.Planning.PlanningLinkService>();
            builder.Services.AddScoped<HpskSite.Services.Planning.PlanningNotifier>();
            builder.Services.AddHostedService<HpskSite.Services.Planning.PlanningNotificationHostedService>();
            builder.Services.AddScoped<HpskSite.Services.Planning.PlanningPurgeService>();
            builder.Services.AddScoped<HpskSite.Services.Planning.PlanningCourseService>();
            builder.Services.AddHostedService<HpskSite.Services.Planning.PlanningPurgeHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Planning.PlanningSchemaGuardHostedService>();

            // Årshjulets och banornas påminnelser 90 dagar före (2026-10-21, plan del C).
            // Run create-due-reminder-table.sql FÖRE deploy.
            builder.Services.AddScoped<DueReminderService>();
            builder.Services.AddHostedService<DueReminderHostedService>();

            // Tracks each club's electronic acceptance of the Personuppgiftsbiträdesavtal (DPA).
            // Backed by the ClubDpaAcceptance table — run create-club-dpa-acceptance-table.sql.
            builder.Services.AddScoped<DpaAcceptanceService>();

            // Register ClubComparisonService as scoped (snapshot is cached via IMemoryCache)
            builder.Services.AddScoped<ClubComparisonService>();

            // Certification authority + writer for instructor / control roles
            builder.Services.AddScoped<CertificationAuthorizationService>();
            builder.Services.AddScoped<CertificationService>();

            // Klubb- och kretsrekord (manual record entry, IsCurrent + history chain)
            builder.Services.AddScoped<CompetitionRecordsService>();

            // Standardmedaljer ledger (per-discipline klass 3 qualification + pooled Guldmedalj accounting)
            builder.Services.AddScoped<StandardMedalLedgerService>();

            // Standardmedalj proof files (PDF/image) stored under App_Data, served via authorized endpoint
            builder.Services.AddScoped<StandardMedalProofStorage>();

            // Materializes won Standard medals from our own competitions into the ledger on publish
            builder.Services.AddScoped<StandardMedalMaterializationService>();

            // Märken (marksmanship proficiency badges, SHB kap 5) — Phase 1: Pistolskyttemärket.
            // Ledger (badges + yearly Guldfodringar + årtalsmärke derivation) + candidate engine
            // (proposes Guldfodring parts from TrainingScores; never writes).
            builder.Services.AddScoped<MarkenLedgerService>();
            builder.Services.AddScoped<MarkenCandidateService>();
            builder.Services.AddScoped<MarkenSignoffAuthority>();
            builder.Services.AddScoped<MarkenCompetitionSeriesSync>();
            // Phase 2: competition-driven discipline märken (Precision/Fält/Milsnabb/NatHelmatch) —
            // harvests hosted results live + merges verified self-reports; evaluates valör + årtalsmärke.
            builder.Services.AddScoped<MarkenCompetitionService>();
            // Phase 3: Stormästarmärket inteckningspoäng entries (career championship merits).
            builder.Services.AddScoped<MarkenStormastarService>();
            // Anmälan + närvaro på klubbens och kretsens evenemang (samma clubSimpleEvent-doctype
            // för båda scopen; ägaren är evenemangets föräldranod).
            builder.Services.AddScoped<ClubEventParticipationService>();
            // Enda stället som svarar på "vem äger händelsen?" (sajtstrukturen fas 0). I dag
            // föräldernoden, efter fas 2 raden i ClubEvent-tabellen.
            builder.Services.AddScoped<HpskSite.Services.Events.EventOwnerResolver>();
            // Enda vägen in till händelserna (sajtstrukturen fas 2a). Nodimplementationen byts mot SQL.
            builder.Services.AddScoped<HpskSite.Services.Events.NodeClubEventStore>();
            builder.Services.AddScoped<HpskSite.Services.Events.SqlClubEventStore>();
            builder.Services.AddScoped<HpskSite.Services.Events.SwitchingClubEventStore>();
            builder.Services.AddScoped<HpskSite.Services.Events.EventViewerFactory>();
            // Tävling → händelse (arrangörens händelsesida kopplas till tävlingarna den beskriver).
            builder.Services.AddScoped<HpskSite.Services.Events.CompetitionEventLinkService>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavingNotification,
                HpskSite.Services.Events.ClubEventNodeGuard>();
            builder.Services.AddScoped<HpskSite.Services.Events.IClubEventStore>(
                sp => sp.GetRequiredService<HpskSite.Services.Events.SwitchingClubEventStore>());
            // Enda vägen in till tävlingsanmälningarna (sajtstrukturen fas 1a). Nodimplementationen
            // byts mot SQL i fas 1b; ingen kod utanför lagringen läser anmälningsnoderna.
            // Växeln väljer nod- eller tabellagring per anrop (SiteSetting Registrations:Store, fas 1c)
            // och vägrar skrivningar under frysning (fas 1d).
            builder.Services.AddSingleton<HpskSite.Services.SiteSettings.SiteSettingService>();
            builder.Services.AddHostedService<HpskSite.Services.SiteSettings.OutOfCompetitionDisciplinesHostedService>();
            builder.Services.AddScoped<HpskSite.Services.Registrations.NodeRegistrationStore>();
            builder.Services.AddScoped<HpskSite.Services.Registrations.SqlRegistrationStore>();
            builder.Services.AddScoped<HpskSite.Services.Registrations.SwitchingRegistrationStore>();
            builder.Services.AddScoped<HpskSite.Services.Registrations.ICompetitionRegistrationStore>(
                sp => sp.GetRequiredService<HpskSite.Services.Registrations.SwitchingRegistrationStore>());
            builder.Services.AddHostedService<HpskSite.Services.Registrations.CompetitionRegistrationSchemaGuardHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Hosting.IdentityFloorHostedService>();
            // Skalplanen D1: lås och räknare i databasen, så att de gäller alla instanser.
            builder.Services.AddSingleton<HpskSite.Services.Hosting.DatabaseLock>();
            builder.Services.AddSingleton<HpskSite.Services.Hosting.RateCounterService>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionMenuService>();
            builder.Services.AddSingleton<HpskSite.Services.LegacyInvoiceHubs>();
            builder.Services.AddScoped<HpskSite.Services.CompetitionHostBackfillService>();

            // C3-planen F6: driftskollen. Räknaren och larmkön är singletons (middlewaren och loggprovidern
            // skriver till dem); tjänsterna registreras som singletons OCH som hostade, så att driftskollens
            // "skriv nu"/"provlarm" anropar samma instans som bakgrunden.
            builder.Services.AddSingleton<HpskSite.Services.Ops.RequestErrorCounter>();
            builder.Services.AddSingleton<HpskSite.Services.Ops.RequestErrorFlushService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<HpskSite.Services.Ops.RequestErrorFlushService>());
            builder.Services.AddSingleton<HpskSite.Services.Ops.CriticalAlertQueue>();
            // En Serilog-sink: Umbraco tar med ILogEventSink ur DI (ReadFrom.Services), men inga ILoggerProvider.
            builder.Services.AddSingleton<Serilog.Core.ILogEventSink, HpskSite.Services.Ops.CriticalAlertSink>();
            builder.Services.AddSingleton<HpskSite.Services.Ops.CriticalAlertService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<HpskSite.Services.Ops.CriticalAlertService>());
            builder.Services.AddHostedService<HpskSite.Services.Ops.OpsSchemaGuardHostedService>();
            builder.Services.AddScoped<HpskSite.Services.Ops.CompetitionHealthService>();

            // C3-planen S0: skyddsnätets läsande underlag (C3BaselineController, bara sajtadmin).
            builder.Services.AddScoped<HpskSite.Services.C3.LegacyCompetitionReadSnapshot>();
            builder.Services.AddScoped<HpskSite.Services.C3.CompetitionAuthorizationReport>();
            builder.Services.AddScoped<HpskSite.Services.C3.CompetitionUrlCorpusSource>();
            builder.Services.AddScoped<HpskSite.Services.C3.CompetitionStoreComparison>();

            // C3-planen S1: tävlingarnas och seriernas lagring. Växeln (SiteSetting Competitions:Store) står
            // på node; tabellen används i S1 bara mot databaskopian. Läsarna flyttas hit i S3.
            builder.Services.AddScoped<HpskSite.Services.Competitions.CompetitionTreePlacement>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.CompetitionDeleteGuard>();
            // C3-planen S5d: ändringsloggen (per begäran, läser den inloggade) och versionsraden (en per instans).
            builder.Services.AddScoped<HpskSite.Services.Competitions.CompetitionChangeRecorder>();
            builder.Services.AddSingleton<HpskSite.Services.Competitions.CompetitionCacheVersion>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.NodeCompetitionStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.SqlCompetitionStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.SwitchingCompetitionStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.ICompetitionStore>(
                sp => sp.GetRequiredService<HpskSite.Services.Competitions.SwitchingCompetitionStore>());
            builder.Services.AddScoped<HpskSite.Services.Competitions.CompetitionPostCache>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.NationalHostService>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.NationalCalendarSource>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.NationalEntryService>();
            builder.Services.AddSingleton<HpskSite.Services.Competitions.NationalCardLinkService>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.NodeCompetitionSeriesStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.SqlCompetitionSeriesStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.VirtualCompetitionNodes>();
            builder.Services.AddSingleton<HpskSite.Services.Competitions.CompetitionLinks>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavingNotification,
                HpskSite.Services.Competitions.CompetitionNodeGuard>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentPublishingNotification,
                HpskSite.Services.Competitions.CompetitionNodeGuard>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.SwitchingCompetitionSeriesStore>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.ICompetitionSeriesStore>(
                sp => sp.GetRequiredService<HpskSite.Services.Competitions.SwitchingCompetitionSeriesStore>());
            builder.Services.Configure<Umbraco.Cms.Web.Common.ApplicationBuilder.UmbracoPipelineOptions>(options =>
                options.AddFilter(new Umbraco.Cms.Web.Common.ApplicationBuilder.UmbracoPipelineFilter(
                    "RequestErrors", postPipeline: app => app.UseMiddleware<HpskSite.Middleware.RequestErrorMiddleware>())));
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavingNotification,
                HpskSite.Services.Registrations.RegistrationNodeGuard>();
            // Enda vägen in till resultatlistorna (skalplanen fas C1). Växeln väljer nod eller tabell per
            // anrop (SiteSetting Results:Store) och vägrar skrivningar under frysning; ingen kod utanför
            // lagringen läser competitionResult-noden.
            builder.Services.AddScoped<HpskSite.Services.Results.NodeCompetitionResultStore>();
            builder.Services.AddScoped<HpskSite.Services.Results.SqlCompetitionResultStore>();
            builder.Services.AddScoped<HpskSite.Services.Results.SwitchingCompetitionResultStore>();
            builder.Services.AddScoped<HpskSite.Services.Results.ICompetitionResultStore>(
                sp => sp.GetRequiredService<HpskSite.Services.Results.SwitchingCompetitionResultStore>());
            // Enda vägen in till startlistorna (skalplanen fas C2). Växeln väljer nod eller tabell per
            // anrop (SiteSetting StartLists:Store) och vägrar skrivningar under frysning; ingen kod utanför
            // lagringen läser precisionStartList- eller finalsStartList-noderna.
            builder.Services.AddScoped<HpskSite.Services.StartLists.NodeStartListStore>();
            builder.Services.AddScoped<HpskSite.Services.StartLists.SqlStartListStore>();
            builder.Services.AddScoped<HpskSite.Services.StartLists.SwitchingStartListStore>();
            builder.Services.AddScoped<HpskSite.Services.StartLists.IStartListStore>(
                sp => sp.GetRequiredService<HpskSite.Services.StartLists.SwitchingStartListStore>());
            builder.Services.AddHostedService<HpskSite.Services.StartLists.StartListSchemaGuardHostedService>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavingNotification,
                HpskSite.Services.StartLists.StartListNodeGuard>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentDeletedNotification,
                HpskSite.Services.StartLists.CompetitionTableRowsCleanupHandler>();
            // Frysningen under underhållsfönstret ska svara med sitt meddelande, inte med ett 500-svar.
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o =>
                o.Filters.Add<HpskSite.Services.Hosting.WriteFrozenExceptionFilter>());
            // Dolda tävlingar (kretsutlysningen F1): ETT filter svarar "finns inte" på varje åtgärd med ett tävlings-id
            // när tävlingen är ett utkast och den som frågar inte är arrangörens personal. Spärrtest: DraftCompetitionGuardTests.
            builder.Services.AddScoped<HpskSite.Services.Competitions.DraftCompetitionAccess>();
            builder.Services.AddScoped<HpskSite.Services.Competitions.DraftCompetitionGuardFilter>();
            builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o =>
                o.Filters.AddService<HpskSite.Services.Competitions.DraftCompetitionGuardFilter>());
            builder.Services.AddHostedService<HpskSite.Services.Results.CompetitionResultSchemaGuardHostedService>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavingNotification,
                HpskSite.Services.Results.CompetitionResultNodeGuard>();
            builder.Services.AddScoped<HpskSite.Services.ClubRosterService>();
            builder.Services.AddScoped<HpskSite.Services.SitePages.SiteSignatureService>();
            builder.Services.AddScoped<HpskSite.Services.SitePages.SiteNewsSocialFactory>();
            builder.Services.AddScoped<HpskSite.Services.SitePages.SiteNewsCommentsFactory>();
            builder.Services.AddScoped<HpskSite.Services.SitePages.SiteNewsAlerts>();   // mejl till klubbens administratörer: "ta bort min bild" och anmäld kommentar
            builder.Services.AddScoped<HpskSite.Services.MemberDirectoryService>();
            builder.Services.AddScoped<HpskSite.Services.MemberPropertyReader>();
            builder.Services.AddScoped<HpskSite.Services.MemberTokenService>();
            builder.Services.AddScoped<HpskSite.Services.TutorialWatchService>();
            builder.Services.AddScoped<HpskSite.Services.MemberNotificationPreferenceService>();
            // Klubbchatten (1a, 2026-12-02)
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatStore>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatImageStorage>();
            builder.Services.AddScoped<HpskSite.Services.Chat.IChatRegionDirectory, HpskSite.Services.Chat.ChatRegionDirectory>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatActors>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatAudiences>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatAlerts>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatAvailabilityService>();
            builder.Services.AddScoped<HpskSite.Services.Chat.ChatPushService>();
            builder.Services.AddHostedService<HpskSite.Services.Chat.ChatSweepHostedService>();
            builder.Services.AddSingleton<HpskSite.Services.Chat.ChatPushNudge>();
            builder.Services.AddSingleton<HpskSite.Services.Chat.ChatPresence>();
            builder.Services.AddSingleton<HpskSite.Services.Chat.ChatMetrics>();
            builder.Services.AddHostedService<HpskSite.Services.Chat.ChatPushNudgeHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Chat.ChatRetentionHostedService>();
            builder.Services.AddScoped<HpskSite.Services.Training.TrainingProgressStore>();
            builder.Services.AddHostedService<HpskSite.Services.MemberTablesSchemaGuardHostedService>();
            // Klubbsidorna steg 1: brytaren per klubb/krets för den nya sidstrukturen. Singleton (mängden av påslagna
            // ägare ligger i minnet); saknad tabell = AV för alla (dagens vy).
            builder.Services.AddSingleton<HpskSite.Services.SitePages.SiteOwnerService>();
            builder.Services.AddSingleton<HpskSite.Services.SitePages.SiteAppearanceService>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentDeletedNotification,
                HpskSite.Services.SitePages.SiteOwnerCleanupHandler>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.ContentSavedNotification,
                HpskSite.Services.SitePages.SiteOwnerAutoEnableHandler>();
            builder.Services.AddHostedService<HpskSite.Services.SitePages.SiteOwnerSchemaGuardHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.SitePages.SiteRetentionHostedService>();
            // Förslagslistan (/forslag, 2026-12-08): mejl vid anmälan, köns sändare, startkontroll och gallring. Ingen brytare: funktionen är live vid deploy (Stefan 2026-12-08).
            builder.Services.AddScoped<HpskSite.Services.Suggestions.SuggestionAlerts>();
            builder.Services.AddScoped<HpskSite.Services.Suggestions.SuggestionNotifier>();
            builder.Services.AddHostedService<HpskSite.Services.Suggestions.SuggestionNotificationHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Suggestions.SuggestionPurgeHostedService>();
            builder.Services.AddHostedService<HpskSite.Services.Suggestions.SuggestionSchemaGuardHostedService>();
            // Skalplanen B3: varje sparad medlem får en ClubMembership-rad per klubb i egenskaperna, och
            // en klubb som tas bort ur egenskaperna ger Utträdd. Saving läser klubbarna FÖRE sparningen.
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.MemberSavingNotification,
                HpskSite.Services.ClubMembershipSyncHandler>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.MemberSavedNotification,
                HpskSite.Services.ClubMembershipSyncHandler>();
            // Säkerhetsplanen 2026-11-02 (P5b): avstängd/låst medlem eller borttagen roll byter säkerhetsstämpeln.
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.MemberSavingNotification,
                HpskSite.Services.Security.SessionRevocationHandler>();
            builder.AddNotificationHandler<Umbraco.Cms.Core.Notifications.RemovedMemberRolesNotification,
                HpskSite.Services.Security.SessionRevocationHandler>();
            builder.Services.AddScoped<HpskSite.Services.Training.TrainingMigrationService>();
            builder.Services.AddScoped<HpskSite.Services.Training.ClubTrainingService>();
            builder.Services.AddScoped<HpskSite.Services.Training.TrainingCourseService>();
            builder.Services.AddScoped<HpskSite.Services.Training.TrainingCourseSeriesService>();
            // Aktivitetssammanställning per medlem och år — mellanlagret mellan närvarologgningen
            // och Föreningsintyget. Helt härledd ur träningslogg + tävlingsdeltagande +
            // evenemangsnärvaro; ETT svar som både Min sida och intygsgenereringen läser.
            builder.Services.AddScoped<MemberActivitySummaryService>();
            // Årets beställnings- och utdelningslista per klubb (märken + standardmedaljer).
            // Helt härledd ur de två liggarna — ingen egen lagring, se tjänstens doc-kommentar.
            builder.Services.AddScoped<MarkenBaseValorService>();
            builder.Services.AddScoped<MarkenOrderListService>();

            // Manual klubb-/kretsmästare entries (auto-compute approach abandoned —
            // many clubs don't run results through pistol.nu)
            builder.Services.AddScoped<CompetitionChampionsService>();

            // Skjutbanedatabas (Shooting Range Database) — Phase 0: ranges + sections + club links +
            // per-club allocations + steward ACL + OSM seed import. Phase 2 adds permits + documents.
            // See SHOOTING_RANGE_DATABASE.md.
            builder.Services.AddScoped<ShootingRangeService>();
            // Range compliance documents (permit/besiktning/buller/lead …) under App_Data, served via
            // an authorized steward-gated endpoint. Mirrors StandardMedalProofStorage.
            builder.Services.AddScoped<RangeDocumentStorage>();
            // Banans kalender (2026-10-11): tävlingar, träningar, händelser, fasta tider och externa
            // bokningar på en bana, för alla klubbar som delar den. Se RangeCalendarService.
            builder.Services.AddScoped<RangeCalendarService>();
            builder.Services.AddHostedService<RangeCalendarSchemaGuardHostedService>();

            // Fältskytte member-stats aggregator (powers /user-profile-page dashboard + Resultat tab)
            builder.Services.AddScoped<FaltskytteStatsService>();

            // Cheap "does member X have data in discipline Y" lookups for member-list dots and mini-dashboard tabs
            builder.Services.AddScoped<MemberDataPresenceService>();

            // Särskjutning (shoot-off) entries for tied medal positions in championship competitions
            builder.Services.AddScoped<ShootOffService>();

            // DNS / DNF — tells "no more results are coming" apart from "still shooting".
            // Consumed by the särskjutning gate, which must not award a medal on a tie that a
            // later series could still break.
            builder.Services.AddScoped<ParticipantStatusService>();

            // Trasiga banor (skjutplatser ur funktion) per tävling — läses av startliste-
            // genereringen, redigeraren och diskens walk-in så ingen placeras där.
            builder.Services.AddScoped<BrokenLaneService>();

            // Fältskytte (Normal/Poäng/Magnumfält) Särskjutning — separate service since Fältskytte
            // uses a different result-entry shape (per-station hits/figures/poängmål)
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Faltskytte.Services.FaltskytteShootOffService>();

            // Fältskyttets resultatlista byggs EN gång — av resultatsidan, särskjutningskortet
            // OCH prisutdelningens artefaktskrivare. Se klassens egen dokumentation för varför
            // en andra beräkning på konsumentsidan är fel här.
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Common.IClubRegionLookup, HpskSite.CompetitionTypes.Common.ClubRegionResolver>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Common.IMemberClubsLookup, HpskSite.CompetitionTypes.Common.MemberClubsLookup>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Common.OutOfCompetitionFlags>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Common.OutOfCompetitionLockReader>();
            builder.Services.AddScoped<FaltskytteResultsBuilder>();
            builder.Services.AddScoped<FaltskytteResultArtifactService>();
            builder.Services.AddScoped<FaltskytteMedalLedger>();
            builder.Services.AddScoped<FaltskytteOutsideCorrectionService>();
            builder.Services.AddScoped<OfficialFaltskytteList>(); // F0c: den frusna listan, för lag/Min sida/serier/särskjutningskort

            // Standalone Fältskytte station configurations (CRUD + sharing + secrecy gate)
            builder.Services.AddScoped<FaltskytteConfigurationService>();

            // Fältskytte "Projekt" — lightweight containers that group configurations
            // (shared access + archive). Config-access rolls up to project members.
            builder.Services.AddScoped<FaltskytteProjectService>();

            // Precision finals start list pipeline:
            //   QualificationService — ranks shooters and computes the 1/6+min10 cutoff (existed before, now DI-registered)
            //   QualifyingResultsService — snapshot the qualifying leaderboard before finals are built
            //   FinalsStartListBuilder — turn snapshot + per-class config into a finals StartListConfiguration
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Precision.Services.PrecisionFinalsQualificationService>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Precision.Services.PrecisionQualifyingResultsService>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Precision.Services.PrecisionResultsBuilder>();
            builder.Services.AddScoped<HpskSite.CompetitionTypes.Precision.Services.PrecisionFinalsStartListBuilder>();

            // Printable Kvitto (receipt) builder — shared by the /kvitto page.
            builder.Services.AddScoped<ReceiptModelBuilder>();

            // Utbildning course catalog (Courses + CourseModules + CoursePrerequisites).
            // Data layer only; access/eligibility gating lives in the controllers.
            // Run create-course-tables.sql. See COURSE_SYSTEM.md.
            builder.Services.AddScoped<CourseService>();

            // Course test engine (Phase 2): versions, prerequisite-gated access, results
            // (online auto-scored + instructor-recorded paper). Reads Märken + certs for eligibility.
            builder.Services.AddScoped<CourseTestService>();

            // In-app functionary messaging (Funktionärs-/stationsmeddelanden) — competition-scoped
            // message store addressed by generic (ScopeType, ScopeKey), delivered over the staff-screen
            // poll. Run create-event-message-tables.sql. Transport/addressing kept pluggable so the
            // later shooter-facing web-push channel can reuse the same rows.
            builder.Services.AddScoped<HpskSite.Services.Messaging.EventMessageService>();

            // Participant (shooter-facing) competition notifications — reuses the EventMessage store
            // (Audience='Shooter') + the web-push pipe. ParticipantAudienceResolver reads registrations
            // via IContentService (unpublished); ParticipantNotificationService composes resolve+post+push.
            // Run add-audience-to-eventmessage.sql. See memory participant-push-notifications.
            builder.Services.AddScoped<HpskSite.Services.Messaging.ParticipantAudienceResolver>();
            builder.Services.AddScoped<HpskSite.Services.Messaging.ParticipantNotificationService>();

            // Competition planning & staffing (Tävlingsplanering) — Phase 1: day-of functionary roster
            // (StaffAssignment) + Phase 1b preparation work-breakdown (WorkArea/WorkItem). Run
            // create-staff-assignment-table.sql + create-work-breakdown-tables.sql. See
            // Documentation/COMPETITION_STAFFING_SYSTEM.md.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffingService>();
            builder.Services.AddScoped<HpskSite.Services.Staffing.WorkBreakdownService>();
            // THE ROLE CATALOG: built-in FunctionaryRoles + arrangör-named StaffRole rows, merged. The one
            // place a role is resolved — never call FunctionaryRoles directly from a surface. Degrades to
            // the built-ins if StaffRole is missing. Run create-staff-role-table.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.RoleCatalogService>();
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffOwnerResolver>();
            // THE DAY AXIS: the days you STAFF (incl. build-up/teardown) — not the days you COMPETE.
            // Seeded from the competition span, owned by the arrangör. Shared by the Bemanning grid and
            // Dagsprogram so they cannot disagree. Run create-staff-day-table.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffDayService>();
            // Guesses which member a free-text roster name was meant to be. Suggestions only — a wrong
            // silent link hands a stranger someone else's shift, invisibly. Run create-staff-role-table.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.PersonMatchService>();
            // THE GRID: roles x days. One builder for the screen AND the printout - the printable sheet
            // used to render its own role-grouped list, so paper looked nothing like the plan on screen.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffingGridService>();
            // (StaffingTemplateService borttagen 2026-10-23: ytan låg i den gamla förberedelselistan. P3:s
            // "Kopiera planeringen" ersätter de sparade mallarna; tabellen StaffingTemplate står kvar, tom.)
            // Materiel-quantity estimate (general Beställningslista from participant/class/series counts).
            builder.Services.AddScoped<HpskSite.Services.Staffing.MaterielEstimateService>();
            // Phase 3: sourcing scope + member self-sign-up. Run create-staffing-source-scope-table.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffingSignupService>();
            // "Sök funktionärer" mail-out (relay to club/region admins, or direct via push+Brevo).
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffRequestService>();
            // Self-sign-up rework: organiser help-slots + member checkbox sign-up. Run create-staff-help-tables.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffHelpService>();
            // Big-comp staffing: shift/pass model + crew needs + coverage matrix. Run create-staff-pass-tables.sql.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffPassService>();
            // Planera dagen: alla starter i en tävling med EN läsning (fält-patruller, precisionens skjutlag).
            builder.Services.AddScoped<HpskSite.Services.Staffing.StartWindowReader>();
            // Planera dagen: kandidatlistan (anmälda skyttar + funktionärsanmälningar, med starter och ledighet).
            // Planera dagen: var finns personens egna starter — över alla tävlingar familjen bemannar (förslag och kandidatlista delar läsningen).
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffBusyReader>();
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffCandidateService>();
            // Planera dagen: Fyll med förslag (luckfyllaren) och tillämpa/ångra.
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffProposalService>();
            // Planera dagen steg 3b: bygg fältets startlista runt funktionärerna (förhandsvisa, tillämpa med backup, ångra).
            builder.Services.AddScoped<HpskSite.Services.Staffing.PatrolPlanService>();
            builder.Services.AddSingleton<HpskSite.Services.Staffing.PatrolPracticeThrottle>();
            // Omgång 3 steg 9: funktionärernas tävlingsavsikter och krockarna över hela familjen (veckan).
            builder.Services.AddScoped<HpskSite.Services.Staffing.ShootIntentService>();
            // Steg 3: personens vecka över familjen (PersonWeek).
            builder.Services.AddScoped<HpskSite.Services.Staffing.FamilyWeekService>();
            // Steg 6b: Hitta ersättare (reservpoolen ur självanmälan, rankad efter ledighet och roll).
            builder.Services.AddScoped<HpskSite.Services.Staffing.StaffReplacementService>();
            builder.Services.AddScoped<HpskSite.Services.Staffing.PlacementNoticeService>();
            // Prep documents (sanktion/inbjudan/ritning…) stored under App_Data (survives deploys).
            builder.Services.AddScoped<HpskSite.Services.Staffing.PrepDocumentStorage>();
            // THE PEOPLE LAYER: one row per human across roster + sign-ups + availability + prep ownership.
            // Every people-facing planning surface projects this, so they can't disagree with each other.
            // No table of its own — it composes the services above. See CompetitionPeopleService.
            builder.Services.AddScoped<HpskSite.Services.Staffing.CompetitionPeopleService>();

            // Register BrevoEmailService and named HttpClient
            builder.Services.AddHttpClient("Brevo");
            // Förbundets webbplats (stomprogrammet). Omdirigeringar följs för hand i anroparen, så att
            // varje steg kan prövas mot värden.
            builder.Services.AddHttpClient("Forbundet", c => { c.Timeout = TimeSpan.FromSeconds(20); c.DefaultRequestHeaders.UserAgent.ParseAdd("pistol.nu/1.0 (+https://pistol.nu)"); })
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            builder.Services.AddScoped<BrevoEmailService>();

            // Configure document archive options from appsettings.json
            builder.Services.Configure<DocumentArchiveOptions>(
                builder.Config.GetSection("DocumentArchive"));
        }
    }
}
