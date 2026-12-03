using HpskSite.Services.Hosting;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Klubbchattens gallring (1b-2), nattligt. Raderar på riktigt: det klubben lovat ("meddelanden äldre än 3/6/12 månader tas bort") gäller oavsett om sajtens
    /// brytare <c>Chat:Mode</c> pausats, så tjänsten är INTE beroende av den. Bara på publiceraren (<c>MayRunScheduled</c>) och under ett databaslås
    /// (<c>chat-retention</c>) så att två instanser aldrig gallrar samtidigt. Körs tidigast 20 timmar efter förra färdiga körningen; en körning som stoppades av tidsbudgeten
    /// fortsätter vid nästa kontroll. Saknas chattens tabeller (inte migrerad) hoppas varvet över utan larm. Larmar (Critical) vid fel, hängande eller för gammal körning
    /// och vid en rapport som legat obehandlad över 90 dagar. Ärver <see cref="IsolatedBackgroundService"/> (aldrig <c>BackgroundService</c>).
    /// </summary>
    public class ChatRetentionHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan RunAfter = TimeSpan.FromHours(20);
        private static readonly TimeSpan Budget = TimeSpan.FromMinutes(10);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ChatRetentionHostedService> _logger;

        public ChatRetentionHostedService(IServiceScopeFactory scopeFactory, ILogger<ChatRetentionHostedService> logger)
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
                catch (Exception ex) { _logger.LogError(ex, "Klubbchattens gallring misslyckades."); }
                try { await Task.Delay(CheckEvery, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            if (!_scopeFactory.MayRunScheduled("chat-retention")) return;
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ChatStore>();
            if (store.SchemaProblems().Count > 0) return;   // inte migrerad: ingenting att gallra, och schemavakten har sagt sitt

            var now = DateTime.Now;
            var last = store.LastRun();
            var health = ChatRetentionRules.Health(last == null ? null : new ChatRetentionRunFacts(last.StoppedBy, last.StartedDate, last.FinishedDate), now);
            if (health == ChatRetentionHealth.Stuck)
                _logger.LogCritical("KLUBBCHATTENS GALLRING HÄNGER: körning {RunId} startade {Started} och har inte avslutats. Kontrollera ClubChatRetentionRun.", last!.Id, last.StartedDate);
            if (health == ChatRetentionHealth.Overdue)
                _logger.LogCritical("KLUBBCHATTENS GALLRING HAR INTE KÖRTS på över {Hours} timmar (senast {Finished}). Meddelanden som klubbarna lovat ta bort ligger kvar.",
                    (int)ChatRetentionRules.OverdueAfter.TotalHours, last?.FinishedDate);
            var oldest = store.OldestUnhandledReportAgeDays();
            if (oldest is int days && days >= ChatRetentionRules.UnhandledReportAlarmDays)
                _logger.LogCritical("En chattrapport har legat obehandlad i {Days} dagar. Ett meddelande med en obehandlad rapport hålls kvar tills den hanteras.", days);

            bool due = last == null || last.StoppedBy == "Budget" || last.StoppedBy == "Error"
                       || (last.FinishedDate ?? last.StartedDate) < now - RunAfter;
            if (last?.StoppedBy == "Running" && health != ChatRetentionHealth.Stuck) due = false;   // en annan instans kör just nu
            if (!due) return;

            var dbLock = scope.ServiceProvider.GetRequiredService<DatabaseLock>();
            using var lease = await dbLock.TryAcquireAsync("chat-retention", TimeSpan.Zero, ct);
            if (lease == null) return;

            var images = scope.ServiceProvider.GetRequiredService<ChatImageStorage>();
            var result = await Task.Run(() => store.RunRetention(Budget, images.Deleter), ct);
            if (result.StoppedBy == "Error")
                _logger.LogCritical("KLUBBCHATTENS GALLRING FICK ETT FEL: {Error}. Raderingen avbröts; nästa körning försöker igen.", result.Error);
            else
                _logger.LogInformation("Klubbchattens gallring ({Stopped}): {Channels} kanaler, {Retired} meddelanden gallrade, {Purged} skal raderade, {Reports} rapportrader rensade, {Rounds} omgångar.",
                    result.StoppedBy, result.ChannelsScanned, result.MessagesRetired, result.MessagesPurged, result.ReportsCleared, result.Rounds);
        }
    }
}
