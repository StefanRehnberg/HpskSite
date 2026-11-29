using HpskSite.Models;
using HpskSite.Services.ClubStats;
using HpskSite.Services.Registrations;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Reglerna bakom klubbens Statistik-flik (2026-11-29): engagemangets gränser, medaljräkningen och "tävlar för".</summary>
    public class ClubStatsRulesTests
    {
        private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0);

        // ── Engagemang: samma gränser som sajtens statistik ──────────────────────────────────

        [Theory]
        [InlineData(0, EngagementBucket.Active)]
        [InlineData(29, EngagementBucket.Active)]
        [InlineData(31, EngagementBucket.Occasional)]
        [InlineData(89, EngagementBucket.Occasional)]
        [InlineData(91, EngagementBucket.Rare)]
        [InlineData(364, EngagementBucket.Rare)]
        [InlineData(366, EngagementBucket.Dormant)]
        [InlineData(2000, EngagementBucket.Dormant)]
        public void Engagemanget_foljer_sajtens_granser(int daysAgo, EngagementBucket expected)
            => Assert.Equal(expected, ClubStatsRules.BucketOf(Now.AddDays(-daysAgo), Now));

        [Fact]
        public void Aldrig_inne_ar_vilande_och_aldrig_inloggad()
        {
            Assert.Equal(EngagementBucket.Dormant, ClubStatsRules.BucketOf(null, Now));
            Assert.True(ClubStatsRules.NeverLoggedIn(null));
            Assert.False(ClubStatsRules.NeverLoggedIn(Now));
        }

        [Fact]
        public void Gransen_ar_exakt_30_dagar()
        {
            Assert.Equal(EngagementBucket.Active, ClubStatsRules.BucketOf(Now.AddDays(-30), Now));
            Assert.Equal(EngagementBucket.Occasional, ClubStatsRules.BucketOf(Now.AddDays(-30).AddSeconds(-1), Now));
            Assert.Equal(EngagementBucket.Occasional, ClubStatsRules.BucketOf(Now.AddDays(-90), Now));
            Assert.Equal(EngagementBucket.Rare, ClubStatsRules.BucketOf(Now.AddDays(-90).AddSeconds(-1), Now));
            Assert.Equal(EngagementBucket.Rare, ClubStatsRules.BucketOf(Now.AddDays(-365), Now));
            Assert.Equal(EngagementBucket.Dormant, ClubStatsRules.BucketOf(Now.AddDays(-365).AddSeconds(-1), Now));
        }

        [Fact]
        public void Nyckeln_ar_stabil_for_varje_grupp()
        {
            Assert.Equal("active", ClubStatsRules.KeyOf(EngagementBucket.Active));
            Assert.Equal("occasional", ClubStatsRules.KeyOf(EngagementBucket.Occasional));
            Assert.Equal("rare", ClubStatsRules.KeyOf(EngagementBucket.Rare));
            Assert.Equal("dormant", ClubStatsRules.KeyOf(EngagementBucket.Dormant));
        }

        [Fact]
        public void Ny_och_aldrig_inloggad_ar_bara_de_som_gick_med_nyligen()
        {
            Assert.True(ClubStatsRules.NewAndNeverLoggedIn(null, Now.AddDays(-10), Now));
            Assert.True(ClubStatsRules.NewAndNeverLoggedIn(null, Now.Date.AddDays(-30), Now));
            Assert.False(ClubStatsRules.NewAndNeverLoggedIn(null, Now.Date.AddDays(-31), Now));
            Assert.False(ClubStatsRules.NewAndNeverLoggedIn(Now, Now.AddDays(-10), Now)); // har loggat in
        }

        [Theory]
        [InlineData(0, "Idag")]
        [InlineData(1, "Igår")]
        [InlineData(5, "5 dagar sedan")]
        [InlineData(13, "13 dagar sedan")]
        [InlineData(14, "2 veckor sedan")]
        [InlineData(45, "6 veckor sedan")]
        [InlineData(60, "2 månader sedan")]
        [InlineData(200, "6 månader sedan")]
        [InlineData(365, "Över ett år sedan")]
        public void Senast_inne_skrivs_pa_svenska(int daysAgo, string expected)
            => Assert.Equal(expected, ClubStatsRules.AgoText(Now.AddDays(-daysAgo), Now));

        [Fact]
        public void Aldrig_inne_skrivs_Aldrig() => Assert.Equal("Aldrig", ClubStatsRules.AgoText(null, Now));

        // ── Standardmedaljer ─────────────────────────────────────────────────────────────────

        private static StandardMedalAward Award(int member, string discipline, string type, string status = StandardMedals.StatusVerified)
            => new() { MemberId = member, Discipline = discipline, MedalType = type, Status = status, Points = type == StandardMedals.Silver ? 2 : 1 };

        [Fact]
        public void Medaljerna_raknas_per_disciplin_och_bara_for_klubbens_medlemmar()
        {
            var awards = new[]
            {
                Award(1, StandardMedals.Precision, StandardMedals.Brons),
                Award(1, StandardMedals.Precision, StandardMedals.Silver),
                Award(2, StandardMedals.Precision, StandardMedals.Brons),
                Award(2, StandardMedals.Faltskytte, StandardMedals.Silver),
                Award(99, StandardMedals.Precision, StandardMedals.Silver), // annan klubb
            };
            var rows = ClubStatsRules.MedalsByDiscipline(awards, new HashSet<int> { 1, 2 }, d => d);
            var p = rows.Single(r => r.Discipline == StandardMedals.Precision);
            Assert.Equal(2, p.Brons);
            Assert.Equal(1, p.Silver);
            Assert.Equal(2, p.Members);
            var f = rows.Single(r => r.Discipline == StandardMedals.Faltskytte);
            Assert.Equal(0, f.Brons);
            Assert.Equal(1, f.Silver);
            Assert.Equal(1, f.Members);
        }

        [Fact]
        public void Avvisade_medaljer_raknas_aldrig_och_rapporterade_visas_for_sig()
        {
            var awards = new[]
            {
                Award(1, StandardMedals.Precision, StandardMedals.Brons),
                Award(1, StandardMedals.Precision, StandardMedals.Brons, StandardMedals.StatusReported),
                Award(1, StandardMedals.Precision, StandardMedals.Silver, StandardMedals.StatusRejected),
            };
            var r = ClubStatsRules.MedalsByDiscipline(awards, new HashSet<int> { 1 }, d => d).Single();
            Assert.Equal(1, r.Brons);
            Assert.Equal(1, r.BronsUnverified);
            Assert.Equal(0, r.Silver);
            Assert.Equal(0, r.SilverUnverified);
        }

        [Fact]
        public void Poangen_ar_brons_1_och_silver_2_verifierat_och_ej_verifierat_var_for_sig()
        {
            var rows = new[]
            {
                new ClubStatsRules.MedalRow("A", "A", Brons: 3, BronsUnverified: 1, Silver: 2, SilverUnverified: 1, Members: 3),
                new ClubStatsRules.MedalRow("B", "B", Brons: 1, BronsUnverified: 0, Silver: 0, SilverUnverified: 0, Members: 1),
            };
            var (verified, unverified) = ClubStatsRules.Points(rows);
            Assert.Equal(3 + 4 + 1, verified);
            Assert.Equal(1 + 2, unverified);
        }

        [Fact]
        public void Disciplinerna_sorteras_med_flest_medaljer_forst()
        {
            var awards = new[]
            {
                Award(1, StandardMedals.Faltskytte, StandardMedals.Brons),
                Award(1, StandardMedals.Precision, StandardMedals.Brons),
                Award(2, StandardMedals.Precision, StandardMedals.Brons),
            };
            var rows = ClubStatsRules.MedalsByDiscipline(awards, new HashSet<int> { 1, 2 }, d => d);
            Assert.Equal(StandardMedals.Precision, rows[0].Discipline);
        }

        // ── Tävlar för ───────────────────────────────────────────────────────────────────────

        private static MemberStart Start(int member, int comp, int club = 0, int daysAgo = 1)
            => new(member, comp, club, Now.AddDays(-daysAgo));

        [Fact]
        public void Tavlar_for_klubben_betyder_anmalans_klubb_eller_ej_satt()
        {
            var starts = new[] { Start(1, 10, club: 5), Start(1, 11, club: 0), Start(1, 12, club: 9) };
            var mine = ClubStatsRules.StartsForClub(starts, 5).Select(s => s.CompetitionId).ToList();
            Assert.Equal(new[] { 10, 11 }, mine);
        }

        [Fact]
        public void Forsta_gangen_ar_de_utan_tidigare_start_som_tavlat_i_ar()
        {
            var yearStart = new DateTime(2026, 1, 1);
            var today = new DateTime(2026, 11, 29);
            var dates = new Dictionary<int, DateTime?>
            {
                [1] = new DateTime(2025, 6, 1),   // tidigare år
                [2] = new DateTime(2026, 3, 1),   // i år
                [3] = new DateTime(2026, 12, 20), // kommande, inte hållen
                [4] = null,                       // okänt datum
            };
            DateTime? DateOf(int id) => dates.GetValueOrDefault(id);
            var starts = new[]
            {
                Start(100, 2),            // bara i år → första gången
                Start(101, 1), Start(101, 2), // tävlade förut → inte första gången
                Start(102, 3),            // bara kommande → har inte tävlat än
                Start(103, 4),            // okänt datum → räknas inte
            };
            Assert.Equal(1, ClubStatsRules.FirstTimers(starts, DateOf, yearStart, today));
        }

        // ── Beröm ────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Berom_kraver_en_ny_toppvecka_med_minst_fem()
        {
            Assert.True(ClubStatsRules.TrainingPraise(new[] { 10, 12, 8, 14 }).Praise);
            Assert.False(ClubStatsRules.TrainingPraise(new[] { 10, 12, 8, 12 }).Praise);   // lika är inte bättre
            Assert.False(ClubStatsRules.TrainingPraise(new[] { 1, 2, 1, 4 }).Praise);       // för få
            Assert.False(ClubStatsRules.TrainingPraise(new[] { 9, 9 }).Praise);             // för kort historia
            var p = ClubStatsRules.TrainingPraise(new[] { 10, 24, 8, 31 });
            Assert.Equal((true, 31, 24), (p.Praise, p.Last, p.PreviousBest));
        }
    }
}
