using HpskSite.Services;
using HpskSite.Services.Chat;
using HpskSite.Services.Hosting;
using HpskSite.Services.Notifications;
using HpskSite.Services.SitePages;
using HpskSite.Services.SiteSettings;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Web.Website.Controllers;

namespace HpskSite.Controllers
{
    /// <summary>
    /// JSON-ytan för klubbchatten (1a). Ordningen är alltid: inloggad FÖRE allt (ingen räknare, ingen databas för en anonym) → brytare/DPA →
    /// <see cref="ChatActors"/> färskt per anrop → <see cref="ChatAccess"/> → kanalreglerna. Kanalens klubb tas ur KANALEN, aldrig ur anropet
    /// (id-lagen, ingen IDOR): en kanal man inte får läsa svarar "finns inte", exakt som en som saknas. Text renderas med textContent i klienten.
    /// Poll är korrekthetsvägen (<c>Messages?after=</c>); ingen hubb i 1a.
    /// </summary>
    public partial class ClubChatController : SurfaceController
    {
        private const int PollLimitPerMinute = 90;
        private const int PulseLimitPerMinute = 60;   // en puls var 2:a sekund i samtalsläge = 30/min; marginal för flera flikar

        private readonly IMemberManager _members;
        private readonly IMemberService _memberService;
        private readonly ChatStore _store;
        private readonly ChatActors _actors;
        private readonly ChatAlerts _alerts;
        private readonly RateCounterService _rate;
        private readonly SiteSettingService _settings;
        private readonly ChatAvailabilityService _availability;
        private readonly ChatPushService _pushService;
        private readonly AdminAuthorizationService _admin;
        private readonly BoardWorkService _work;
        private readonly MemberPropertyReader _props;
        private readonly ClubRosterService _roster;
        private readonly MemberNotificationPreferenceService _prefs;
        private readonly WebPushService _pushSubscriptions;
        private readonly ChatImageStorage _images;
        private readonly IConfiguration _config;
        private readonly ILogger<ClubChatController> _logger;
        private readonly ClubService _clubs;
        private readonly DpaAcceptanceService _dpa;
        private readonly ChatAudiences _audiences;
        private readonly ChatPushNudge _pushNudge;
        private readonly ChatPresence _presence;
        private readonly IChatRegionDirectory _regions;

        public ClubChatController(IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory,
            ServiceContext services, AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            IMemberManager members, IMemberService memberService, ChatStore store, ChatActors actors, ChatAlerts alerts, RateCounterService rate,
            SiteSettingService settings, ChatAvailabilityService availability, AdminAuthorizationService admin, BoardWorkService work, MemberPropertyReader props,
            ClubRosterService roster, MemberNotificationPreferenceService prefs, ChatPushService pushService, WebPushService pushSubscriptions,
            ChatImageStorage images, IConfiguration config, ILogger<ClubChatController> logger, ClubService clubs, DpaAcceptanceService dpa, ChatAudiences audiences,
            ChatPushNudge pushNudge, ChatPresence presence, IChatRegionDirectory regions)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _regions = regions;
            _clubs = clubs; _dpa = dpa; _audiences = audiences; _pushNudge = pushNudge; _presence = presence;
            _members = members; _memberService = memberService; _store = store; _actors = actors; _alerts = alerts; _rate = rate;
            _settings = settings; _availability = availability; _admin = admin; _work = work; _props = props; _roster = roster; _prefs = prefs; _pushService = pushService; _pushSubscriptions = pushSubscriptions;
            _images = images; _config = config; _logger = logger;
        }

        // ── Gemensamt ──

        private IActionResult Fail(string message, string? code = null) => Json(new { success = false, message, code });
        private IActionResult NotFoundJson() => Fail("Kanalen finns inte.", "notfound");
        private bool Throttled(string key, int limit, TimeSpan window) => _rate.Increment(key, window) > limit;

        private async Task<int> CurrentMemberIdAsync()
        {
            var cur = await _members.GetCurrentMemberAsync();
            if (cur?.Email == null) return 0;
            return _memberService.GetByEmail(cur.Email)?.Id ?? 0;
        }

        private Task<ChatAvailability> AvailabilityAsync(int clubId) => _availability.AvailabilityAsync(clubId);

        private sealed record ChannelCtx(IActionResult? Error, int MemberId = 0, ChatViewer? Viewer = null, ChatChannelRow? Channel = null,
            ChatChannelFacts CF = default, ChatViewerFacts VF = default, bool Moderator = false, ChatStore.ChatChannelViewRow? View = null);

        private static ChatChannelKind KindOf(string kind) => ChatChannelKinds.Parse(kind);

        /// <summary>
        /// Kanalens fakta och betraktarens fakta ur EN rad (<see cref="ChatStore.ChannelViewsForClub"/>). "Har ansvarig" HÄRLEDS
        /// (<see cref="ChatResponsibilityRules.IsValid"/>): raden finns och, för en enskild person, hen är fortfarande aktiv medlem i kanalen och passerar
        /// ChatAccess. Annars står en rad kvar efter att den ansvarige lämnat klubben eller blivit låst. <paramref name="accessCache"/> = ansvarigas
        /// ChatAccess, en uppslagning per person och anrop (inte per kanal).
        /// </summary>
        private async Task<(ChatChannelFacts CF, ChatViewerFacts VF)> FactsOfAsync(ChatStore.ChatChannelViewRow v, ChatViewer viewer, Dictionary<int, bool> accessCache)
        {
            bool valid = false;
            if (v.RespKind != null)
            {
                bool isBoard = v.RespKind == "Board";
                bool activeMember = false, hasAccess = false;
                if (!isBoard && v.RespMemberId is int rid)
                {
                    activeMember = v.RespIsActiveMember == 1;
                    if (activeMember && !accessCache.TryGetValue(rid, out hasAccess))
                    {
                        hasAccess = (await _actors.ResolveAsync(rid, v.OwnerType == "Region" ? ChatOwner.Region(v.OwnerId) : ChatOwner.Club(v.OwnerId)))?.Access == ChatAccessDecision.Allowed;
                        accessCache[rid] = hasAccess;
                    }
                }
                valid = ChatResponsibilityRules.IsValid(new ChatResponsibilityFacts(true, isBoard, activeMember, hasAccess));
            }
            bool iAmResponsible = v.RespKind == "Member" && v.RespMemberId == viewer.MemberId;
            var cf = new ChatChannelFacts(KindOf(v.Kind), v.WriteMode == "AdminOnly" ? ChatWriteMode.AdminOnly : ChatWriteMode.All, valid, v.ClosedDate != null);
            return (cf, viewer.ForChannel(v.IsActiveMember == 1, iAmResponsible && v.IsActiveMember == 1));
        }

        /// <summary>Vilken relation till kanalen som släpper in anroparen i gaten. <c>Read</c> = får läsa den (de flesta anrop).</summary>
        private enum ChannelNeed
        {
            Read,
            /// <summary>Har en obesvarad inbjudan till kanalen (Gå med / Avböj): ser kanalens inbjudan men aldrig innehållet.</summary>
            Invitee,
            /// <summary>Läser kanalen, eller är styrelsen som ser att den finns (Ta över, Stäng): aldrig innehållet.</summary>
            ReadOrExistence,
        }

