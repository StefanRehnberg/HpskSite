using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// ⚠️ SPÄRREN FÖR RESULTATRADSLÄSARE (Hemortens, Deploy 0). En Hemortens-värdtävlings rader är egenrapporterade tills kontrollanten godkänt kortet,
    /// och märken är enkelriktade. Därför ska varje kod som läser resultatrader utanför tävlingens egna ytor antingen gå genom
    /// <c>NationalCardResultGate</c> (<c>OnlyCounted</c> / <c>OnlyApprovedIfNationalHost</c>) eller stå här med ett uttryckligt skäl.
    /// En NY fil som läser resultattabellerna fäller testet tills någon har bestämt vilken grupp den hör till.
    /// Den andra halvan: varje fil i "måste gå genom grinden" ska faktiskt anropa den (att lägga filen i listan räcker inte).
    /// </summary>
    public class ResultRowReadGuardTests
    {
        /// <summary>Märken, profil, Mina resultat, omräknare: ska anropa grinden.</summary>
        private static readonly string[] MustGate =
        {
            "Services/MarkenCompetitionSeriesSync.cs",
            "Services/MarkenCompetitionService.cs",
            "Services/UnifiedResultsService.cs",
            "Controllers/MemberController.cs",
            "Controllers/TrainingScoringController.cs",
            "Services/Results/PrecisionResultArtifactRefresher.cs",
        };

        /// <summary>Medvetet utan grind, med skäl. Värdet är en sträng som MÅSTE finnas i filen (skälet är kod, inte bara en kommentar).</summary>
        private static readonly Dictionary<string, string> DeliberatelyUngated = new()
        {
            ["Services/ShooterStatisticsService.cs"] = "NationalSeasonId > 0",   // Hemortens räknas inte i rullande snitt/ranking
            ["Services/MemberActivitySummaryService.cs"] = "Hemortens (RT_",     // deltagande räknas även okontrollerat (föreningsintyget)
            ["Services/RegionFeeCompetitionService.cs"] = "",                    // kretsavgift: kontrollera att värdtävlingar aldrig ger avgift
            ["CompetitionTypes/Precision/Controllers/PrecisionStartListController.cs"] = "",   // skydd mot borttagning av en anmälan med resultat
        };

        /// <summary>Granskade övriga: personalvyer, resultatsidan (har egen grind), GDPR, seed, andra grenar, tävlingens egna byggare.</summary>
        private static readonly HashSet<string> Reviewed = new(StringComparer.OrdinalIgnoreCase)
        {
            "CompetitionTypes/Common/CompetitionResultTables.cs", "CompetitionTypes/Common/PrecisionFamilyResultReader.cs",
            "CompetitionTypes/Common/SeriesCalculation/ScoreSources/PrecisionFamilySeriesScoreSource.cs",
            "CompetitionTypes/Faltskytte/Controllers/FaltskytteCardEntryController.cs", "CompetitionTypes/Faltskytte/Controllers/FaltskytteController.cs",
            "CompetitionTypes/Faltskytte/Services/FaltskytteMedalLedger.cs", "CompetitionTypes/Faltskytte/Services/FaltskyttePatrolWrites.cs",
            "CompetitionTypes/Faltskytte/Services/FaltskytteResultArtifactService.cs", "CompetitionTypes/Faltskytte/Services/FaltskytteResultsBuilder.cs",
            "CompetitionTypes/Faltskytte/Services/FaltskytteSeriesScoreSource.cs", "CompetitionTypes/Faltskytte/Services/FaltskytteStatsService.cs",
            "CompetitionTypes/Faltskytte/Services/OfficialFaltskytteList.cs",
            "CompetitionTypes/Precision/Controllers/UmbracoStartListRepository.cs", "CompetitionTypes/Precision/Services/PrecisionFinalsQualificationService.cs",
            "CompetitionTypes/Precision/Services/PrecisionOutOfCompetition.cs", "CompetitionTypes/Precision/Services/PrecisionQualifyingResultsService.cs",
            "CompetitionTypes/Precision/Services/PrecisionResultsBuilder.cs", "CompetitionTypes/Precision/Services/PrecisionResultsService.cs",
            "CompetitionTypes/Springskytte/Controllers/SpringskytteController.cs", "CompetitionTypes/Springskytte/Controllers/SpringskytteController.Stafett.cs",
            "CompetitionTypes/Springskytte/Services/SpringskytteScoringService.cs", "CompetitionTypes/Springskytte/Services/SpringskytteWithdrawalCleanup.cs",
            "Controllers/AnkeborgSeedController.cs", "Controllers/Api/StatsApiController.cs", "Controllers/CompetitionEditController.cs",
            "Controllers/CompetitionResultsController.cs", "Controllers/CompetitionResultsController.NextStep.cs", "Controllers/FaltskytteStatsController.cs",
            "Controllers/MarkenController.cs", "Controllers/SpringskytteSimulationController.cs", "Controllers/SsmPrecisionSeedController.cs",
            "Services/ClassMergingService.cs", "Services/Competitions/CompetitionDeleteGuard.cs", "Services/Competitions/NationalCardResultGate.cs",
            "Services/Competitions/NationalCardRows.cs", "Services/Competitions/NationalCardStatusRows.cs",   // statusraden: skyttens EGNA kort, visar bara läget, räknar inget
"Services/Competitions/NationalEntryRows.cs", "Services/Competitions/NationalListRows.cs",
            "Services/Competitions/NationalResultTables.cs",   // bara tabellnamnen (UNION av Precisions och Magnums rader); läsarna ovan grindar godkända kort
            "Services/CompetitionTeamService.cs", "Services/Hosting/StoredTimeBasis.cs", "Services/MarkenCandidateService.cs",
            "Services/MemberDataPresenceService.cs", "Services/MemberDataPurgeService.cs", "Services/RegistrationClassChangeService.cs",
            "Services/Staffing/PatrolPlanService.cs", "Services/StartListCleanup/FaltskytteStartListCleanupSource.cs",
            "Services/StartListCleanup/PrecisionFamilyStartListCleanupSource.cs",
        };

        private static readonly Regex ReadsResultRows = new(
            @"ResultEntry|CompetitionResultTables\.(For|TryFor|ForSharedResultEndpoint)\(|PrecisionFamilyResultReader\.FetchAsync\(", RegexOptions.Compiled);

        private static readonly string[] SkipDirs = { "obj", "bin", "Migrations", "node_modules", "wwwroot" };

        [Fact]
        public void Varje_fil_som_laser_resultatrader_ar_granskad()
        {
            var root = SiteRoot();
            var unknown = new List<string>();
            foreach (var (rel, text) in SourceFiles(root))
            {
                if (("/" + rel).Contains("/Models/")) continue;   // modellklasserna och registret, inga läsare
                if (!ReadsResultRows.IsMatch(text)) continue;
                if (MustGate.Contains(rel) || DeliberatelyUngated.ContainsKey(rel) || Reviewed.Contains(rel)) continue;
                unknown.Add(rel);
            }
            Assert.True(unknown.Count == 0,
                "Ny läsare av resultatrader. Hemortens-kort är egenrapporterade tills de godkänts: gå genom NationalCardResultGate.OnlyCounted " +
                "(och lägg filen i MustGate) eller lägg den i DeliberatelyUngated/Reviewed med ett skäl:\n  " + string.Join("\n  ", unknown));
        }

        [Fact]
        public void Filerna_som_maste_ga_genom_grinden_anropar_den()
        {
            var root = SiteRoot();
            foreach (var rel in MustGate)
            {
                var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"{rel} finns inte (listan är gammal)");
                var text = File.ReadAllText(path);
                Assert.True(text.Contains("NationalCardResultGate.OnlyCounted(") || text.Contains("NationalCardResultGate.OnlyApprovedIfNationalHost("),
                    $"{rel} ska läsa resultatrader genom NationalCardResultGate men anropar den inte.");
            }
        }

        [Fact]
        public void Medvetet_ogrindade_filer_bar_sitt_skal_i_koden()
        {
            var root = SiteRoot();
            foreach (var (rel, marker) in DeliberatelyUngated)
            {
                var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"{rel} finns inte (listan är gammal)");
                if (marker.Length > 0) Assert.True(File.ReadAllText(path).Contains(marker), $"{rel}: förväntade \"{marker}\" (skälet till att filen saknar grind)");
            }
        }

        [Fact]
        public void Monstret_traffar_en_ogrindad_lasare()
        {
            // Mönstret som skulle fångat F2: en läsare som hämtar rader men inte nämner grinden.
            const string ungatedReader = "var rows = db.Fetch<dynamic>(\"SELECT * FROM PrecisionResultEntry WHERE MemberId = @0\", id);";
            Assert.Matches(ReadsResultRows, ungatedReader);
            Assert.DoesNotContain("NationalCardResultGate", ungatedReader);
        }

        private static IEnumerable<(string Rel, string Text)> SourceFiles(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                foreach (var sub in Directory.GetDirectories(dir))
                    if (!SkipDirs.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) stack.Push(sub);
                foreach (var f in Directory.GetFiles(dir, "*.cs"))
                    yield return (Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f));
            }
        }

        private static string SiteRoot([CallerFilePath] string thisFile = "")
        {
            var site = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!, "HpskSite");
            Assert.True(Directory.Exists(site), $"Site source not found at {site}");
            return site;
        }
    }
}
