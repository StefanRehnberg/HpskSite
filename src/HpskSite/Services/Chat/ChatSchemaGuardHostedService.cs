using HpskSite.Services.Hosting;
using HpskSite.Services.SiteSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Startkontroll för klubbchatten. Kontrollen är obligatorisk först när chatten är i bruk: <c>Chat:Mode</c> är något annat än off, eller
    /// <c>ClubChatSetting</c> har rader (en klubb har valts för piloten). Då larmar den Critical om en tabell, en kolumn eller ett index som
    /// koden skriver mot saknas — en migrering som inte kördats ger annars bara "något gick fel" för användaren. Med chatten av och ingen
    /// pilotklubb är en saknad tabell ett normalt tillstånd och det sägs bara på Information-nivå.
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
                var settings = scope.ServiceProvider.GetRequiredService<SiteSettingService>();

                var mode = ChatMode.Parse(settings.Get(ChatMode.SettingKey, "off"));
                var missing = store.SchemaProblems();
                bool inUse = mode != ChatSiteMode.Off || store.HasPilotClubs();

                if (missing.Count == 0)
                    _logger.LogInformation("Klubbchatten: tabeller, kolumner och index finns.");
                else if (inUse)
                    _logger.LogCritical(
                        "KLUBBCHATTEN ÄR TRASIG: {Missing} saknas (Chat:Mode = {Mode}). Kanaler, meddelanden och utskick faller. "
                        + "Kör Migrations/create-club-chat-tables.sql.", string.Join(", ", missing), ChatMode.ToText(mode));
                else
                    _logger.LogInformation("Klubbchatten är av och saknar tabeller/kolumner ({Missing}); inget larm.", string.Join(", ", missing));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbchattens startkontroll kunde inte genomföras.");
            }
        }
    }
}
