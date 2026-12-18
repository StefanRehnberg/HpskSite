using HpskSite.CompetitionTypes.Common;
using HpskSite.CompetitionTypes.Precision.Controllers;
using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.Models;
using HpskSite.Models.StartLists;
using HpskSite.Services.Results;
using HpskSite.Services.StartLists;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services
{
    /// <summary>Vad ett klassbyte på en anmälan skulle flytta. Läses FÖRE bytet så att arrangören får bekräfta.</summary>
    public sealed class ClassChangeImpact
    {
        /// <summary>False = tävlingen är inte en gren i precisionsfamiljen; då flyttas ingenting (fält och springskytte har egna ytor).</summary>
        public bool Supported { get; set; }

        /// <summary>Skyttens resultatrader (en per serie) i den gamla klassen.</summary>
        public int ResultRows { get; set; }

        /// <summary>Skyttens resultatrader som REDAN ligger i den nya klassen — då går bytet inte att göra utan att slå ihop två starter.</summary>
        public int ConflictRows { get; set; }

        /// <summary>Kvalstartlistor där skytten står i den gamla klassen. De skrivs om.</summary>
        public List<string> StartLists { get; } = new();

        /// <summary>Finalstartlistor där skytten står i den gamla klassen. De rörs INTE (finalisterna är redan uttagna ur en rankning).</summary>
        public List<string> FinalsLists { get; } = new();

        /// <summary>Något som flyttas och därför ska bekräftas.</summary>
        public bool AnythingToMove => ResultRows > 0 || StartLists.Count > 0;
    }

    /// <summary>Vad ett klassbyte faktiskt gjorde.</summary>
    public sealed class ClassChangeOutcome
    {
        public int ResultRowsMoved { get; set; }
        public List<string> StartListsUpdated { get; } = new();
        public bool ResultsRecalculated { get; set; }

        /// <summary>Saker som INTE gick, eller som arrangören måste titta på. Visas för arrangören — aldrig tyst.</summary>
        public List<string> Warnings { get; } = new();

        public bool AnythingChanged => ResultRowsMoved > 0 || StartListsUpdated.Count > 0;
    }

    /// <summary>
    /// Flyttar en skyttes resultat och startplatser när klassen byts på HANS ANMÄLAN (Redigera anmälan).
    ///
    /// <para><b>Varför.</b> Resultatrader är nyckelade på (tävling, medlem, KLASS, serie), och startlistan bär klassen som en kopierad
    /// sträng. Att byta klass på anmälan ensam lämnar därför poängen kvar under den gamla klassen: den syns inte i resultatinmatningen
    /// (som filtrerar på skyttens nuvarande klass) men ligger kvar i resultat- och serielistan — skytten fastnar i fel klass
    /// (Hallandsserien, december 2026, L vet Y → L vet Ä; rättades för hand i SQL). Samma luckor som
    /// <c>class-change-result-row-orphaning</c> beskriver för de två andra klassbytesytorna; resultatinmatningens
    /// <c>ChangeShooterClass</c> är referensen och den här tjänsten gör motsvarande.</para>
    ///
    /// <para><b>Bara byten.</b> Vad som är ett byte avgörs av <see cref="ClassRenamePairing"/>; en klass som bara tas bort flyttar ingenting.</para>
    ///
    /// <para><b>Bara precisionsfamiljen</b> (<see cref="OutOfCompetitionLock.IsPrecisionFamily"/>). Fält och springskytte har egen radform
    /// och egna startlistor och rörs inte.</para>
    ///
    /// <para><b>Direktplacering</b> skriver inte om startlistan här: den listan byggs ur anmälningarna och byggs om av anroparen.</para>
    /// </summary>
    public class RegistrationClassChangeService
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly IStartListStore _startLists;
        private readonly StartListHtmlRenderer _renderer;
        private readonly SeriesCalculationService _seriesCalculation;
        private readonly PrecisionResultArtifactRefresher _artifactRefresher;
        private readonly ILogger<RegistrationClassChangeService> _logger;

        public RegistrationClassChangeService(
            IUmbracoDatabaseFactory databaseFactory,
            IStartListStore startLists,
            StartListHtmlRenderer renderer,
            SeriesCalculationService seriesCalculation,
            PrecisionResultArtifactRefresher artifactRefresher,
            ILogger<RegistrationClassChangeService> logger)
        {
            _databaseFactory = databaseFactory;
            _startLists = startLists;
            _renderer = renderer;
            _seriesCalculation = seriesCalculation;
            _artifactRefresher = artifactRefresher;
            _logger = logger;
        }

        /// <summary>Vad ett byte <paramref name="from"/> → <paramref name="to"/> skulle flytta. Ändrar ingenting.</summary>
        public ClassChangeImpact Preview(HpskSite.Models.Competitions.CompetitionInfo competition, int memberId, string from, string to)
        {
            var impact = new ClassChangeImpact { Supported = OutOfCompetitionLock.IsPrecisionFamily(competition.TypeId) };
            if (!impact.Supported || memberId <= 0) return impact;

            var fromKey = ShootingClasses.NormalizeKey(from);
            var toKey = ShootingClasses.NormalizeKey(to);

            foreach (var row in ResultRowCounts(competition, memberId))
            {
                var key = ShootingClasses.NormalizeKey(row.ShootingClass);
                if (key == fromKey) impact.ResultRows += row.Cnt;
                else if (key == toKey) impact.ConflictRows += row.Cnt;
            }

            if (DirektplaceringConfig.Parse(competition.DirektplaceringConfig) == null)
            {
                foreach (var list in _startLists.List(competition.Id, StartListKind.Qualifying))
                    if (StartListShooterClassPatch.Count(list.ConfigurationData, memberId, from) > 0)
                        impact.StartLists.Add(ListName(list));
            }

            foreach (var list in _startLists.List(competition.Id, StartListKind.Finals))
                if (StartListShooterClassPatch.Count(list.ConfigurationData, memberId, from) > 0)
                    impact.FinalsLists.Add(ListName(list));

            return impact;
        }

        /// <summary>
        /// Flyttar resultatraderna och skriver om kvalstartlistorna, räknar om resultatlistan och tömmer seriens cache. Anropas EFTER att
        /// anmälan sparats. Varje steg är best-effort och misslyckas aldrig tyst: det som inte gick hamnar i <see cref="ClassChangeOutcome.Warnings"/>.
        /// </summary>
        public async Task<ClassChangeOutcome> ApplyAsync(
            HpskSite.Models.Competitions.CompetitionInfo competition, int memberId, string from, string to)
        {
            var outcome = new ClassChangeOutcome();
            if (!OutOfCompetitionLock.IsPrecisionFamily(competition.TypeId) || memberId <= 0) return outcome;

            // 1. Resultatrader.
            try { outcome.ResultRowsMoved = MoveResultRows(competition, memberId, from, to); }
            catch (Exception ex)
            {
                // Troligen en unik nyckel: skytten har redan rader i den nya klassen. Bytet av anmälan är redan sparat.
                _logger.LogWarning(ex, "Resultatraderna kunde inte flyttas {From} -> {To} (tävling {CompetitionId}, medlem {MemberId})",
                    from, to, competition.Id, memberId);
                outcome.Warnings.Add("Resultaten kunde inte flyttas automatiskt — kontrollera resultatinmatningen.");
            }

            // 2. Kvalstartlistorna (direktplacering byggs om av anroparen).
            if (DirektplaceringConfig.Parse(competition.DirektplaceringConfig) == null)
            {
                foreach (var list in _startLists.List(competition.Id, StartListKind.Qualifying))
                {
                    try
                    {
                        if (await PatchStartListAsync(list, competition.Name ?? "", memberId, from, to))
                            outcome.StartListsUpdated.Add(ListName(list));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Startlistan {ListId} kunde inte skrivas om vid klassbyte (tävling {CompetitionId}, medlem {MemberId})",
                            list.Id, competition.Id, memberId);
                        outcome.Warnings.Add($"Startlistan \"{ListName(list)}\" kunde inte uppdateras — kontrollera den.");
                    }
                }
            }

            foreach (var list in _startLists.List(competition.Id, StartListKind.Finals))
                if (StartListShooterClassPatch.Count(list.ConfigurationData, memberId, from) > 0)
                    outcome.Warnings.Add($"Finalstartlistan \"{ListName(list)}\" ändrades inte — skytten står kvar där i den gamla klassen.");

            // 3. Resultatlistan och serien. Räknas om när något ändrats: artefakten läser både resultatrader och startlistans klass.
            if (outcome.AnythingChanged)
            {
                outcome.ResultsRecalculated = await _artifactRefresher.RefreshAsync(competition.Id, "klassbyte (Redigera anmälan)");
                if (!outcome.ResultsRecalculated && outcome.ResultRowsMoved > 0)
                    outcome.Warnings.Add("Resultatlistan kunde inte räknas om automatiskt — tryck Uppdatera på resultatlistan.");
                try { _seriesCalculation.InvalidateCacheForCompetition(competition.Id); }
                catch (Exception ex) { _logger.LogWarning(ex, "Seriens cache kunde inte tömmas efter klassbyte (tävling {CompetitionId})", competition.Id); }
            }

            return outcome;
        }

        private sealed class ClassRowCount
        {
            public string ShootingClass { get; set; } = "";
            public int Cnt { get; set; }
        }

        private static string ResultTable(HpskSite.Models.Competitions.CompetitionInfo competition) =>
            CompetitionResultTables.ForSharedResultEndpoint(competition.TypeId ?? "Precision");

        private List<ClassRowCount> ResultRowCounts(HpskSite.Models.Competitions.CompetitionInfo competition, int memberId)
        {
            using var db = _databaseFactory.CreateDatabase();
            return db.Fetch<ClassRowCount>(
                $"SELECT ShootingClass, COUNT(*) AS Cnt FROM [{ResultTable(competition)}] WHERE CompetitionId = @0 AND MemberId = @1 GROUP BY ShootingClass",
                competition.Id, memberId);
        }

        /// <summary>
        /// En UPDATE per lagrad stavning av den gamla klassen (id eller namn), så att raderna behåller sin form. En skytt med rader i båda
        /// formerna är möjlig i prod och grupperas ändå ihop av <see cref="ShootingClasses.NormalizeKey"/>.
        /// </summary>
        private int MoveResultRows(HpskSite.Models.Competitions.CompetitionInfo competition, int memberId, string from, string to)
        {
            var fromKey = ShootingClasses.NormalizeKey(from);
            var table = ResultTable(competition);
            var moved = 0;
            foreach (var stored in ResultRowCounts(competition, memberId)
                         .Where(r => ShootingClasses.NormalizeKey(r.ShootingClass) == fromKey)
                         .Select(r => r.ShootingClass)
                         .ToList())
            {
                using var db = _databaseFactory.CreateDatabase();
                moved += db.Execute(
                    $"UPDATE [{table}] SET ShootingClass = @0, LastModified = @1 WHERE CompetitionId = @2 AND MemberId = @3 AND ShootingClass = @4",
                    ClassRenamePairing.SameForm(stored, to), DateTime.Now, competition.Id, memberId, stored);
            }

            if (moved > 0)
                _logger.LogInformation("Klassbyte via Redigera anmälan: {Rows} resultatrader {From} -> {To} (tävling {CompetitionId}, medlem {MemberId})",
                    moved, from, to, competition.Id, memberId);
            return moved;
        }

        /// <summary>Skriver om listans JSON och uppdaterar den cachade HTML:en. Publicerar bara en lista som redan var publicerad.</summary>
        private async Task<bool> PatchStartListAsync(StartListRecord list, string competitionName, int memberId, string from, string to)
        {
            var newConfig = StartListShooterClassPatch.Rewrite(list.ConfigurationData, memberId, from, to, out _);
            if (newConfig == null) return false;

            // Konfigurationen är auktoriteten; en misslyckad omritning är en gammal cache, inte en förlorad ändring.
            string? html = null;
            try
            {
                var config = JsonConvert.DeserializeObject<StartListConfiguration>(newConfig);
                if (config != null) html = await _renderer.GenerateStartListHtml(config, competitionName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunde inte rita om den cachade startlistan {ListId} efter klassbyte", list.Id);
            }

            var saved = _startLists.Update(list.Id, r =>
            {
                r.ConfigurationData = newConfig;
                if (html != null) r.StartListContent = html;
            }, StartListPublish.IfPublished);
            return saved != null;
        }

        private static string ListName(StartListRecord list) =>
            string.IsNullOrWhiteSpace(list.Name) ? $"Startlista {list.Id}" : list.Name;
    }
}
