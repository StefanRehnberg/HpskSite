using HpskSite.Services;
using HpskSite.Services.Chat;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Egna kanaler (klubbchatten 1b-1): skapa, bjuda in, svara på inbjudan, lämna, ta bort, stänga och "Ta över ansvaret". Varje anrop går genom samma gate som
    /// resten (<see cref="ChannelGateAsync"/>: kanalens klubb ur kanalen, inloggad, regel per anrop, allt som inte får ses svarar "finns inte") och prövar sin regel i
    /// <see cref="ChatCustomChannelRules"/>/<see cref="ChatChannelRules"/>. Tillståndsbytet är en villkorad SQL-sats i <see cref="ChatStore"/>, så två samtidiga anrop
    /// aldrig båda lyckas. Mejl och push efter att skrivningen gjorts; ett misslyckat mejl är aldrig ett fel för den som bjöd in.
    /// </summary>
    public partial class ClubChatController
    {
        private const int MaxInvitesPerCall = 50;
        private const int MaxInvitesPerChannelPerDay = 30;

        /// <summary>Visningsnamn (förnamn + efternamn) för några medlemmar, i en uppslagning.</summary>
        private Dictionary<int, string> NamesOf(IEnumerable<int> ids)
        {
            var list = ids.Distinct().ToList();
            if (list.Count == 0) return new Dictionary<int, string>();
            return _props.Read(new[] { "firstName", "lastName" }, list).ToDictionary(r => r.Id, r => r.DisplayName);
        }

        // ── Skapa ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ChatAccess i klubben i anropet; ChatCustomChannelRules.CanCreate (klubbens val, tak, 3 per dygn för vanliga medlemmar); ansvaret godkänt")]
        public async Task<IActionResult> CreateChannel(int clubId, string? name, string? description, bool accepted, string? audiences = null)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till klubbchatten.", "denied");
            if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return Fail("Klubbchatten är inte öppen.", "unavailable");
            if (Throttled($"chat-create:{memberId}", 20, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");

            var settings = _store.GetClubSettings(clubId);
            var refusal = ChatCustomChannelRules.CanCreate(v.ForChannel(false, false), ChatCustomChannelRules.ParseWho(settings.WhoCanCreate),
                _store.CustomCreatedByMemberLast24h(clubId, memberId), _store.OpenCustomCount(clubId));
            if (refusal == ChatCreateRefusal.NotAllowed) return Fail("Klubben har valt att bara styrelsen och klubbadmin skapar egna kanaler.", "denied");
            if (refusal == ChatCreateRefusal.ClubFull) return Fail($"Klubben har redan {ChatCustomChannelRules.MaxOpenChannelsPerClub} öppna egna kanaler. Stäng en som inte används först.", "full");
            if (refusal == ChatCreateRefusal.TooManyToday) return Fail($"Du har redan skapat {ChatCustomChannelRules.MaxNewChannelsPerMemberPerDay} kanaler det senaste dygnet. Försök igen i morgon.", "rate");
            if (!accepted) return Fail("Du måste godkänna ansvaret för att skapa kanalen.", "notaccepted");

            var check = ChatCustomChannelRules.CheckName(name, out var clean);
            if (check == ChatNameCheck.TooShort) return Fail($"Kanalen behöver ett namn på minst {ChatCustomChannelRules.MinNameLength} tecken.", "name");
            if (check == ChatNameCheck.TooLong) return Fail($"Namnet får vara högst {ChatCustomChannelRules.MaxNameLength} tecken.", "name");
            if (check == ChatNameCheck.Reserved) return Fail("Det namnet är reserverat för klubbens egna kanaler. Välj ett annat.", "name");

            // Grupper läggs till direkt: bara styrelsen och klubbadmin, oavsett klubbens val om vem som får skapa kanaler. Prövas FÖRE att kanalen skapas.
            var specs = ChatAudienceRules.ParseMany(audiences);
            if (specs.Count > 0 && !ChatAudienceRules.CanAddGroups(v.ForChannel(false, false)))
                return Fail("Bara styrelsen och klubbens administratör kan lägga till grupper direkt. Du bjuder in enskilda medlemmar efter att kanalen är skapad.", "denied");

            var (outcome, channelId) = _store.CreateCustomChannel(clubId, clean, ChatCustomChannelRules.CleanDescription(description), memberId, v.DisplayName);
            if (outcome == ChatStore.CreateOutcome.NameTaken) return Fail("Det finns redan en öppen kanal med det namnet i klubben.", "name");
            if (outcome == ChatStore.CreateOutcome.ClubFull) return Fail($"Klubben har redan {ChatCustomChannelRules.MaxOpenChannelsPerClub} öppna egna kanaler.", "full");

            int added = 0, notAdded = 0;
            if (specs.Count > 0)
            {
                try
                {
                    var wanted = _audiences.Members(clubId, specs, memberId);
                    var done = _store.AddMembersDirect(channelId, wanted, memberId, v.DisplayName, "added-group");
                    _store.SaveFollowedAudiences(channelId, specs.Select(s => (s.Kind, s.RefId)), memberId);
                    added = done.Count; notAdded = Math.Max(0, wanted.Count - done.Count);
                }
                catch (Exception ex) { _logger.LogError(ex, "Urvalet till kanal {ChannelId} kunde inte läggas till.", channelId); notAdded = -1; }
            }
            return Json(new { success = true, channelId, added, notAdded });
        }

        /// <summary>
        /// Kretsens egen kanal (en arbetsgrupp). Bara kretsstyrelsen och kretsens egen administratör skapar (Stefan 2026-12-14); det finns inget val som släpper in andra medlemmar.
        /// Anropet bär kretsens id (från kretsens adminflik Kretschatt); anroparen prövas mot DEN kretsen (<c>ResolveAsync</c> kräver ett aktivt medlemskap i en av kretsens klubbar), så ett
        /// annat kretsid ger samma nekande som en okänd krets. Medlemsomfånget är Region: bara aktiva medlemmar i kretsens klubbar kan bjudas in.
        /// Inga urval (grupper) i första steget — en kretskanal startar med bara skaparen.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kretsstyrelse eller kretsens egen admin (CanCreate med Board); ChatAccess mot kretsen i anropet (aktivt medlemskap i en av kretsens klubbar); PUB-avtalet (tillgängligheten); ansvaret godkänt")]
        public async Task<IActionResult> CreateRegionChannel(int regionId, string? name, string? description, bool accepted)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (regionId <= 0) return Fail("Du har inte tillgång till kretschatten.", "denied");
            var owner = ChatOwner.Region(regionId);
            var v = await _actors.ResolveAsync(memberId, owner);   // åtkomsten FÖRE tillgängligheten: ett kretsid utifrån avslöjar inte om kretsens chatt är öppen
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till kretschatten.", "denied");
            if (await _availability.AvailabilityAsync(owner) != ChatAvailability.Available) return Fail("Kretschatten är inte öppen.", "unavailable");
            if (Throttled($"chat-create-region:{memberId}", 20, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");

            var refusal = ChatCustomChannelRules.CanCreate(v.ForChannel(false, false), ChatWhoCanCreate.Board, 0, _store.OpenCustomCountRegion(regionId));
            if (refusal == ChatCreateRefusal.NotAllowed) return Fail("Bara kretsens styrelse och administratör skapar egna kanaler i kretsen.", "denied");
            if (refusal == ChatCreateRefusal.ClubFull) return Fail($"Kretsen har redan {ChatCustomChannelRules.MaxOpenChannelsPerClub} öppna egna kanaler. Stäng en som inte används först.", "full");
            if (!accepted) return Fail("Du måste godkänna ansvaret för att skapa kanalen.", "notaccepted");

            var check = ChatCustomChannelRules.CheckName(name, out var clean);
            if (check == ChatNameCheck.TooShort) return Fail($"Kanalen behöver ett namn på minst {ChatCustomChannelRules.MinNameLength} tecken.", "name");
            if (check == ChatNameCheck.TooLong) return Fail($"Namnet får vara högst {ChatCustomChannelRules.MaxNameLength} tecken.", "name");
            if (check == ChatNameCheck.Reserved) return Fail("Det namnet är reserverat för kretsens egna kanaler. Välj ett annat.", "name");

            var (outcome, channelId) = _store.CreateCustomChannelRegion(regionId, clean, ChatCustomChannelRules.CleanDescription(description), memberId, v.DisplayName);
            if (outcome == ChatStore.CreateOutcome.NameTaken) return Fail("Det finns redan en öppen kanal med det namnet i kretsen.", "name");
            if (outcome == ChatStore.CreateOutcome.ClubFull) return Fail($"Kretsen har redan {ChatCustomChannelRules.MaxOpenChannelsPerClub} öppna egna kanaler.", "full");
            return Json(new { success = true, channelId });
        }

        /// <summary>Urvalen en ny kanal kan starta med, med antal som går att lägga till. Bara den som får lägga till grupper (styrelsen, klubbadmin).</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ChatAccess i klubben i anropet; ChatAudienceRules.CanAddGroups (styrelse eller klubbadmin)")]
        public async Task<IActionResult> AudienceOptions(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till klubbchatten.", "denied");
            if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return Fail("Klubbchatten är inte öppen.", "unavailable");
            if (!ChatAudienceRules.CanAddGroups(v.ForChannel(false, false))) return Fail("Du får inte lägga till grupper.", "denied");
            if (Throttled($"chat-audiences:{memberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var (options, cannotAdd) = _audiences.Options(clubId);
            return Json(new
            {
                success = true, cannotAdd,
                options = options.Select(o => new { key = o.Key, label = o.Label, group = o.Group, count = o.Count, follows = o.Follows }),
            });
        }

        // ── Vilka kan bjudas in ──

        /// <summary>
        /// Sökning bland klubbens medlemmar som går att bjuda in (aktiva i klubben, godkända, ej låsta, vuxna), och — utan namn — hur många som inte går än och varför.
        /// Bara den som får skapa en kanal (<paramref name="channelId"/> = 0) eller är ansvarig för kanalen (en befintlig): namnen ska inte kunna läsas av vem som helst.
        /// </summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ChatAccess; den som får skapa kanaler (CanCreate) eller kanalens ansvariga (CanInvite via gaten)")]
        public async Task<IActionResult> Invitable(int clubId, int channelId = 0, string? q = null, bool region = false)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            if (Throttled($"chat-invitable:{memberId}", 60, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            // Kretsens kanal (befintlig, eller en ny som skapas: region=true med en av mina klubbar): kandidaterna är kretsens aktiva medlemmar.
            int regionId = 0;
            if (channelId > 0)
            {
                var gr = await ChannelGateAsync(channelId, allowRegion: true);
                if (gr.Error != null) return gr.Error;
                if (gr.Channel!.OwnerType == "Region")
                {
                    if (!ChatCustomChannelRules.CanInvite(gr.CF, gr.VF)) return NotFoundJson();
                    regionId = gr.Channel.OwnerId;
                }
            }
            else if (region)
            {
                var myClubs = _props.Read(new[] { "primaryClubId", "memberClubIds" }, new[] { memberId }).FirstOrDefault()?.AllClubIds ?? new List<int>();
                regionId = myClubs.Contains(clubId) ? _regions.RegionOfClub(clubId) : 0;
                if (regionId <= 0) return Fail("Du har inte tillgång till kretschatten.", "denied");
                var rv = await _actors.ResolveAsync(memberId, ChatOwner.Region(regionId));
                if (rv == null || rv.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till kretschatten.", "denied");
                if (await _availability.AvailabilityAsync(ChatOwner.Region(regionId)) != ChatAvailability.Available) return Fail("Kretschatten är inte öppen.", "unavailable");
                if (ChatCustomChannelRules.CanCreate(rv.ForChannel(false, false), ChatWhoCanCreate.Board, 0, 0) == ChatCreateRefusal.NotAllowed)
                    return Fail("Du får inte skapa kanaler i kretsen.", "denied");
            }
            if (regionId > 0)
            {
                var takenR = channelId > 0 ? _store.ChannelMembersRegion(channelId, regionId).Select(m => m.MemberId).ToHashSet() : new HashSet<int>();
                var idsR = _roster.ActiveInClubs(_regions.ClubsIn(regionId)).Select(e => e.MemberId).Distinct().Where(i => i != memberId && !takenR.Contains(i)).ToList();
                var factsR = _actors.ReachFacts(idsR);
                var eligibleR = factsR.Where(f => ChatCustomChannelRules.CanBeInvited(f.Approved, f.Locked, f.Age)).Select(f => f.MemberId).ToList();
                var matchesR = new List<object>();
                var queryR = (q ?? "").Trim();
                if (queryR.Length >= 2)
                    matchesR.AddRange(NamesOf(eligibleR).Where(kv => kv.Value.Contains(queryR, StringComparison.CurrentCultureIgnoreCase))
                        .OrderBy(kv => kv.Value, StringComparer.CurrentCultureIgnoreCase).Take(20).Select(kv => new { id = kv.Key, name = kv.Value }));
                // Ingen påminnelse om personnummer för kretsen (påminnelsen är klubbens mejl): missingPersonNumber 0.
                return Json(new { success = true, matches = matchesR, cannotInvite = factsR.Count - eligibleR.Count, missingPersonNumber = 0, eligible = eligibleR.Count });
            }

            ChatViewer viewer;
            if (channelId > 0)
            {
                var g = await ChannelGateAsync(channelId);
                if (g.Error != null) return g.Error;
                if (!ChatCustomChannelRules.CanInvite(g.CF, g.VF)) return NotFoundJson();
                clubId = g.Channel!.OwnerId;
                viewer = g.Viewer!;
            }
            else
            {
                var v = await _actors.ResolveAsync(memberId, clubId);
                if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till klubbchatten.", "denied");
                if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return Fail("Klubbchatten är inte öppen.", "unavailable");
                var settings = _store.GetClubSettings(clubId);
                if (ChatCustomChannelRules.CanCreate(v.ForChannel(false, false), ChatCustomChannelRules.ParseWho(settings.WhoCanCreate), 0, 0) == ChatCreateRefusal.NotAllowed)
                    return Fail("Du får inte skapa kanaler i klubben.", "denied");
                viewer = v;
            }

            var taken = channelId > 0 ? _store.ChannelMembers(channelId, clubId).Select(m => m.MemberId).ToHashSet() : new HashSet<int>();
            var ids = _roster.ActiveMemberIds(clubId).Distinct().Where(i => i != memberId && !taken.Contains(i)).ToList();
            var facts = _actors.ReachFacts(ids);
            var eligible = facts.Where(f => ChatCustomChannelRules.CanBeInvited(f.Approved, f.Locked, f.Age)).Select(f => f.MemberId).ToList();
            int missingPn = facts.Count(f => f.Approved && !f.Locked && (f.Age == ChatAgeStatus.Missing || f.Age == ChatAgeStatus.Invalid));

            var matches = new List<object>();
            var query = (q ?? "").Trim();
            if (query.Length >= 2)
            {
                matches.AddRange(NamesOf(eligible)
                    .Where(kv => kv.Value.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy(kv => kv.Value, StringComparer.CurrentCultureIgnoreCase).Take(20)
                    .Select(kv => new { id = kv.Key, name = kv.Value }));
            }
            return Json(new { success = true, matches, cannotInvite = facts.Count - eligible.Count, missingPersonNumber = missingPn, eligible = eligible.Count });
        }

        /// <summary>
        /// "Påminn dem som saknar personnummer": ett mejl till var och en (högst en per medlem och vecka, <see cref="ChatAlerts.PersonNumberReminderAsync"/>), för den som
        /// får skapa kanaler. Namnen visas aldrig för den som påminner.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; ChatAccess; den som får skapa kanaler (CanCreate); högst en gång per dygn")]
        public async Task<IActionResult> RemindMissingPersonNumbers(int clubId)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in för att använda klubbchatten.", "login");
            var v = await _actors.ResolveAsync(memberId, clubId);
            if (v == null || v.Access != ChatAccessDecision.Allowed) return Fail("Du har inte tillgång till klubbchatten.", "denied");
            if (await AvailabilityAsync(clubId) != ChatAvailability.Available) return Fail("Klubbchatten är inte öppen.", "unavailable");
            var settings = _store.GetClubSettings(clubId);
            if (ChatCustomChannelRules.CanCreate(v.ForChannel(false, false), ChatCustomChannelRules.ParseWho(settings.WhoCanCreate), 0, 0) == ChatCreateRefusal.NotAllowed)
                return Fail("Du får inte skapa kanaler i klubben.", "denied");
            if (Throttled($"chat-remind-pn-all:{memberId}", 1, TimeSpan.FromDays(1))) return Fail("Ni har redan påmint i dag. Det går en gång per dygn.", "already");

            var ids = _roster.ActiveMemberIds(clubId).Distinct().Where(i => i != memberId).ToList();
            var targets = _actors.ReachFacts(ids).Where(f => f.Approved && !f.Locked && (f.Age == ChatAgeStatus.Missing || f.Age == ChatAgeStatus.Invalid)).Take(MailLimitsMax).ToList();
            int sent = 0;
            foreach (var t in targets)
            {
                var m = _memberService.GetById(t.MemberId);
                if (m == null || string.IsNullOrWhiteSpace(m.Email)) continue;
                var outcome = await _alerts.PersonNumberReminderAsync(clubId, ClubName(clubId), t.MemberId, m.Name ?? "", m.Email, ChatUrl(clubId));
                if (outcome == ChatAlerts.ReminderOutcome.Sent) sent++;
            }
            return Json(new { success = true, sent });
        }

        private static int MailLimitsMax => HpskSite.Services.Mail.MailLimits.MaxRecipientsPerSend;

        // ── Bjuda in ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead) + CanInvite (bara kanalens ansvariga medlem); varje mottagare prövas mot klubben, ChatAccess-kraven och DecideInvite")]
        public async Task<IActionResult> Invite(int channelId, string? memberIds)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (!ChatCustomChannelRules.CanInvite(g.CF, g.VF)) return Fail("Bara kanalens ansvariga kan bjuda in.", "denied");
            if (Throttled($"chat-invite:{g.MemberId}", 20, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var wanted = (memberIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out var i) ? i : 0).Where(i => i > 0 && i != g.MemberId).Distinct().Take(MaxInvitesPerCall).ToList();
            if (wanted.Count == 0) return Fail("Välj vilka som ska bjudas in.");

            var clubId = g.Channel!.OwnerId;
            bool isRegionChannel = g.Channel.OwnerType == "Region";
            // Vem som får bjudas in avgörs av kanalens omfång (ChatMemberScopes.InScope), inte av att kanalen råkar ägas av en klubb.
            // Alla utanför omfånget räknas som ett enda notEligible, så svaret avslöjar inte vilka som finns i kretsen.
            var scope = ChatMemberScopes.Parse(g.Channel.MemberScope);
            // Kretsens kanal: ägaren ÄR kretsen (OwnerId = kretsens id) och omfånget är alltid Region. Klubbens: kretsen slås upp ur klubben.
            var inClub = isRegionChannel ? new HashSet<int>() : _roster.ActiveMemberIds(clubId).ToHashSet();
            var regionId = isRegionChannel ? clubId : scope == ChatMemberScope.Region ? _regions.RegionOfClub(clubId) : 0;
            if (isRegionChannel) scope = ChatMemberScope.Region;
            var inScope = wanted.Where(id => ChatMemberScopes.InScope(scope, inClub.Contains(id),
                scope == ChatMemberScope.Region && _roster.IsActiveInRegion(id, regionId))).ToHashSet();
            var facts = _actors.ReachFacts(inScope.ToList()).ToDictionary(f => f.MemberId);
            int notEligible = 0, already = 0, tooSoon = 0, full = 0, conflict = 0, dayCap = 0;
            var invited = new List<int>();
            var now = DateTime.Now;
            foreach (var id in wanted)
            {
                if (!facts.TryGetValue(id, out var f) || !ChatCustomChannelRules.CanBeInvited(f.Approved, f.Locked, f.Age)) { notEligible++; continue; }
                var row = _store.GetMember(channelId, id);
                var decision = ChatCustomChannelRules.DecideInvite(ChatCustomChannelRules.ParseState(row?.State), row?.EndedDate, now, _store.CountActiveAndInvited(channelId), g.CF.IsClosed);
                switch (decision)
                {
                    case ChatInviteDecision.AlreadyMember: case ChatInviteDecision.AlreadyInvited: already++; continue;
                    case ChatInviteDecision.TooSoonAfterDecline: tooSoon++; continue;
                    case ChatInviteDecision.ChannelFull: full++; continue;
                    case ChatInviteDecision.ChannelClosed: return NotFoundJson();
                }
                if (_rate.Increment($"chat-invite-day:{channelId}", TimeSpan.FromDays(1)) > MaxInvitesPerChannelPerDay) { dayCap++; break; }
                if (_store.SendInvite(channelId, id, g.MemberId, decision)) invited.Add(id); else conflict++;
            }

            // Mejl och push efter att skrivningen gjorts; ett fel här stoppar aldrig inbjudan (den ligger kvar och syns i rälsen).
            var url = Request.PublicBase() + (isRegionChannel ? "/klubbchatt" : "/klubbchatt?clubId=" + clubId) + "#vy=inbjudan&id=" + channelId;
            foreach (var id in invited)
            {
                try
                {
                    var m = _memberService.GetById(id);
                    // Kretsens inbjudan går bara som push och i rälsen: mejlmallen bär en klubb (namn, svarsadress) som kretsen inte har.
                    if (m != null && !isRegionChannel) await _alerts.ChannelInviteAsync(clubId, ClubName(clubId), channelId, id, m.Name ?? "", m.Email ?? "", g.Viewer!.DisplayName, g.Channel.Name, url);
                    if (_prefs.IsEnabled(id, NotificationTopics.ClubChat))
                        await _pushSubscriptions.SendToMemberAsync(id, "Klubbchatt", "Du har fått en inbjudan till en kanal", url, $"chat-invite:{channelId}");
                }
                catch { /* loggas i tjänsterna */ }
            }
            return Json(new { success = true, invited = invited.Count, notEligible, already, tooSoon, full, conflict, dayCap });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate för inbjudna (CanRespondToInvite): bara den egna obesvarade inbjudan")]
        public async Task<IActionResult> RespondInvite(int channelId, bool accept)
        {
            var g = await ChannelGateAsync(channelId, ChannelNeed.Invitee, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (Throttled($"chat-respond:{g.MemberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");
            var ok = accept ? _store.AcceptInvite(channelId, g.MemberId) : _store.DeclineInvite(channelId, g.MemberId);
            return ok ? Json(new { success = true, channelId }) : Fail("Inbjudan finns inte längre.", "notfound");
        }

        // ── Lämna, ta bort, stänga, ta över ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead) + CanLeave: en aktiv medlem som inte är ansvarig")]
        public async Task<IActionResult> LeaveChannel(int channelId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (g.VF.IsResponsibleMember) return Fail("Du är ansvarig för kanalen. Stäng kanalen, eller be styrelsen ta över ansvaret, innan du lämnar.", "responsible");
            if (!ChatCustomChannelRules.CanLeave(g.CF, g.VF)) return NotFoundJson();
            return _store.Leave(channelId, g.MemberId) ? Json(new { success = true }) : Fail("Du är inte längre med i kanalen.", "notfound");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead) + CanRemoveMember: bara kanalens ansvariga, aldrig sig själv eller den ansvariga")]
        public async Task<IActionResult> RemoveMember(int channelId, int targetMemberId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            bool targetIsResponsible = g.View!.RespKind == "Member" && g.View.RespMemberId == targetMemberId;
            if (!ChatCustomChannelRules.CanRemoveMember(g.CF, g.VF, targetMemberId == g.MemberId, targetIsResponsible))
                return Fail("Du kan inte ta bort den personen.", "denied");
            return _store.RemoveMember(channelId, targetMemberId, g.MemberId) ? Json(new { success = true }) : Fail("Personen är inte med i kanalen.", "notfound");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (läser kanalen, eller styrelsen som ser att den finns) + CanClose: kanalens ansvariga eller styrelsen")]
        public async Task<IActionResult> CloseChannel(int channelId)
        {
            var g = await ChannelGateAsync(channelId, ChannelNeed.ReadOrExistence, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (!ChatCustomChannelRules.CanClose(g.CF, g.VF)) return Fail("Du kan inte stänga kanalen.", "denied");
            return _store.CloseChannel(channelId) ? Json(new { success = true }) : Fail("Kanalen är redan stängd.", "notfound");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (läser kanalen, eller styrelsen som ser att den finns) + CanTakeOver: styrelsen (reserv klubbadmin); ansvarsförbindelsen godkänd")]
        public async Task<IActionResult> TakeOver(int channelId, bool accepted)
        {
            var g = await ChannelGateAsync(channelId, ChannelNeed.ReadOrExistence, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (!ChatChannelRules.CanTakeOver(g.CF, g.VF)) return Fail("Du kan inte ta över ansvaret för kanalen.", "denied");
            if (!accepted) return Fail("Du måste godkänna ansvaret för att ta över kanalen.", "notaccepted");
            if (Throttled($"chat-takeover:{g.MemberId}", 10, TimeSpan.FromDays(1))) return Fail("För många försök.", "rate");
            var key = g.VF.IsActiveChannelMember ? "takeover-member" : g.VF.IsBoardMember ? "takeover-board" : "takeover-admin";
            return _store.TakeOver(channelId, g.MemberId, g.Viewer!.DisplayName, key) ? Json(new { success = true, channelId }) : Fail("Kanalen är stängd.", "notfound");
        }

        // ── Medlemmar ──

        /// <summary>Medlemmarna för dem som är med. Den ansvariga ser dessutom de inbjudna och de som tackat nej (utan tjatknapp: en ny inbjudan går först efter 30 dagar).</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad; kanalens gate (CanRead): bara kanalens medlemmar ser listan")]
        public async Task<IActionResult> ChannelMembers(int channelId)
        {
            var g = await ChannelGateAsync(channelId, allowRegion: true);
            if (g.Error != null) return g.Error;
            if (g.CF.Kind != ChatChannelKind.Custom) return NotFoundJson();
            if (Throttled($"chat-members:{g.MemberId}", 60, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            var clubId = g.Channel!.OwnerId;
            var rows = g.Channel.OwnerType == "Region" ? _store.ChannelMembersRegion(channelId, clubId) : _store.ChannelMembers(channelId, clubId);
            bool moderator = g.Moderator;
            var declined = moderator ? _store.DeclinedInvites(channelId) : new List<ChatStore.ChatDeclinedRow>();
            var names = NamesOf(rows.Select(r => r.MemberId).Concat(declined.Select(d => d.MemberId)));
            var now = DateTime.Now;
            return Json(new
            {
                success = true,
                members = rows.Where(r => r.State == "Active" || moderator).Select(r => new
                {
                    id = r.MemberId, name = names.TryGetValue(r.MemberId, out var n) ? n : "Medlem", state = r.State, isResponsible = r.IsResponsible == 1, isMe = r.MemberId == g.MemberId,
                    since = (r.State == "Active" ? r.JoinedDate : (DateTime?)r.InvitedDate)?.ToString("yyyy-MM-dd"),
                    canRemove = ChatCustomChannelRules.CanRemoveMember(g.CF, g.VF, r.MemberId == g.MemberId, r.IsResponsible == 1),
                }),
                declined = declined.Select(d => new
                {
                    id = d.MemberId, name = names.TryGetValue(d.MemberId, out var n) ? n : "Medlem", date = d.EndedDate.ToString("yyyy-MM-dd"),
                    canInviteAgainFrom = d.EndedDate.AddDays(ChatCustomChannelRules.DeclineCooldownDays).ToString("yyyy-MM-dd"),
                    canInviteAgain = now >= d.EndedDate.AddDays(ChatCustomChannelRules.DeclineCooldownDays),
                }),
            });
        }

        // ── Klubbens val ──

        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("inloggad; klubbadmin för klubben i anropet (eller webbplatsens administratör); ChatAccess")]
        public async Task<IActionResult> SetWhoCanCreate(int clubId, string who)
        {
            var memberId = await CurrentMemberIdAsync();
            if (memberId == 0) return Fail("Logga in.", "login");
            var v = await _actors.ResolveAsync(memberId, clubId);
            bool siteAdmin = await _admin.IsCurrentUserAdminAsync();
            if (!siteAdmin && (v == null || v.Access != ChatAccessDecision.Allowed || !v.IsClubAdmin)) return Fail("Bara klubbens administratör kan ändra det.", "denied");
            if (who != "Board" && who != "Members") return Fail("Okänt val.");
            _store.SetWhoCanCreate(clubId, who == "Members" ? ChatWhoCanCreate.Members : ChatWhoCanCreate.Board);
            return Json(new { success = true, who });
        }
    }
}
