using HpskSite.Services.Hosting;
using HpskSite.Services.SiteSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Startkontroll för klubbchatten. Chatten är öppen för alla klubbar, så kontrollen larmar alltid Critical om en tabell, en kolumn eller ett index
    /// som koden skriver mot saknas — en migrering som inte kördats ger annars bara "något gick fel" för användaren.
    ///
    /// <para>Kunde kontrollen inte genomföras sägs det, i stället för att påstå att något saknas (en kontroll får aldrig översätta
    /// "kunde inte fråga" till ett svar). Förebild: <c>CompetitionCallSchemaGuardHostedService</c>.</para>
    /// </summary>
    public class ChatSchemaGuardHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(85);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ChatSchemaGuardHostedService> _logger;

        public ChatSchemaGuardHostedService(IServiceScopeFactory scopeFactory, ILogger<ChatSchemaGuardHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<ChatStore>();

                var missing = store.SchemaProblems();

                if (missing.Count == 0)
                    _logger.LogInformation("Klubbchatten: tabeller, kolumner och index finns.");
                else
                    _logger.LogCritical(
                        "KLUBBCHATTEN ÄR TRASIG: {Missing} saknas. Kanaler, meddelanden och utskick faller. "
                        + "Kör Migrations/create-club-chat-tables.sql.", string.Join(", ", missing));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbchattens startkontroll kunde inte genomföras.");
            }
        }
    }
}
