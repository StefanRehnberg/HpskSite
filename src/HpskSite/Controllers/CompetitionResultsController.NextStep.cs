using HpskSite.CompetitionTypes.Common;
using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.Models;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Umbraco.Cms.Core.Models;
using Umbraco.Extensions;
using PrecisionResultEntry = HpskSite.CompetitionTypes.Precision.Models.PrecisionResultEntry;

namespace HpskSite.Controllers
{
    /// <summary>
    /// "Nästa steg"-kortet överst på tävlingssidan (precisionsfamiljen). Endpointen samlar ihop
    /// talen; <see cref="CompetitionNextStep"/> avgör fasen.
    ///
    /// ⚠️ Läser bara det som redan lagras — anmälningar, startlistornas publiceringsflaggor,
    /// inmatade serier, finalstartlistorna per vapengrupp, DNS/DNF och resultatlistans
    /// <c>isOfficial</c>. Ingen ny tabell, och ingen yta skriver något här.
    ///
    /// ⚠️ Ett fel får ALDRIG bli ett tomt svar (lärdomen från KM 3468, där finalkortet visade
    /// "inga resultat" på ett serverfel). Kortet visar då ett eget felläge.
    /// </summary>
    public partial class CompetitionResultsController
    {
        [HttpGet]
        public async Task<IActionResult> GetNextStep(int competitionId)
        {
            if (competitionId <= 0) return Json(new { success = false, message = "Ogiltig tävling." });
            if (!await CanManageCompetitionResults(competitionId))
                return Json(new { success = false, denied = true, message = "Du har inte behörighet att se tävlingens läge." });

            try
            {
                return Json(await BuildNextStepAsync(competitionId));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetNextStep failed for competition {CompetitionId}", competitionId);
                return Json(new { success = false, failed = true, message = "Tävlingens läge kunde inte läsas." });
            }
        }

        private sealed record NsStart(int MemberId, string ClassKey, string Group, int TeamNumber, string RawClass = "");

