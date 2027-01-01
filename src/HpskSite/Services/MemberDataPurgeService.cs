using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Services
{
    /// <summary>
    /// Hard-delete helper: removes EVERY row across the app's custom DB tables where the given
    /// Umbraco member is the SUBJECT (the row is that member's own data). Used when a member is
    /// hard-deleted so no orphaned personal data lingers in the custom tables.
    ///
    /// CORRECTNESS RULE (see the (table, column) map below):
    ///   A row is deleted ONLY when the member is the OWNER/SUBJECT of it — the table's primary
    ///   member column (MemberId, CandidateMemberId, HolderMemberId, …). ACTOR / audit columns
    ///   (EnteredBy, EnteredByMemberId, CreatedByMemberId, SignedOffByMemberId, ValidatedByMemberId,
    ///   VerifiedByMemberId, AssignedByMemberId, PaidConfirmedByMemberId, RequestedApproverMemberId,
    ///   IssuedByMemberId, CertifiedByMemberId, RevokedByMemberId, ReviewedByMemberId, ApprovedByMemberId,
    ///   AppliedByMemberId, ResponseByMemberId, GrantedByMemberId, EnabledByMemberId, RangeOfficerId, …)
    ///   only record who performed an action on someone else's row and are NEVER used here. Tables that
    ///   reference the member solely through an actor column are deliberately omitted (see _skipped notes).
    ///
    /// This is destructive and irreversible. Every statement is table-existence-guarded so a
    /// not-yet-created table is a silent no-op, and each runs in its own try/catch so a single
    /// failure can't abort the rest of the purge.
    /// </summary>
    public class MemberDataPurgeService
    {
        private readonly IScopeProvider _scopeProvider;

        public MemberDataPurgeService(IScopeProvider scopeProvider)
        {
            _scopeProvider = scopeProvider;
        }

        // -------------------------------------------------------------------------------------------------
        // Authoritative (table, subject-column) map. Derived by reading every CREATE TABLE in
        // Migrations/*.sql + Scripts/*.sql and confirming the real column name per table.
        //
        // Deliberately SKIPPED (actor-only OR no member column — never the subject's own row):
        //   MembershipFeeCategory        — no member column (ClubId/Year only)
        //   ClubDpaAcceptance            — only AcceptedByMemberId (actor; the row is about the CLUB)
        //   CompetitionTeam              — CreatedBy (actor) + ClubId; a team is not "about" one member
        //   CompetitionTeamMember        — INCLUDED below (MemberId = this member is a team member)
        //   TrainingGroups               — CreatedByMemberId (actor/owner); the group is not the member's data
        //   TrainingMatches              — CreatedByMemberId (actor); the match row is not the member's data
        //   TrainingMatchTeams           — CreatedBy (actor) + ClubId; no subject member column
        //   PrecisionResultEntrySession  — RangeOfficerId only (actor; a live entry-lock, not the shooter's data)
        //   Courses / CourseModules / CoursePrerequisites / CourseTestVersions — no member column
        //   (Training match SERIES scores are stored in the shared TrainingScores table — covered below.)
        // -------------------------------------------------------------------------------------------------
        /// <summary>
        /// Shared with <see cref="MemberMergeService"/>, which moves these same rows to another
        /// member instead of deleting them. One map, two operations — if a new table is added
        /// here, merge picks it up for free. Two copies would drift, and a drifted merge silently
        /// leaves a person's results behind on a member that is about to be deleted.
        /// </summary>
        public static (string Table, string Column)[] SubjectTables => _tables;

        private static readonly (string Table, string Column)[] _tables = new[]
        {
            // ── Membership / keys / föreningsintyg / fees ──
            ("ClubMembership",               "MemberId"),
            ("MemberAccessKey",              "MemberId"),
            ("MemberToken",                  "MemberId"),
            ("MemberTutorialWatch",          "MemberId"),
            // Klubbchatten steg 0: medlemmens ämnesinställningar för push. Surrogat-Id + unikt (MemberId, Topic) → sammanslagningen tar krockar rad för rad.
            ("MemberNotificationPreference", "MemberId"),
            // Klubbchatten: läsmarkör/tystning och medlemskap i egna kanaler är uppgifter om personen och har inget värde utan den → hård radering (surrogat-Id + unikt index: sammanslagningen tar krockar rad för rad).
            ("ChannelReadMarker",            "MemberId"),
            // Förfrågan om klubbadmin (2026-12-16): medlemmens egna förfrågningar är uppgifter om personen. Surrogat-Id; det filtrerade unika indexet (ClubId, MemberId, bara Open) tar krockar rad för rad.
            ("ClubAdminRequest",             "MemberId"),
            // Tillfällig första klubbadmin: raden är en uppgift om personen och har inget värde utan den → hård radering.
            ("ClubAdminProvisional",         "MemberId"),
            ("ClubChannelMember",            "MemberId"),
            // Klubbchatten: en reaktion (gilla) är en uppgift om personen och har inget värde utan den → hård radering (unikt (MessageId, MemberId): sammanslagningen tar krockar rad för rad).
            ("ClubChatReaction",             "MemberId"),
            // Klubbchatten: åldersintyget är en uppgift om personen → hård radering (unikt MemberId: sammanslagningen tar krockar rad för rad).
            ("ClubChatAgeAttestation",       "MemberId"),
            // Klubbchatten 1b: ett förslag om att lämna över ansvaret TILL en person har inget värde utan personen → hård radering (surrogat-Id, inget unikt index på medlem).
            ("ClubChannelDelegation",        "ToMemberId"),
            ("MemberCertificateIssue",       "MemberId"),
            ("MembershipFeeCharge",          "MemberId"),
            ("ClubMembershipOption",         "MemberId"),   // kassörens ikryssade tillval (unikt per medlem/klubb/tillval — sammanslagningen tar krockar rad för rad)
            // Åldersreglerna (steg 3b): undantaget och loggen om typbyten är uppgifter om medlemmen. Båda har surrogat-Id (MoveRowByRow).
            // Sammanslagningen flyttar undantaget till överlevaren (försiktigast: inget byts av sig självt); krockar går rad för rad.
            // ByMemberId är aktören (kassören) och räknas inte.
            ("ClubMemberAgeRuleOptOut",      "MemberId"),
            ("ClubMembershipTypeChange",     "MemberId"),

            // ── Certifications ──
            ("MemberCertifications",         "MemberId"),
            ("CertificationRequests",        "CandidateMemberId"),   // subject = the member the cert is FOR

            // ── Märken (marksmanship proficiency badges) ──
            // Reaktioner på nyheter (2026-11-19): vem som reagerade är en personuppgift och raden har inget värde utan personen → hård radering. Tabellen har ett surrogat-Id
            // (MemberMergeService.MoveRowByRow kräver det när båda kontona reagerat på samma nyhet och det unika indexet krockar vid sammanslagningen).
            ("SitePostReaction",             "MemberId"),
            // /pqt (2026-11-28): vem som gillade sidan och vem som anmält intresse för märken är uppgifter om personen och raderna har inget värde utan den → hård radering.
            // Båda har surrogat-Id och unikt index på MemberId (MemberMergeService.MoveRowByRow tar krocken rad för rad).
            ("PqtLike",                      "MemberId"),
            ("PqtBadgeInterest",             "MemberId"),
            // Förslagslistan (2026-12-08): en röst och en notis är uppgifter om personen och har inget värde utan den → hård radering. Båda har surrogat-Id och unikt index
            // (MemberMergeService.MoveRowByRow tar krocken rad för rad: den som röstat på båda kontona behåller en röst). En röst vars medlem saknas räknas ändå (Stefan 2026-12-08).
            ("SuggestionVote",               "MemberId"),
            ("SuggestionNotice",             "MemberId"),
            // Klubbprogrammet (F7): önskemålet om att bli tävlingsledare är en uppgift om personen och har inget värde utan den → hård radering.
            // Surrogat-Id finns (MemberMergeService kräver det när båda kontona önskat samma tävling och det unika indexet krockar).
            ("CompetitionManagerWish",       "MemberId"),

            ("MemberBadge",                  "MemberId"),
            ("MemberBadgeQualification",     "MemberId"),
            ("MarkenSeries",                 "MemberId"),
            ("MarkenCompetitionResult",      "MemberId"),
            ("MarkenStormastarEntry",        "MemberId"),

            // ── Standardmedaljer ──
            ("StandardMedalAward",           "MemberId"),
            ("StandardMedalGoldApplication", "MemberId"),

            // ── Training (log, groups, matches, handicap stats) ──
            ("TrainingScores",              "MemberId"),
            ("MemberTrainingProgress",      "MemberId"),   // Skyttetrappans framsteg (skalplanen B5)
            ("TrainingGroupMembers",        "MemberId"),
            ("TrainingMatchParticipants",   "MemberId"),
            ("TrainingMatchJoinRequests",   "MemberId"),
            ("ShooterStatistics",           "MemberId"),

            // ── Competition results (one per-discipline table + shoot-off + team membership) ──
            ("PrecisionResultEntry",         "MemberId"),
            ("DuellResultEntry",             "MemberId"),
            ("MagnumPrecisionResultEntry",   "MemberId"),
            ("MilsnabbResultEntry",          "MemberId"),
            ("NationellHelmatchResultEntry", "MemberId"),
            ("SpringskytteResultEntry",      "MemberId"),
            // Sportpistol och Standardpistol saknades här — GDPR-rensningen lämnade skyttens resultat kvar, och en
            // sammanslagning flyttade märkesserierna (MarkenSeries) men inte resultaten bakom dem, så nästa
            // synk såg serierna som föräldralösa och raderade dem. (FaltskytteResultEntry saknas också: egen fråga.)
            ("SportpistolResultEntry",       "MemberId"),
            ("StandardpistolResultEntry",    "MemberId"),
            ("CompetitionShootOffEntry",     "MemberId"),
            ("CompetitionTeamMember",        "MemberId"),

            // ── Records / champions (subject = the record/title holder) ──
            ("CompetitionRecords",           "HolderMemberId"),
            ("CompetitionChampions",         "HolderMemberId"),

            // ── Board work (subject = the member who holds the role) ──
            ("BoardRoles",                   "MemberId"),

            // ── Shooting-range activity (subject = the member who shot) ──
            ("RangeActivitySession",         "MemberId"),

            // ── Anmälan och närvaro på händelser och träningar (fas B5) ──
            // GuestOfMemberId är BETALAREN för en gästrad (medlemmen som tog med sin fru), alltså ett
            // subjekt och inte en aktör — vid en sammanslagning ska ansvaret följa med till kontot som
            // blir kvar. SignedUpByMemberId/RecordedByMemberId är aktörer och räknas medvetet inte.
            // ⚠️ ClubTraining.SkjutledareMemberId står INTE här: kartan RADERAR vid gallring, och en
            // träning får inte försvinna för att skjutledarens uppgifter gallras.
            ("ClubEventParticipant",         "MemberId"),
            ("ClubEventParticipant",         "GuestOfMemberId"),

            // ── Lånevapenbokningar (subject = medlemmen som lånar) ──
            ("FirearmBooking",               "MemberId"),

            // ── Tävlingsplanering: funktionärens EGNA uppgifter (anmälan till pass, tillgänglighet) ──
            // Uppdragen i bemanningen och ansvaret i förberedelserna står INTE här — de hör till
            // arrangörens planering och får inte försvinna. De ligger i AssignmentColumns nedan, där
            // gallringen tar bort personuppgifterna men lämnar raden (tillagt 2026-10-21).
            ("StaffAvailability",            "MemberId"),
            ("StaffHelpSignup",              "MemberId"),
            // Omgång 3 steg 9: vilka tävlingar funktionären tänker tävla i (funktionärens egna uppgifter).
            ("PlanningShootIntent",          "MemberId"),
            // Rikstävlingen på hemortens banor (2026-12-17, Expertgruppen K15): skyttens anmälan och starter. Surrogat-Id, ingen FK mellan dem
            // (rensning och sammanslagning går tabell för tabell; en unik krock vid sammanslagning rapporteras, den rättas inte tyst).
            ("NationalEntry",                "MemberId"),
            ("NationalStart",                "MemberId"),
            // Hemortens lag (steg 5): skyttens plats i en förenings lag. Lagets egen rad (förening + lagtävling) är föreningens och rörs inte.
            ("NationalTeamMember",           "MemberId"),
            // Rikstävlingens skjutkortskontroll (steg 4): kontrollen av skyttens kort rensas med skytten; kontrollantens namn släpps i AssignmentColumns.
            ("NationalCardCheck",            "MemberId"),
            // Värdtävlingens valda kontrollant (skiva 2): valet försvinner med medlemmen.
            ("NationalCardChecker",          "MemberId"),
            // Planera dagen: personens eget läge (skjuter först, reserv …) är en uppgift om personen.
            ("PlanningShooterMode",          "MemberId"),
            // Utanför mästerskapet: beslutsloggen (vem som fick sin flagga satt/borttagen) hör till skytten och rensas bara med en
            // GDPR-rensning av medlemmen (Stefan 2026-11-04, beslut 13). Beslutsraden själv hör till anmälan (CASCADE) — bara vem som satte den släpps (AssignmentColumns).
            ("ChampionshipDecisionLog",      "MemberId"),
            // Avanmälan (2026-11-16): raden bär skyttens namn, klubb och klasser — en uppgift om skytten. WithdrawnByMemberId/RefundedByMemberId är aktörer och räknas inte.
            ("CompetitionWithdrawal",        "MemberId"),
            // Betalningsintyget (2026-12-17): en anmälan som väntar på skyttens intyg bär skyttens id; raden är kortlivad men räknas som personuppgift.
            ("CompetitionRegistrationPaymentHold", "MemberId"),

            // ── Kursen (fas D): anteckningar och registrerade serier om deltagaren ──
            // AuthorMemberId/RecordedByMemberId är aktörer och räknas inte.
            ("TrainingCourseNote",           "MemberId"),
            ("TrainingCourseSeries",         "MemberId"),

            // ── Auth / devices / push ──
            ("RefreshTokens",                "MemberId"),
            ("DeviceRegistrations",          "MemberId"),
            ("WebPushSubscription",          "MemberId"),
            ("ScheduleReminderLog",          "MemberId"),   // påminnelsernas spärr (push och veckomejl) — bär medlems-id och nyckel

            // ── Ranking / stats ──
            ("RankingSnapshot",              "MemberId"),

            // ── Utbildning (course access / results / reviewer grant — all the member's own) ──
            ("CourseTestAccess",             "MemberId"),
            ("CourseTestResults",            "MemberId"),
            ("CourseReviewers",              "MemberId"),
        };

        /// <summary>
        /// Rader som PEKAR på medlemmen men tillhör någon annan — ett funktionärsuppdrag i en tävlings
        /// bemanning, ansvaret för ett område eller en uppgift i förberedelserna. Vid gallring tas
        /// personuppgifterna bort (medlemmen och de denormaliserade namnen/kontaktuppgifterna) och raden
        /// står kvar, eftersom arrangörens planering inte får tappa en rad för att en medlem gallras. Vid en
        /// sammanslagning flyttas medlemskolumnen till kontot som blir kvar, precis som SubjectTables.
        /// <para>ClearSql är resten av SET-satsen vid gallring (efter att medlemskolumnen satts till NULL).</para>
        /// </summary>
        public static (string Table, string MemberColumn, string ClearSql)[] AssignmentColumns => _assignmentColumns;

        private static readonly (string Table, string MemberColumn, string ClearSql)[] _assignmentColumns = new[]
        {
            ("StaffAssignment", "MemberId",
                "DisplayName = N'Borttagen medlem', Phone = NULL, Email = NULL, OriginalName = NULL, Note = NULL, HasAdminAccess = 0"),
            // Kontrollanten som godkände/avvisade ett skjutkort släpps vid gallring; kontrollen står kvar (namnet blir "Borttagen medlem").
            ("NationalCardCheck", "DecidedByMemberId", "DecidedByName = N'Borttagen medlem'"),
            ("WorkArea",        "ResponsibleMemberId", "ResponsibleName = NULL"),
            ("WorkItem",        "AssignedMemberId",    "AssignedName = NULL"),
            // Tävlingsplaneringen (2026-10-21): deltagarraden står kvar så att meddelandena behåller
            // en författare, men tappar namnet och gästadressen. Svar, röster och läsmarkering pekar på
            // deltagaren (PlanningMember.Id), aldrig på medlemmen — de behöver ingen egen rad här.
            ("PlanningMember",  "MemberId",
                "DisplayName = N'Borttagen medlem', GuestEmail = NULL, RemovedAt = ISNULL(RemovedAt, GETDATE())"),
            // Medlemmens egen förfrågan om att få vara med i en planering: namn och skäl tas bort.
            ("PlanningRequest", "MemberId",
                "Name = N'Borttagen medlem', Message = NULL, ProposedRepresents = NULL"),
            // Fältskytte (2026-10-31): "gå i samma patrull som" pekar på en annan medlem men tillhör den som valde. Vid gallring/sammanslagning
            // släpps pekaren (NULL, eller flyttas till kontot som blir kvar) och raden står kvar. ClearSql får inte vara tom (satsen blir "SET x = NULL, " = syntaxfel),
            // därför en neutral tilldelning.
            ("CompetitionRegistrationClass", "JoinMemberId", "ClassKey = ClassKey"),
            // Utanför mästerskapet: den som SATTE beslutet (arrangören) släpps vid gallring; själva beslutet och loggraden står kvar
            // (SetByMemberId är NULL-bar, CHECK tillåter NULL). ClearSql får inte nämna medlemskolumnen och inte vara tom.
            ("CompetitionRegistrationClassDecision", "SetByMemberId", "SetAt = SetAt"),
            ("ChampionshipDecisionLog",              "SetByMemberId", "SetAt = SetAt"),
            // Klubbsidorna steg 1 (2026-11-07): vem som slog på den nya sidstrukturen för en klubb/krets är en aktör, inte ett
            // ämne. Pekaren släpps (NULL-bar), raden och brytaren står kvar. ClearSql får inte vara tom eller nämna medlemskolumnen.
            ("SiteOwner",                            "EnabledByMemberId", "UpdatedDate = UpdatedDate"),
            // Klubbsidorna steg 2a (2026-11-08): den som sparade en sida, en version, en loggrad eller öppnade stödläget är en aktör.
            // Pekaren släpps (alla är NULL-bara); sidan, versionen och loggraden står kvar (loggen bär bara hash, aldrig text).
            ("SiteOwner",                            "TermsAcceptedByMemberId", "UpdatedDate = UpdatedDate"),   // den som accepterade villkoren; accepten själv (datum, version) står kvar
            ("SitePage",                             "UpdatedByMemberId", "UpdatedDate = UpdatedDate"),
            ("SitePageVersion",                      "SavedByMemberId",   "SavedDate = SavedDate"),
            ("SiteAudit",                            "ActorMemberId",     "CreatedDate = CreatedDate"),
            ("SiteSupportGrant",                     "MemberId",          "CreatedDate = CreatedDate"),
            ("SiteFile",                             "UploadedByMemberId", "UploadedDate = UploadedDate"),   // bilden står kvar, uppladdaren släpps
            ("SiteFormEntry",                        "HandledByMemberId", "CreatedDate = CreatedDate"),      // anmälan står kvar (den hör till föreningen), bara vem som avgjorde släpps
            // Nyheterna (2026-11-13): nyheten hör till föreningen och står kvar; författaren släpps och namnet på raden blir neutralt ("Tidigare medlem").
            ("SitePost",                             "AuthorMemberId",    "AuthorName = N'Tidigare medlem'"),
            ("SitePost",                             "UpdatedByMemberId", "UpdatedDate = UpdatedDate"),
            // Nyheternas galleri, kommentarer och bildförfrågningar (2026-11-19). Den här kartan är GDPR-raderingsvägen: en raderingsbegäran tömmer kommentarens TEXT och namn (en kommentar
            // kan nämna personen själv). Ett vanligt utträde anonymiserar bara namnet vid visning (SiteNewsCommentsFactory) — texten står då kvar. Samtycket står kvar men personen som
            // bekräftade släpps. Förfrågans och anmälans fria text rensas: den kan nämna namn.
            ("SitePostComment",                      "AuthorMemberId",    "AuthorName = N'Tidigare medlem', Body = N'(Kommentaren är raderad på begäran)'"),
            ("SitePostComment",                      "DeletedByMemberId", "CreatedDate = CreatedDate"),
            ("SitePostCommentReport",                "ReporterMemberId",  "Reason = NULL"),
            ("SitePostCommentReport",                "HandledByMemberId", "CreatedDate = CreatedDate"),
            ("SiteOwner",                            "NewsCommentsEnabledByMemberId", "NewsCommentsEnabled = NewsCommentsEnabled"),
            ("SitePostImage",                        "ConsentByMemberId", "ConsentDate = ConsentDate"),
            ("SitePostImageRequest",                 "RequesterMemberId", "Message = NULL"),
            ("SitePostImageRequest",                 "HandledByMemberId", "CreatedDate = CreatedDate"),
            // /pqt (2026-11-28): samma regler som nyhetskommentarerna. En raderingsbegäran tömmer kommentarens text och namn; anmälarens fria text rensas; de som raderade/hanterade är aktörer.
            ("PqtComment",                           "AuthorMemberId",    "AuthorName = N'Tidigare medlem', Body = N'(Kommentaren är raderad på begäran)'"),
            ("PqtComment",                           "DeletedByMemberId", "CreatedDate = CreatedDate"),
            ("PqtCommentReport",                     "ReporterMemberId",  "Reason = NULL"),
            ("PqtCommentReport",                     "HandledByMemberId", "CreatedDate = CreatedDate"),
            // Förslagslistan (2026-12-08). Förslaget står kvar (andras röster hänger på det) men texten töms vid en raderingsbegäran (en text kan nämna personen); författaren släpps.
            // Kommentarens text och namn töms som på nyheterna och /pqt; anmälarens fria text rensas; de som dolde/slog ihop/hanterade/raderade är aktörer.
            ("Suggestion",                           "AuthorMemberId",    "Title = N'(Raderat på begäran)', Body = N'(Förslaget är raderat på begäran)'"),
            ("Suggestion",                           "MergedByMemberId",  "CreatedDate = CreatedDate"),
            ("Suggestion",                           "HiddenByMemberId",  "CreatedDate = CreatedDate"),
            ("SuggestionComment",                    "AuthorMemberId",    "AuthorName = N'Tidigare medlem', Body = N'(Kommentaren är raderad på begäran)'"),
            ("SuggestionComment",                    "DeletedByMemberId", "CreatedDate = CreatedDate"),
            ("SuggestionCommentReport",              "ReporterMemberId",  "Reason = NULL"),
            ("SuggestionCommentReport",              "HandledByMemberId", "CreatedDate = CreatedDate"),
            ("SuggestionReport",                     "ReporterMemberId",  "Reason = NULL"),
            ("SuggestionReport",                     "HandledByMemberId", "CreatedDate = CreatedDate"),
            ("SuggestionEvent",                      "ByMemberId",        "CreatedDate = CreatedDate"),
            // Klubbchatten (2026-12-02). En raderingsbegäran tömmer meddelandets text och namn (en text kan nämna personen); borttagen-av, rapportens parter och ansvarsraden släpps
            // (alla kolumner är NULL-bara). Rapportens ögonblicksbild (BodySnapshot) rensas för den raderades EGNA inlägg. Ansvarsraden behåller NAMNET (AcceptedByName) som bevis på godkännandet.
            // 1b (Stefan 2026-12-02): en raderad medlems meddelanden FÖRSVINNER ur tråden (DeletedDate sätts, ListMessages visar inte raden). En bild överlever annars en raderingsbegäran:
            // gallringens steg 2a tar bort filen för varje bild vars meddelande är raderat, och för en uppladdad men aldrig skickad bild efter 24 timmar.
            ("ClubChatMessage",                      "AuthorMemberId",    "AuthorName = N'Tidigare medlem', Body = N'', DeletedDate = COALESCE(DeletedDate, SYSDATETIME()), DeletedReason = COALESCE(DeletedReason, N'Erasure')"),
            ("ClubChatMessage",                      "DeletedByMemberId", "CreatedDate = CreatedDate"),
            ("ClubChatReport",                       "AuthorMemberId",    "AuthorName = N'Tidigare medlem', BodySnapshot = N''"),
            ("ClubChatReport",                       "ReporterMemberId",  "Comment = NULL"),
            ("ClubChatReport",                       "HandledByMemberId", "CreatedDate = CreatedDate"),
            ("ClubChannelResponsibility",            "ResponsibleMemberId", "AcceptedDate = AcceptedDate"),
            ("ClubChannelResponsibility",            "AcceptedByMemberId", "AcceptedDate = AcceptedDate"),
            ("ClubChannelMember",                    "InvitedByMemberId", "InvitedDate = InvitedDate"),
            ("ClubChannelMember",                    "EndedByMemberId",   "InvitedDate = InvitedDate"),
            ("ClubChannel",                          "CreatedByMemberId", "CreatedDate = CreatedDate"),
            // Klubbchatten 1b: bildens uppladdare släpps; raden och filen städas av gallringen via meddelandet. Den som föreslog en överlämning släpps (förslaget står kvar tills det avgjorts).
            ("ClubChatImage",                        "UploadedByMemberId", "UploadedDate = UploadedDate"),
            ("ClubChannelDelegation",                "FromMemberId",      "ProposedDate = ProposedDate"),
            ("ClubChannelAudience",                  "AddedByMemberId",   "CreatedDate = CreatedDate"),
            // Kretsutlysningen F2 (2026-11-20). Tävlingsansökans kontaktperson är en uppgift om personen (namn, e-post, telefon): släpps vid gallring, ansökan står kvar
            // (den hör till klubben och kretsens beslut). Rättning av en lucka som fanns sedan fas 4 — ansökans händelserader (ByName) har ByMemberId NOT NULL och kan inte släppas utan en
            // schemaändring i prod; den är en egen fråga.
            ("CompetitionApplication",               "ContactMemberId",   "ContactName = NULL, ContactEmail = NULL, ContactPhone = NULL"),
            // Utlysningens aktörer (vem som la till, ändrade datum, utsåg) och händelseloggens namn. Utlysningen och loggen står kvar (kretsens program och "varför fick klubben X tävlingen?").
            ("CompetitionCall",                      "CreatedByMemberId",     "UpdatedAt = UpdatedAt"),
            ("CompetitionCall",                      "AwardedByMemberId",     "UpdatedAt = UpdatedAt"),
            ("CompetitionCall",                      "DateChangedByMemberId", "UpdatedAt = UpdatedAt"),
            ("CompetitionCallEvent",                 "ByMemberId",            "ByName = N'Borttagen medlem'"),
            // Förfrågan om klubbadmin: den som avgjorde släpps, raden (och dess utfall) står kvar för medlemmen som bad.
            ("ClubAdminRequest",                     "DecidedByMemberId",     "DecidedByName = N'Borttagen medlem'"),
            // Klubbens önskemål (F3): kontaktpersonen och den som skrev in det åt klubben är uppgifter om personer; anteckningen kan nämna namn.
            ("CompetitionCallWish",                  "ContactMemberId",       "Note = NULL"),
            ("CompetitionCallWish",                  "RegisteredByMemberId",  "UpdatedAt = UpdatedAt"),
            // Klubbprogrammet (F7): den som stängde rollen är en aktör; stängningen står kvar.
            ("CompetitionManagerClosure",            "ClosedByMemberId",      "ClosedAt = ClosedAt"),
            ("CompetitionManagerSeek",               "OpenedByMemberId",      "OpenedAt = OpenedAt"),
            // Stationskortets Full/Kompakt (fas 3b): den som satte valet är en aktör; valet står kvar.
            ("FaltskytteStationPrintOption",         "UpdatedByMemberId",     "UpdatedAt = UpdatedAt"),
        };

        /// <summary>
        /// Deletes all subject-owned rows for <paramref name="memberId"/> across every mapped table.
        /// Runs in a single auto-completing scope; each table is guarded + isolated so partial
        /// failures are recorded and don't abort the rest.
        /// </summary>
        public MemberPurgeResult PurgeMemberData(int memberId)
        {
            var result = new MemberPurgeResult();

            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            var db = scope.Database;

            foreach (var (table, column) in _tables)
            {
                try
                {
                    // OBJECT_ID guard → a not-yet-created table is a silent no-op (never throws).
                    var deleted = db.Execute(
                        $"IF OBJECT_ID('dbo.{table}','U') IS NOT NULL DELETE FROM [{table}] WHERE [{column}] = @0",
                        memberId);

                    if (deleted > 0)
                    {
                        result.Deleted[table] = deleted;
                        result.TotalRowsDeleted += deleted;
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{table}: {ex.Message}");
                }
            }

            foreach (var (table, column, clearSql) in _assignmentColumns)
            {
                try
                {
                    var cleared = db.Execute(
                        $"IF OBJECT_ID('dbo.{table}','U') IS NOT NULL UPDATE [{table}] SET [{column}] = NULL, {clearSql} WHERE [{column}] = @0",
                        memberId);

                    if (cleared > 0)
                    {
                        result.Anonymized[table] = cleared;
                        result.TotalRowsAnonymized += cleared;
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{table}: {ex.Message}");
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Outcome of a <see cref="MemberDataPurgeService.PurgeMemberData"/> call.
    /// </summary>
    public class MemberPurgeResult
    {
        /// <summary>Total rows deleted across all tables.</summary>
        public int TotalRowsDeleted;

        /// <summary>Per-table deleted-row counts (only tables that deleted &gt; 0 rows appear).</summary>
        public Dictionary<string, int> Deleted = new();

        /// <summary>Rows kept but stripped of the member's personal data (<see cref="MemberDataPurgeService.AssignmentColumns"/>).</summary>
        public int TotalRowsAnonymized;

        /// <summary>Per-table anonymized-row counts.</summary>
        public Dictionary<string, int> Anonymized = new();

        /// <summary>"Table: message" for any table whose delete threw (the rest still ran).</summary>
        public List<string> Errors = new();
    }
}
