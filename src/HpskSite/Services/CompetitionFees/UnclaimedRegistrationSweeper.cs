using HpskSite.Models.CompetitionFees;
using HpskSite.Services.Hosting;
using HpskSite.Services.Registrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HpskSite.Services.CompetitionFees
{
    /// <summary>
    /// Städar anmälningar som aldrig fick sitt betalningsintyg (Stefan 2026-12-17): när en tävling kräver att skytten intygar
    /// betalning ("Jag har betalat") och 30 minuter gått utan intyg tas anmälan bort. Betalningen räknas om (den öppna
    /// avgiftsbegäran makuleras) och platsen blir ledig.
    ///
    /// <para>Prövar om vid varje borttagning (<see cref="RegistrationWithdrawalService.RemoveUnclaimedAsync"/>): en anmälan med
    /// intygad eller mottagen betalning tas ALDRIG bort här, bara dess spärr släpps. Går svepet sönder händer inget värre
    /// än att en obetald anmälan står kvar längre.</para>
    /// </summary>
    public class UnclaimedRegistrationSweeper : IsolatedBackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<UnclaimedRegistrationSweeper> _logger;

        public UnclaimedRegistrationSweeper(IServiceScopeFactory scopeFactory, ILogger<UnclaimedRegistrationSweeper> logger)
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
                try { if (_scopeFactory.MayRunScheduled(nameof(UnclaimedRegistrationSweeper))) await RunOnceAsync(); }
                catch (Exception ex) { _logger.LogError(ex, "Städningen av anmälningar utan betalningsintyg kunde inte köras."); }

                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Ett varv. Publik så att en svit kan köra det direkt. Returnerar antalet borttagna anmälningar.</summary>
        public async Task<int> RunOnceAsync(int minutes = CompetitionPaymentHold.MinutesToClaim)
        {
            using var scope = _scopeFactory.CreateScope();
            var fees = scope.ServiceProvider.GetRequiredService<CompetitionFeeService>();
            var withdrawals = scope.ServiceProvider.GetRequiredService<RegistrationWithdrawalService>();

            List<CompetitionRegistrationPaymentHold> stale;
            try { stale = fees.StalePaymentHolds(minutes); }
            catch (Exception ex)
            {
                // Tabellen saknas före migreringen — då finns inga spärrar att städa. Tyst efter första loggen räcker inte; logga som varning.
                _logger.LogWarning(ex, "Betalningsspärrarna kunde inte läsas — finns dbo.CompetitionRegistrationPaymentHold? (Migrations/add-payment-claim-requirement.sql)");
                return 0;
            }

            var removed = 0;
            foreach (var hold in stale)
            {
                try
                {
                    if (await withdrawals.RemoveUnclaimedAsync(hold.CompetitionId, hold.RegistrationId, onlyMemberId: null)) removed++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Anmälan {RegistrationId} i tävling {CompetitionId} gick inte att städa bort.", hold.RegistrationId, hold.CompetitionId);
                }
            }
            if (removed > 0) _logger.LogInformation("Städade bort {Count} anmälan(ar) utan betalningsintyg.", removed);
            return removed;
        }
    }
}
