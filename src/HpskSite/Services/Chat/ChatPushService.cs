using HpskSite.Services.Hosting;
using HpskSite.Services.Notifications;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Tillståndsbaserat pushutskick för klubbchatten (1a). Inget minnes-jobb som förloras vid en omstart: kanalens <c>LastMessageId</c> mot
    /// <c>PushedUpToId</c> och varje medlems <c>ChannelReadMarker</c> (läst, aviserad, senaste push) bär allt. Ett varv: för varje kanal med nytt
    /// → mottagare (Hela klubben: klubbens medlemmar, Styrelsen: ledamöterna) som är godkända/ej låsta/vuxna, har ämnet på, inte tystat kanalen
    /// och har en prenumeration → <see cref="ChatPushRules"/> avgör. Spärren tas FÖRE utskicket (<see cref="RateCounterService.TryClaimOnce"/>).
    /// Texten är samlad ("3 nya i Hela klubben") och bär aldrig meddelandet. Länken öppnar rätt kanal.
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
        private readonly ILogger<ChatPushService> _logger;

        public ChatPushService(ChatStore store, ChatActors actors, ChatAvailabilityService availability, ClubRosterService roster,
            MemberNotificationPreferenceService prefs, WebPushService push, RateCounterService rate, ILogger<ChatPushService> logger)
        {
            _store = store; _actors = actors; _availability = availability; _roster = roster; _prefs = prefs; _push = push; _rate = rate; _logger = logger;
        }

        /// <summary>Ett varv. Returnerar antalet skickade push.</summary>
        public async Task<int> RunOnceAsync(DateTime now, CancellationToken ct = default)
        {
            if (!_push.IsConfigured) return 0;
            int sent = 0;
            foreach (var ch in _store.ChannelsNeedingPush())
            {
                if (ct.IsCancellationRequested || sent >= ChatPushRules.MaxPerRound) break;
                if (ch.OwnerType != "Club") continue;
                if (await _availability.AvailabilityAsync(ch.OwnerId) != ChatAvailability.Available) continue;

                var candidates = ch.Kind switch
                {
                    "Club" => _roster.ActiveMemberIds(ch.OwnerId),
                    "Board" => _store.BoardMemberIds(ch.OwnerId),
                    _ => _store.CustomPushCandidates(ch.Id, ch.OwnerId),   // egna kanaler: aktiva kanalmedlemmar som fortfarande är aktiva i klubben
                };
                candidates = candidates.Distinct().ToList();
                var adults = _actors.EligibleAdults(candidates);
                var ids = candidates.Where(adults.Contains).ToList();
                var markers = _store.Markers(ch.Id, ids).ToDictionary(m => m.MemberId);
                var topicOn = _prefs.EnabledFor(ids, NotificationTopics.ClubChat);
                var withSub = _push.GetMemberIdsWithSubscriptions(ids);

                var oldest = ids.Count == 0 ? ch.LastMessageId : ids.Min(i => markers.TryGetValue(i, out var m) ? Math.Max(m.LastReadMessageId, m.LastNotifiedMessageId) : 0);
                var recent = _store.RecentAuthors(ch.Id, Math.Max(oldest, ch.LastMessageId - 150)).Select(r => (r.Id, r.AuthorMemberId)).ToList();
                var decisions = new List<ChatPushDecision>();
                // En egen kanals namn är inte ens för låsskärmen att läsa: "Nytt i en av dina kanaler" (tavla 7).
                var channelLabel = ch.Kind == "Custom" ? null : ch.Name;

                foreach (var id in ids)
                {
                    markers.TryGetValue(id, out var m);
                    var fresh = ChatPushRules.NewFor(id, m?.LastReadMessageId ?? 0, m?.LastNotifiedMessageId ?? 0, recent);
                    var d = ChatPushRules.Decide(m?.Muted ?? false, topicOn.Contains(id), withSub.Contains(id), fresh, m?.LastPushAt, now);
                    decisions.Add(d);
                    if (d != ChatPushDecision.Send) continue;
                    if (sent >= ChatPushRules.MaxPerRound) { decisions[^1] = ChatPushDecision.Throttled; continue; }
                    // Spärren FÖRE utskicket: samma kanal, medlem och senaste meddelande aviseras aldrig två gånger, ens vid en omstart mitt i varvet.
                    if (!_rate.TryClaimOnce($"chat-push:{ch.Id}:{id}:{ch.LastMessageId}", TimeSpan.FromDays(1))) continue;
                    try
                    {
                        var n = await _push.SendToMemberAsync(id, "Klubbchatt", ChatPushRules.Text(channelLabel, fresh),
                            $"/klubbchatt?clubId={ch.OwnerId}#vy=kanal&id={ch.Id}", ChatPushRules.Tag(ch.Id));
                        _store.MarkNotified(ch.Id, id, ch.LastMessageId);
                        if (n > 0) sent++;
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "Chattpush till medlem {MemberId} i kanal {ChannelId} misslyckades.", id, ch.Id); }
                }
                if (ChatPushRules.CanAdvancePushedUpTo(decisions)) _store.SetPushedUpTo(ch.Id, ch.LastMessageId);
            }
            return sent;
        }
    }
}
