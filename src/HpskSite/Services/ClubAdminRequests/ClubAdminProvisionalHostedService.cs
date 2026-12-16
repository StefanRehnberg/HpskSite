using HpskSite.Services.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Det dagliga svepet över tillfälliga klubbadmin: påminner tio dagar före fristen, tar bort en obekräftad roll som löpt ut
    /// (om klubben har en annan bestående admin) och avslutar rader vars person inte längre är admin.
    ///
    /// <para>⚠️ Frågar <c>MayRunScheduled</c> i början av varje varv (skalplanen D4): med två instanser hade båda sopat.
    /// Spärrarna i databasen (villkorade UPDATE före utskick) skyddar också, men varvet ska inte ens köras.</para>
    /// </summary>
    public class ClubAdminProvisionalHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(8);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ClubAdminProvisionalHostedService> _logger;

        public ClubAdminProvisionalHostedService(IServiceScopeFactory scopeFactory, ILogger<ClubAdminProvisionalHostedService> logger)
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
                if (_scopeFactory.MayRunScheduled(nameof(ClubAdminProvisionalHostedService)))
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var problem = scope.ServiceProvider.GetRequiredService<ClubAdminRequestService>().SchemaProblem();
                        if (problem != null)
                            _logger.LogCritical("DEN TILLFÄLLIGA KLUBBADMIN-ROLLEN SOPAS INTE: {Missing} saknas. Kör Migrations/create-club-admin-provisional-table.sql.", problem);
                        else
                        {
                            var r = await scope.ServiceProvider.GetRequiredService<ClubAdminProvisionalService>().SweepAsync(DateTime.Now);
                            if (r.Reminded + r.Removed + r.Cancelled + r.KeptNoOtherAdmin > 0)
                                _logger.LogInformation("Tillfälliga klubbadmin: {Checked} öppna, {Reminded} påminda, {Removed} borttagna, {Cancelled} avslutade, {Kept} kvar (klubben saknar annan admin).",
                                    r.Checked, r.Reminded, r.Removed, r.Cancelled, r.KeptNoOtherAdmin);
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { _logger.LogError(ex, "Svepet över tillfälliga klubbadmin misslyckades."); }
                }
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
