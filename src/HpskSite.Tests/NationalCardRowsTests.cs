using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingens skjutkortskontroll (steg 4): rena regler och SQL. Resultat visas bara när kontrollanten godkänt och inget ändrats sedan.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalCardRowsTests
    {
        private const int Shooter = 2147480911, Checker = 2147480912, Host = 2147480913;

        private static readonly (int, string)[] Card = { (1, "X 10 9 9 8"), (2, "10 10 10 9 9") };

        [Fact]
        public void Kontrollsumman_ar_stabil_oberoende_av_ordning_och_ändras_med_ett_skott()
        {
            Assert.Equal(NationalCardRows.Hash(Card), NationalCardRows.Hash(Card.Reverse()));
            Assert.NotEqual(NationalCardRows.Hash(Card), NationalCardRows.Hash(new[] { (1, "X 10 9 9 7"), (2, "10 10 10 9 9") }));
            Assert.NotEqual(NationalCardRows.Hash(Card), NationalCardRows.Hash(new[] { (1, "X 10 9 9 8") }));
        }

        [Theory]
        [InlineData("[\"10\",\"9\",\"9\",\"X\",\"8\"]", 46, 1, "10 9 9 X 8")]   // så lagrar SaveResult serierna (JSON-array)
        [InlineData("X 10 9 9 8", 46, 1, "X 10 9 9 8")]
        [InlineData("10,9,9,X,8", 46, 1, "10 9 9 X 8")]
        [InlineData(null, 0, 0, "")]
        public void Skotten_laser_bade_SaveResults_JSON_och_text(string? shots, int sum, int xs, string text)
        {
            Assert.Equal(sum, NationalCardRows.SumOf(shots));
            Assert.Equal(xs, NationalCardRows.XOf(shots));
            Assert.Equal(text, NationalCardRows.Text(shots));
        }

        [SqlFact]
        public void Beslut_pa_ett_kort_som_ändrats_sedan_kontrollanten_tittade_vagras()
        {
            using var f = new SiteSqlFixture();
            Enter(f, 1, "X 10 9 9 8");
            var seen = NationalCardRows.Cards(f.Db, Host).Single().ResultHash;
            f.Db.Execute("UPDATE dbo.PrecisionResultEntry SET Shots = N'10 10 10 10 10' WHERE CompetitionId = @0 AND MemberId = @1", Host, Shooter);

            Assert.False(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", true, Checker, "Olle", null, seen).Ok);
            Assert.Equal(0, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalCardCheck WHERE HostCompetitionId = @0", Host));
            var now = NationalCardRows.Cards(f.Db, Host).Single().ResultHash;
            Assert.True(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", true, Checker, "Olle", null, now).Ok);
        }

        [Theory]
        [InlineData(null, null, NationalCardState.Pending)]
        [InlineData("Approved", "AA", NationalCardState.Approved)]
        [InlineData("Approved", "BB", NationalCardState.Pending)]   // ändrat efter godkännandet: dolt igen
        [InlineData("Rejected", "AA", NationalCardState.Rejected)]
        [InlineData("Rejected", "BB", NationalCardState.Pending)]   // rättat: väntar på ny kontroll
        public void Lagets_regler(string? status, string? stored, NationalCardState expected) =>
            Assert.Equal(expected, NationalCardRows.StateOf(status, stored, "AA"));

        private static void Enter(SiteSqlFixture f, int series, string shots, string cls = "RT_C_1u") => f.Db.Execute(
            "INSERT INTO dbo.PrecisionResultEntry (CompetitionId, SeriesNumber, MemberId, TeamNumber, Position, ShootingClass, Shots, EnteredBy, EnteredAt, LastModified) " +
            "VALUES (@0, @1, @2, 0, 0, @3, @4, 0, SYSDATETIME(), SYSDATETIME())", Host, series, Shooter, cls, shots);

        [SqlFact]
        public void Godkannande_visar_kortet_en_andring_doljer_det_igen_och_avvisning_kraver_orsak()
        {
            using var f = new SiteSqlFixture();
            Enter(f, 1, "X 10 9 9 8"); Enter(f, 2, "10 10 10 9 9");

            Assert.Equal(NationalCardState.Pending, NationalCardRows.Cards(f.Db, Host).Single().State);
            Assert.Empty(NationalCardRows.ApprovedCards(f.Db, Host));

            Assert.False(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", true, Shooter, "Skytten", null).Ok);        // eget kort
            Assert.False(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", false, Checker, "Olle", " ").Ok);          // avvisa utan orsak
            Assert.False(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_9x", true, Checker, "Olle", null).Ok);          // kortet finns inte

            Assert.True(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", true, Checker, "Olle", null).Ok);
            Assert.Equal(NationalCardState.Approved, NationalCardRows.Cards(f.Db, Host).Single().State);
            Assert.Contains((Shooter, NationalCardRows.Norm("RT_C_1u")), NationalCardRows.ApprovedCards(f.Db, Host));

            // Resultatet ändras efter godkännandet: kortet är dolt igen.
            f.Db.Execute("UPDATE dbo.PrecisionResultEntry SET Shots = N'10 10 10 10 10' WHERE CompetitionId = @0 AND MemberId = @1 AND SeriesNumber = 2", Host, Shooter);
            Assert.Equal(NationalCardState.Pending, NationalCardRows.Cards(f.Db, Host).Single().State);
            Assert.Empty(NationalCardRows.ApprovedCards(f.Db, Host));

            // Avvisa med orsak: "Att rätta"; ett nytt beslut ersätter det gamla (en rad per kort).
            Assert.True(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", false, Checker, "Olle", "Serie 2 stämmer inte med kortet").Ok);
            var card = NationalCardRows.Cards(f.Db, Host).Single();
            Assert.Equal(NationalCardState.Rejected, card.State);
            Assert.Equal("Serie 2 stämmer inte med kortet", card.Reason);
            Assert.True(NationalCardRows.Decide(f.Db, Host, Shooter, "RT_C_1u", true, Checker, "Olle", null).Ok);
            Assert.Equal(1, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalCardCheck WHERE HostCompetitionId = @0", Host));
            Assert.Equal(NationalCardState.Approved, NationalCardRows.Cards(f.Db, Host).Single().State);
        }

        [SqlFact]
        public void Klassnamn_med_och_utan_blanksteg_ar_samma_kort()
        {
            using var f = new SiteSqlFixture();
            Enter(f, 1, "10 10 10 10 10", "C 1");
            Assert.True(NationalCardRows.Decide(f.Db, Host, Shooter, "C1", true, Checker, "Olle", null).Ok);
            Assert.Equal(NationalCardState.Approved, NationalCardRows.Cards(f.Db, Host).Single().State);
        }
    }
}
