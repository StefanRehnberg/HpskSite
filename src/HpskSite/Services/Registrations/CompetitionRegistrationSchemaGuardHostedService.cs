using HpskSite.Services.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Services.Registrations
{
    /// <summary>
    /// Startkontroll för anmälningstabellerna (sajtstrukturen fas 1b): larmar Critical om
    /// <c>create-competition-registration-tables.sql</c> inte är körd.
    ///
    /// <para><b>⚠️ Varför den behövs redan innan växeln slås om:</b> skriptet byter primärnyckel på
    /// <c>CompetitionFeeChoice</c>, och koden skriver nu på (tävling, anmälan). Och står växeln på
    /// <c>table</c> utan tabellerna faller varje anmälan.</para>
    ///
    /// <para>Stoppar inte starten — samma avvägning som de andra startkontrollerna.</para>
    /// </summary>
    public class CompetitionRegistrationSchemaGuardHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<CompetitionRegistrationSchemaGuardHostedService> _logger;

        public CompetitionRegistrationSchemaGuardHostedService(
            IServiceScopeFactory scopeFactory, ILogger<CompetitionRegistrationSchemaGuardHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        /// <summary>Det som saknas. Tom lista = schemat finns.</summary>
        public static List<string> MissingSchema(IScopeProvider scopeProvider)
        {
            using var scope = scopeProvider.CreateScope(autoComplete: true);
            var db = scope.Database;
            var missing = new List<string>();
            foreach (var t in new[] { "CompetitionRegistration", "CompetitionRegistrationClass", "CompetitionRegistrationLegacyId", "SiteSetting" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(@0, 'U') IS NULL THEN 0 ELSE 1 END", "dbo." + t) == 0)
                    missing.Add(t);
            if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.CompetitionTeam', 'LegacyRegistrationDocId') IS NULL THEN 0 ELSE 1 END") == 0)
                missing.Add("CompetitionTeam.LegacyRegistrationDocId");
            if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.CompetitionRegistrationClass', 'JoinMemberId') IS NULL THEN 0 ELSE 1 END") == 0)
                missing.Add("CompetitionRegistrationClass.JoinMemberId (add-registration-class-join-member.sql)");
            // Utanför mästerskapet / patrullmax (add-out-of-competition-and-patrol-max.sql): tabellerna och tävlingens kolumner.
            // En kolumn som saknas fäller Create/kopiering av en tävling och varje ändring av det nya fältet — så larma före det.
            foreach (var t in new[] { "CompetitionRegistrationClassDecision", "ChampionshipDecisionLog" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(@0, 'U') IS NULL THEN 0 ELSE 1 END", "dbo." + t) == 0)
                    missing.Add(t + " (add-out-of-competition-and-patrol-max.sql)");
            foreach (var c in new[] { "MaxPatrolSize", "ChampionshipWeaponGroups", "ChampionshipParticipants", "HideOutOfCompetitionInPlace", "FaltskyttePublishedGroups" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.Competition', @0) IS NULL THEN 0 ELSE 1 END", c) == 0)
                    missing.Add("Competition." + c + " (add-out-of-competition-and-patrol-max.sql)");
            // Medaljer och priser enligt klubbens egna regler (add-competition-medal-rules.sql): Create/kopiering skriver ALLA fält och faller på en saknad kolumn.
            foreach (var c in new[] { "MedalGroupingMode", "MedalPlaces", "MedalTieRule" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.Competition', @0) IS NULL THEN 0 ELSE 1 END", c) == 0)
                    missing.Add("Competition." + c + " (add-competition-medal-rules.sql)");
            // Vad anmälan frågar efter om skytten (add-competition-registration-identity.sql): Create/kopiering skriver ALLA fält.
            foreach (var c in new[] { "ShooterIdPolicy", "PersonNumberPolicy" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.Competition', @0) IS NULL THEN 0 ELSE 1 END", c) == 0)
                    missing.Add("Competition." + c + " (add-competition-registration-identity.sql)");
            // Tävlingens banor på skjutbanan (add-competition-range-sections.sql): Create/kopiering skriver ALLA fält.
            if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.Competition', 'RangeSectionIds') IS NULL THEN 0 ELSE 1 END") == 0)
                missing.Add("Competition.RangeSectionIds (add-competition-range-sections.sql)");
            // Tiden tävlingen upptar banan (add-competition-range-times.sql): Create/kopiering skriver ALLA fält.
            foreach (var c in new[] { "RangeStartTime", "RangeEndTime" })
                if (db.ExecuteScalar<int>("SELECT CASE WHEN COL_LENGTH('dbo.Competition', @0) IS NULL THEN 0 ELSE 1 END", c) == 0)
                    missing.Add("Competition." + c + " (add-competition-range-times.sql)");
            if (db.ExecuteScalar<int>(@"SELECT COUNT(*) FROM sys.index_columns ic
                    JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                    WHERE i.object_id = OBJECT_ID('dbo.CompetitionFeeChoice') AND i.is_primary_key = 1") != 2)
                missing.Add("CompetitionFeeChoice (primärnyckeln tävling + anmälan)");
            return missing;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var missing = MissingSchema(scope.ServiceProvider.GetRequiredService<IScopeProvider>());
                if (missing.Count == 0)
                {
                    _logger.LogInformation("Anmälningslagringen: tabellerna finns.");
                    return;
                }
                _logger.LogCritical(
                    "TÄVLINGS- OCH ANMÄLNINGSSCHEMAT SAKNAS: {Missing}. Kör skriptet som står efter varje namn i Migrations/ "
                    + "(guardade, säkra att köra om; create-competition-registration-tables.sql för anmälningstabellerna). "
                    + "Står Registrations:Store på 'table' faller varje anmälan, och en saknad tävlingskolumn fäller skapa/kopiera tävling.",
                    string.Join(", ", missing));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Anmälningstabellernas startkontroll kunde inte genomföras.");
            }
        }
    }
}