        /// <summary>Kanalens gate för läs/skriv/moderera. Alla fel utom "logga in" och "stängt" svarar som "finns inte".</summary>
        /// <param name="allowRegion">
        /// Släpper in en KRETSKANAL. Av som förval: nästan alla åtgärder läser <c>Channel.OwnerId</c> som ett klubbid (klubbens namn, mejl, kvot, push), och ett kretsid är aldrig ett klubbid.
        /// Bara åtgärder som är genomgångna för kretsen sätter den (Messages, Pulse, Send, EditMessage, Delete, MarkRead, Mute, DismissBand, Mentionables).
        /// </param>
        private async Task<ChannelCtx> ChannelGateAsync(int channelId, ChannelNeed need = ChannelNeed.Read, bool allowRegion = false)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return new ChannelCtx(Fail("Logga in för att använda klubbchatten.", "login"));
            if (channelId <= 0) return new ChannelCtx(NotFoundJson());
            var ch = _store.GetChannel(channelId);
            bool isRegion = ch != null && ch.OwnerType == "Region";
            if (ch == null || (ch.OwnerType != "Club" && !(isRegion && allowRegion))) return new ChannelCtx(NotFoundJson());
            if (isRegion) return await RegionGateAsync(memberId, ch, channelId, need);
            // ⚠️ Ordningen är medveten (Expertgruppen 1b K6): medlemskap och läsrätt FÖRE tillgängligheten. Annars skiljer "Klubbchatten är inte öppen" en kanal som
            // finns (i en klubb där chatten är av) från en som saknas, och en inloggad användare kan lista kanal-id och klubbarnas pilotläge. Allt som inte är läsbart
            // för anroparen svarar exakt som en kanal som inte finns.
            var viewer = await _actors.ResolveAsync(memberId, ch.OwnerId);
            if (viewer == null) return new ChannelCtx(NotFoundJson());
            var view = _store.ChannelView(ch.OwnerId, memberId, channelId);
            if (view == null) return new ChannelCtx(NotFoundJson());
            var (cf, vf) = await FactsOfAsync(view, viewer, new Dictionary<int, bool>());
            bool related = need switch
            {
                ChannelNeed.Invitee => ChatCustomChannelRules.CanRespondToInvite(cf, vf, ChatCustomChannelRules.ParseState(view.MyState)),
                ChannelNeed.ReadOrExistence => ChatChannelRules.CanRead(cf, vf) || ChatChannelRules.CanSeeExistence(cf, vf),
                _ => ChatChannelRules.CanRead(cf, vf),
            };
            if (!related) return new ChannelCtx(NotFoundJson());
            if (await AvailabilityAsync(ch.OwnerId) != ChatAvailability.Available) return new ChannelCtx(Fail("Klubbchatten är inte öppen.", "unavailable"));
            return new ChannelCtx(null, memberId, viewer, ch, cf, vf, ChatChannelRules.CanModerate(cf, vf), view);
        }

        /// <summary>Kretskanalens gate: samma ordning och samma regler som klubbens, mot kretsens betraktare, vy och tillgänglighet.</summary>
        private async Task<ChannelCtx> RegionGateAsync(int memberId, ChatChannelRow ch, int channelId, ChannelNeed need)
        {
            var owner = ChatOwner.Region(ch.OwnerId);
            var viewer = await _actors.ResolveAsync(memberId, owner);
            if (viewer == null) return new ChannelCtx(NotFoundJson());
            var view = _store.ChannelViewRegion(ch.OwnerId, memberId, channelId);
            if (view == null) return new ChannelCtx(NotFoundJson());
            var (cf, vf) = await FactsOfAsync(view, viewer, new Dictionary<int, bool>());
            bool related = need switch
            {
                ChannelNeed.Invitee => ChatCustomChannelRules.CanRespondToInvite(cf, vf, ChatCustomChannelRules.ParseState(view.MyState)),
                ChannelNeed.ReadOrExistence => ChatChannelRules.CanRead(cf, vf) || ChatChannelRules.CanSeeExistence(cf, vf),
                _ => ChatChannelRules.CanRead(cf, vf),
            };
            if (!related) return new ChannelCtx(NotFoundJson());
            if (await _availability.AvailabilityAsync(owner) != ChatAvailability.Available) return new ChannelCtx(Fail("Kretschatten är inte öppen.", "unavailable"));
            return new ChannelCtx(null, memberId, viewer, ch, cf, vf, ChatChannelRules.CanModerate(cf, vf), view);
        }

        /// <summary>Historikgolvet. En egen kanal: den dag medlemmen gick med (ur kanalraden), annars klubbens/styrelsens regel.</summary>
        private static DateTime FloorFor(ChatViewer v, ChatStore.ChatChannelViewRow ch)
            => ChatChannelRules.HistoryFloor(KindOf(ch.Kind), v.MemberSince, v.MembershipRowCreated, ch.MyJoinedDate, v.BoardRoleAssigned);

        private string ClubName(int clubId) => _work.OwnerContact(HpskSite.Models.DocumentOwnerType.Club, clubId).Name;

        private string ChatUrl(int clubId) => Request.PublicBase() + "/klubbchatt?clubId=" + clubId;

        /// <summary>
        /// Länk till en bestämd vy i klubbens chatt (t.ex. "start" eller "rapporter"). Utan vyn väljer sidan "senaste konversationen" över ALLA klubbar mottagaren är med i,
        /// så en knapp i ett mejl som lovar en viss sak måste bära vyn och klubben i adressen.
        /// </summary>
        private string ChatUrl(int clubId, string view) => ChatUrl(clubId) + "#vy=" + view + "&club=" + clubId;

        /// <summary>Klubbens logotyp som en liten kvadratisk bild (avatar för kanalen Hela klubben). Tom sträng när klubben saknar logotyp.</summary>
        private string ClubLogoUrl(int clubId)
        {
            try
            {
                if (clubId <= 0 || !UmbracoContextAccessor.TryGetUmbracoContext(out var ctx)) return "";
                var logo = ctx.Content?.GetById(clubId)?.Value<Umbraco.Cms.Core.Models.PublishedContent.IPublishedContent>("logo");
                var url = logo?.Url();
                return string.IsNullOrWhiteSpace(url) ? "" : url + "?width=80&height=80&rmode=pad";
            }
            catch { return ""; }
        }

        /// <summary>Klubbens adminpanel (där PUB-avtalet godkänns). Tom sträng när klubbsidan inte finns.</summary>
        private string ClubAdminUrl(int clubId)
        {
            if (clubId <= 0 || !UmbracoContextAccessor.TryGetUmbracoContext(out var ctx)) return "";
            var n = ctx.Content?.GetById(clubId);
            return n == null || n.ContentType.Alias != "club" ? "" : n.Url() + "#clubAdmin";
        }

        // ── Översikt ──

        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem; ChatAccess (godkänd, ej låst, aktivt medlemskap, vuxen) prövas per anrop")]
        public async Task<IActionResult> State(int clubId = 0)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (Throttled($"chat-state:{memberId}", PollLimitPerMinute, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var row = _props.Read(new[] { "primaryClubId", "memberClubIds" }, new[] { memberId }).FirstOrDefault();
            var clubs = row?.AllClubIds ?? new List<int>();
            // En länk kan peka på en klubb du inte är medlem i (till exempel från klubbadminpanelen när du administrerar klubben): då visas dina egna klubbar i stället.
            if (clubId <= 0 || !clubs.Contains(clubId)) clubId = clubs.FirstOrDefault();
            if (clubId <= 0) return Fail("Du är inte medlem i någon klubb.", "noclub");

            var avail = await AvailabilityAsync(clubId);
            var clubName = ClubName(clubId);
            var clubList = clubs.Select(c => new { id = c, name = ClubName(c) }).ToList();
            if (avail != ChatAvailability.Available)
            {
                // Chatten är inte öppen för klubben: rollen skickas med, så att sidan kan visa rätt nästa steg (klubbadmin godkänner avtalet, de andra ber om det).
                var closedViewer = await _actors.ResolveAsync(memberId, clubId);
                bool member = closedViewer != null && closedViewer.Access != ChatAccessDecision.NotMember;
                return Json(new
                {
                    success = true, available = false, reason = avail.ToString(), clubId, clubName, clubShortName = HpskSite.Helpers.ClubNameHelper.Shorten(clubName), clubs = clubList,
                    isMember = member, isClubAdmin = member && closedViewer!.IsClubAdmin, isBoardMember = member && closedViewer!.IsBoardMember,
                    clubAdminUrl = ClubAdminUrl(clubId), logoUrl = ClubLogoUrl(clubId),
                });
            }

            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access == ChatAccessDecision.NotMember || v.Access == ChatAccessDecision.NotApproved || v.Access == ChatAccessDecision.Locked)
                return Fail("Du har inte tillgång till klubbchatten.", "denied");
            if (v.Access != ChatAccessDecision.Allowed)
                return Json(new { success = true, available = true, access = v.Access.ToString(), clubId, clubName, clubShortName = HpskSite.Helpers.ClubNameHelper.Shorten(clubName), logoUrl = ClubLogoUrl(clubId), clubAdminUrl = ClubAdminUrl(clubId), clubs = clubList });

            // Tre listor ur EN fråga: kanalerna jag läser, inbjudningarna jag fått (aldrig innehåll) och — för styrelsen — egna kanaler som finns men som den inte läser.
            var channels = new List<object>();
            var invites = new List<object>();
            var existence = new List<object>();
            ChatStore.ChatChannelViewRow? clubChannel = null;
            var accessCache = new Dictionary<int, bool>();
            var settings = _store.GetClubSettings(clubId);
            var rows = _store.ChannelViewsForClub(clubId, memberId);
            // Överlämningar (1b-4): den jag själv lämnat över (väntar på svar) och de som väntar på MITT svar. Bara obesvarade med frist kvar.
            var pendingByChannel = new Dictionary<int, ChatDelegationRow>();
            foreach (var r in rows.Where(r => r.Kind == "Custom" && r.ClosedDate == null && r.RespKind == "Member" && r.RespMemberId == memberId))
            {
                var pd = _store.PendingDelegation(r.Id);
                if (pd != null && ChatDelegationRules.EffectiveState(pd.State, pd.ExpiresDate <= DateTime.Now) == ChatDelegationState.Pending) pendingByChannel[r.Id] = pd;
            }
            var incoming = _store.PendingDelegationsTo(memberId, clubId);
            var inviterNames = NamesOf(rows.Where(r => r.Kind == "Custom" && r.MyState == "Invited" && r.MyInvitedBy.HasValue).Select(r => r.MyInvitedBy!.Value)
                .Concat(pendingByChannel.Values.Select(p => p.ToMemberId)).Concat(incoming.Where(d => d.FromMemberId.HasValue).Select(d => d.FromMemberId!.Value)));
            foreach (var ch in rows)
            {
                var (cf, vf) = await FactsOfAsync(ch, v, accessCache);
                bool isCustom = ch.Kind == "Custom";
                if (!ChatChannelRules.CanRead(cf, vf))
                {
                    if (!isCustom || ch.ClosedDate != null) continue;
                    if (ChatCustomChannelRules.CanRespondToInvite(cf, vf, ChatCustomChannelRules.ParseState(ch.MyState)))
                        invites.Add(new
                        {
                            id = ch.Id, name = ch.Name, memberCount = ch.MemberCount, responsibleName = ch.RespName, hasResponsible = cf.HasResponsibility,
                            invitedByName = ch.MyInvitedBy.HasValue && inviterNames.TryGetValue(ch.MyInvitedBy.Value, out var inviter) ? inviter : "En medlem",
                            invitedDate = ch.MyInvitedDate?.ToString("yyyy-MM-dd"), retentionMonths = settings.RetentionMonths,
                        });
                    if (ChatChannelRules.CanSeeExistence(cf, vf))
                        existence.Add(new
                        {
                            id = ch.Id, name = ch.Name, memberCount = ch.MemberCount, responsibleName = ch.RespName, hasResponsible = cf.HasResponsibility,
                            canTakeOver = ChatChannelRules.CanTakeOver(cf, vf), canClose = ChatCustomChannelRules.CanClose(cf, vf),
                        });
                    continue;
                }
                if (ch.Kind == "Club") clubChannel = ch;
                var floor = FloorFor(v, ch);
                var lastRead = ch.LastReadMessageId ?? 0;
                var unread = ch.LastMessageId > lastRead ? _store.Unread(ch.Id, memberId, floor, lastRead) : 0;
                var mentioned = unread > 0 && _store.HasUnreadMention(ch.Id, memberId, floor, lastRead);
                channels.Add(new
                {
                    id = ch.Id, kind = ch.Kind, name = ch.Name, writeMode = ch.WriteMode,
                    unread, mentioned,unreadLabel = ChatMessageRules.UnreadLabel(unread), lastMessageId = ch.LastMessageId,
                    canWrite = ChatChannelRules.CanWrite(cf, vf), readOnlyReason = ChatChannelRules.ReadOnlyReason(cf, vf),
                    canModerate = ChatChannelRules.CanModerate(cf, vf), muted = ch.Muted ?? false, mutedUntil = ch.MutedUntil.HasValue && ch.MutedUntil.Value > DateTime.Now ? ch.MutedUntil.Value.ToString("yyyy-MM-ddTHH:mm:ss") : null, bandDismissed = ch.BandDismissed ?? false,
                    historyFrom = floor == DateTime.MaxValue ? null : floor.ToString("yyyy-MM-dd"),
                    // Egna kanaler: det bandet, "Om kanalen" och rälsen bygger sin text av (tavla 7).
                    description = ch.Description, memberCount = isCustom ? ch.MemberCount : (int?)null, responsibleName = isCustom ? ch.RespName : null,
                    hasResponsible = cf.HasResponsibility, isResponsible = vf.IsResponsibleMember,
                    canInvite = ChatCustomChannelRules.CanInvite(cf, vf), canLeave = ChatCustomChannelRules.CanLeave(cf, vf), canClose = ChatCustomChannelRules.CanClose(cf, vf),
                    canDelegate = ChatDelegationRules.CanPropose(cf, vf),
                    delegation = pendingByChannel.TryGetValue(ch.Id, out var pdel)
                        ? new { id = pdel.Id, toMemberId = pdel.ToMemberId, toName = inviterNames.TryGetValue(pdel.ToMemberId, out var tn) ? tn : "en medlem", expires = pdel.ExpiresDate.ToString("yyyy-MM-dd") }
                        : null,
                    retentionMonths = settings.RetentionMonths,
                });
            }
            var who = ChatCustomChannelRules.ParseWho(settings.WhoCanCreate);
            var createRefusal = ChatCustomChannelRules.CanCreate(v.ForChannel(false, false), who,
                _store.CustomCreatedByMemberLast24h(clubId, memberId), _store.OpenCustomCount(clubId));
            bool canSetWho = v.IsClubAdmin || await _admin.IsCurrentUserAdminAsync();
            // Väntande förkortning (3 dagars karens): klubbadmin ser den, med antalet som försvinner, och kan ångra.
            var pendingRetention = canSetWho ? _store.GetPending(clubId) : null;
            object? retentionPending = pendingRetention == null ? null : new
            {
                months = pendingRetention.Months, from = pendingRetention.FromDate.ToString("yyyy-MM-dd"),
                messages = _store.CountExpired(clubId, pendingRetention.Months).Messages,
            };

            bool canOpenClub = v.IsBoardMember || v.IsClubAdmin;
            var moderator = canOpenClub;
            int reportsOpen = moderator ? _store.OpenReportsForClub(clubId).Count : 0;
            var pushOn = _prefs.IsEnabled(memberId, NotificationTopics.ClubChat);
            var pushSender = _prefs.IsEnabled(memberId, NotificationTopics.ClubChatSender);

            var region = await RegionSectionAsync(memberId, clubId);

            return Json(new
            {
                success = true, available = true, access = "Allowed", clubId, clubName, clubs = clubList, region,
                me = new { id = memberId, name = v.DisplayName },
                channels, invites, existence,
                delegations = incoming.Select(d => new
                {
                    id = d.Id, channelId = d.ChannelId, channelName = rows.FirstOrDefault(r => r.Id == d.ChannelId)?.Name ?? "",
                    fromName = d.FromMemberId.HasValue && inviterNames.TryGetValue(d.FromMemberId.Value, out var fn) ? fn : "Ansvarig",
                    expires = d.ExpiresDate.ToString("yyyy-MM-dd"),
                }),
                canCreate = createRefusal == ChatCreateRefusal.None, createRefusal = createRefusal.ToString(),
                canAddGroups = ChatAudienceRules.CanAddGroups(v.ForChannel(false, false)),
                whoCanCreate = who.ToString(), canSetWho, retentionMonths = settings.RetentionMonths, retentionPending,
                // Bildutrymmet: klubbadmin ser hur mycket som används av kvoten (klubben kan inte köpa mer själv; sajtadmin kan höja gränsen).
                imageUsage = canSetWho ? new { usedMb = Math.Round(_store.ImageUsageBytes(clubId) / 1048576.0, 1), limitMb = ClubQuotaBytes(clubId) / 1048576 } : null,
                limits = new { maxChannels = ChatCustomChannelRules.MaxOpenChannelsPerClub, maxMembers = ChatCustomChannelRules.MaxMembersPerChannel, maxPerDay = ChatCustomChannelRules.MaxNewChannelsPerMemberPerDay },
                clubChannelOpened = clubChannel != null,
                canOpenClub, canOpenBoard = v.IsBoardMember && _store.GetClubKindChannel(clubId, "Board") == null,
                clubHasBoard = v.ClubHasBoard, isModerator = moderator, reportsOpen, pushOn, pushSender, clubAdminUrl = ClubAdminUrl(clubId), logoUrl = ClubLogoUrl(clubId), clubShortName = HpskSite.Helpers.ClubNameHelper.Shorten(clubName),
                responsibleText = v.ClubHasBoard ? "Styrelsen" : "Klubbadmin (ingen styrelse är inlagd)",
                textVersion = ChatStore.TextVersion,
            });
        }

        /// <summary>
        /// Öppnar Hela kretsen eller Kretsstyrelsen (ansvarsförbindelsen, som klubbens OpenChannel). Kretsen härleds ur klubben anroparen är medlem i, aldrig ur ett id i anropet.
        /// Kretsstyrelsen öppnas bara av en ledamot i kretsstyrelsen; Hela kretsen av en ledamot eller kretsens egen administratör (aldrig sajt- eller klubbadmin).
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ledamot i kretsstyrelsen eller (Hela kretsen) kretsens egen administratör; ChatAccess mot kretsen; kretsen härleds ur anroparens klubb")]
        public async Task<IActionResult> OpenRegionChannel(int clubId, string kind, bool accepted)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (!accepted) return Fail("Du måste godkänna ansvaret för att öppna kanalen.", "notaccepted");
            if (kind != "Region" && kind != "RegionBoard") return Fail("Okänd kanal.");
            // Klubben måste vara en av anroparens egna: annars kunde vem som helst peka på en annan krets via ett klubbid.
            var clubs = _props.Read(new[] { "primaryClubId", "memberClubIds" }, new[] { memberId }).FirstOrDefault()?.AllClubIds ?? new List<int>();
            if (!clubs.Contains(clubId)) return Fail("Du har inte tillgång till kretschatten.", "denied");
            var regionId = _regions.RegionOfClub(clubId);
            if (regionId <= 0) return Fail("Du har inte tillgång till kretschatten.", "denied");
            var owner = ChatOwner.Region(regionId);
            if (await _availability.AvailabilityAsync(owner) != ChatAvailability.Available) return Fail("Kretschatten är inte öppen.", "unavailable");
            var v = await _actors.ResolveAsync(memberId, owner);
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till kretschatten.", "denied");
            bool may = kind == "RegionBoard" ? v.IsBoardMember : (v.IsBoardMember || v.IsClubAdmin);
            if (!may) return Fail("Bara kretsens styrelse eller kretsadmin kan öppna kanalen.", "denied");
            if (Throttled($"chat-open:{memberId}", 20, TimeSpan.FromDays(1))) return Fail("För många försök.", "rate");

            var ch = _store.EnsureRegionKindChannel(regionId, kind, memberId);
            if (_store.CurrentResponsibility(ch.Id) == null)
                _store.AcceptResponsibility(ch.Id, "Board", null, memberId, v.DisplayName);
            return Json(new { success = true, channelId = ch.Id });
        }

        /// <summary>
        /// Kretsens administratör godkänner PUB-avtalet för kretsen (samma avtal och version som klubbens). Kretsen härleds ur en av anroparens egna klubbar,
        /// och bara kretsens EGEN administratör får göra det (aldrig sajt- eller klubbadmin). Av med <c>Chat:RegionEnabled</c>.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kretsens egen administratör (IsOwnRegionAdmin); kretsen härleds ur anroparens klubb; ChatAccess mot kretsen")]
        public async Task<IActionResult> AcceptRegionDpa(int clubId, bool accepted)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (!accepted) return Fail("Du måste godkänna avtalet.", "notaccepted");
            if (!_availability.RegionEnabled) return Fail("Du har inte tillgång till kretschatten.", "denied");
            var clubs = _props.Read(new[] { "primaryClubId", "memberClubIds" }, new[] { memberId }).FirstOrDefault()?.AllClubIds ?? new List<int>();
            var regionId = clubs.Contains(clubId) ? _regions.RegionOfClub(clubId) : 0;
            if (regionId <= 0) return Fail("Du har inte tillgång till kretschatten.", "denied");
            var v = await _actors.ResolveAsync(memberId, ChatOwner.Region(regionId));
            if (v == null || v.Access != ChatAccessDecision.Allowed || !v.IsClubAdmin) return Fail("Bara kretsens administratör kan godkänna avtalet.", "denied");
            if (Throttled($"chat-regiondpa:{memberId}", 10, TimeSpan.FromDays(1))) return Fail("För många försök.", "rate");
            await _dpa.RecordRegionAcceptanceAsync(regionId, memberId, v.DisplayName, HttpContext.Connection.RemoteIpAddress?.ToString());
            return Json(new { success = true });
        }

        /// <summary>
        /// Kretsens egen sektion i State (Stefans beslut 2026-12-15: samma sida, kretsens kanaler som egen sektion). Null när klubben saknar krets, kretschatten inte är
        /// öppen (avtal OCH <c>Chat:RegionEnabled</c>) eller betraktaren inte har tillgång — sidan visar då ingenting, och ingen krets avslöjas. Läser bara; de som kan
        /// skapa och skriva kommer med skrivvägarna. Kanalerna körs genom SAMMA regler som klubbens (<see cref="ChatChannelRules.CanRead"/>).
        /// </summary>
        private async Task<object?> RegionSectionAsync(int memberId, int clubId)
        {
            var regionId = _regions.RegionOfClub(clubId);
            if (regionId <= 0) return null;
            var owner = ChatOwner.Region(regionId);
            var viewer = await _actors.ResolveAsync(memberId, owner);
            if (viewer == null || viewer.Access != ChatAccessDecision.Allowed) return null;
            if (await _availability.AvailabilityAsync(owner) != ChatAvailability.Available)
            {
                // Avtalet saknas: bara kretsens EGEN administratör får veta det (och godkänna det). Är funktionen av, eller är du någon annan, visas ingenting.
                if (!_availability.RegionEnabled || !viewer.IsClubAdmin) return null;
                return new { id = regionId, name = _regions.NameOf(regionId) ?? "", available = false, canAccept = true };
            }

            var accessCache = new Dictionary<int, bool>();
            var channels = new List<object>();
            var invites = new List<object>();
            var regionRows = _store.ChannelViewsForRegion(regionId, memberId);
            var retention = _store.GetRegionSettings(owner).RetentionMonths;
            var inviterNames = NamesOf(regionRows.Where(r => r.Kind == "Custom" && r.MyState == "Invited" && r.MyInvitedBy.HasValue).Select(r => r.MyInvitedBy!.Value));
            foreach (var ch in regionRows)
            {
                var (cf, vf) = await FactsOfAsync(ch, viewer, accessCache);
                bool isCustom = ch.Kind == "Custom";
                if (!ChatChannelRules.CanRead(cf, vf))
                {
                    // En kretskanal jag är inbjuden till: en rad i "Att svara på", aldrig innehållet.
                    if (isCustom && ch.ClosedDate == null && ChatCustomChannelRules.CanRespondToInvite(cf, vf, ChatCustomChannelRules.ParseState(ch.MyState)))
                        invites.Add(new
                        {
                            id = ch.Id, name = ch.Name, memberCount = ch.MemberCount, responsibleName = ch.RespName, hasResponsible = cf.HasResponsibility,
                            invitedByName = ch.MyInvitedBy.HasValue && inviterNames.TryGetValue(ch.MyInvitedBy.Value, out var inviter) ? inviter : "En medlem",
                            invitedDate = ch.MyInvitedDate?.ToString("yyyy-MM-dd"), retentionMonths = retention,
                        });
                    continue;
                }
                var floor = FloorFor(viewer, ch);
                var lastRead = ch.LastReadMessageId ?? 0;
                var unread = ch.LastMessageId > lastRead ? _store.Unread(ch.Id, memberId, floor, lastRead) : 0;
                channels.Add(new
                {
                    id = ch.Id, kind = ch.Kind, name = ch.Name, writeMode = ch.WriteMode, unread, unreadLabel = ChatMessageRules.UnreadLabel(unread),
                    lastMessageId = ch.LastMessageId, canWrite = ChatChannelRules.CanWrite(cf, vf), readOnlyReason = ChatChannelRules.ReadOnlyReason(cf, vf),
                    muted = ch.Muted ?? false, memberCount = isCustom ? ch.MemberCount : (int?)null,
                    // Kretsens egna kanaler: samma fält som klubbens bär till "Om kanalen" och bandet. Överlämning av ansvar är klubbens (läser klubbid) och byggs inte för kretsen än.
                    canModerate = ChatChannelRules.CanModerate(cf, vf), description = ch.Description, responsibleName = isCustom ? ch.RespName : null,
                    hasResponsible = cf.HasResponsibility, isResponsible = vf.IsResponsibleMember,
                    canInvite = ChatCustomChannelRules.CanInvite(cf, vf), canLeave = ChatCustomChannelRules.CanLeave(cf, vf), canClose = ChatCustomChannelRules.CanClose(cf, vf),
                    canDelegate = false, retentionMonths = retention,
                    historyFrom = floor == DateTime.MaxValue ? null : floor.ToString("yyyy-MM-dd"),
                });
            }
            bool mayCreate = viewer.IsBoardMember || viewer.IsClubAdmin;
            var createRefusal = ChatCustomChannelRules.CanCreate(viewer.ForChannel(false, false), ChatWhoCanCreate.Board, 0, _store.OpenCustomCountRegion(regionId));
            bool hasRegionChannel = _store.GetRegionKindChannel(regionId, "Region") != null;   // bara Hela kretsen räknas: en egen kanal hindrar inte att den startas
            return new
            {
                id = regionId, name = _regions.NameOf(regionId) ?? "", channels, invites,
                canCreate = mayCreate && createRefusal == ChatCreateRefusal.None, createRefusal = mayCreate ? createRefusal.ToString() : "NotAllowed",
                limits = new { maxChannels = ChatCustomChannelRules.MaxOpenChannelsPerClub, maxMembers = ChatCustomChannelRules.MaxMembersPerChannel },
                isModerator = viewer.IsBoardMember || viewer.IsClubAdmin,
                reportsOpen = (viewer.IsBoardMember || viewer.IsClubAdmin) ? _store.OpenReportsForRegion(regionId).Count : 0,
                canOpenRegion = !hasRegionChannel && (viewer.IsBoardMember || viewer.IsClubAdmin),
                canOpenBoard = viewer.IsBoardMember && _store.GetRegionKindChannel(regionId, "RegionBoard") == null,
            };
        }

        // ── Öppna kanalen (ansvarsförbindelsen) ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot eller klubbadmin i klubben; ChatAccess")]
        public async Task<IActionResult> OpenChannel(int clubId, string kind, bool accepted)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (!accepted) return Fail("Du måste godkänna ansvaret för att öppna kanalen.", "notaccepted");
            if (kind != "Club" && kind != "Board") return Fail("Okänd kanal.");
            if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return Fail("Klubbchatten är inte öppen.", "unavailable");
            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till klubbchatten.", "denied");
            bool may = kind == "Board" ? v.IsBoardMember : (v.IsBoardMember || v.IsClubAdmin);
            if (!may) return Fail("Bara klubbens styrelse eller klubbadmin kan öppna kanalen.", "denied");
            if (Throttled($"chat-open:{memberId}", 20, TimeSpan.FromDays(1))) return Fail("För många försök.", "rate");

            var ch = _store.EnsureClubKindChannel(clubId, kind, kind == "Board" ? "Styrelsen" : "Hela klubben", memberId);
            // En befintlig gällande ansvarsrad ersätts inte av ett nytt klick: öppna är idempotent.
            if (_store.CurrentResponsibility(ch.Id) == null)
                _store.AcceptResponsibility(ch.Id, "Board", null, memberId, v.DisplayName);
            return Json(new { success = true, channelId = ch.Id });
        }

        // ── Meddelanden ──

        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate: ChatAccess + CanRead per anrop, kanalens klubb ur kanalen")]
        public async Task<IActionResult> Messages(int channelId, int after = 0, int before = 0, bool visible = false)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-poll:{g.MemberId}", PollLimitPerMinute, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            // Fliken är framme och kanalen öppen: då ser medlemmen meddelandena här och ska inte också få en notis om dem. Närvaron sparas bara i minnet (ChatPresence).
            if (before == 0) { if (visible) _presence.Touch(g.MemberId, channelId, DateTime.Now); else _presence.Leave(g.MemberId, channelId); }

            var floor = FloorFor(g.Viewer!, g.View!);
            var rows = _store.ListMessages(channelId, floor, after > 0 ? after : null, before > 0 ? before : null);
            var left = LeftOf(g.Channel!, rows.Where(r => r.AuthorMemberId.HasValue).Select(r => r.AuthorMemberId!.Value).Distinct().ToList());
            var hasOlder = rows.Count > 0 && _store.HasOlder(channelId, floor, rows[0].Id);
            var images = _store.ImagesFor(channelId, rows.Select(r => r.Id).ToList());
            var marker = g.View;
            var reactions = _store.ReactionsFor(channelId, rows.Where(r => r.Kind != "System").Select(r => r.Id).ToList(), g.MemberId);
            var reported = _store.ReportedMessageIds(rows.Where(r => r.AuthorMemberId == g.MemberId).Select(r => r.Id));
            var pictures = PicturesOf(rows.Where(r => r.Kind != "System" && r.AuthorMemberId.HasValue && !left.Contains(r.AuthorMemberId.Value)).Select(r => r.AuthorMemberId!.Value));
            var canWrite = ChatChannelRules.CanWrite(g.CF, g.VF);
            var quotes = QuotesFor(channelId, rows, floor);
            var mentionNames = MentionNames(g.Channel, rows.Where(r => r.Kind != "System").Select(r => r.Body));
            // Sett av: bara när kanalen har det påslaget. Antalen i en fråga per sida; namnen hämtas först på begäran (SeenBy).
            Dictionary<int, int>? seen = null; bool seeAllReaders = false;
            if (g.View!.ShowReadCount)
            {
                seen = _store.SeenCounts(channelId, g.Channel.OwnerId, g.Channel.Kind, rows.Where(r => r.Kind != "System").Select(r => r.Id).ToList());
                seeAllReaders = g.Moderator || await _admin.IsCurrentUserAdminAsync();
            }

            return Json(new
            {
                success = true,
                showReadCount = g.View.ShowReadCount,
                messages = rows.Select(r => Dto(r, g, left, images.TryGetValue(r.Id, out var im) ? im : null, pictures, reported, reactions.TryGetValue(r.Id, out var rx) ? rx : null, quotes, mentionNames, seen, seeAllReaders)),
                hasOlder,
                lastMessageId = g.Channel.LastMessageId,
                lastReadId = marker?.LastReadMessageId ?? 0,
                canWrite, readOnlyReason = ChatChannelRules.ReadOnlyReason(g.CF, g.VF), writeMode = g.Channel.WriteMode,
                muted = marker?.Muted ?? false, mutedUntil = marker?.MutedUntil.HasValue == true && marker.MutedUntil!.Value > DateTime.Now ? marker.MutedUntil.Value.ToString("yyyy-MM-ddTHH:mm:ss") : null, bandDismissed = marker?.BandDismissed ?? false,
                historyFrom = floor == DateTime.MaxValue ? null : floor.ToString("yyyy-MM-dd"),
                canModerate = g.Moderator,
            });
        }

        /// <summary>
        /// Pulsen: kanalens löpnummer och inget annat. Klienten frågar ofta (några sekunder) och hämtar meddelandena (<see cref="Messages"/>) först när löpnumret ändrats.
        /// Samma åtkomstprövning som Messages (kanalens gate) och samma närvaromarkering, men en egen, lägre spärr: frågan är billig men kommer oftare.
        /// <c>seq = -1</c> betyder att löpnumret inte finns (migreringen ej körd) och att klienten ska hämta flödet som vanligt.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (ChannelGateAsync)")]
        public async Task<IActionResult> Pulse(int channelId, bool visible = false)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-pulse:{g.MemberId}", PulseLimitPerMinute, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            if (visible) _presence.Touch(g.MemberId, channelId, DateTime.Now); else _presence.Leave(g.MemberId, channelId);
            return Json(new { success = true, seq = _store.ChannelSeq(channelId) });
        }

        /// <summary>
        /// Systemraden skrivs vid läsning ur sin nyckel, inte som lagrad text med ett namn i: id:t (<c>AuthorMemberId</c>) är det som GDPR-kartan når, och namnet
        /// kan då bli "Tidigare medlem" när personen lämnat klubben. Okänd nyckel faller tillbaka på den lagrade texten.
        /// </summary>
        public static string SystemText(string? key, string name, string stored) => key switch
        {
            "takeover-board" => $"{name} ur styrelsen har gått med för att ta över ansvaret.",
            "takeover-admin" => $"{name}, klubbens administratör, har gått med för att ta över ansvaret.",
            "takeover-member" => $"{name} har tagit över ansvaret för kanalen.",
            "delegated" => $"{name} har tagit över ansvaret för kanalen efter en överlämning.",
            "added-follow" => $"{(int.TryParse(stored, out var nf) ? nf : 0)} nya medlemmar lades till kanalen. De hör till urvalet kanalen skapades med och kan lämna den när de vill.",
            "added-group" => $"{name} la till {(int.TryParse(stored, out var n) ? n : 0)} medlemmar i kanalen. Alla kan lämna den när de vill.",
            _ => stored,
        };

        /// <summary>
        /// Medlemmarnas profilbilder (egenskapen profilePictureUrl) för skribenterna i ett urval meddelanden, i EN fråga. Bara en adress på sajten (börjar med "/") eller https släpps igenom,
        /// så att ett konstigt värde aldrig blir en länk i chatten. Samma bilder som klubbens medlemslista visar. Tomt = inga bilder (då visas initialerna).
        /// </summary>
        private Dictionary<int, string> PicturesOf(IEnumerable<int> memberIds)
        {
            var ids = memberIds.Distinct().ToList();
            var result = new Dictionary<int, string>();
            if (ids.Count == 0) return result;
            try
            {
                foreach (var row in _props.Read(new[] { "profilePictureUrl" }, ids))
                {
                    var url = (row.Get("profilePictureUrl") ?? "").Trim();
                    if ((url.StartsWith("/") && !url.StartsWith("//")) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) result[row.Id] = url;
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Profilbilder till chatten kunde inte läsas — initialerna visas i stället."); }
            return result;
        }

        /// <summary>
        /// Vilka som får nämnas i en kanal = samma mängd som pushens mottagare (kanalens aktiva medlemmar som är aktiva i klubben). Kontrolleras vid sändning (Sanitize).
        /// </summary>
        /// <summary>Högst så många namn @-väljaren får i ett svar.</summary>
        private const int MentionPickerMax = 8;

        private List<int> ActiveRegionChannelMembers(ChatChannelRow ch)
        {
            var active = _roster.ActiveInClubs(_regions.ClubsIn(ch.OwnerId)).Select(e => e.MemberId).ToHashSet();
            return _store.ActiveChannelMemberIds(ch.Id).Where(active.Contains).ToList();
        }

        private HashSet<int> MentionableIds(ChatChannelRow ch)
        {
            // En kretskanal: kretsens ID är aldrig ett klubbid, så den får ALDRIG gå genom klubbens grenar ovan.
            if (ch.OwnerType == "Region")
                return (ch.Kind switch
                {
                    "Region" => _roster.ActiveInClubs(_regions.ClubsIn(ch.OwnerId)).Select(e => e.MemberId).ToList(),
                    "RegionBoard" => _store.RegionBoardMemberIds(ch.OwnerId),
                    _ => ActiveRegionChannelMembers(ch),   // egna kretskanaler: medlemmar som fortfarande är aktiva i kretsen
                }).ToHashSet();
            var ids = ch.Kind switch
            {
                "Club" => _roster.ActiveMemberIds(ch.OwnerId),
                "Board" => _store.BoardMemberIds(ch.OwnerId),
                _ => _store.CustomPushCandidates(ch.Id, ch.OwnerId),
            };
            return ids.ToHashSet();
        }

        /// <summary>Av <paramref name="ids"/>: de som inte längre är med i kanalens ägare (klubben, eller någon av kretsens klubbar). Visas som "Tidigare medlem".</summary>
        private HashSet<int> LeftOf(ChatChannelRow ch, IReadOnlyCollection<int> ids)
            => ch.OwnerType == "Region"
                ? ids.Where(i => !_roster.IsActiveInRegion(i, ch.OwnerId)).ToHashSet()
                : _roster.LeftMemberIds(ch.OwnerId, ids);

        private Func<int, string?> MentionNames(ChatChannelRow ch, IEnumerable<string?> bodies)
            => ch.OwnerType == "Region" ? MentionNamesCore(ids => LeftOf(ch, ids), bodies) : MentionNames(ch.OwnerId, bodies);

        /// <summary>
        /// Namnuppslag för @-omnämnanden i en uppsättning texter: EN uppslagning per hämtning (aldrig per meddelande). Utträdda/avlidna och okända id ger null → maskat namn
        /// (<see cref="ChatMentionRules.Render"/>). Allt som visar en meddelandetext för en människa går genom den här.
        /// </summary>
        private Func<int, string?> MentionNames(int clubId, IEnumerable<string?> bodies) => MentionNamesCore(ids => _roster.LeftMemberIds(clubId, ids), bodies);

        private Func<int, string?> MentionNamesCore(Func<List<int>, HashSet<int>> leftOf, IEnumerable<string?> bodies)
        {
            var ids = bodies.SelectMany(b => ChatMentionRules.Extract(b)).Distinct().ToList();
            if (ids.Count == 0) return _ => null;
            var names = new Dictionary<int, string>();
            try
            {
                var left = leftOf(ids);
                var present = ids.Where(i => !left.Contains(i)).ToList();
                if (present.Count > 0)
                    foreach (var row in _props.Read(Array.Empty<string>(), present))
                        if (!string.IsNullOrWhiteSpace(row.Name)) names[row.Id] = row.Name;
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Namn till @-omnämnanden kunde inte läsas — de visas som 'tidigare medlem'."); }
            return id => names.TryGetValue(id, out var n) ? n : null;
        }

        private object Dto(ChatMessageRow r, ChannelCtx g, HashSet<int> left, ChatStore.ChatMessageImageRow? image = null, Dictionary<int, string>? pictures = null, HashSet<int>? reported = null, ChatReactionSummary? reactions = null, Dictionary<int, ChatQuote>? quotes = null, Func<int, string?>? mentionNames = null, Dictionary<int, int>? seen = null, bool seeAllReaders = false)
        {
            var name = r.AuthorMemberId.HasValue && left.Contains(r.AuthorMemberId.Value) ? "Tidigare medlem" : r.AuthorName;
            return DtoOf(r, g, name, image, pictures, reported, reactions, quotes, mentionNames, seen, seeAllReaders);
        }

        /// <summary>
        /// Citaten för ett urval meddelanden, i EN fråga. Alla regler (historikgolv, borttaget, maskade namn) ligger i <see cref="ChatReplyRules.Resolve"/>.
        /// Ett svar vars mål inte längre finns (gallrat) får ett citat som "borttaget", aldrig ett fel.
        /// </summary>
        private Dictionary<int, ChatQuote> QuotesFor(int channelId, IEnumerable<ChatMessageRow> rows, DateTime floor)
        {
            var ids = rows.Where(r => r.ReplyToMessageId.HasValue).Select(r => r.ReplyToMessageId!.Value).Distinct().ToList();
            var result = new Dictionary<int, ChatQuote>();
            if (ids.Count == 0) return result;
            var found = _store.QuotedMessages(channelId, ids);
            var authors = found.Values.Where(v => v.Row.AuthorMemberId.HasValue).Select(v => v.Row.AuthorMemberId!.Value).Distinct().ToList();
            var channelRow = _store.GetChannel(channelId);
            var left = authors.Count == 0 || channelRow == null ? new HashSet<int>() : LeftOf(channelRow, authors);
            var mentionNames = channelRow == null ? (_ => null) : MentionNames(channelRow, found.Values.Select(v => v.Row.Body));
            foreach (var id in ids)
            {
                if (!found.TryGetValue(id, out var f)) { result[id] = new ChatQuote(id, ChatQuoteState.Removed, null, null); continue; }
                var q = f.Row;
                result[id] = ChatReplyRules.Resolve(id, q.Kind == "System", q.CreatedDate, q.DeletedDate != null || q.HiddenDate != null, q.AuthorName,
                    q.AuthorMemberId.HasValue && left.Contains(q.AuthorMemberId.Value), ChatMentionRules.Render(q.Body, mentionNames), f.HasImage, floor);
            }
            return result;
        }

        private static object? QuoteDto(int? replyTo, Dictionary<int, ChatQuote>? quotes)
        {
            if (!replyTo.HasValue || quotes == null || !quotes.TryGetValue(replyTo.Value, out var q)) return null;
            return new { id = q.Id, state = q.State.ToString(), authorName = q.AuthorName, snippet = q.Snippet };
        }

        private object DtoOf(ChatMessageRow r, ChannelCtx g, string authorName, ChatStore.ChatMessageImageRow? image = null, Dictionary<int, string>? pictures = null, HashSet<int>? reported = null, ChatReactionSummary? reactions = null, Dictionary<int, ChatQuote>? quotes = null, Func<int, string?>? mentionNames = null, Dictionary<int, int>? seen = null, bool seeAllReaders = false) => new
        {
            // Sett av: null = kanalen visar det inte. Antalet ser alla som läser kanalen; namnen (SeenBy) bara skribenten, kanalens ansvariga och sajtadmin.
            seenCount = seen == null || r.Kind == "System" ? (int?)null : (seen.TryGetValue(r.Id, out var sn) ? sn : 0),
            canSeeReaders = seen != null && r.Kind != "System" && (r.AuthorMemberId == g.MemberId || seeAllReaders),
            replyTo = QuoteDto(r.ReplyToMessageId, quotes),
            id = r.Id,
            authorName,
            authorPicture = r.Kind != "System" && r.AuthorMemberId.HasValue && pictures != null && pictures.TryGetValue(r.AuthorMemberId.Value, out var pic) ? pic : null,
            isOwn = r.AuthorMemberId == g.MemberId && r.Kind != "System",
            isSystem = r.Kind == "System",
            // "Ansvarig" bredvid namnet i en egen kanal (tavla 7). Bara den som är ansvarig nu; ett äldre inlägg av en som lämnat över märks inte.
            authorIsResponsible = g.CF.Kind == ChatChannelKind.Custom && r.Kind != "System" && r.AuthorMemberId.HasValue
                                  && g.View != null && g.View.RespKind == "Member" && g.View.RespMemberId == r.AuthorMemberId,
            // ⚠️ Aldrig råa Body: en @[m:id]-token ska aldrig nå en människa. Renderad text + bitar (bodyParts) för markering; redigering utgår från den renderade texten + bodyParts (klienten kodar om valda omnämnanden vid sparning).
            body = r.Kind == "System" ? SystemText(r.SystemKey, authorName, r.Body) : ChatMentionRules.Render(r.Body, mentionNames ?? (_ => null)),
            bodyParts = r.Kind == "System" || mentionNames == null || ChatMentionRules.Extract(r.Body).Count == 0 ? null : ChatMentionRules.Parts(r.Body, mentionNames),            // Bilden: id och mått, aldrig filnamn. Själva filen hämtas genom Image, som prövar kanalens gate per anrop.
            image = image == null ? null : new { id = image.ImageId, w = image.Width, h = image.Height },
            date = r.CreatedDate.ToString("yyyy-MM-dd"),
            time = r.CreatedDate.ToString("HH:mm"),
            canDelete = r.Kind != "System" && ChatMessageRules.CanDelete(g.MemberId, r.AuthorMemberId, g.Moderator),
            // Redigera: bara författaren, inom 24 timmar och inte om meddelandet är rapporterat. Märket "(redigerad)" syns för alla.
            canEdit = ChatMessageRules.CanEdit(g.MemberId, r.AuthorMemberId, r.Kind, r.CreatedDate, DateTime.Now, r.DeletedDate != null, reported != null && reported.Contains(r.Id)) && ChatChannelRules.CanWrite(g.CF, g.VF),
            edited = r.EditedDate != null,
            editedDate = r.EditedDate?.ToString("yyyy-MM-dd HH:mm"),
            canReport = r.Kind != "System" && r.AuthorMemberId != g.MemberId,
            // En kretskanal: React är ännu inte genomgången för kretsen (svarar "finns inte"), så knappen lovas inte.
            // Reaktioner (samma fem som nyheterna): bara antal, aldrig namn. Man reagerar på andras meddelanden, inte sina egna.
            canReact = r.Kind != "System" && r.AuthorMemberId != g.MemberId && g.Channel!.OwnerType == "Club",
            reactions = reactions == null ? new Dictionary<string, int>() : reactions.ByKind,
            myReaction = reactions?.Mine,
        };

        /// <summary>Får anroparen skriva i kanalen? Null = ja, annars svaret med skälet. EN regel för Send och SendImage.</summary>
        private IActionResult? WriteRefusal(ChannelCtx g)
        {
            if (ChatChannelRules.CanWrite(g.CF, g.VF)) return null;
            return Fail(ChatChannelRules.ReadOnlyReason(g.CF, g.VF) switch
            {
                "no-responsible" => g.CF.Kind == ChatChannelKind.Custom
                    ? "Kanalen är skrivskyddad. Be styrelsen ta över ansvaret så kan ni skriva igen."
                    : "Kanalen är skrivskyddad tills en ansvarig godkänt den.",
                "admin-only" => "Bara klubbens administratörer skriver i den här kanalen.",
                "closed" => "Kanalen är stängd.",
                _ => "Du kan inte skriva här.",
            }, "readonly");
        }

        /// <summary>
        /// Listan till @-väljaren: kanalens medlemmar som får nämnas (samma mängd som <see cref="MentionableIds"/>), id + namn, sorterat på namn. Hämtas EN gång per kanal och
        /// filtreras i klienten. Bara namn lämnas ut, inget annat; anroparen måste kunna skriva i kanalen.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate: ChatAccess + CanWrite per anrop; bara namn på kanalens egna medlemmar")]
        public async Task<IActionResult> Mentionables(int channelId, string? q = null)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            var refused = WriteRefusal(g);
            if (refused != null) return refused;
            if (Throttled($"chat-mentionables:{g.MemberId}", 120, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var ids = MentionableIds(g.Channel!).Where(i => i != g.MemberId).ToList();
            var people = new List<object>();
            if (ids.Count > 0)
            {
                // Aldrig hela klubben: högst MentionPickerMax namn per svar. Namnen läses en gång och filtreras på det som skrivits; den dyra åldersprövningen
                // görs bara på de första träffarna, i omgångar, tills listan är full.
                var query = (q ?? "").Trim().ToLowerInvariant();
                if (query.Length > 30) query = query.Substring(0, 30);
                var named = _props.Read(new[] { "profilePictureUrl" }, ids)
                    .Where(r => !string.IsNullOrWhiteSpace(r.Name))
                    .Select(r => (r.Id, Name: r.Name.Trim()))
                    .Where(r => query.Length == 0 || r.Name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.StartsWith(query, StringComparison.Ordinal)))
                    .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                foreach (var chunk in named.Chunk(MentionPickerMax * 3))
                {
                    var adults = _actors.EligibleAdults(chunk.Select(c => c.Id).ToList());
                    foreach (var c in chunk.Where(c => adults.Contains(c.Id)))
                    {
                        if (people.Count >= MentionPickerMax) break;
                        people.Add(new { id = c.Id, name = c.Name });
                    }
                    if (people.Count >= MentionPickerMax) break;
                }
            }
            return Json(new { success = true, people });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate: ChatAccess + CanWrite per anrop")]
        public async Task<IActionResult> Send(int channelId, string? body, string? nonce, int replyTo = 0)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            var refused = WriteRefusal(g);
            if (refused != null) return refused;
            if (Throttled($"chat-send:{g.MemberId}", 20, TimeSpan.FromMinutes(1)) || Throttled($"chat-send-day:{g.MemberId}", 500, TimeSpan.FromDays(1)))
                return Fail("Du skickar för snabbt. Vänta en stund.", "rate");

            var (clean, err) = SiteCommentRules.Validate(body);
            if (err != null || clean == null) return Fail(err ?? "Skriv något först.");
            var check = ChatMessageRules.CheckBody(clean, out var text);
            if (check != ChatBodyCheck.Ok) return Fail(check == ChatBodyCheck.Empty ? "Skriv något först." : "Meddelandet är för långt (högst 2000 tecken).");
            if (nonce != null && nonce.Length > 40) nonce = nonce[..40];

            // Svar: målet prövas mot kanalen och skribentens historikgolv. Går det inte (borttaget, gallrat, annan kanal) sparas meddelandet ändå, utan koppling.
            int? replyId = null;
            if (replyTo > 0)
            {
                var target = _store.GetMessage(replyTo);
                if (target != null && ChatReplyRules.CanReplyTo(channelId, target.ChannelId, target.Kind == "System", target.DeletedDate != null || target.HiddenDate != null, target.CreatedDate, FloorFor(g.Viewer!, g.View!)))
                    replyId = replyTo;
            }
            // @-omnämnanden: bara kanalens medlemmar behåller sin token, resten blir vanlig text (steg 2b). Sanering före lagring.
            text = ChatMentionRules.Sanitize(text, MentionableIds(g.Channel!));
            var res = _store.Post(channelId, g.MemberId, g.Viewer!.DisplayName, text, nonce, replyId);
            _store.AdvanceMarker(channelId, g.MemberId, res.MessageId);
            if (!res.Duplicate) _pushNudge.Poke();   // pushen går inom sekunder, inte vid nästa minutvarv
            var row = _store.GetMessage(res.MessageId);
            if (row == null) return Fail("Meddelandet kunde inte sparas.");
            return Json(new { success = true, duplicate = res.Duplicate, message = Dto(row, g, new HashSet<int>(), null, PicturesOf(new[] { g.MemberId }), null, null, QuotesFor(channelId, new[] { row }, FloorFor(g.Viewer!, g.View!)), MentionNames(g.Channel!, new[] { row.Body })) });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanWrite); BARA författaren, inom 24 timmar, inte rapporterat (ChatMessageRules.CanEdit prövas i en villkorad UPDATE)")]
        public async Task<IActionResult> EditMessage(int channelId, int messageId, string? body)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            var refused = WriteRefusal(g);
            if (refused != null) return refused;
            if (Throttled($"chat-edit:{g.MemberId}", 20, TimeSpan.FromMinutes(1))) return Fail("Du ändrar för snabbt. Vänta en stund.", "rate");

            var (clean, err) = SiteCommentRules.Validate(body);
            // En bild kan stå utan text, så ett tomt meddelande är bara tillåtet när det finns en bild.
            var hasImage = _store.ImagesFor(channelId, new List<int> { messageId }).ContainsKey(messageId);
            string text;
            if ((err != null || clean == null) && hasImage && string.IsNullOrWhiteSpace(body)) text = "";
            else
            {
                if (err != null || clean == null) return Fail(err ?? "Skriv något först.");
                var check = ChatMessageRules.CheckBody(clean, out text);
                if (check != ChatBodyCheck.Ok) return Fail(check == ChatBodyCheck.Empty ? "Skriv något först." : "Meddelandet är för långt (högst 2000 tecken).");
            }

            text = ChatMentionRules.Sanitize(text, MentionableIds(g.Channel!));
            var res = _store.EditMessage(channelId, messageId, g.MemberId, text);
            if (res == ChatEditResult.Edited)
            {
                var row = _store.GetMessage(messageId);
                if (row == null) return Fail("Meddelandet finns inte.", "notfound");
                var images = _store.ImagesFor(channelId, new List<int> { messageId });
                return Json(new { success = true, message = Dto(row, g, new HashSet<int>(), images.TryGetValue(messageId, out var im) ? im : null, PicturesOf(new[] { g.MemberId }), _store.ReportedMessageIds(new[] { messageId }), _store.ReactionsFor(channelId, new List<int> { messageId }, g.MemberId).GetValueOrDefault(messageId), QuotesFor(channelId, new[] { row }, FloorFor(g.Viewer!, g.View!)), MentionNames(g.Channel!, new[] { row.Body })) });
            }
            return res switch
            {
                ChatEditResult.NotFound => Fail("Meddelandet finns inte.", "notfound"),
                ChatEditResult.Reported => Fail("Meddelandet är rapporterat och kan inte längre ändras.", "reported"),
                ChatEditResult.TooOld => Fail("Du kan bara ändra ett meddelande de första 24 timmarna.", "toolate"),
                _ => Fail("Du kan inte ändra det här meddelandet.", "denied"),
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate; författaren eller moderator (ChatMessageRules.CanDelete)")]
        public async Task<IActionResult> Delete(int channelId, int messageId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            var msg = _store.GetMessage(messageId);
            if (msg == null || msg.ChannelId != channelId || msg.DeletedDate != null) return Fail("Meddelandet finns inte.", "notfound");
            if (msg.Kind == "System" && !g.Moderator) return Fail("Meddelandet finns inte.", "notfound");
            if (!ChatMessageRules.CanDelete(g.MemberId, msg.AuthorMemberId, g.Moderator)) return Fail("Du kan inte ta bort det här meddelandet.", "denied");
            var reason = msg.AuthorMemberId == g.MemberId ? "Author" : "Board";
            return _store.SoftDelete(channelId, messageId, g.MemberId, reason) ? Json(new { success = true }) : Fail("Meddelandet finns inte.", "notfound");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); läsmarkören gäller bara den egna raden")]
        public async Task<IActionResult> MarkRead(int channelId, int lastId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-mark:{g.MemberId}", PollLimitPerMinute, TimeSpan.FromMinutes(1))) return Fail("För många anrop.", "rate");
            // Aldrig längre fram än kanalens senaste meddelande.
            var id = Math.Min(Math.Max(lastId, 0), g.Channel!.LastMessageId);
            var current = _store.GetMarker(channelId, g.MemberId)?.LastReadMessageId ?? 0;
            if (ChatMessageRules.ShouldAdvanceMarker(current, id)) _store.AdvanceMarker(channelId, g.MemberId, id);
            return Json(new { success = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); gäller bara den egna raden")]
        public async Task<IActionResult> Mute(int channelId, bool muted, int hours = 0)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            // hours > 0 = tyst på tid (1 timme … en vecka); muted = tills vidare; inget av dem = ljud på.
            DateTime? until = null;
            if (!muted && hours > 0) until = DateTime.Now.AddHours(Math.Min(hours, ChatPushRules.MaxMuteHours));
            _store.SetMuted(channelId, g.MemberId, muted, until);
            return Json(new { success = true, mutedUntil = until?.ToString("yyyy-MM-ddTHH:mm:ss") });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); gäller bara den egna raden")]
        public async Task<IActionResult> DismissBand(int channelId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            _store.DismissBand(channelId, g.MemberId);
            return Json(new { success = true });
        }

        // ── Åldern: personnummer eller intyg (de två vägarna in på låskortet) ──

        private string? PersonNumberOf(int memberId) => _props.Read(new[] { "personNumber" }, new[] { memberId }).FirstOrDefault()?.Get("personNumber");

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; bara medlemmen själv; vägras när personnumret visar under 18 (intyget ersätter bara ett saknat eller oläsligt personnummer)")]
        public async Task<IActionResult> AttestAdult()
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            if (Throttled($"chat-age:{memberId}", 10, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");
            var status = ChatAge.Evaluate(PersonNumberOf(memberId), DateOnly.FromDateTime(DateTime.Now)).Status;
            if (status == ChatAgeStatus.Minor) return Fail("Ditt personnummer visar att du är under 18 år, så klubbchatten är inte öppen för dig än.", "minor");
            if (status == ChatAgeStatus.Missing || status == ChatAgeStatus.Invalid) _store.Attest(memberId);
            return Json(new { success = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; bara medlemmen själv; bara när personnumret saknas eller är oläsligt (ett giltigt ändras i profilen); numret valideras och sparas på profilen, loggas aldrig")]
        public async Task<IActionResult> SavePersonNumber(string? personNumber)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            if (Throttled($"chat-age:{memberId}", 10, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");
            var today = DateOnly.FromDateTime(DateTime.Now);
            var current = ChatAge.Evaluate(PersonNumberOf(memberId), today).Status;
            if (current == ChatAgeStatus.Adult || current == ChatAgeStatus.Minor) return Fail("Du har redan ett personnummer i din profil. Ändra det där.", "exists");
            var normalized = ChatAge.Normalize(personNumber, today);
            if (normalized == null) return Fail("Det går inte att läsa som ett personnummer. Skriv det som ÅÅÅÅMMDD-XXXX.", "invalid");
            var member = _memberService.GetById(memberId);
            if (member == null) return Fail("Medlemmen hittades inte.", "notfound");
            member.SetValue("personNumber", normalized);
            _memberService.Save(member);
            var minor = ChatAge.Evaluate(normalized, today).Status == ChatAgeStatus.Minor;
            return Json(new { success = true, minor });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate; bara medlemmen själv (ämnesinställning för push)")]
        public async Task<IActionResult> SetPush(bool enabled)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            _prefs.Set(memberId, NotificationTopics.ClubChat, enabled);
            return Json(new { success = true });
        }

        /// <summary>Visa avsändarens namn i notisen (förval på; aldrig meddelandetexten). Bara medlemmen själv.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; bara medlemmen själv (ämnesinställning för push)")]
        public async Task<IActionResult> SetPushSender(bool enabled)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            _prefs.Set(memberId, NotificationTopics.ClubChatSender, enabled);
            return Json(new { success = true });
        }

        /// <summary>
        /// Provnotis: en notis till medlemmens EGNA enheter så att hen ser att det fungerar. Bara till sig själv, aldrig till någon annan, med en neutral text (inget meddelandeinnehåll),
        /// högst 5 per timme. Svaret säger hur många enheter som nåddes, så knappen kan skilja "kom fram" från "ingen enhet är registrerad".
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; bara medlemmens egna enheter (provnotis till sig själv)")]
        public async Task<IActionResult> TestPush()
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            if (Throttled($"chat-testpush:{memberId}", 5, TimeSpan.FromHours(1))) return Fail("Du har provat några gånger nu. Vänta en stund och försök igen.", "rate");
            var res = await _pushSubscriptions.SendToMemberDetailedAsync(memberId, "Provnotis från pistol.nu", "Det fungerar! Så här ser en notis från klubbchatten ut.", "/klubbchatt", "chat-test", urgent: true);
            return Json(new { success = true, attempted = res.Attempted, delivered = res.Delivered, failed = res.Failed });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate; moderator (styrelse, reserv klubbadmin)")]
        public async Task<IActionResult> SetWriteMode(int channelId, string mode)
        {
            var g = await ChannelGateAsync(channelId);
            if (g.Error != null) return g.Error;
            if (!g.Moderator) return Fail("Bara klubbens ansvariga kan ändra det.", "denied");
            if (mode != "All" && mode != "AdminOnly") return Fail("Okänt läge.");
            _store.SetWriteMode(channelId, mode == "AdminOnly" ? ChatWriteMode.AdminOnly : ChatWriteMode.All);
            return Json(new { success = true });
        }

        // ── Reaktioner (gilla) ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); bara andras meddelanden som medlemmen ser (historikgolvet, inte dolt/borttaget/system) — villkoret ligger i SetReaction")]
        public async Task<IActionResult> React(int channelId, int messageId, string kind)
        {
            var g = await ChannelGateAsync(channelId);
            if (g.Error != null) return g.Error;
            if (!HpskSite.Services.SitePages.SitePostReactionKinds.IsValid(kind)) return Fail("Okänd reaktion.");
            if (Throttled($"chat-react:{g.MemberId}", 60, TimeSpan.FromMinutes(1))) return Fail("Du reagerar för snabbt. Vänta en stund.", "rate");
            if (!_store.SetReaction(channelId, messageId, g.MemberId, kind, FloorFor(g.Viewer!, g.View!))) return Fail("Du kan inte reagera på det här meddelandet.", "notfound");
            return Json(ReactionState(channelId, messageId, g.MemberId));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead); tar bara bort medlemmens EGEN reaktion (raden nycklas på medlemmen)")]
        public async Task<IActionResult> ClearReaction(int channelId, int messageId)
        {
            var g = await ChannelGateAsync(channelId);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-react:{g.MemberId}", 60, TimeSpan.FromMinutes(1))) return Fail("Du reagerar för snabbt. Vänta en stund.", "rate");
            _store.ClearReaction(channelId, messageId, g.MemberId);
            return Json(ReactionState(channelId, messageId, g.MemberId));
        }

        private object ReactionState(int channelId, int messageId, int memberId)
        {
            var s = _store.ReactionsFor(channelId, new List<int> { messageId }, memberId).GetValueOrDefault(messageId);
            return new { success = true, id = messageId, reactions = s?.ByKind ?? new Dictionary<string, int>(), myReaction = s?.Mine };
        }

        // ── Rapporter ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanReport = CanRead); aldrig det egna meddelandet")]
        public async Task<IActionResult> Report(int channelId, int messageId, string category, string? comment)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (!ChatChannelRules.CanReport(g.CF, g.VF)) return NotFoundJson();
            if (!ChatMessageRules.IsKnownCategory(category)) return Fail("Välj en orsak.");
            if (comment != null && comment.Length > ChatMessageRules.MaxCommentLength) return Fail("Kommentaren är för lång.");
            if (Throttled($"chat-report:{g.MemberId}", 10, TimeSpan.FromDays(1))) return Fail("Du har rapporterat många inlägg i dag.", "rate");
            var msg = _store.GetMessage(messageId);
            if (msg == null || msg.ChannelId != channelId || msg.DeletedDate != null || msg.HiddenDate != null || msg.Kind == "System") return Fail("Meddelandet finns inte.", "notfound");
            if (msg.AuthorMemberId == g.MemberId) return Fail("Du kan inte rapportera ditt eget meddelande.");

            var outcome = _store.Report(channelId, messageId, g.MemberId, category, comment, DateTime.Now);
            if (outcome == ChatStore.ReportOutcome.NotFound) return Fail("Meddelandet finns inte.", "notfound");
            if (outcome == ChatStore.ReportOutcome.AlreadyReported) return Json(new { success = true, already = true });

            var clubId = g.Channel!.OwnerId;   // klubbens eller kretsens id, efter kanalens ägare (OwnerOf)
            var owner = OwnerOf(g.Channel);
            // Mejlet efter att skrivningen gjorts; ett misslyckat mejl är aldrig ett fel för den som rapporterar (rapporten ligger kvar i kön).
            try
            {
                var open = owner.Type == ChatOwnerType.Region ? _store.OpenReportsForRegion(clubId) : _store.OpenReportsForClub(clubId);
                var rep = open.OrderByDescending(r => r.Id).FirstOrDefault(r => r.MessageId == messageId && r.ReporterMemberId == g.MemberId)
                          ?? _store.EscalatedReports().OrderByDescending(r => r.Id).FirstOrDefault(r => r.MessageId == messageId && r.ReporterMemberId == g.MemberId);
                if (rep != null) await _alerts.ReportedAsync(owner, OwnerNameOf(g.Channel), rep.Id, category, OwnerReportsUrl(g.Channel));
            }
            catch { /* loggas i tjänsten */ }
            return Json(new { success = true, serious = ChatMessageRules.GoesStraightToSiteAdmin(category), dueDays = ChatMessageRules.ReportDueDays });
        }

        private static ChatOwner OwnerOf(ChatChannelRow ch) => ch.OwnerType == "Region" ? ChatOwner.Region(ch.OwnerId) : ChatOwner.Club(ch.OwnerId);

        private string OwnerNameOf(ChatChannelRow ch) => ch.OwnerType == "Region" ? (_regions.NameOf(ch.OwnerId) ?? "") : ClubName(ch.OwnerId);

        /// <summary>Länk till rapportvyn för kanalens ägare. Kretsens länk bär ingen klubb (mottagarna är med i olika klubbar); sidan väljer kretsens sektion själv.</summary>
        private string OwnerReportsUrl(ChatChannelRow ch)
            => ch.OwnerType == "Region" ? Request.PublicBase() + "/klubbchatt#vy=kretsrapporter" : ChatUrl(ch.OwnerId, "rapporter");

        /// <summary>Kretsens ansvariga: ledamot i kretsstyrelsen eller kretsens EGEN administratör (aldrig sajt- eller klubbadmin), med chattillgång och öppen kretschatt.</summary>
        private async Task<(IActionResult? Error, int MemberId, ChatViewer? Viewer)> RegionModeratorAsync(int regionId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return (Fail("Logga in.", "login"), 0, null);
            var owner = ChatOwner.Region(regionId);
            if (await _availability.AvailabilityAsync(owner) != ChatAvailability.Available) return (Fail("Kretschatten är inte öppen.", "unavailable"), 0, null);
            var v = await _actors.ResolveAsync(memberId, owner);
            if (v == null || v.Access != ChatAccessDecision.Allowed || !(v.IsBoardMember || v.IsClubAdmin))
                return (Fail("Bara kretsens ansvariga ser rapporterna.", "denied"), 0, null);
            return (null, memberId, v);
        }

        /// <summary>Kretsens öppna rapporter. Kretsen härleds ur en av anroparens egna klubbar (som OpenRegionChannel), aldrig ur ett id i anropet.</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ledamot i kretsstyrelsen eller kretsens egen administratör; ChatAccess mot kretsen; kretsen härleds ur anroparens klubb")]
        public async Task<IActionResult> RegionReports(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            var clubs = _props.Read(new[] { "primaryClubId", "memberClubIds" }, new[] { memberId }).FirstOrDefault()?.AllClubIds ?? new List<int>();
            var regionId = clubs.Contains(clubId) ? _regions.RegionOfClub(clubId) : 0;
            if (regionId <= 0) return Fail("Bara kretsens ansvariga ser rapporterna.", "denied");
            var (err, _, _) = await RegionModeratorAsync(regionId);
            if (err != null) return err;
            var now = DateTime.Now;
            var rows = _store.OpenReportsForRegion(regionId);
            var channels = rows.Select(r => r.ChannelId).Distinct().ToDictionary(id => id, id => _store.GetChannel(id));
            return Json(new
            {
                success = true,
                reports = rows.Select(r =>
                {
                    var rch = channels[r.ChannelId];
                    var names = rch == null ? (_ => (string?)null) : MentionNames(rch, new[] { r.BodySnapshot });
                    return new
                    {
                        id = r.Id, category = r.Category, body = ChatMentionRules.Render(r.BodySnapshot, names), authorName = r.AuthorName, channelId = r.ChannelId, channelName = rch?.Name ?? "",
                        reportedDate = r.CreatedDate.ToString("yyyy-MM-dd"), daysLeft = ChatMessageRules.DaysLeft(r.DueDate, now), hasImage = false, comment = r.Comment,
                    };
                }),
            });
        }

        private async Task<(IActionResult? Error, int MemberId, ChatViewer? Viewer)> ClubModeratorAsync(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return (Fail("Logga in.", "login"), 0, null);
            if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return (Fail("Klubbchatten är inte öppen.", "unavailable"), 0, null);
            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access != ChatAccessDecision.Allowed || !(v.IsBoardMember || v.IsClubAdmin))
                return (Fail("Bara klubbens ansvariga ser rapporterna.", "denied"), 0, null);
            return (null, memberId, v);
        }

        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i klubben; ChatAccess")]
        public async Task<IActionResult> Reports(int clubId)
        {
            var (err, _, _) = await ClubModeratorAsync(clubId);
            if (err != null) return err;
            var now = DateTime.Now;
            var rows = _store.OpenReportsForClub(clubId);
            // Kanalnamnet visas: rapporterna täcker alla klubbens kanaler, även egna, och styrelsen ska se var inlägget står.
            var channelNames = rows.Select(r => r.ChannelId).Distinct().ToDictionary(id => id, id => _store.GetChannel(id)?.Name ?? "");
            var mentionNames = MentionNames(clubId, rows.Select(r => r.BodySnapshot));
            return Json(new
            {
                success = true,
                reports = rows.Select(r => new
                {
                    id = r.Id, category = r.Category, body = ChatMentionRules.Render(r.BodySnapshot, mentionNames), authorName = r.AuthorName, channelId = r.ChannelId, channelName = channelNames[r.ChannelId],
                    reportedDate = r.CreatedDate.ToString("yyyy-MM-dd"), daysLeft = ChatMessageRules.DaysLeft(r.DueDate, now),
                    hasImage = r.ImageId != null,   // bilden hämtas genom ReportImage (aldrig ett filnamn)
                    comment = r.Comment,   // rapportörens namn lämnas aldrig ut
                }),
            });
        }

        /// <summary>Räckvidden (antal, inga namn) och de som saknar personnummer (namn, aldrig numret). Bara klubbens ansvariga.</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i klubben; ChatAccess")]
        public async Task<IActionResult> Reach(int clubId)
        {
            var (err, memberId, _) = await ClubModeratorAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-reach:{memberId}", 20, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var buckets = ReachBuckets(clubId);
            var s = ChatReachRules.Summarize(buckets.Select(b => b.Bucket));
            var clubChannel = _store.GetClubKindChannel(clubId, "Club");
            int unreadMembers = clubChannel == null ? 0 : _store.UnreadMemberIds(clubChannel.Id, clubId, CanUseIds(buckets)).Count;
            return Json(new
            {
                success = true,
                total = s.Total, canUse = s.CanUse, reachable = s.Reachable, noSubscription = s.NoSubscription, topicOff = s.TopicOff,
                missingPersonNumber = s.MissingPersonNumber, invalidPersonNumber = s.InvalidPersonNumber, minors = s.Minor, noAccount = s.NoAccount,
                needPersonNumber = buckets.Where(b => b.Bucket == ChatReachBucket.MissingPersonNumber || b.Bucket == ChatReachBucket.InvalidPersonNumber)
                    .OrderBy(b => b.Fact.Name, StringComparer.CurrentCultureIgnoreCase).Take(200)
                    .Select(b => new { id = b.Fact.MemberId, name = b.Fact.Name, invalid = b.Bucket == ChatReachBucket.InvalidPersonNumber }),
                channelOpened = clubChannel != null,
                unreadMembers,
                clubHasBoard = _store.BoardMemberIds(clubId).Count > 0,
                canMail = await _admin.IsClubAdminForClub(clubId),   // klubbmejlet (ClubEmail) kräver klubbadmin
                url = ChatUrl(clubId),
            });
        }

        /// <summary>QR-kod till klubbchattens adress, för affischen i "Flytta gruppen". Bara klubbens ansvariga; koden bär bara den vanliga adressen (ingen token), så den ger ingen åtkomst i sig.</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i klubben; ChatAccess")]
        public async Task<IActionResult> JoinQr(int clubId)
        {
            var (err, memberId, _) = await ClubModeratorAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-joinqr:{memberId}", 20, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            try
            {
                var gen = new QRCoder.QRCodeGenerator();
                using var data = gen.CreateQrCode(ChatUrl(clubId), QRCoder.QRCodeGenerator.ECCLevel.Q);
                var qr = new QRCoder.QRCode(data);
                using var img = qr.GetGraphic(pixelsPerModule: 10, darkColor: SixLabors.ImageSharp.Color.Black, lightColor: SixLabors.ImageSharp.Color.White, drawQuietZones: true);
                using var ms = new System.IO.MemoryStream();
                img.Save(ms, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                return File(ms.ToArray(), "image/png");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kunde inte generera QR-kod för klubbchatten");
                return Fail("QR-koden kunde inte skapas.", "error");
            }
        }

        private List<(ChatActors.ReachFact Fact, ChatReachBucket Bucket)> ReachBuckets(int clubId)
        {
            var ids = _roster.ActiveMemberIds(clubId).Distinct().ToList();
            var facts = _actors.ReachFacts(ids);
            var topicOn = _prefs.EnabledFor(ids, NotificationTopics.ClubChat);
            var withSub = _pushSubscriptions.GetMemberIdsWithSubscriptions(ids);
            return facts.Select(f => (Fact: f, Bucket: ChatReachRules.Classify(f.Approved, f.Locked, f.Age, topicOn.Contains(f.MemberId), withSub.Contains(f.MemberId)))).ToList();
        }

        private static List<int> CanUseIds(IEnumerable<(ChatActors.ReachFact Fact, ChatReachBucket Bucket)> buckets)
            => buckets.Where(b => b.Bucket == ChatReachBucket.Reachable || b.Bucket == ChatReachBucket.NoSubscription || b.Bucket == ChatReachBucket.TopicOff)
                .Select(b => b.Fact.MemberId).ToList();

        /// <summary>
        /// "Påminn dem som inte läst": ett mejl (aldrig meddelandets text) till de som kan använda chatten och har olästa i Hela klubben.
        /// Högst ett utskick per klubb och dygn (<see cref="ChatAlerts.UnreadReminderAsync"/>), högst <c>MailLimits.MaxRecipientsPerSend</c> mottagare.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i klubben; ChatAccess")]
        public async Task<IActionResult> RemindUnread(int clubId)
        {
            var (err, memberId, _) = await ClubModeratorAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-remind-try:{memberId}", 10, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var channel = _store.GetClubKindChannel(clubId, "Club");
            if (channel == null) return Fail("Kanalen Hela klubben är inte öppnad än.", "notfound");

            var ids = _store.UnreadMemberIds(channel.Id, clubId, CanUseIds(ReachBuckets(clubId)));
            var to = new List<(string, string)>();
            foreach (var id in ids)
            {
                var m = _memberService.GetById(id);
                if (m != null && !string.IsNullOrWhiteSpace(m.Email)) to.Add((m.Name ?? "", m.Email.Trim()));
            }
            var (outcome, sent, capped) = await _alerts.UnreadReminderAsync(clubId, ClubName(clubId), to, ChatUrl(clubId));
            return outcome switch
            {
                ChatAlerts.ReminderOutcome.AlreadySentRecently => Fail("Ni har redan påmint i dag. Det går en gång per dygn.", "already"),
                ChatAlerts.ReminderOutcome.NoRecipients => Fail("Ingen att påminna just nu: alla som kan använda chatten har läst.", "none"),
                _ => Json(new { success = true, sent, capped, max = HpskSite.Services.Mail.MailLimits.MaxRecipientsPerSend }),
            };
        }

        /// <summary>Påminner EN medlem i klubben som saknar/har ogiltigt personnummer. Medlemmen prövas mot klubbens egen lista (ingen annan går att nå).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i klubben; ChatAccess; målet måste vara aktiv medlem i klubben utan giltigt personnummer")]
        public async Task<IActionResult> RemindPersonNumber(int clubId, int targetMemberId)
        {
            var (err, memberId, _) = await ClubModeratorAsync(clubId);
            if (err != null) return err;
            if (Throttled($"chat-remind-try:{memberId}", 10, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var target = ReachBuckets(clubId).FirstOrDefault(b => b.Fact.MemberId == targetMemberId);
            if (target.Fact == null || (target.Bucket != ChatReachBucket.MissingPersonNumber && target.Bucket != ChatReachBucket.InvalidPersonNumber))
                return Fail("Medlemmen behöver ingen påminnelse.", "notfound");
            var m = _memberService.GetById(targetMemberId);
            var outcome = m == null ? ChatAlerts.ReminderOutcome.NoRecipients
                : await _alerts.PersonNumberReminderAsync(clubId, ClubName(clubId), targetMemberId, m.Name ?? "", m.Email ?? "", ChatUrl(clubId));
            return outcome switch
            {
                ChatAlerts.ReminderOutcome.AlreadySentRecently => Fail("Medlemmen har redan fått en påminnelse den senaste veckan.", "already"),
                ChatAlerts.ReminderOutcome.NoRecipients => Fail("Medlemmen har ingen e-postadress.", "none"),
                _ => Json(new { success = true }),
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; styrelseledamot (reserv klubbadmin) i rapportens klubb; ChatAccess")]
        public async Task<IActionResult> HandleReport(int reportId, bool remove)
        {
            var report = _store.GetReport(reportId);
            if (report == null) return Fail("Rapporten finns inte.", "notfound");
            var ch = _store.GetChannel(report.ChannelId);
            if (ch == null) return Fail("Rapporten finns inte.", "notfound");
            var (err, memberId, _) = ch.OwnerType == "Region" ? await RegionModeratorAsync(ch.OwnerId) : await ClubModeratorAsync(ch.OwnerId);
            if (err != null) return err;
            if (report.State != "Open") return Fail("Rapporten är redan behandlad eller har gått vidare till pistol.nu.", "notfound");
            return _store.HandleReport(reportId, memberId, remove) ? Json(new { success = true }) : Fail("Rapporten finns inte.", "notfound");
        }

        // ── Sajtadmin: brytare, pilot, rapporter som gått vidare ──

        private async Task<(IActionResult? Error, int MemberId)> SiteAdminAsync()
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return (Fail("Logga in.", "login"), 0);
            if (!await _admin.IsCurrentUserAdminAsync()) return (Fail("Bara sajtadministratörer.", "denied"), 0);
            return (null, memberId);
        }

        /// <summary>Kör pushvarvet nu (prov och felsökning). Bara sajtadmin; svarar hur många push som skickades och om Web Push är konfigurerat.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync)")]
        public async Task<IActionResult> RunSweepNow()
        {
            var (err, _) = await SiteAdminAsync();
            if (err != null) return err;
            var sent = await _pushService.RunOnceAsync(DateTime.Now);
            return Json(new { success = true, sent });
        }

        /// <summary>Kör gallringen nu (prov och felsökning): samma körning som det nattliga varvet, för ALLA klubbars kanaler. Svarar med vad som gallrades.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync)")]
        public async Task<IActionResult> RunRetentionNow()
        {
            var (err, _) = await SiteAdminAsync();
            if (err != null) return err;
            var r = await Task.Run(() => _store.RunRetention(TimeSpan.FromMinutes(2), _images.Deleter));
            return Json(new { success = r.StoppedBy != "Error", r.StoppedBy, r.MessagesRetired, r.MessagesPurged, r.ImagesDeleted, r.BytesFreed, r.ReportsCleared, r.Error });
        }

        /// <summary>Stödläge: orsak krävs (minst 10 tecken), åtkomsten loggas i SiteAudit och klubbens ansvariga får mejl. Först då lämnas texten ut.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadmin; orsak krävs, loggas i SiteAudit, klubben mejlas")]
        public async Task<IActionResult> AdminReview(int reportId, string? reason)
        {
            var (err, memberId) = await SiteAdminAsync();
            if (err != null) return err;
            var problem = SiteSupport.ReasonProblem(reason);
            if (problem != null) return Fail(problem);
            var r = _store.GetReport(reportId);
            var ch = r == null ? null : _store.GetChannel(r.ChannelId);
            if (r == null || ch == null) return Fail("Rapporten finns inte.", "notfound");
            _store.AuditSupportRead(ch.OwnerId, memberId, reportId, ch.OwnerType);
            try { await _alerts.SupportReadAsync(OwnerOf(ch), OwnerNameOf(ch), reportId, OwnerReportsUrl(ch)); } catch { /* loggas i tjänsten */ }
            return Json(new { success = true, body = ChatMentionRules.Render(r.BodySnapshot, MentionNames(ch, new[] { r.BodySnapshot })), authorName = r.AuthorName, category = r.Category, comment = r.Comment, state = r.State, hasImage = r.ImageId != null });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad sajtadmin (IsCurrentUserAdminAsync)")]
        public async Task<IActionResult> AdminHandle(int reportId, bool remove)
        {
            var (err, memberId) = await SiteAdminAsync();
            if (err != null) return err;
            return _store.HandleReport(reportId, memberId, remove) ? Json(new { success = true }) : Fail("Rapporten finns inte eller är redan behandlad.", "notfound");
        }
    }
}
