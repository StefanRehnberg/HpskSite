using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Resultatlistans grind (steg 4, skiva 4): på en rikstävlingsvärd bara godkända och oförändrade kort; annars oförändrat.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalCardResultGateTests
    {
        private const int Host = 2147480931, Anna = 2147480932, Bo = 2147480933, Checker = 2147480934, Plain = 2147480935;

        private static void Enter(SiteSqlFixture f, int comp, int member, string cls, int series, string shots) => f.Db.Execute(
            "INSERT INTO dbo.PrecisionResultEntry (CompetitionId, SeriesNumber, MemberId, TeamNumber, Position, ShootingClass, Shots, EnteredBy, EnteredAt, LastModified) " +
            "VALUES (@0, @1, @2, 0, 0, @3, @4, 0, SYSDATETIME(), SYSDATETIME())", comp, series, member, cls, shots);

        private static List<PrecisionResultEntry> Rows(SiteSqlFixture f, int comp) =>
            f.Db.Fetch<PrecisionResultEntry>("SELECT * FROM dbo.PrecisionResultEntry WHERE CompetitionId = @0", comp);

        [Fact]
        public void Filtret_behaller_bara_godkanda_kort_och_jamfor_klassen_utan_blanksteg()
        {
            var rows = new[] { (Anna, "C 1"), (Bo, "C1"), (Bo, "B1") };
            var approved = new HashSet<(int, string)> { (Anna, "C1") };
            Assert.Equal(new[] { (Anna, "C 1") }, NationalCardResultGate.Filter(rows, approved, r => r.Item1, r => r.Item2));
        }

        [SqlFact]
        public void Pa_en_vard_visas_bara_godkanda_kort_en_andring_doljer_dem_igen_och_en_vanlig_tavling_ar_orord()
        {
            using var f = new SiteSqlFixture();
            f.Db.Execute("INSERT INTO dbo.NationalClubHost (NationalId, ClubId, DefaultCompetitionId) VALUES (2147480900, 2147480901, @0)", Host);
            Enter(f, Host, Anna, "RT_C_1u", 1, "10 10 10 9 9"); Enter(f, Host, Bo, "RT_C_1u", 1, "9 9 9 9 9");
            Enter(f, Plain, Anna, "RT_C_1u", 1, "10 10 10 9 9");

            // Inget godkänt: listan på värden är tom, men en vanlig tävling rörs inte.
            Assert.Empty(NationalCardResultGate.OnlyApprovedIfNationalHost(f.Db, Host, Rows(f, Host)));
            Assert.Single(NationalCardResultGate.OnlyApprovedIfNationalHost(f.Db, Plain, Rows(f, Plain)));

            Assert.True(NationalCardRows.Decide(f.Db, Host, Anna, "RT_C_1u", true, Checker, "Olle", null).Ok);
            Assert.Equal(new[] { Anna }, NationalCardResultGate.OnlyApprovedIfNationalHost(f.Db, Host, Rows(f, Host)).Select(r => r.MemberId));

            // Avvisat räknas inte som visat.
            Assert.True(NationalCardRows.Decide(f.Db, Host, Bo, "RT_C_1u", false, Checker, "Olle", "Serie 1 stämmer inte").Ok);
            Assert.Equal(new[] { Anna }, NationalCardResultGate.OnlyApprovedIfNationalHost(f.Db, Host, Rows(f, Host)).Select(r => r.MemberId));

            // Ändras Annas serie efter godkännandet är hon dold igen.
            f.Db.Execute("UPDATE dbo.PrecisionResultEntry SET Shots = N'10 10 10 10 10' WHERE CompetitionId = @0 AND MemberId = @1", Host, Anna);
            Assert.Empty(NationalCardResultGate.OnlyApprovedIfNationalHost(f.Db, Host, Rows(f, Host)));
        }
    }
}
