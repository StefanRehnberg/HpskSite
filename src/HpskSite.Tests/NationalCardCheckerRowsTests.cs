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
        public void Flera_kontrollanter_kan_laggas_till_och_tas_bort_och_ledarna_kommer_ur_namnda_ledare_och_rosterroller()
        {
            using var f = new SiteSqlFixture();
            Assert.Empty(NationalCardCheckerRows.List(f.Db, Host));
            Assert.False(NationalCardCheckerRows.IsChecker(f.Db, Host, Other));
            NationalCardCheckerRows.Add(f.Db, Host, Other);
            NationalCardCheckerRows.Add(f.Db, Host, Chief);
            NationalCardCheckerRows.Add(f.Db, Host, Chief);   // idempotent
            Assert.Equal(new[] { Other, Chief }.OrderBy(x => x), NationalCardCheckerRows.List(f.Db, Host).OrderBy(x => x));   // båda är kontrollanter (Stefan 2026-12-19)
            Assert.True(NationalCardCheckerRows.IsChecker(f.Db, Host, Other));
            Assert.True(NationalCardCheckerRows.IsChecker(f.Db, Host, Chief));
            Assert.False(NationalCardCheckerRows.IsChecker(f.Db, Host, Leader));
            Assert.False(NationalCardCheckerRows.IsChecker(f.Db, Host, 0));
            Assert.False(NationalCardCheckerRows.IsChecker(f.Db, NotHost, Other));   // en annan tävlings kontrollant är ingen här
            NationalCardCheckerRows.Remove(f.Db, Host, Other);
            Assert.False(NationalCardCheckerRows.IsChecker(f.Db, Host, Other));
            Assert.True(NationalCardCheckerRows.IsChecker(f.Db, Host, Chief));
            NationalCardCheckerRows.Clear(f.Db, Host);
            Assert.Empty(NationalCardCheckerRows.List(f.Db, Host));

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
