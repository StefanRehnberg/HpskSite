using HpskSite.Services.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Startkontroll för förfrågningar om klubbadmin. Saknas tabellen faller "Be om adminrättigheter" för alla medlemmar —
    /// och ingen admin får veta det. Critical, eftersom prod loggar Warning och uppåt. Kunde kontrollen inte genomföras sägs det
    /// i stället för att påstå att tabellen saknas (en kontroll får aldrig översätta "kunde inte fråga" till ett svar).
    /// </summary>
    public class ClubAdminRequestSchemaGuardHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(95);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ClubAdminRequestSchemaGuardHostedService> _logger;

        public ClubAdminRequestSchemaGuardHostedService(IServiceScopeFactory scopeFactory, ILogger<ClubAdminRequestSchemaGuardHostedService> logger)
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
                var problem = scope.ServiceProvider.GetRequiredService<ClubAdminRequestService>().SchemaProblem();
                if (problem == null)
                    _logger.LogInformation("Förfrågan om klubbadmin: tabellen finns.");
                else
                    _logger.LogCritical(
                        "FÖRFRÅGAN OM KLUBBADMIN ÄR TRASIG: {Missing} saknas. Medlemmar kan inte be om adminrättigheter och ingen admin ser några förfrågningar, "
                        + "och en klubbs första admin kan inte göras tillfällig. "
                        + "Kör Migrations/create-club-admin-request-table.sql och Migrations/create-club-admin-provisional-table.sql.", problem);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Startkontrollen för förfrågan om klubbadmin kunde inte genomföras.");
            }
        }
    }
}
