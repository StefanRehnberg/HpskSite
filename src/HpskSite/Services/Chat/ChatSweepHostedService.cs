using HpskSite.Services.Hosting;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Klubbchattens bakgrundsvarv (1a), en gång i minuten: (0) medlemmar som lämnat klubben lämnar sina egna kanaler (1b-1), (1) pushutskick (<see cref="ChatPushService"/>), (2) rapporter vars sju dagar gått ut
    /// går vidare till sajtadmin (<see cref="ChatStore.EscalateDue"/> + mejl). Bara på publiceraren (<c>MayRunScheduled</c>) och under ett databaslås
    /// (<c>chat-sweep</c>) så att två instanser aldrig aviserar samma sak. Av när sajtens brytare är av — datan bevaras. Ärver
    /// <see cref="IsolatedBackgroundService"/> (aldrig <c>BackgroundService</c>).
    /// </summary>
    public class ChatSweepHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ChatSweepHostedService> _logger;
        private DateTime _lastEscalationCheck = DateTime.MinValue;
        private DateTime _lastAudienceSync = DateTime.MinValue;

        public ChatSweepHostedService(IServiceScopeFactory scopeFactory, ILogger<ChatSweepHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try { await RunAsync(stoppingToken); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _logger.LogError(ex, "Klubbchattens bakgrundsvarv misslyckades."); }
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            if (!_scopeFactory.MayRunScheduled("chat-sweep")) return;
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var dbLock = sp.GetRequiredService<DatabaseLock>();
            using var lease = await dbLock.TryAcquireAsync("chat-sweep", TimeSpan.Zero, ct);
            if (lease == null) return;   // en annan instans kör varvet

            var now = DateTime.Now;
            // Den som lämnat klubben lämnar också alla egna kanaler (återinträde kräver en ny inbjudan). Varje minut räcker: åtkomsten stängs ändå direkt
            // av ChatAccess (aktivt klubbmedlemskap) och av att antal och listor bara räknar aktiva klubbmedlemmar.
            var left = sp.GetRequiredService<ChatStore>().RemoveFormerMembers();
            if (left > 0) _logger.LogInformation("Klubbchatten: {Left} medlemsrader avslutade (lämnat klubben).", left);
            // Kretsens egna kanaler: den som inte längre är aktiv i någon av kretsens klubbar lämnar dem. Kretsens klubbar kommer ur trädet, så prövningen sker här och inte i SQL.
            try
            {
                var chatStoreR = sp.GetRequiredService<ChatStore>();
                var rows = chatStoreR.RegionCustomMemberRows();
                if (rows.Count > 0)
                {
                    var roster = sp.GetRequiredService<ClubRosterService>();
                    var regions = sp.GetRequiredService<IChatRegionDirectory>();
                    var activeByRegion = new Dictionary<int, HashSet<int>>();
                    var gone = new List<(int, int)>();
                    foreach (var r in rows)
                    {
                        if (!activeByRegion.TryGetValue(r.RegionId, out var active))
                            activeByRegion[r.RegionId] = active = roster.ActiveInClubs(regions.ClubsIn(r.RegionId)).Select(e => e.MemberId).ToHashSet();
                        if (!active.Contains(r.MemberId)) gone.Add((r.ChannelId, r.MemberId));
                    }
                    if (gone.Count > 0)
                    {
                        var removed = chatStoreR.RemoveFormerRegionMembers(gone);
                        if (removed > 0) _logger.LogInformation("Kretschatten: {Left} medlemsrader avslutade (lämnat kretsen).", removed);
                    }
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Kretschattens städning av tidigare medlemmar misslyckades."); }
            // Urval som följer med (Hela klubben, träningsgrupper): nya i urvalet läggs till kanalen. Bara tillägg. Var femte minut räcker.
            if (now - _lastAudienceSync >= TimeSpan.FromMinutes(5))
            {
                _lastAudienceSync = now;
                var synced = sp.GetRequiredService<ChatAudiences>().SyncFollowed();
                if (synced.Count > 0) _logger.LogInformation("Klubbchatten: {Count} kanaler fick nya medlemmar ur sina urval.", synced.Count);
            }
            // Obesvarade överlämningar vars frist (14 dagar) gått ut förfaller; den som lämnade över får veta (hen är fortfarande ansvarig).
            var chatStore = sp.GetRequiredService<ChatStore>();
            var expiredDelegations = chatStore.ExpireDueDelegations();
            if (expiredDelegations.Count > 0)
            {
                var members = sp.GetRequiredService<Umbraco.Cms.Core.Services.IMemberService>();
                var chatAlerts = sp.GetRequiredService<ChatAlerts>();
                var work = sp.GetRequiredService<BoardWorkService>();
                var publicBase = sp.GetRequiredService<PublicUrls>().Base(null);
                foreach (var d in expiredDelegations)
                {
                    try
                    {
                        var ch = chatStore.GetChannel(d.ChannelId);
                        var from = d.FromMemberId.HasValue ? members.GetById(d.FromMemberId.Value) : null;
                        var to = members.GetById(d.ToMemberId);
                        if (ch == null || from == null) continue;
                        var clubName = work.OwnerContact(HpskSite.Models.DocumentOwnerType.Club, ch.OwnerId).Name;
                        await chatAlerts.DelegationEndedAsync(ch.OwnerId, clubName, d.Id, from.Name ?? "", from.Email ?? "", to?.Name ?? "Mottagaren", ch.Name, declined: false,
                            publicBase + "/klubbchatt?clubId=" + ch.OwnerId + "#vy=om&id=" + ch.Id);
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "Mejl om förfallen chattöverlämning {DelegationId} misslyckades.", d.Id); }
                }
            }
            // Samma lås som det direkta utskicket (ChatPushNudgeHostedService): ett utskick körs aldrig två gånger samtidigt. Upptaget = det direkta utskicket gör jobbet.
            using (var pushLease = await dbLock.TryAcquireAsync(ChatPushNudgeHostedService.LockName, TimeSpan.FromSeconds(5), ct))
            {
                if (pushLease != null)
                {
                    var sent = await sp.GetRequiredService<ChatPushService>().RunOnceAsync(now, ct);
                    if (sent > 0) _logger.LogInformation("Klubbchatten: {Sent} push skickade.", sent);
                }
            }

            // Eskaleringen räcker en gång i kvarten (fristen räknas i dagar).
            if (now - _lastEscalationCheck >= TimeSpan.FromMinutes(15))
            {
                _lastEscalationCheck = now;
                var store = sp.GetRequiredService<ChatStore>();
                var alerts = sp.GetRequiredService<ChatAlerts>();
                var work = sp.GetRequiredService<BoardWorkService>();
                var baseUrl = sp.GetRequiredService<PublicUrls>().Base(null);   // aldrig ur ett Host-huvud (säkerhetsplanen H7)
                foreach (var r in store.EscalateDue(now))
                {
                    var ch = store.GetChannel(r.ChannelId);
                    if (ch == null) continue;
                    var isRegion = ch.OwnerType == "Region";
                    var name = work.OwnerContact(isRegion ? HpskSite.Models.DocumentOwnerType.Region : HpskSite.Models.DocumentOwnerType.Club, ch.OwnerId).Name;
                    try { await alerts.EscalatedAsync(ch.OwnerId, name, r.Id, isRegion ? baseUrl + "/klubbchatt#vy=kretsrapporter" : baseUrl + "/klubbchatt?clubId=" + ch.OwnerId); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Mejl om eskalerad chattrapport {ReportId} misslyckades.", r.Id); }
                }
            }
        }
    }
}
