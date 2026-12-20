using HpskSite.CompetitionTypes.Common;
using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.CompetitionTypes.Precision.Services;
using HpskSite.Services.Competitions;
using HpskSite.Services.Kretsgranskning;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Umbraco.Cms.Infrastructure.Persistence;
using FinalResults = HpskSite.CompetitionTypes.Precision.Models.PrecisionFinalResults;

namespace HpskSite.Services.Results
{
    /// <summary>
    /// Räknar om och SPARAR resultatartefakten (<c>resultData</c>) för en tävling i precisionsfamiljen.
    ///
    /// ⚠️ EN skrivväg för artefakten (<c>result-artifact-single-write-path</c>). Metoden bodde som en privat metod i
    /// <c>CompetitionResultsController</c> och flyttades hit (2026-12-18) så att Redigera anmälan kan räkna om listan efter ett
    /// klassbyte utan en andra, handskriven kopia. Controllern delegerar hit — det finns fortfarande bara EN räkning.
    ///
    /// ⚠️ Den sparade sammanslagningen (<c>mergeConfig</c>) MÅSTE med, annars räknas artefakten om utan arrangörens klassammanslagning.
    /// ⚠️ Tom resultatmängd är ett giltigt läge — efter att den sista raden tagits bort SKA listan bli tom.
    /// ⚠️ Vilka som står utanför mästerskapet FRYSES före räkningen på en officiell lista (<see cref="FreezeOutOfCompetitionDecisions"/>).
    ///
    /// Publicerar bara om listan fanns; <c>isOfficial</c> bevaras.
    /// </summary>
    public class PrecisionResultArtifactRefresher
    {
        private readonly ICompetitionStore _competitions;
        private readonly ICompetitionResultStore _results;
        private readonly PrecisionResultsBuilder _precisionResults;
        private readonly OutOfCompetitionFlags _outOfCompetition;
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly ResultReviewHooks _reviewHooks;
        private readonly ILogger<PrecisionResultArtifactRefresher> _logger;

        public PrecisionResultArtifactRefresher(
            ICompetitionStore competitions,
            ICompetitionResultStore results,
            PrecisionResultsBuilder precisionResults,
            OutOfCompetitionFlags outOfCompetition,
            IUmbracoDatabaseFactory databaseFactory,
            ResultReviewHooks reviewHooks,
            ILogger<PrecisionResultArtifactRefresher> logger)
        {
            _competitions = competitions;
            _results = results;
            _precisionResults = precisionResults;
            _outOfCompetition = outOfCompetition;
            _databaseFactory = databaseFactory;
            _reviewHooks = reviewHooks;
            _logger = logger;
        }

        /// <summary>
        /// FRYSNING av vilka som står utanför mästerskapet (Stefan 2026-11-06, samma regel som fältets <c>FaltskytteResultArtifactService</c>): en
        /// OFFICIELL lista har beslut för varje klassrad, så att en omräkning aldrig tyst ändrar vem som tävlar om mästerskapet — inte heller för
        /// en sen anmälan, vars förslag stämplas här. Anropas av varje skrivväg för en officiell precisionslista, FÖRE räkningen. Gör ingenting
        /// när beteendet inte gäller tävlingen (<see cref="ChampionshipRule.OutOfCompetitionApplies"/>), så precisionsfamiljen påverkas inte
        /// förrän den släpps in.
        /// </summary>
        public void FreezeOutOfCompetitionDecisions(HpskSite.Models.Competitions.CompetitionInfo competition, string reason)
        {
            var rule = ChampionshipRule.For(competition);
            if (!rule.OutOfCompetitionApplies) return;
            var (frozenOut, frozenIn) = _outOfCompetition.FreezeDecisions(competition, rule);
            if (frozenOut > 0 || frozenIn > 0)
                _logger.LogWarning("Officiell lista, tävling {CompetitionId} ({Reason}): {Out} förslag 'utanför' och {In} 'tävlar' stämplades som beslut",
                    competition.Id, reason, frozenOut, frozenIn);
        }

        /// <summary>
        /// Räknar om artefakten. Best-effort: en misslyckad omräkning får inte rapportera en lyckad skrivning som misslyckad —
        /// anroparen berättar i stället att listan behöver uppdateras för hand (returnerar false).
        /// </summary>
        public async Task<bool> RefreshAsync(int competitionId, string reason)
        {
            try
            {
                var competition = _competitions.GetSaved(competitionId);
                if (competition == null) return false;

                var resultPage = _results.Get(competition.Id);
                if (resultPage == null) return false;

                if (resultPage.IsOfficial) FreezeOutOfCompetitionDecisions(competition, reason);

                // ⚠️ Den sparade sammanslagningen MÅSTE med. Utan den räknas artefakten om
                // utan arrangörens klassammanslagning — samma tysta förlust som
                // `Merges = null` gav i CreateResultsList innan KeepExistingMerges fanns.
                List<ClassMergeAction>? storedMerges = null;
                var mergeConfigJson = resultPage.MergeConfig;
                if (!string.IsNullOrEmpty(mergeConfigJson))
                {
                    try { storedMerges = JsonConvert.DeserializeObject<List<ClassMergeAction>>(mergeConfigJson); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Kunde inte läsa mergeConfig vid omräkning ({Reason})", reason); }
                }

                // Tom resultatmängd är ett giltigt läge — efter att den sista raden tagits
                // bort SKA listan bli tom. Att hoppa över omräkningen då lämnar en artefakt
                // som beskriver resultat som inte finns.
                var results = await GetCompetitionResultsAsync(competitionId);
                var finalResults = await CalculateFinalResults(results, competitionId, storedMerges);

                var refreshedJson = JsonConvert.SerializeObject(finalResults);
                _results.Update(competition.Id, r =>
                {
                    r.ResultData = refreshedJson;
                    r.LastUpdated = DateTime.Now;
                });

                _logger.LogInformation("Resultatartefakten omräknad för tävling {CompetitionId} ({Reason})",
                    competitionId, reason);
                await _reviewHooks.AfterResultDataWrittenAsync(competitionId, refreshedJson);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunde inte räkna om resultatartefakten för tävling {CompetitionId} ({Reason})",
                    competitionId, reason);
                return false;
            }
        }

        /// <summary>Tävlingens resultatrader ur rätt tabell (precisionsfamiljens läsare) — samma fråga som resultatsidan ställer.</summary>
        private async Task<List<PrecisionResultEntry>> GetCompetitionResultsAsync(int competitionId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var compTypeId = _competitions.GetSaved(competitionId)?.CompetitionType ?? "Precision";
            var rows = await PrecisionFamilyResultReader.FetchAsync(db, compTypeId,
                "WHERE CompetitionId = @0 ORDER BY TeamNumber, Position, SeriesNumber", competitionId);
            // Deploy 0 (K3): på en Hemortens-värd får det publika resultData bara bära godkända kort.
            return HpskSite.Services.Competitions.NationalCardResultGate.OnlyApprovedIfNationalHost(db, competitionId, rows);
        }

        private Task<FinalResults> CalculateFinalResults(List<PrecisionResultEntry> results, int competitionId, List<ClassMergeAction>? merges = null)
            => _precisionResults.BuildAsync(results, competitionId, merges);
    }
}
