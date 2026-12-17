using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingens nationella lista (steg 5): publicering ur datumet, rangordning och att bara godkända, oförändrade, kompletta kort kommer med.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalListRowsTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _out;
        public NationalListRowsTests(Xunit.Abstractions.ITestOutputHelper o) => _out = o;

        private const int Season = 2147480920, OtherSeason = 2147480921, Checker = 2147480930;
        private const int A = 2147480931, B = 2147480932, C = 2147480933, D = 2147480934, E = 2147480935;

        private static NationalListRow Row(int member, int total, int xs, string cls = "RT_C_1u") =>
            new(member, cls, 1, total, xs, 0, new[] { total }, 0);

        [Fact]
        public void Publicering_raknas_ur_datumet_och_gransen_ar_inklusive()
        {
            var at = new DateTime(2027, 6, 7, 0, 0, 0);
            Assert.False(NationalListRows.IsPublished(null, at.AddYears(5)));
            Assert.False(NationalListRows.IsPublished(at, at.AddSeconds(-1)));
            Assert.True(NationalListRows.IsPublished(at, at));
            Assert.True(NationalListRows.IsPublished(at, at.AddDays(30)));
        }

        [Fact]
        public void Rangordning_ar_poang_sedan_innertior_och_lika_delar_placering_per_klass()
        {
            var ranked = NationalListRows.Rank(new[]
            {
                Row(1, 280, 5), Row(2, 290, 1), Row(3, 280, 7), Row(4, 280, 5), Row(5, 100, 0),
                Row(6, 295, 9, "RT_C_2"),
            });
            int Place(int member) => ranked.Single(r => r.MemberId == member).Place;
            Assert.Equal(1, Place(2));
            Assert.Equal(2, Place(3));
            Assert.Equal(3, Place(1));
            Assert.Equal(3, Place(4));      // samma poäng och innertior: delad placering
            Assert.Equal(5, Place(5));      // nästa placering hoppar över
            Assert.Equal(1, Place(6));      // egen klass räknas för sig
        }

        [Fact]
        public void Vid_lika_poang_och_innertior_avgor_aterrakningen_fran_sista_serien()
        {
            static NationalListRow R(int member, params int[] series) => new(member, "RT_C_1u", 1, series.Sum(), 4, 0, series, 0);
            var ranked = NationalListRows.Rank(new[]
            {
                // Alla fem: 294 poäng och 4 innertior. Återräkningen läser serierna från sista och bakåt.
                R(1, 50, 48, 49, 47, 50, 50),      // bakifrån 50, 50, ...  -> bäst
                R(2, 49, 49, 49, 49, 49, 49),      // bakifrån 49, 49, 49, 49, 49, 49
                R(3, 49, 48, 49, 49, 49, 50),      // bakifrån 50, 49, 49, 49, 48, 49
                R(4, 48, 49, 49, 49, 49, 50),      // bakifrån 50, 49, 49, 49, 49, 48 -> före 3
                R(5, 49, 49, 49, 49, 49, 49),      // helt lika som 2: delad placering
            });
            int Place(int m) => ranked.Single(r => r.MemberId == m).Place;
            Assert.Equal(new[] { 1, 4, 3, 2, 5 }, ranked.Select(r => r.MemberId).ToArray());
            Assert.Equal(1, Place(1));
            Assert.Equal(2, Place(4));
            Assert.Equal(3, Place(3));
            Assert.Equal(4, Place(2));
            Assert.Equal(4, Place(5));            // helt lika serier: delad placering
        }

        private static int Host(SiteSqlFixture f, int season, int occasion) => f.Db.ExecuteScalar<int>(
            "INSERT INTO dbo.Competition ([Key], Name, CreateDate, UpdateDate, NationalSeasonId, NationalOccasionNo) VALUES (NEWID(), N'Test', SYSDATETIME(), SYSDATETIME(), @0, @1); SELECT CAST(SCOPE_IDENTITY() AS int);", season, occasion);

        private static void Card(SiteSqlFixture f, int host, int member, string cls, params string[] series)
        {
            for (var i = 0; i < series.Length; i++)
                f.Db.Execute(
                    "INSERT INTO dbo.PrecisionResultEntry (CompetitionId, SeriesNumber, MemberId, TeamNumber, Position, ShootingClass, Shots, EnteredBy, EnteredAt, LastModified) " +
                    "VALUES (@0, @1, @2, 0, 0, @3, @4, 0, SYSDATETIME(), SYSDATETIME())", host, i + 1, member, cls, series[i]);
        }

        private static string[] Full(string shots) => Enumerable.Repeat(shots, 6).ToArray();

        [SqlFact]
        public void Listan_innehaller_bara_godkanda_oforandrade_kompletta_kort_i_arets_tavlingar()
        {
            using var f = new SiteSqlFixture();
            var host1 = Host(f, Season, 1);
            var host2 = Host(f, Season, 2);                 // tillfälle 2: står inte i NationalClubHost men räknas
            var elsewhere = Host(f, OtherSeason, 1);        // ett annat år

            Card(f, host1, A, "RT_C_1u", Full("[\"10\",\"10\",\"9\",\"X\",\"8\"]"));   // godkänt, JSON-format som SaveResult skriver
            Card(f, host2, B, "RT_C_1u", Full("X X 10 10 9"));                           // godkänt på tillfälle 2
            Card(f, host1, C, "RT_C_1u", Full("10 10 10 10 10"));                        // väntar på kontroll
            Card(f, host1, D, "RT_C_1u", Full("10 10 10 10 9"));                         // godkänt, ändras sedan
            Card(f, host1, E, "RT_C_1u", new[] { "10 10 10 10 10", "10 10 10 10 10" });   // godkänt men bara två serier
            Card(f, elsewhere, A, "RT_C_1u", Full("10 10 10 10 10"));                    // godkänt men i ett annat år

            foreach (var (host, member) in new[] { (host1, A), (host2, B), (host1, D), (host1, E), (elsewhere, A) })
                Assert.True(NationalCardRows.Decide(f.Db, host, member, "RT_C_1u", true, Checker, "Olle", null).Ok);
            f.Db.Execute("UPDATE dbo.PrecisionResultEntry SET Shots = N'9 9 9 9 9' WHERE CompetitionId = @0 AND MemberId = @1 AND SeriesNumber = 3", host1, D);

            var list = NationalListRows.Load(f.Db, Season, 6);
            Assert.Equal(new[] { B, A }, list.Select(r => r.MemberId).ToArray());         // B: 6 × 49 = 294 (X = 10) före A: 6 × 47 = 282
            Assert.Equal(new[] { 1, 2 }, list.Select(r => r.Place).ToArray());
            var a = list.Single(r => r.MemberId == A);
            Assert.Equal(6 * 47, a.Total);                                                 // JSON-skotten räknas rätt
            Assert.Equal(6, a.Xs);
            Assert.DoesNotContain(list, r => r.MemberId is C or D or E);
        }

        /// <summary>Skalprov (planens steg 5: ~7 000 starter, ~42 000 serierader): läsningen ska vara en handfull frågor, inte en per klubb eller skytt.</summary>
        [SqlFact]
        public void Listan_med_sjutusen_godkanda_kort_laddas_pa_rimlig_tid()
        {
            using var f = new SiteSqlFixture();
            var hosts = Enumerable.Range(0, 300).Select(i => Host(f, Season, 1 + i % 3)).ToList();
            var classes = HpskSite.Models.NationalClasses.Precision.Take(7).Select(c => c.Id).ToArray();
            const int cards = 7000;
            var rnd = new Random(7);
            var entryRows = new List<string>(); var checkRows = new List<string>();
            for (var i = 0; i < cards; i++)
            {
                var host = hosts[i % hosts.Count]; var member = 2100000000 + i; var cls = classes[i % classes.Length];
                var series = Enumerable.Range(0, 6).Select(_ => string.Join(' ', Enumerable.Range(0, 5).Select(_ => rnd.Next(7, 11) == 10 && rnd.Next(3) == 0 ? "X" : rnd.Next(7, 11).ToString()))).ToList();
                for (var s = 0; s < 6; s++) entryRows.Add($"({host},{s + 1},{member},0,0,N'{cls}',N'{series[s]}',0,SYSDATETIME(),SYSDATETIME())");
                var hash = NationalCardRows.Hash(series.Select((x, k) => (k + 1, x)));
                checkRows.Add($"({host},{member},N'{cls}',N'Approved',N'{hash}',0,N'Test')");
            }
            foreach (var chunk in entryRows.Chunk(900))
                f.Db.Execute("INSERT INTO dbo.PrecisionResultEntry (CompetitionId, SeriesNumber, MemberId, TeamNumber, Position, ShootingClass, Shots, EnteredBy, EnteredAt, LastModified) VALUES " + string.Join(",", chunk));
            foreach (var chunk in checkRows.Chunk(900))
                f.Db.Execute("INSERT INTO dbo.NationalCardCheck (HostCompetitionId, MemberId, CardClass, Status, ResultHash, DecidedByMemberId, DecidedByName) VALUES " + string.Join(",", chunk));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var list = NationalListRows.Load(f.Db, Season, 6);
            sw.Stop();
            Assert.Equal(cards, list.Count);
            Assert.True(sw.ElapsedMilliseconds < 3000, $"Load tog {sw.ElapsedMilliseconds} ms");
            _out.WriteLine($"NationalListRows.Load: {cards} kort / {cards * 6} serier på {sw.ElapsedMilliseconds} ms");
        }

        [SqlFact]
        public void Ett_tillfalle_utan_rad_i_NationalClubHost_ar_en_vardtavling()
        {
            using var f = new SiteSqlFixture();
            var occasion = Host(f, Season, 2);
            var plain = f.Db.ExecuteScalar<int>("INSERT INTO dbo.Competition ([Key], Name, CreateDate, UpdateDate) VALUES (NEWID(), N'Vanlig', SYSDATETIME(), SYSDATETIME()); SELECT CAST(SCOPE_IDENTITY() AS int);");
            Assert.True(NationalCardCheckerRows.IsNationalHost(f.Db, occasion));
            Assert.False(NationalCardCheckerRows.IsNationalHost(f.Db, plain));
        }
    }
}
