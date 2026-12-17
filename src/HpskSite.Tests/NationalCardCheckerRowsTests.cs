using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingens kontrollant (steg 4, skiva 2): kontrollanten får inte leda tävlingen; valet är EN rad per värdtävling.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalCardCheckerRowsTests
    {
        private const int Host = 2147480921, Chief = 2147480922, Leader = 2147480923, Other = 2147480924, NotHost = 2147480925;

        [Fact]
        public void Skjutledare_och_tavlingsledare_kan_inte_vara_kontrollant()
        {
            var leaders = new HashSet<int> { Leader };
            Assert.False(NationalCardCheckerRows.Validate(Leader, leaders).Ok);
            Assert.False(NationalCardCheckerRows.Validate(0, leaders).Ok);
            Assert.True(NationalCardCheckerRows.Validate(Other, leaders).Ok);
        }

        [SqlFact]
        public void Valet_ersatter_det_gamla_och_ledarna_kommer_ur_namnda_ledare_och_rosterroller()
        {
            using var f = new SiteSqlFixture();
            Assert.Equal(0, NationalCardCheckerRows.Get(f.Db, Host));
            NationalCardCheckerRows.Set(f.Db, Host, Other);
            NationalCardCheckerRows.Set(f.Db, Host, Chief);
            Assert.Equal(Chief, NationalCardCheckerRows.Get(f.Db, Host));
            Assert.Equal(1, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0", Host));
            NationalCardCheckerRows.Clear(f.Db, Host);
            Assert.Equal(0, NationalCardCheckerRows.Get(f.Db, Host));

            // Ledare = den namngivna tävlingsledaren + rosterrader som skjutledare/tävlingsledning (inte andra roller).
            f.Db.Execute("INSERT INTO dbo.StaffAssignment (CompetitionId, MemberId, RoleKey, DisplayName, Status) VALUES (@0, @1, N'skjutledare', N'Skjutledaren', N'Planned')", Host, Leader);
            f.Db.Execute("INSERT INTO dbo.StaffAssignment (CompetitionId, MemberId, RoleKey, DisplayName, Status) VALUES (@0, @1, N'sekretariat', N'Sekreteraren', N'Planned')", Host, Other);
            var leaders = NationalCardCheckerRows.LeaderIds(f.Db, Host, new[] { Chief });
            Assert.Contains(Chief, leaders);
            Assert.Contains(Leader, leaders);
            Assert.DoesNotContain(Other, leaders);
        }

        [SqlFact]
        public void Bara_en_klubbs_vardtavling_ar_en_vard()
        {
            using var f = new SiteSqlFixture();
            f.Db.Execute("INSERT INTO dbo.NationalClubHost (NationalId, ClubId, DefaultCompetitionId) VALUES (2147480900, 2147480901, @0)", Host);
            Assert.True(NationalCardCheckerRows.IsNationalHost(f.Db, Host));
            Assert.False(NationalCardCheckerRows.IsNationalHost(f.Db, NotHost));
            Assert.False(NationalCardCheckerRows.IsNationalHost(f.Db, 0));
        }
    }
}
