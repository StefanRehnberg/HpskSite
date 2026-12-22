using HpskSite.CompetitionTypes.Common;
using HpskSite.CompetitionTypes.Faltskytte.Models;
using HpskSite.CompetitionTypes.Faltskytte.Services;
using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.Models.PrizeGiving;
using Newtonsoft.Json;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace HpskSite.Services
{
    /// <summary>
    /// Bygger prisutdelningsvyn ur den SPARADE resultatartefakten.
    ///
    /// ⚠️ TJÄNSTEN RANKAR INTE OM NÅGOT. Medaljörerna läses ur
    /// <see cref="PrecisionFinalResults.MedalAwards"/>, som fylls av CalculateFinalResults där
    /// mästerskapskategorin, finalistfiltret, innertiorna och särskjutningens utfall alla finns
    /// i hand samtidigt. Att räkna om medaljordningen här skulle kräva att alla fyra
    /// återskapades, och just den förväxlingen (mästerskapskategori mot skicklighetsklass) har
    /// uppstått tre gånger i den här kodbasen — i finalgallringen, i särskjutningen och i
    /// medaljräkningen.
    ///
    /// Det ENDA som ordnas här är hederspriskandidaterna, och det är medvetet: den ordningen
    /// följer en annan regel (alla deltagare, inte bara finalisterna) och fördelningen är
    /// arrangörens beslut som ska kunna ändras utan att resultatlistan räknas om.
    /// </summary>
    public class PrizeGivingService
    {
        /// <summary>Egenskapen på tävlingen som säger om hederspriser utgår (SHB C.3.4.2).</summary>
        public const string HonoraryEnabledProperty = "isAwardingHonoraryAward";

        /// <summary>
        /// Egenskapen på <c>competitionResult</c> där arrangörens egen hedersprisfördelning
        /// bor — som JSON, kategorinamn → antal.
        ///
        /// ⚠️ EGEN EGENSKAP, skild från <c>resultData</c>. Fördelningen är ett manuellt beslut
        /// och måste överleva att resultatlistan räknas om. Exakt den lärdomen kostade oss
        /// <c>mergeConfig</c>: klassammanslagningen låg i samma skrivväg som omräkningen, så
        /// varje omräkning utan uttryckligt val nollade arrangörens sammanslagning.
        /// </summary>
        public const string HonoraryConfigProperty = "honoraryAwardConfig";

        private readonly IContentService _contentService;
        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;
        private readonly CompetitionTeamService _teamService;
        private readonly ShootOffService _shootOffService;
        private readonly FaltskytteShootOffService _faltShootOffService;
        private readonly ILogger<PrizeGivingService> _logger;
        private readonly HpskSite.Services.Results.ICompetitionResultStore _results;

        public PrizeGivingService(
            IContentService contentService,
            CompetitionTeamService teamService,
            ShootOffService shootOffService,
            FaltskytteShootOffService faltShootOffService,
            ILogger<PrizeGivingService> logger,
            HpskSite.Services.Results.ICompetitionResultStore results,
            HpskSite.Services.Competitions.ICompetitionStore competitions)
        {
            _results = results;
            _competitions = competitions;
            _contentService = contentService;
            _teamService = teamService;
            _shootOffService = shootOffService;
            _faltShootOffService = faltShootOffService;
            _logger = logger;
        }

        /// <summary>Resultatnoden för en tävling, eller null när ingen resultatlista finns.</summary>
        public HpskSite.Models.Results.CompetitionResultRecord? GetResultNode(int competitionId) => _results.Get(competitionId);

        public async Task<PrizeGivingModel?> BuildAsync(int competitionId, string? weaponGroup, bool canEdit)
        {
            var competition = _competitions.GetSaved(competitionId);
            if (competition == null) return null;

            var scope = competition.CompetitionScope ?? "";
            var competitionType = competition.CompetitionType ?? "Precision";
            var model = new PrizeGivingModel
            {
                CompetitionId = competitionId,
                CompetitionName = competition.CompetitionName ?? competition.Name ?? "",
                CompetitionType = competitionType,
                // "Delar tävlingen ut placeringsmedaljer?" — ett mästerskap, eller en tävling där arrangören valt egna medaljregler.
                // (Namnet IsChampionship är modellens gamla; utan medaljer visas en läslista, PlacementsOnly.)
                IsChampionship = ChampionshipRule.For(competition).AwardsPlacementMedals,
                SelectedWeaponGroup = (weaponGroup ?? "").Trim(),
                CanEdit = canEdit
            };
            // Grenens enheter som de ser ut NU. Lagkorten räknas live och ska ha de här; för
            // individens tal är de bara en reserv — artefakten bär sina egna, se nedan.
            var liveVariant = ApplyDisciplineLabels(model, competition);

            var resultNode = GetResultNode(competitionId);
            model.HasResultList = resultNode != null;

            var artifactJson = resultNode?.ResultData;
            PrecisionFinalResults? artifact = null;
            if (!string.IsNullOrWhiteSpace(artifactJson))
            {
                try
                {
                    artifact = JsonConvert.DeserializeObject<PrecisionFinalResults>(artifactJson);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Kunde inte läsa resultatartefakten för tävling {CompetitionId}", competitionId);
                }
            }

            if (artifact == null)
            {
                model.Warnings.Add("Det finns ingen resultatlista att dela ut priser efter. "
                    + "Skapa och uppdatera resultatlistan på fliken Resultat först.");
                return model;
            }

            model.ResultsUpdatedAt = artifact.UpdatedAt;
            model.MedalsComputed = artifact.MedalAwardsComputed;

            // ⚠️ INDELNINGEN BESKRIVER ARTEFAKTEN, inte tävlingens nuvarande inställning. Samma
            // regel som enheterna nedan: talen står still medan konfigurationen kan ändras, och
            // en etikett ur nuläget över en lista ur artefakten är en tyst lögn.
            // ⚠️ Indelningen gäller bara vapengrupp C (de enda som delas i Dam/Vet/Jun). På ett
            // mästerskap utan C — t.ex. KM i vapengrupp B — beskrev texten "vapengrupp C delas i
            // öppen, Dam, Vet Y…", alltså något som inte finns på tävlingen (Sune 2026-10-03).
            var hasGroupC = artifact.MedalAwards == null || artifact.MedalAwards.Count == 0
                || artifact.MedalAwards.Any(a => string.Equals(a.WeaponGroup, "C", StringComparison.OrdinalIgnoreCase));
            // Klubbens egna regler (per klass, fast antal platser, oavgjort): läses ur ARTEFAKTEN (null = SHB:s förval, och i gamla artefakter).
            var artifactMode = MedalGroupingModes.Normalize(artifact.MedalGroupingMode)
                ?? (artifact.MedalsPerWeaponGroup ? MedalGroupingModes.WeaponGroup : MedalGroupingModes.Shb);
            var artifactPlaces = artifact.MedalPlaces ?? 0;
            var artifactTie = MedalTieRules.Normalize(artifact.MedalTieRule) ?? MedalTieRules.ShootOff;
            var (groupingText, groupingStale) = BuildGroupingLabels(
                model.IsChampionship, hasGroupC, artifactMode, artifactPlaces, artifactTie, ChampionshipRule.For(competition));
            model.MedalGroupingText = groupingText;
            model.MedalGroupingStale = groupingStale;

            // ⚠️ TALEN OCH ENHETEN KOMMER UR SAMMA KÄLLA. Artefakten bär sedan 2026-09-13 de
            // enheter den räknades i, och de vinner över tävlingens nuvarande konfiguration:
            // siffran i kortet är artefaktens, alltså måste etiketten också vara det. En
            // artefakt skriven före det fältet säger ingenting, och då gäller konfigurationen
            // som förr.
            if (!string.IsNullOrWhiteSpace(artifact.ScoreUnit)) model.ScoreUnit = artifact.ScoreUnit!;
            if (!string.IsNullOrWhiteSpace(artifact.SecondaryUnit)) model.SecondaryUnit = artifact.SecondaryUnit!;

            // ⚠️ OCH NÄR DE SKILJER SIG ÄR LISTAN INAKTUELL. Byter en fälttävling från
            // normalfält till poängfält ändras varje tal i resultatlistan (poäng = träff +
            // figurer), men artefakten ser lika färsk ut som förut. Det är exakt det läge som
            // visade "46 p / 19 pmål" i prislistan där resultatlistan visade "65 p / 22 pm":
            // talen var träff och figurer, räknade före bytet.
            if (liveVariant != null
                && !string.IsNullOrWhiteSpace(artifact.ScoringVariant)
                && !string.Equals(artifact.ScoringVariant, liveVariant, StringComparison.OrdinalIgnoreCase))
            {
                var wasPoints = string.Equals(artifact.ScoringVariant, "Poang", StringComparison.OrdinalIgnoreCase);
                model.Warnings.Insert(0,
                    $"Resultatlistan räknades som {(wasPoints ? "poängfält" : "normalfält")} "
                    + $"({artifact.ScoreUnit}/{artifact.SecondaryUnit}), men tävlingen räknas nu som "
                    + $"{(wasPoints ? "normalfält" : "poängfält")}. Talen nedan är alltså inte de som gäller — "
                    + "klicka Uppdatera på fliken Resultat och ladda om sidan.");
            }

            // ── Individuella medaljer ────────────────────────────────────────────────
            var allAwards = artifact.MedalAwards ?? new List<PrecisionMedalCategoryAwards>();

            // Vapengrupperna kommer ur medaljkategorierna när de finns, annars ur klasserna —
            // annars blir bordsväljaren tom på en tävling vars artefakt är för gammal.
            model.AvailableWeaponGroups = allAwards.Count > 0
                ? allAwards.Select(a => a.WeaponGroup)
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g, StringComparer.CurrentCulture)
                    .ToList()
                : (artifact.ClassGroups ?? new List<PrecisionClassGroup>())
                    .SelectMany(cg => cg.Shooters)
                    .Select(sh => ChampionshipCategory.WeaponGroupFor(sh.ShootingClass))
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g, StringComparer.CurrentCulture)
                    .ToList();

            model.Individual = FilterByGroup(allAwards, a => a.WeaponGroup, model.SelectedWeaponGroup);

            if (model.IsChampionship && !artifact.MedalAwardsComputed)
            {
                // Skiljer "inga medaljer" från "vet inte". En tom ceremoni för ett mästerskap är
                // värre än ett ärligt "räkna om listan först".
                model.Warnings.Add("Resultatlistan räknades ut innan medaljfunktionen fanns, "
                    + "så medaljörerna är inte beräknade. Räkna om listan på fliken Resultat.");
            }
            else if (!model.IsChampionship)
            {
                // Läslista i stället för en tom ceremoni: de tre bästa i varje grupp som resultatlistan
                // visar (sammanslagna klasser är EN grupp). Inga medaljer räknas och inget reduceras.
                model.PlacementsOnly = true;
                model.Individual = FilterByGroup(
                    BuildPlacementLists(artifact.ClassGroups ?? new List<PrecisionClassGroup>()),
                    a => a.WeaponGroup,
                    model.SelectedWeaponGroup);
                model.Warnings.Add("Tävlingen är inte ett mästerskap, så inga medaljer räknas ut. Listan visar de tre "
                    + "bästa i varje klass så som resultatlistan visar klasserna. Hederspriser visas om de utgår.");
            }

            // ── Lagmedaljer ──────────────────────────────────────────────────────────
            model.Teams = FilterByGroup(
                await BuildTeamGroupsAsync(competition, model.IsChampionship, artifactPlaces),
                t => t.WeaponGroup,
                model.SelectedWeaponGroup);

            // ── Hederspriser ─────────────────────────────────────────────────────────
            model.Honorary = BuildHonorary(competition, HonoraryPropertyMissing(competitionId), resultNode, artifact, scope,
                model.SelectedWeaponGroup, model.ScoreUnit);

            // ── Varningar som gör ceremonin osäker ───────────────────────────────────
            await AddIntegrityWarningsAsync(model, competition, resultNode, artifact);

            return model;
        }

        /// <summary>
        /// Texten som säger hur medaljerna delades ut, och varningen när tävlingens val ändrats efter att listan räknades ut. Ren funktion
        /// (ingen tjänst, ingen databas) så att klubbens egna regler kan låsas med tester. <paramref name="awardsMedals"/> =
        /// <see cref="ChampionshipRule.AwardsPlacementMedals"/>. Texten om vapengrupp C kräver att C finns; klubbens egna regler beskrivs alltid
        /// (per klass gäller alla vapengrupper). Utan medaljer: ingen text.
        /// </summary>
        internal static (string Text, string? Stale) BuildGroupingLabels(
            bool awardsMedals, bool hasGroupC, string artifactMode, int artifactPlaces, string artifactTie, ChampionshipRule current)
        {
            var customRules = artifactMode == MedalGroupingModes.Class || artifactPlaces > 0 || artifactTie != MedalTieRules.ShootOff;
            if (!awardsMedals || !(hasGroupC || customRules)) return ("", null);

            var text = MedalGrouping.Describe(artifactMode, artifactPlaces, artifactTie);
            string? stale = null;
            if (current.GroupingModeName != artifactMode || current.MedalPlaces != artifactPlaces || current.TieRule != artifactTie)
            {
                stale =
                    "Medaljindelningen har ändrats sedan listan räknades ut. Listan nedan är "
                    + $"räknad så här: {text} "
                    + $"Tävlingen är nu inställd på: {MedalGrouping.Describe(current.GroupingModeName, current.MedalPlaces, current.TieRule)} "
                    + "Räkna om listan på fliken Resultat.";
            }
            return (text, stale);
        }

        /// <summary>
        /// Läslistan för en tävling som inte är mästerskap: de tre bästa i varje resultatlistegrupp (sammanslagna
        /// klasser är EN grupp), i den ordning resultatlistan redan har.
        ///
        /// ⚠️ Räknar INGET om: ordningen är artefaktens. Skyttar som inte startat eller brutit (DNS/DNF) och
        /// skyttar utanför mästerskapet tas inte med. En plats där flera står exakt lika (poäng och andrahandstal)
        /// NAMNGER ingen — den står som oavgjord, precis som en oavgjord medaljplats gör — för att uppropet inte
        /// ska läsa upp fel person. Tabellen delar inte ut medaljer och bär inget antal att reducera.
        /// </summary>
        public static List<PrecisionMedalCategoryAwards> BuildPlacementLists(IEnumerable<PrecisionClassGroup> groups)
        {
            var result = new List<PrecisionMedalCategoryAwards>();
            foreach (var group in groups)
            {
                var competing = group.Shooters
                    .Where(s => !s.OutOfCompetition && string.IsNullOrEmpty(s.ParticipationStatus))
                    .ToList();
                if (competing.Count == 0) continue;

                var weaponGroup = ChampionshipCategory.WeaponGroupForClasses(competing.Select(s => s.ShootingClass));
                if (weaponGroup.Length == 0) weaponGroup = ChampionshipCategory.WeaponGroupFor(competing[0].ShootingClass);

                var category = new PrecisionMedalCategoryAwards
                {
                    CategoryName = string.IsNullOrWhiteSpace(group.DisplayClassName) ? group.ClassName : group.DisplayClassName!,
                    WeaponGroup = weaponGroup,
                    Participants = competing.Select(s => s.MemberId).Distinct().Count(),
                    MedalCountText = "De tre bästa"
                };

                var idx = 0;
                while (idx < competing.Count && idx < 3)
                {
                    var s = competing[idx];
                    var end = idx + 1;
                    while (end < competing.Count
                           && competing[end].TotalScore == s.TotalScore
                           && competing[end].TotalXCount == s.TotalXCount) end++;

                    if (end - idx == 1)
                    {
                        category.Awards.Add(new PrecisionMedalAward
                        {
                            Place = idx + 1,
                            Medal = PlaceLabel(idx + 1),
                            MemberId = s.MemberId,
                            Name = s.Name,
                            Club = s.Club,
                            ShootingClass = s.ShootingClass,
                            TotalScore = s.TotalScore,
                            XCount = s.TotalXCount
                        });
                    }
                    else
                    {
                        var names = competing.Skip(idx).Take(end - idx).Select(x => x.Name).ToList();
                        var between = names.Count == 2
                            ? $"{names[0]} och {names[1]}"
                            : string.Join(", ", names.Take(names.Count - 1)) + " och " + names.Last();
                        var lastShown = Math.Min(end, 3);
                        var range = lastShown > idx + 1 ? $"{PlaceLabel(idx + 1)}–{PlaceLabel(lastShown)}" : PlaceLabel(idx + 1);
                        category.Unresolved.Add($"{range} — lika resultat mellan {between}");
                    }
                    idx = end;
                }

                category.MedalCount = category.Awards.Count;
                result.Add(category);
            }
            return result;
        }

        private static string PlaceLabel(int place) => place <= 2 ? $"{place}:a" : $"{place}:e";

        /// <summary>
        /// Grenens egna ord för resultatet, och om den har lagtävling.
        ///
        /// ⚠️ NORMALFÄLT RÄKNAR TRÄFF OCH FIGUR, poängfält och magnumfält räknar poäng och
        /// poängmål. Samma delning som <c>FaltskytteResultArtifactService.FaltskytteScoreReader</c>
        /// gör när talen SKRIVS — håll dem i takt, annars visar sidan en annan enhet än den
        /// siffran räknades i. Scoringmode läses ur konfigurationen först: egenskapen på
        /// tävlingen är en spegel som kan vara inaktuell.
        /// </summary>
        /// <returns>
        /// "Poang" eller "Normal" för fältskyttefamiljen — räknesättet som gäller NU — och null
        /// för grenar som bara har ett. Anroparen jämför det mot artefaktens egna enheter.
        /// </returns>
        private static string? ApplyDisciplineLabels(PrizeGivingModel model, HpskSite.Models.Competitions.CompetitionInfo competition)
        {
            var isFalt = model.CompetitionType is "Faltskytte" or "MagnumFalt";
            if (!isFalt) return null;

            var config = FaltskytteConfigParser.Parse(competition.StationConfig);
            // Magnumfält räknas som Normal (träff först): FaltskytteScoringMode.ResolveFor är EN avgörare för alla läsare.
            var scoringMode = FaltskytteScoringMode.ResolveFor(model.CompetitionType, config, competition.ScoringMode);
            var usesPoints = string.Equals(scoringMode, FaltskytteScoringMode.Poang, StringComparison.OrdinalIgnoreCase);

            model.ScoreUnit = usesPoints ? "p" : "träff";
            // ⚠️ LAGKORTEN RÄKNAS LIVE, inte ur artefakten (CalculateTeamResultsAsync), så de
            // bär alltid tävlingens NUVARANDE enhet. Individens tal kan komma ur en artefakt
            // som räknades i den andra — då ska korten säga olika, för de ÄR olika.
            model.TeamScoreUnit = model.ScoreUnit;
            // ⚠️ Lagets andrahandstal är FIGURER i båda varianterna — SHB D.6.11.2.2 sätter
            // "största sammanlagda antalet träffade figurer" först i kedjan även i poängfält,
            // där individen i stället särskiljs på poängmål. Lag och individ har alltså inte
            // samma andra tal, och det är inte ett förbiseende.
            model.SecondaryUnit = usesPoints ? "pmål" : "fig";
            model.TeamSecondaryUnit = "fig";

            return usesPoints ? FaltskytteScoringMode.Poang : FaltskytteScoringMode.Normal;
        }

        /// <summary>
        /// Filtrerar på vapengrupp. En rad utan känd vapengrupp visas ALLTID — hellre en rad för
        /// mycket vid ett bord än en medalj som ingen ser.
        /// </summary>
        private static List<T> FilterByGroup<T>(List<T> items, Func<T, string> group, string selected)
        {
            if (string.IsNullOrWhiteSpace(selected)) return items;
            return items
                .Where(i => string.IsNullOrWhiteSpace(group(i))
                            || string.Equals(group(i), selected, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private async Task<List<PrizeTeamGroup>> BuildTeamGroupsAsync(HpskSite.Models.Competitions.CompetitionInfo competition, bool isChampionship, int places = 0)
        {
            var groups = new List<PrizeTeamGroup>();
            if (!isChampionship) return groups;

            var competitionType = competition.CompetitionType ?? "Precision";
            var numberOfSeries = competition.NumberOfSeriesOrStations;

            var teamGroups = await _teamService.CalculateTeamResultsAsync(competition.Id, competitionType, numberOfSeries);

            foreach (var tg in teamGroups)
            {
                // "Startande lag" och "anmälda lag" är inte samma sak, och skillnaden ändrar
                // antalet medaljer. Ett lag utan en enda inmatad serie har inte startat.
                var starting = tg.Teams.Count(t => t.MemberResults.Any(m => m.HasResult));
                var isJun = tg.TeamClass.Contains("Jun", StringComparison.OrdinalIgnoreCase);
                // Klubbens fasta antal platser gäller även lagen (Stefan 2026-11-18: lagmedaljer ja); utan det SHB:s reducering efter antal lag.
                var (medalCount, medalText) = ChampionshipMedalCount.For(starting, isJun, "lag", places);

                var group = new PrizeTeamGroup
                {
                    TeamClass = tg.TeamClass,
                    WeaponGroup = WeaponGroupOfTeamClass(tg.TeamClass),
                    StartingTeams = starting,
                    MedalCount = medalCount,
                    MedalCountText = medalText,
                    Reduced = medalCount < 3,
                    IsRelay = tg.Teams.Any(t => t.IsRelay)
                };

                var ranked = tg.Teams.Where(t => t.Rank > 0).OrderBy(t => t.Rank).ToList();
                for (int place = 1; place <= medalCount && place <= ranked.Count; place++)
                {
                    var team = ranked[place - 1];

                    // Lagsärskjutning är inte modellerad, så ett oskiljbart lagpar kan inte
                    // avgöras av systemet. Det ska sägas, inte gissas: C.4.3.1.11 pekar särskilt
                    // ut lagtävlingar som det som måste kontrolleras före prisutdelningen.
                    //
                    // ⚠️ FRÅGAN STÄLLS TILL GRENENS EGEN KEDJA, inte till poäng + X. Fältskyttets
                    // kedja är fyra led djup (SHB D.6.11.2.2: figurer, poängmål, sista stationen
                    // och bakåt), så ett tvåledat test hade flaggat lag som regelverket skiljer
                    // åt — och en påstådd oavgjord medaljplats stoppar en ceremoni lika säkert
                    // som en verklig. Nyckeln byggs där resultatet räknas; se
                    // <see cref="TeamResult.TiebreakKey"/>.
                    var tied = ranked
                        .Where(t => t.TeamId != team.TeamId
                                    && TiebreakKeyComparer.Unseparated(t, team))
                        .ToList();
                    if (tied.Count > 0)
                    {
                        var names = string.Join(" och ", new[] { team.TeamName }.Concat(tied.Select(t => t.TeamName)));
                        var line = $"{ChampionshipMedalCount.MedalNameForPlace(place)} — lagen står lika: {names}. "
                                 + "Ordningen måste avgöras av arrangören.";
                        if (!group.Unresolved.Contains(line)) group.Unresolved.Add(line);
                        continue;
                    }

                    group.Awards.Add(new PrizeTeamAward
                    {
                        Place = place,
                        Medal = ChampionshipMedalCount.MedalNameForPlace(place),
                        TeamName = team.TeamName,
                        ClubName = team.ClubName,
                        TotalScore = team.TotalScore,
                        XCount = team.TotalXCount,
                        Members = team.MemberResults
                            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
                            .Select(m => new PrizeTeamMember { MemberId = m.MemberId, Name = m.Name })
                            .ToList()
                    });
                }

                if (group.Awards.Count > 0 || group.Unresolved.Count > 0) groups.Add(group);
            }

            return groups
                .OrderBy(g => g.WeaponGroup, StringComparer.CurrentCulture)
                .ThenBy(g => g.TeamClass, StringComparer.CurrentCulture)
                .ToList();
        }

        /// <summary>
        /// Vapengruppen för en lagklass. Lagklasserna heter "A", "B", "C Öppen", "C Dam",
        /// "C Vet", "C Jun", "R", "M", "A Opt" — vapengruppen är alltid första bokstaven.
        /// </summary>
        private static string WeaponGroupOfTeamClass(string teamClass)
        {
            var t = (teamClass ?? "").Trim();
            if (t.Length == 0) return "";
            var first = char.ToUpperInvariant(t[0]);
            return first is 'A' or 'B' or 'C' or 'R' or 'M' or 'L' ? first.ToString() : "";
        }

        /// <summary>
        /// Saknar tävlingens dokumenttyp hedersprisfältet? Det är en fråga om DOKUMENTTYPEN, som posten
        /// inte bär — därför noden. Försvinner när tävlingarna flyttar till tabellen (där finns fältet alltid).
        /// </summary>
        private bool HonoraryPropertyMissing(int competitionId) =>
            !_competitions.CanStore(HonoraryEnabledProperty); // C3-planen §5d

        private PrizeHonorarySection BuildHonorary(
            HpskSite.Models.Competitions.CompetitionInfo competition,
            bool honoraryPropertyMissing,
            HpskSite.Models.Results.CompetitionResultRecord? resultNode,
            PrecisionFinalResults artifact,
            string scope,
            string selectedWeaponGroup,
            string scoreUnit)
        {
            var section = new PrizeHonorarySection
            {
                PropertyMissing = honoraryPropertyMissing
            };

            // Saknad egenskap läses som "utgår inte", men sidan säger varför i stället för att tiga.
            section.Enabled = !section.PropertyMissing && competition.IsAwardingHonoraryAward;
            if (!section.Enabled) return section;

            var classGroups = artifact.ClassGroups ?? new List<PrecisionClassGroup>();
            // En skytt utanför mästerskapet är inte med i tävlingen: hon räknas inte i deltagarantalet (och därmed inte i kvoten) och är aldrig
            // hederspriskandidat (Stefan 2026-11-06). Artefaktens skyttar bär OutOfCompetition; utan någon gäst är allt som förut.
            var (allShooters, anyOutside) = HpskSite.CompetitionTypes.Precision.Services.PrecisionOutOfCompetition.SplitByOutside(classGroups);

            section.ParticipantCount = artifact.ParticipantCount > 0 && !anyOutside
                ? artifact.ParticipantCount
                : allShooters.Select(s => s.MemberId).Distinct().Count();

            var stored = ReadHonoraryConfig(resultNode);
            var shownMembers = new HashSet<int>();

            // ⚠️ FÖLJER ARTEFAKTEN, inte tävlingens nuvarande inställning. Hederspriserna står
            // bredvid medaljerna på samma sida, och medaljerna kommer ur artefakten — läste de
            // två olika indelningar skulle sidan visa fyra hedersprisklasser intill en enda
            // medaljgrupp. Samma skäl som att enheterna reser med talen.
            // Klubbens regel "per klass": hederspriserna räknas ändå per VAPENGRUPP (Stefan 2026-11-18). SHB:s kvot är "minst en fjärdedel
            // av de i tävlingen deltagande" (C.3.4.2) och per skicklighetsklass blev den en handfull skyttar; arrangörens manuella antal
            // är dessutom nycklade på gruppnamnet och ska inte försvinna när indelningen av medaljerna byts.
            var groupMap = MedalGroupingModes.Normalize(artifact.MedalGroupingMode) == MedalGroupingModes.Class
                ? MedalGroupMap.WeaponGroup
                : MedalGroupMap.For(ChampionshipRule.ForScope(scope, artifact.MedalsPerWeaponGroup));

            // ⚠️ ORDNINGEN HÄR ÄR INTE MEDALJORDNINGEN. Hederspriser tillfaller deltagarna, inte
            // finalisterna, så mängden är en annan än medaljens — och därför får den här
            // ordningen aldrig användas för att peka ut en medaljör. Medaljörerna kommer
            // uteslutande ur artefaktens MedalAwards.
            foreach (var cat in allShooters
                         .GroupBy(s => groupMap.GroupFor(s.ShootingClass))
                         .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                         .OrderBy(g => g.Key, StringComparer.CurrentCulture))
            {
                var group = ChampionshipCategory.WeaponGroupFor(cat.First().ShootingClass);
                if (!string.IsNullOrWhiteSpace(selectedWeaponGroup)
                    && !string.IsNullOrWhiteSpace(group)
                    && !string.Equals(group, selectedWeaponGroup, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ordered = cat
                    .OrderByDescending(s => s.TotalScore)
                    .ThenByDescending(s => s.TotalXCount)
                    .ThenBy(s => s.Name, StringComparer.CurrentCulture)
                    .ToList();

                var participants = ordered.Select(s => s.MemberId).Distinct().Count();
                var proposed = ChampionshipMedalCount.MinimumHonoraryAwards(participants);
                var count = stored.TryGetValue(cat.Key, out var manual) ? Math.Max(0, manual) : proposed;

                var category = new PrizeHonoraryCategory
                {
                    CategoryName = cat.Key,
                    WeaponGroup = group,
                    Participants = participants,
                    ProposedCount = proposed,
                    Count = Math.Min(count, ordered.Count)
                };

                for (int i = 0; i < ordered.Count; i++)
                {
                    var s = ordered[i];
                    category.Candidates.Add(new PrizeHonoraryCandidate
                    {
                        Order = i + 1,
                        MemberId = s.MemberId,
                        Name = s.Name,
                        Club = s.Club,
                        ShootingClass = s.ShootingClass,
                        TotalScore = s.TotalScore,
                        XCount = s.TotalXCount
                    });
                }

                MarkBoundaryTie(category, scoreUnit);
                section.Categories.Add(category);
                shownMembers.UnionWith(ordered.Select(s => s.MemberId));
            }

            // Vid ett bord (?grupp=) summeras bara bordets grupper, alltså gäller fjärdedelen också bara deras
            // deltagare. Annars stod det "För få" vid varje bord fast hela tävlingen uppfyllde kravet.
            if (!string.IsNullOrWhiteSpace(selectedWeaponGroup)) section.ParticipantCount = shownMembers.Count;
            section.Minimum = ChampionshipMedalCount.MinimumHonoraryAwards(section.ParticipantCount);
            section.IsCustomised = section.Categories.Any(c => stored.ContainsKey(c.CategoryName));

            return section;
        }

        /// <summary>
        /// Flaggar oskiljbara skyttar PRECIS VID GRÄNSEN för sista hederspriset.
        ///
        /// SHB D.6.11.2 avgör ordningen med särskjutning för dem som deltar i en sådan, och
        /// annars med lottning. Det spelar bara roll där gränsen går: två som står lika mitt i
        /// listan får båda ett pris, och att be funktionären lotta där vore påhittat arbete.
        /// </summary>
        private static void MarkBoundaryTie(PrizeHonoraryCategory category, string scoreUnit)
        {
            if (category.Count <= 0 || category.Count >= category.Candidates.Count) return;

            var last = category.Candidates[category.Count - 1];
            var tied = category.Candidates
                .Where(c => c.TotalScore == last.TotalScore && c.XCount == last.XCount)
                .ToList();
            if (tied.Count < 2) return;

            // Sträcker sig gruppen över gränsen? Annars är den helt inom eller helt utanför.
            var spansBoundary = tied.Any(c => c.Order <= category.Count)
                                && tied.Any(c => c.Order > category.Count);
            if (!spansBoundary) return;

            var names = string.Join(", ", tied.Select(c => c.Name));
            // ⚠️ Enheten är GRENENS, inte "p". Ett normalfältsresultat på 32 träff skrivet
            // "32 p" läses som ett annat resultat — samma fälla som medaljkortens etiketter.
            var note = $"Står lika på {last.TotalScore} {scoreUnit} ({tied.Count} skyttar: {names}) och delar den sista "
                     + "hederspriseplatsen. Ordningen avgörs av särskjutning för dem som deltagit i en sådan, "
                     + "annars genom lottning (SHB D.6.11.2).";
            foreach (var c in tied) c.TieNote = note;
        }

        /// <summary>Arrangörens sparade fördelning, kategorinamn → antal. Tom när inget är sparat.</summary>
        public Dictionary<string, int> ReadHonoraryConfig(HpskSite.Models.Results.CompetitionResultRecord? resultNode)
        {
            var empty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (resultNode == null) return empty;

            var json = resultNode.HonoraryAwardConfig;
            if (string.IsNullOrWhiteSpace(json)) return empty;
            try
            {
                var parsed = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
                return parsed == null
                    ? empty
                    : new Dictionary<string, int>(parsed, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kunde inte läsa hedersprisfördelningen på nod {NodeId}", resultNode.Id);
                return empty;
            }
        }

        /// <summary>
        /// Den nya fördelningen (JSON, tom = systemets förslag) efter en sparning eller återställning.
        ///
        /// ⚠️ <paramref name="onlyShown"/> = sidan visar EN vapengrupp (?grupp=). Då rörs bara grupperna i
        /// <paramref name="counts"/>; de andra bordens antal står kvar. Från hela sidan ersätts allt.
        /// </summary>
        public static string ApplyHonoraryChange(
            IReadOnlyDictionary<string, int> current, IReadOnlyDictionary<string, int>? counts, bool reset, bool onlyShown)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (onlyShown)
                foreach (var kv in current) result[kv.Key] = kv.Value;

            foreach (var kv in counts ?? new Dictionary<string, int>())
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                // Återställning TAR BORT siffran. Att skriva ner förslaget hade låst det när deltagarantalet ändras.
                if (reset) result.Remove(kv.Key.Trim());
                else result[kv.Key.Trim()] = Math.Max(0, kv.Value);
            }

            return result.Count == 0 ? "" : JsonConvert.SerializeObject(result);
        }

        /// <summary>True när fördelningen kan sparas — annars saknas doctype-egenskapen.</summary>
        public bool CanStoreHonoraryConfig(HpskSite.Models.Results.CompetitionResultRecord? resultNode) =>
            resultNode != null && _results.CanStore(HpskSite.Models.Results.CompetitionResultField.HonoraryAwardConfig);

        private async Task AddIntegrityWarningsAsync(
            PrizeGivingModel model,
            HpskSite.Models.Competitions.CompetitionInfo competition,
            HpskSite.Models.Results.CompetitionResultRecord? resultNode,
            PrecisionFinalResults artifact)
        {
            // ⚠️ ÄR ARTEFAKTEN ÄLDRE ÄN SÄRSKJUTNINGEN? Då beskriver medaljlistan ett
            // annat utfall än det som faktiskt skjutits, och det syns inte på något annat
            // sätt — en oavgjord medaljplats ser likadan ut oavsett om striden är oavgjord
            // eller om artefakten bara inte hunnit med. Rapporterat 2026-09-08: artefakt
            // skriven 13:10, det avgörande resultatet inmatat 14:06.
            //
            // Orsaken är åtgärdad (SaveShootOffEntry räknar om artefakten), men vakten
            // står kvar: den täcker artefakter sparade före den fixen, och den gör en
            // misslyckad omräkning synlig i stället för tyst.
            //
            // Medvetet SMAL — bara särskjutningen, inte resultatrader i allmänhet. En
            // allmän "resultaten är nyare än listan" skulle larma oavbrutet medan
            // resultaten matas in, och en varning som alltid lyser slutar betyda något.
            try
            {
                // ⚠️ FÄLTSKYTTE HAR EN EGEN SÄRSKJUTNINGSTABELL. Läses bara precisionsfamiljens
                // svarar den tomt för en fälttävling, och vakten tiger just på den gren där den
                // först behövdes.
                var newest = model.CompetitionType is "Faltskytte" or "MagnumFalt"
                    ? (await _faltShootOffService.GetEntriesForCompetitionAsync(model.CompetitionId))
                        .Select(e => (DateTime?)SwedishTime.FromUtc(e.LastModified)).Max()
                    : (await _shootOffService.GetEntriesForCompetitionAsync(model.CompetitionId))
                        .Select(e => (DateTime?)e.LastModified).Max();

                if (newest.HasValue)
                {
                    if (newest.Value > artifact.UpdatedAt)
                    {
                        model.Warnings.Insert(0,
                            $"Särskjutningsresultat matades in {newest:d MMM HH:mm}, efter att den här "
                            + $"listan räknades ut ({artifact.UpdatedAt:d MMM HH:mm}). "
                            + "Medaljerna nedan kan vara felaktiga — öppna fliken Resultat (listan räknas "
                            + "om av sig själv) och ladda om den här sidan.");
                    }
                }
            }
            catch (Exception ex)
            {
                // En vakt som inte kan läsas får inte ta ner ceremonin. Men den får inte
                // heller tiga: kan vi inte avgöra om listan är aktuell ska det sägas.
                _logger.LogWarning(ex, "Kunde inte jämföra särskjutningen mot resultatlistan för tävling {CompetitionId}",
                    model.CompetitionId);
                model.Warnings.Add("Kunde inte kontrollera om listan är räknad efter de senaste "
                    + "särskjutningsresultaten. Räkna om listan på fliken Resultat om en särskjutning nyligen matats in.");
            }

            // C.4.3.1.11: "Tävlingsresultaten skall före prisutdelningen vara noga kontrollerade,
            // inte minst i lagtävlingar." En opublicerad lista är per definition inte den
            // kontrollerade listan.
            if (resultNode != null && !resultNode.IsOfficial)
            {
                model.Warnings.Add("Resultatlistan är inte publicerad som officiell. "
                    + "Kontrollera och publicera den innan prisutdelningen.");
            }

            var numberOfSeries = competition.NumberOfSeriesOrStations;
            var numberOfFinalSeries = competition.EffectiveFinalSeries;
            var qualificationSeries = numberOfFinalSeries > 0
                ? numberOfSeries - numberOfFinalSeries
                : numberOfSeries;

            if (qualificationSeries > 0)
            {
                // Bara grundomgången kontrolleras. Vilka som var finalister vet den här sidan
                // inte, och en skytt som gallrats bort ska inte flaggas för serier hen aldrig
                // var uttagen att skjuta.
                var incomplete = (artifact.ClassGroups ?? new List<PrecisionClassGroup>())
                    .SelectMany(cg => cg.Shooters)
                    .Count(s => s.ParticipationStatus == null
                                && s.Results.Count(r => r.SeriesNumber <= qualificationSeries) < qualificationSeries);
                if (incomplete > 0)
                {
                    model.Warnings.Add($"{incomplete} "
                        + (incomplete == 1 ? "skytt saknar" : "skyttar saknar")
                        + $" serier i grundomgången ({qualificationSeries} serier). "
                        + "Kontrollera resultaten innan medaljerna delas ut.");
                }
            }

            if (model.TotalUnresolved > 0)
            {
                model.Warnings.Add($"{model.TotalUnresolved} medaljplats"
                    + (model.TotalUnresolved == 1 ? "" : "er")
                    + " kan inte delas ut än — särskjutningen är inte avgjord. "
                    + "De är markerade i rött nedan.");
            }
        }
    }
}
