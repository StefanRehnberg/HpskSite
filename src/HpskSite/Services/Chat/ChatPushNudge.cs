using HpskSite.Services.Hosting;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Väcker pushutskicket direkt när ett chattmeddelande sparats, så att notisen kommer efter sekunder i stället för efter upp till en minut (minutvarvet i
    /// <see cref="ChatSweepHostedService"/> väntar inte längre på något och finns kvar som skyddsnät: en omstart, ett fel eller en annan instans tappar ingen notis).
    /// Flera väckningar i rad slås ihop till en. Signalen bär ingen data — utskicket är fortfarande tillståndsbaserat (LastMessageId mot PushedUpToId och läsmarkörerna).
    /// </summary>
    public sealed class ChatPushNudge
    {
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
        private int _pending;

        /// <summary>Anropas efter att ett meddelande sparats. Gör ingenting tungt: sätter bara en signal.</summary>
        public void Poke()
        {
            if (Interlocked.Exchange(ref _pending, 1) == 0) _signal.Release();
        }

        public async Task WaitAsync(CancellationToken ct)
        {
            await _signal.WaitAsync(ct);
            Interlocked.Exchange(ref _pending, 0);
        }
    }

    /// <summary>
    /// Kör pushutskicket när <see cref="ChatPushNudge"/> väcker det. Mottagare som hamnar i spärren (<see cref="ChatPushRules.MinGap"/>) får sitt samlade push när spärren gått ut:
    /// tjänsten kör om rundan tills ingen väntar (högst <see cref="MaxRounds"/>). Samma lås (<c>chat-push</c>) som minutvarvet, så ett utskick aldrig körs två gånger samtidigt.
    /// Bara på publiceraren. Ärver <see cref="IsolatedBackgroundService"/> (aldrig <c>BackgroundService</c>).
    /// </summary>
    public sealed class ChatPushNudgeHostedService : IsolatedBackgroundService
    {
        public const string LockName = "chat-push";
        private const int MaxRounds = 10;

        private readonly ChatPushNudge _nudge;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ChatPushNudgeHostedService> _logger;

        public ChatPushNudgeHostedService(ChatPushNudge nudge, IServiceScopeFactory scopeFactory, ILogger<ChatPushNudgeHostedService> logger)
        {
            _nudge = nudge; _scopeFactory = scopeFactory; _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await _nudge.WaitAsync(stoppingToken); }
                catch (OperationCanceledException) { return; }

                try { await RunRoundsAsync(stoppingToken); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _logger.LogWarning(ex, "Klubbchattens direkta pushutskick misslyckades (minutvarvet tar det)."); }
            }
        }

        private async Task RunRoundsAsync(CancellationToken ct)
        {
            if (!_scopeFactory.MayRunScheduled("chat-push-nudge")) return;
            for (var round = 0; round < MaxRounds && !ct.IsCancellationRequested; round++)
            {
                bool waiting;
                using (var scope = _scopeFactory.CreateScope())
                {
                    var sp = scope.ServiceProvider;
                    using var lease = await sp.GetRequiredService<DatabaseLock>().TryAcquireAsync(LockName, TimeSpan.FromSeconds(10), ct);
                    if (lease == null) return;   // utskicket pågår redan (minutvarvet); det tar det som väntar
                    var result = await sp.GetRequiredService<ChatPushService>().RunRoundAsync(DateTime.Now, ct);
                    if (result.Sent > 0) _logger.LogInformation("Klubbchatten: {Sent} push skickade direkt.", result.Sent);
                    waiting = result.Waiting;
                }
                if (!waiting) return;
                await Task.Delay(ChatPushRules.MinGap + TimeSpan.FromMilliseconds(500), ct);
            }
        }
    }
}