        private async Task<object> BuildNextStepAsync(int competitionId)
        {
            var comp = _competitions.GetSaved(competitionId)
                       ?? throw new InvalidOperationException("Tävlingen finns inte.");
            var typeId = GetCompetitionTypeId(competitionId);
            if (!CompetitionSurfaces.HasFunktionarerHub(typeId) || typeId.Contains("Spring", StringComparison.OrdinalIgnoreCase))
                return new { success = true, supported = false };

            int numSeries = comp.NumberOfSeriesOrStations;
            int finalSeries = CompetitionFinals.Effective(typeId, comp.NumberOfFinalSeries);
            int qual = PrecisionFamilyResultReader.QualifyingSeriesCount(numSeries, finalSeries);

            // ── Anmälningar ────────────────────────────────────────────────────────────
            // Antalet via anmälningslagringen (sajtstrukturen fas 1a), som räknar alla anmälningar.
            int registrations = _registrations.CountByCompetition(new[] { competitionId })
                .GetValueOrDefault(competitionId);
            DateTime? closes = null;
            try
            {
                var raw = comp.RegistrationCloseDate;
                if (raw.HasValue && raw.Value > DateTime.MinValue.AddYears(1)) closes = raw;
            }
            catch { /* ett oläsbart datum ska inte fälla kortet */ }

            // ── Startlistorna ──────────────────────────────────────────────────────────
            // Även listorna under den äldre hubben (genom IStartListStore).
            var startLists = _startLists.List(competitionId);
            var qualNodes = startLists.Where(r => r.Kind == HpskSite.Models.StartLists.StartListKind.Qualifying).ToList();
            bool hasStartList = qualNodes.Count > 0;
            bool startListPublished = qualNodes.Any(n => n.IsOfficial);
            var qualCfg = LoadOfficialStartListConfig(competitionId);

            var qualStarts = (qualCfg?.Teams ?? new List<StartListTeam>())
                .SelectMany(t => (t.Shooters ?? new List<StartListShooter>())
                    .Where(s => s.MemberId > 0)
                    .Select(s => new NsStart(s.MemberId, ShootingClasses.NormalizeKey(s.WeaponClass),
                        ChampionshipCategory.WeaponGroupFor(s.WeaponClass), t.TeamNumber, s.WeaponClass ?? "")))
                .GroupBy(s => s.MemberId + "|" + s.ClassKey).Select(g => g.First())
                .ToList();
            int teamCount = qualCfg?.Teams?.Count(t => (t.Shooters?.Count ?? 0) > 0) ?? 0;
            string firstStartTime = qualCfg?.Teams?.OrderBy(t => t.TeamNumber).Select(t => t.StartTime)
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";

            // ── Resultat och DNS/DNF ──────────────────────────────────────────────────
            var rows = hasStartList ? await GetCompetitionResultsInternal(competitionId) : new List<PrecisionResultEntry>();
            var entered = new HashSet<string>(rows.Select(r =>
                r.MemberId + "|" + ShootingClasses.NormalizeKey(r.ShootingClass) + "|" + r.SeriesNumber));
            var statuses = new Dictionary<string, CompetitionParticipantStatus>();
            try
            {
                foreach (var s in await _participantStatusService.GetForCompetitionAsync(competitionId))
                    statuses[s.MemberId + "|" + ShootingClasses.NormalizeKey(s.ShootingClass)] = s;
            }
            catch (Exception ex) { _logger.LogWarning(ex, "NextStep: DNS/DNF kunde inte läsas för {Id}", competitionId); }

            // Sista serien skytten ska skjuta: DNS = inga, DNF = fram till serien före.
            int LastDue(int memberId, string classKey, int upTo)
            {
                if (!statuses.TryGetValue(memberId + "|" + classKey, out var st)) return upTo;
                if (st.Status == CompetitionParticipantStatus.Dns) return 0;
                var from = st.FromSeriesNumber ?? 1;
                return Math.Min(upTo, from - 1);
            }
            bool Has(NsStart s, int series) => entered.Contains(s.MemberId + "|" + s.ClassKey + "|" + series);

            // ── Finalstartlistorna, en per vapengrupp ──────────────────────────────────
            var finalsLists = startLists.Where(r => r.Kind == HpskSite.Models.StartLists.StartListKind.Finals).Select(n =>
            {
                var json = n.ConfigurationData;
                StartListConfiguration? cfg = null;
                try { cfg = string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<StartListConfiguration>(json); }
                catch { /* en trasig lista räknas som saknad i stället för att fälla kortet */ }
                return new
                {
                    Node = n,
                    Group = FinalsWeaponGroup.FromConfiguration(cfg),
                    Published = n.IsOfficial,
                    Starts = (cfg?.Teams ?? new List<StartListTeam>())
                        .SelectMany(t => (t.Shooters ?? new List<StartListShooter>())
                            .Where(s => s.MemberId > 0)
                            .Select(s => new NsStart(s.MemberId, ShootingClasses.NormalizeKey(s.WeaponClass),
                                ChampionshipCategory.WeaponGroupFor(s.WeaponClass), t.TeamNumber, s.WeaponClass ?? "")))
                        .ToList()
                };
            }).ToList();

            // Mästerskapsklassernas indelning (C delas i Dam/Vet/Jun eller inte) — samma regel som medaljerna.
            // Per klass (klubbens egen regel) följer gruppen resultatlistans sammanslagningar, som i byggarna.
            var groupMap = MedalGroupMap.For(ChampionshipRule.For(comp),
                HpskSite.Services.ClassMergingService.BuildMergeGroupLookup(
                    ReadStoredMerges(_results.Get(competitionId), false) ?? new List<HpskSite.Services.ClassMergeAction>()));

            // ── Per vapengrupp ─────────────────────────────────────────────────────────
            var groupNames = qualStarts.Select(s => s.Group).Distinct()
                .OrderBy(g => ShootingClassOrder.Key(g, ShootingClassOrder.ResultList)).ToList();
            var groupInputs = new List<CompetitionNextStep.GroupInput>();
            var groupRows = new List<object>();
            foreach (var g in groupNames)
            {
                var starts = qualStarts.Where(s => s.Group == g).ToList();
                int qExp = 0, qEnt = 0, lastSeries = 0, gapTeam = 0;
                foreach (var s in starts.OrderBy(s => s.TeamNumber))
                {
                    int due = LastDue(s.MemberId, s.ClassKey, qual);
                    int got = 0;
                    for (int n = 1; n <= qual; n++)
                    {
                        if (!Has(s, n)) continue;
                        lastSeries = Math.Max(lastSeries, n);
                        if (n <= due) got++;
                    }
                    qExp += due; qEnt += got;
                    if (got < due && gapTeam == 0) gapTeam = s.TeamNumber;
                }

                // Gruppens egen lista, annars en äldre heltävlingslista.
                var fl = finalsLists.FirstOrDefault(f => string.Equals(f.Group, g, StringComparison.OrdinalIgnoreCase))
                         ?? finalsLists.FirstOrDefault(f => f.Group.Length == 0);
                int fExp = 0, fEnt = 0, fLast = 0, fGapTeam = 0;
                if (fl != null && finalSeries > 0)
                {
                    foreach (var s in fl.Starts.Where(s => s.Group == g).OrderBy(s => s.TeamNumber))
                    {
                        int due = LastDue(s.MemberId, s.ClassKey, qual + finalSeries) - qual;
                        due = Math.Max(0, Math.Min(finalSeries, due));
                        int got = 0;
                        for (int n = 1; n <= finalSeries; n++)
                        {
                            if (!Has(s, qual + n)) continue;
                            fLast = Math.Max(fLast, n);
                            if (n <= due) got++;
                        }
                        fExp += due; fEnt += got;
                        if (got < due && fGapTeam == 0) fGapTeam = s.TeamNumber;
                    }
                }

                // Mästerskapsklasser med resultat som saknar finalister — se GroupInput.MissingFinalCategories.
                var missingCats = new List<string>();
                if (fl != null && finalSeries > 0)
                {
                    var withResults = starts.Where(s => Enumerable.Range(1, qual).Any(n => Has(s, n)))
                        .Select(s => groupMap.GroupFor(s.RawClass)).Where(c => c.Length > 0);
                    var inFinal = new HashSet<string>(fl.Starts.Where(s => s.Group == g)
                        .Select(s => groupMap.GroupFor(s.RawClass)), StringComparer.OrdinalIgnoreCase);
                    missingCats = withResults.Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(c => !inFinal.Contains(c)).OrderBy(c => c).ToList();
                }

                var gi = new CompetitionNextStep.GroupInput
                {
                    Group = g, Starts = starts.Count, QualExpected = qExp, QualEntered = qEnt,
                    HasFinalsList = fl != null, FinalsExpected = fExp, FinalsEntered = fEnt,
                    MissingFinalCategories = missingCats.Count
                };
                groupInputs.Add(gi);
                var gPhase = CompetitionNextStep.ForGroup(gi, finalSeries);
                groupRows.Add(new
                {
                    group = g,
                    starts = starts.Count,
                    phase = gPhase.ToString(),
                    qualExpected = qExp, qualEntered = qEnt, qualLastSeries = lastSeries, qualGapTeam = gapTeam,
                    hasFinalsList = fl != null,
                    missingFinalCategories = missingCats,
                    finalsListId = fl?.Node.Id ?? 0,
                    finalsPublished = fl?.Published ?? false,
                    finalsExpected = fExp, finalsEntered = fEnt, finalsLastSeries = fLast, finalsGapTeam = fGapTeam
                });
            }

            // ── Resultatlistan ─────────────────────────────────────────────────────────
            var resultPage = _results.Get(competitionId);
            bool resultsOfficial = resultPage?.IsOfficial ?? false;

            // ── Särskjutning — bara när allt är inmatat (uträkningen är tung) ──────────
            bool? unresolvedTies = null;
            var ties = new List<object>();
            bool allEntered = startListPublished && groupInputs.Any(g => g.QualExpected > 0)
                && groupInputs.Where(g => g.QualExpected > 0)
                    .All(g => CompetitionNextStep.ForGroup(g, finalSeries) == CompetitionNextStep.Phase.PublishResults);
            if (allEntered)
            {
                try
                {
                    // Samma rader som resultatlistan (på en rikstävlingsvärd bara godkända kort), så att särskjutningen gäller det listan visar.
                    var calc = await CalculateFinalResults(await GetResultListRowsInternal(competitionId), competitionId, ReadStoredMerges(resultPage, false));
                    var groups = calc.MedalCategoryTies.Count > 0
                        ? calc.MedalCategoryTies.SelectMany(ct => ct.Groups.Select(tg => (ct.CategoryName, tg)))
                        : calc.ClassGroups.SelectMany(cg => (cg.TiedMedalGroups ?? new List<PrecisionTiedMedalGroup>())
                            .Select(tg => (cg.ClassName, tg)));
                    foreach (var (cat, tg) in groups.Where(x => !x.tg.Resolved))
                        ties.Add(new
                        {
                            category = cat,
                            medal = tg.MedalTier,
                            score = tg.TotalScore,
                            names = tg.Shooters.Select(s => s.Name).ToList()
                        });
                    unresolvedTies = ties.Count > 0;
                }
                catch (Exception ex)
                {
                    // "Vet inte" — kortet går då på publiceringsflaggan. Loggas, sväljs inte tyst.
                    _logger.LogWarning(ex, "NextStep: särskjutningsläget kunde inte räknas för {Id}", competitionId);
                }
            }

            // ── Rikstävlingens skjutkortskontroll (steg 4): "Att rätta" och vad som väntar på kontrollanten ─────────
            object? cardCheck = null;
            using (var cardDb = _umbracoDatabaseFactory.CreateDatabase())
            {
                if (HpskSite.Services.Competitions.NationalCardCheckerRows.IsNationalHost(cardDb, competitionId))
                {
                    var cards = HpskSite.Services.Competitions.NationalCardRows.Cards(cardDb, competitionId);
                    var names = BuildEntererNameMap(cards.Select(c => c.MemberId));
                    string NameOf(int id) => names.TryGetValue(id, out var n) ? n : "Skytt #" + id;
                    var rulesYear = cardDb.ExecuteScalar<int?>(
                        "SELECT n.RulesYear FROM dbo.NationalCompetition n WHERE n.Id = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", competitionId) ?? 0;
                    var discipline = cardDb.ExecuteScalar<string>(
                        "SELECT n.Discipline FROM dbo.NationalCompetition n WHERE n.Id = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", competitionId);
                    // "Att betala till förbundet": klubbens starter × förbundets avgift. Klubbens eget påslag ingår aldrig.
                    object? payable = null;
                    var hostNationalId = cardDb.ExecuteScalar<int>("SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0", competitionId);   // competition-sql-ok: värdtävling
                    var hostClubId = cardDb.ExecuteScalar<int>("SELECT ClubId FROM dbo.Competition WHERE Id = @0", competitionId);   // competition-sql-ok: värdtävling
                    if (hostNationalId > 0)
                    {
                        var hostNational = HpskSite.Services.Competitions.NationalHostRows.GetCompetition(cardDb, hostNationalId);
                        var fee = hostNational?.FeePerStart;
                        var teamFee = hostNational?.FeePerTeam;
                        var starts = HpskSite.Services.Competitions.NationalHostRows.ClubStarts(cardDb, hostNationalId, hostClubId);
                        // Lagstarter (steg 5): varje anmält lag (A, B, C och damlaget) är en lagstart till förbundets lagavgift. Lägre klasser kostar inget.
                        var teams = HpskSite.Services.Competitions.NationalTeamRows.Teams(cardDb, hostNationalId, hostClubId).Count;
                        if (HpskSite.Services.Competitions.NationalFeeRules.PayableToFederation(starts, fee, teams, teamFee) is int amount)
                            payable = new
                            {
                                starts, feePerStart = fee, amount,
                                startsAmount = HpskSite.Services.Competitions.NationalFeeRules.PayableToFederation(starts, fee),
                                teams, feePerTeam = teamFee,
                                teamsAmount = teamFee is int tf ? teams * tf : (int?)null
                            };
                    }
                    cardCheck = new
                    {
                        payable,
                        // Speglar att skicka in: godkända kort vars poäng når klassens gräns (NationalMirrorLimits).
                        mirrors = cards.Count(c => c.State == HpskSite.Services.Competitions.NationalCardState.Approved
                            && HpskSite.Models.NationalMirrorLimits.MustSendClassId(rulesYear, c.CardClass, c.Series.Sum(s => HpskSite.Services.Competitions.NationalCardRows.SumOf(s.Shots)), discipline)),
                        checkerChosen = HpskSite.Services.Competitions.NationalCardCheckerRows.List(cardDb, competitionId).Count > 0,
                        total = cards.Count,
                        approved = cards.Count(c => c.State == HpskSite.Services.Competitions.NationalCardState.Approved),
                        pending = cards.Count(c => c.State == HpskSite.Services.Competitions.NationalCardState.Pending),
                        rejected = cards.Where(c => c.State == HpskSite.Services.Competitions.NationalCardState.Rejected)
                            .Select(c => new
                            {
                                name = NameOf(c.MemberId),
                                classLabel = HpskSite.Services.Competitions.NationalResultTables.LabelOf(c.CardClass, discipline),
                                reason = c.Reason ?? "",
                                by = c.DecidedByName
                            }).ToList()
                    };
                }
            }

            var phase = CompetitionNextStep.Resolve(new CompetitionNextStep.Input
            {
                HasStartList = hasStartList,
                StartListPublished = startListPublished,
                FinalSeries = finalSeries,
                Groups = groupInputs,
                ResultsOfficial = resultsOfficial,
                UnresolvedTies = unresolvedTies
            });

            return new
            {
                success = true,
                supported = true,
                phase = phase.ToString(),
                step = CompetitionNextStep.StepIndex(phase),
                serverTime = DateTime.Now.ToString("HH:mm"),
                registrations,
                registrationCloses = closes?.ToString("yyyy-MM-dd"),
                registrationOpen = closes == null || closes.Value >= DateTime.Now,
                hasStartList,
                startListPublished,
                startListId = qualNodes.OrderByDescending(n => n.IsOfficial).FirstOrDefault()?.Id ?? 0,
                teamCount,
                startCount = qualStarts.Count,
                firstStartTime,
                qualSeries = qual,
                finalSeries,
                hasSkjutledareView = CompetitionSurfaces.HasSkjutledareView(typeId),
                groups = groupRows,
                ties,
                cardCheck,
                resultsOfficial,
                // Prisutdelningssidan gäller mästerskapsmedaljer — utan mästerskap säger den bara "0 medaljer".
                isChampionship = ChampionshipRule.For(comp).AwardsPlacementMedals,
                // Påminnelsen om klubbens medaljregler: ytan gäller tävlingen och inget val är gjort ännu.
                medalRules = new
                {
                    available = MedalRulesSurfaceEnabled(comp) && ChampionshipRule.For(comp).MayChooseMedalRules,
                    chosen = ChampionshipRule.For(comp).StoredGroupingMode != null
                }
            };
        }
    }
}
