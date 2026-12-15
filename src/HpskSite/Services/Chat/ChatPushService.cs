using System.Diagnostics;
using HpskSite.Services.Hosting;
using HpskSite.Services.Notifications;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Tillståndsbaserat pushutskick för klubbchatten (1a). Inget minnes-jobb som förloras vid en omstart: kanalens <c>LastMessageId</c> mot
    /// <c>PushedUpToId</c> och varje medlems <c>ChannelReadMarker</c> (läst, aviserad, senaste push) bär allt. Ett varv: för varje kanal med nytt
    /// → mottagare (Hela klubben: klubbens medlemmar, Styrelsen: ledamöterna) som är godkända/ej låsta/vuxna, har ämnet på, inte tystat kanalen,
    /// inte tittar på kanalen just nu (<see cref="ChatPresence"/>) och har en prenumeration → <see cref="ChatPushRules"/> avgör. Spärren tas FÖRE utskicket
    /// (<see cref="RateCounterService.TryClaimOnce"/>). Texten är samlad ("3 nya i Hela klubben") och bär aldrig meddelandet. Länken öppnar rätt kanal.
    /// <para>
    /// Utskicket går PARALLELLT (<see cref="SendParallelism"/>): beslut och spärr tas först en medlem i taget, prenumerationerna hämtas i EN fråga, själva HTTP-anropen
    /// körs samtidigt och rör inte databasen (inget Umbraco-scope delas mellan uppgifterna), och bokföringen görs sedan i ordning. En stor kanal tar därför sekunder, inte minuter.
    /// </para>
    /// </summary>
    public class ChatPushService
    {
        private readonly ChatStore _store;
        private readonly ChatActors _actors;
        private readonly ChatAvailabilityService _availability;
        private readonly ClubRosterService _roster;
        private readonly MemberNotificationPreferenceService _prefs;
        private readonly WebPushService _push;
        private readonly RateCounterService _rate;
        private readonly ChatPresence _presence;
        private readonly ILogger<ChatPushService> _logger;
        private readonly ChatMetrics _metrics;
        private readonly IChatRegionDirectory _regions;

        /// <summary>Så många utskick som pågår samtidigt. Varje utskick är en HTTP-förfrågan till Google/Mozilla/Apple; en i taget gav minuter för en stor kanal.</summary>
        public const int SendParallelism = 16;

        public ChatPushService(ChatStore store, ChatActors actors, ChatAvailabilityService availability, ClubRosterService roster,
            MemberNotificationPreferenceService prefs, WebPushService push, RateCounterService rate, ChatPresence presence, ChatMetrics metrics, IChatRegionDirectory regions, ILogger<ChatPushService> logger)
        {
            _metrics = metrics; _regions = regions;
            _store = store; _actors = actors; _availability = availability; _roster = roster; _prefs = prefs; _push = push; _rate = rate; _presence = presence; _logger = logger;
        }

        /// <summary>Ett varv. Returnerar antalet skickade push.</summary>
        public async Task<int> RunOnceAsync(DateTime now, CancellationToken ct = default) => (await RunRoundAsync(now, ct)).Sent;

        private List<int> RegionCustomMembers(int channelId, int regionId)
        {
            var active = _roster.ActiveInClubs(_regions.ClubsIn(regionId)).Select(e => e.MemberId).ToHashSet();
            return _store.ActiveChannelMemberIds(channelId).Where(active.Contains).ToList();
        }

        private sealed record Planned(int Index, int MemberId, int Fresh, int Attempt, string Text);

        /// <summary>Ett varv. <c>Waiting</c> = någon mottagare väntar på spärren eller på ett nytt försök, så utskicket ska köras igen om en stund.</summary>
        public async Task<ChatPushRound> RunRoundAsync(DateTime now, CancellationToken ct = default)
        {
            if (!_push.IsConfigured) return new ChatPushRound(0, false);            int sent = 0, planned = 0;
            bool waiting = false;
            foreach (var ch in _store.ChannelsNeedingPush())
            {
                if (ct.IsCancellationRequested) break;
                // Taket kapade varvet: resten tas nästa varv, och utskicket ska köras igen (förut bröts det utan att säga det, så de väntade på minutvarvet).
                if (planned >= ChatPushRules.MaxPerRound) { waiting = true; break; }
                bool isRegion = ch.OwnerType == "Region";
                if (ch.OwnerType != "Club" && !isRegion) continue;
                if (await _availability.AvailabilityAsync(isRegion ? ChatOwner.Region(ch.OwnerId) : ChatOwner.Club(ch.OwnerId)) != ChatAvailability.Available) continue;
                var watch = Stopwatch.StartNew();

                var candidates = ch.Kind switch
                {
                    "Club" => _roster.ActiveMemberIds(ch.OwnerId),
                    "Board" => _store.BoardMemberIds(ch.OwnerId),
                    // Kretsen: alla aktiva i kretsens klubbar (Hela kretsen) respektive kretsstyrelsens ledamöter. EligibleAdults nedan tar bort dem som inte får chatta.
                    "Region" => _roster.ActiveInClubs(_regions.ClubsIn(ch.OwnerId)).Select(e => e.MemberId).ToList(),
                    "RegionBoard" => _store.RegionBoardMemberIds(ch.OwnerId),
                    // Kretsens egna kanaler: kanalens aktiva medlemmar som fortfarande är aktiva i någon av kretsens klubbar (klubbens SQL gäller aldrig kretsen: ägar-id är ett kretsid).
                    _ when isRegion => RegionCustomMembers(ch.Id, ch.OwnerId),
                    _ => _store.CustomPushCandidates(ch.Id, ch.OwnerId),   // egna kanaler (och senare direktsamtal): aktiva kanalmedlemmar som fortfarande är aktiva i klubben
                };
                candidates = candidates.Distinct().ToList();
                var adults = _actors.EligibleAdults(candidates);
                var ids = candidates.Where(adults.Contains).ToList();
                var markers = _store.Markers(ch.Id, ids).ToDictionary(m => m.MemberId);
                var topicOn = _prefs.EnabledFor(ids, NotificationTopics.ClubChat);
                var withSub = _push.GetMemberIdsWithSubscriptions(ids);
                var present = _presence.PresentIn(ch.Id, now);

                var oldest = ids.Count == 0 ? ch.LastMessageId : ids.Min(i => markers.TryGetValue(i, out var m) ? Math.Max(m.LastReadMessageId, m.LastNotifiedMessageId) : 0);
                var recentRows = _store.RecentAuthors(ch.Id, Math.Max(oldest, ch.LastMessageId - 150));
                var recent = recentRows.Select(r => (r.Id, r.AuthorMemberId)).ToList();
                var recentNamed = recentRows.Select(r => (r.Id, r.AuthorMemberId, r.AuthorName)).ToList();
                var senderOn = _prefs.EnabledFor(ids, NotificationTopics.ClubChatSender);
                var decisions = new List<ChatPushDecision>();
                // En egen kanals (och ett direktsamtals) namn är inte ens för låsskärmen att läsa: "Nytt i en av dina kanaler" (tavla 7).
                var channelLabel = ch.Kind is "Custom" or "Direct" ? null : ch.Name;

                // 1) Besluta och ta spärren, en medlem i taget. Spärren FÖRE utskicket: samma kanal, medlem och senaste meddelande får högst MaxAttempts försök
                // (en räknare, inte "en gång"), ens vid en omstart mitt i varvet. Ett lyckat utskick markeras som aviserat och då försöks det inte mer;
                // ett som inte nådde någon enhet får ett nytt försök nästa varv.
                var toSend = new List<Planned>();
                foreach (var id in ids)
                {
                    markers.TryGetValue(id, out var m);
                    var fresh = ChatPushRules.NewFor(id, m?.LastReadMessageId ?? 0, m?.LastNotifiedMessageId ?? 0, recent);
                    var d = ChatPushRules.Decide(ChatPushRules.IsMuted(m?.Muted ?? false, m?.MutedUntil, now), topicOn.Contains(id), withSub.Contains(id), fresh, m?.LastPushAt, now, present.Contains(id));
                    decisions.Add(d);
                    if (d != ChatPushDecision.Send) continue;
                    if (planned >= ChatPushRules.MaxPerRound) { decisions[^1] = ChatPushDecision.Throttled; continue; }
                    var attempt = _rate.Increment($"chat-push:{ch.Id}:{id}:{ch.LastMessageId}", TimeSpan.FromDays(1));
                    if (attempt > ChatPushRules.MaxAttempts) continue;
                    // Texten byggs per mottagare (det de själva inte sett): med avsändaren om medlemmen inte valt bort den, annars bara antalet.
                    string text;
                    if (senderOn.Contains(id))
                    {
                        var (sender, single) = ChatPushRules.SenderFor(id, m?.LastReadMessageId ?? 0, m?.LastNotifiedMessageId ?? 0, recentNamed);
                        text = ChatPushRules.TextWithSender(channelLabel, fresh, sender, single);
                    }
                    else text = ChatPushRules.Text(channelLabel, fresh);
                    toSend.Add(new Planned(decisions.Count - 1, id, fresh, attempt, text));
                    planned++;
                }

                // 2) Skicka. Prenumerationerna hämtas i EN fråga; själva utskicken är ren HTTP (inget scope) och går samtidigt.
                int delivered = 0, devices = 0, problems = 0;
                if (toSend.Count > 0)
                {
                    var subs = _push.GetSubscriptionsFor(toSend.Select(t => t.MemberId));
                    // Klubbens länk bär klubben; kretsens gör det inte (mottagarna är med i olika klubbar), sidan hittar kanalen på id:t.
                    var url = isRegion ? $"/klubbchatt#vy=kanal&id={ch.Id}" : $"/klubbchatt?clubId={ch.OwnerId}#vy=kanal&id={ch.Id}";
                    var tag = ChatPushRules.Tag(ch.Id);
                    using var gate = new SemaphoreSlim(SendParallelism);
                    var results = await Task.WhenAll(toSend.Select(async t =>
                    {
                        await gate.WaitAsync();
                        try
                        {
                            var list = subs.TryGetValue(t.MemberId, out var l) ? l : new List<Models.WebPush.WebPushSubscriptionRow>();
                            // urgent: Urgency high + kort TTL, annars skjuter Android upp en "normal" push i minuter när telefonen vilar.
                            var outcome = await _push.SendCoreAsync(list, "Klubbchatt", t.Text, url, tag, urgent: true);
                            return (Plan: t, Outcome: (PushSendOutcome?)outcome, Error: (Exception?)null);
                        }
                        catch (Exception ex) { return (Plan: t, Outcome: (PushSendOutcome?)null, Error: (Exception?)ex); }
                        finally { gate.Release(); }
                    }));

                    // 3) Bokför i ordning: bedömning, aviserad, borttagna prenumerationer i ett svep.
                    var expired = new List<string>();
                    // Post→push: från att kanalens senaste meddelande postades till att utskicket gjordes (samma för alla mottagare i varvet).
                    var postedAt = _store.MessageCreated(ch.LastMessageId);
                    double? latency = postedAt.HasValue ? Math.Max(0, (DateTime.Now - postedAt.Value).TotalSeconds) : null;
                    foreach (var r in results)
                    {
                        var t = r.Plan;
                        if (r.Error != null)
                        {
                            _logger.LogWarning(r.Error, "Chattpush till medlem {MemberId} i kanal {ChannelId} misslyckades (försök {Attempt} av {Max}).", t.MemberId, ch.Id, t.Attempt, ChatPushRules.MaxAttempts);
                            decisions[t.Index] = ChatPushDecision.Throttled;   // ett undantag är ett försök som kan tas om, inte ett avslutat
                            problems++;
                            continue;
                        }
                        var res = r.Outcome!.Result;
                        expired.AddRange(r.Outcome.ExpiredEndpoints);
                        devices += res.Attempted;
                        _metrics.Record(new ChatPushSample(DateTime.Now, res.Delivered, res.Failed, res.Expired, res.Delivered > 0 ? latency : null));
                        var judgement = ChatPushRules.Judge(res.Delivered, res.Failed, t.Attempt);
                        // En rad per medlem bara när något gick snett; annars räcker kanalens sammandrag nedan (förut en loggrad per medlem och utskick: hundratals per meddelande).
                        if (!(judgement == ChatPushRules.SendJudgement.Delivered && res.Failed == 0 && res.Expired == 0))
                        {
                            problems++;
                            _logger.LogWarning("Chattpush till medlem {MemberId} i kanal {ChannelId}: {Delivered} av {Attempted} enheter nådda, {Failed} misslyckade, {Expired} borttagna (försök {Attempt} av {Max}, {Judgement}).",
                                t.MemberId, ch.Id, res.Delivered, res.Attempted, res.Failed, res.Expired, t.Attempt, ChatPushRules.MaxAttempts, judgement);
                        }
                        if (judgement == ChatPushRules.SendJudgement.Retry)
                        {
                            decisions[t.Index] = ChatPushDecision.Throttled;   // kanalen står kvar som "inte avslutad", så nästa varv tar den igen
                            continue;
                        }
                        _store.MarkNotified(ch.Id, t.MemberId, ch.LastMessageId);
                        if (res.Delivered > 0) { sent++; delivered++; }
                    }
                    _push.RemoveSubscriptions(expired);
                }

                if (ChatPushRules.CanAdvancePushedUpTo(decisions)) _store.SetPushedUpTo(ch.Id, ch.LastMessageId);
                else waiting = true;

                if (toSend.Count > 0)
                    _logger.LogInformation("Chattpush i kanal {ChannelId}: {Delivered} av {Planned} mottagare nådda ({Devices} enheter, {Problems} med problem), {Present} läser just nu, {Ms} ms.",
                        ch.Id, delivered, toSend.Count, devices, problems, present.Count, watch.ElapsedMilliseconds);
            }
            return new ChatPushRound(sent, waiting);
        }
    }

    public sealed record ChatPushRound(int Sent, bool Waiting);
}
