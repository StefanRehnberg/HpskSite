using HpskSite.Services.Registrations;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Rikstävlingen K1 mot den riktiga databasen (HPSK_TEST_SQL, transaktion som rullas tillbaka): en skytt kan ha en vapengrupp hos EN värd.
    /// Unik-nyckeln <c>UX_NationalStart_NationalMemberGroup</c> är det som håller; släpps den ska provet falla.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalStartSqlTests
    {
        private const int Member = 2147480901;

        private static int NewCompetition(SiteSqlFixture f, int nationalSeasonId) => f.Db.ExecuteScalar<int>(@"
INSERT INTO dbo.Competition ([Key], Name, CreateDate, UpdateDate, NationalSeasonId, NationalOccasionNo)
VALUES (NEWID(), 'ZZ NationalStart-prov', SYSDATETIME(), SYSDATETIME(), @0, IIF(@0 > 0, 1, 0));
SELECT CAST(SCOPE_IDENTITY() AS int);", nationalSeasonId);

        private static int Rows(SiteSqlFixture f, int competitionId) =>
            f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalStart WHERE HostCompetitionId = @0 AND MemberId = @1", competitionId, Member);

        [SqlFact]
        public void Samma_vapengrupp_hos_tva_varden_ger_unik_krock_men_efter_avanmalan_gar_det()
        {
            using var f = new SiteSqlFixture();
            var a = NewCompetition(f, 1);
            var b = NewCompetition(f, 1);

            SqlRegistrationStore.ProjectNationalStarts(f.Db, a, Member, new[] { "RT_C_2" });
            Assert.Equal(1, Rows(f, a));

            var ex = Assert.Throws<SqlException>(() => SqlRegistrationStore.ProjectNationalStarts(f.Db, b, Member, new[] { "RT_C_2" }));
            Assert.Contains("UX_NationalStart_NationalMemberGroup", ex.Message);
            Assert.Equal(0, Rows(f, b));

            // Annan vapengrupp hos B är tillåten.
            SqlRegistrationStore.ProjectNationalStarts(f.Db, b, Member, new[] { "RT_B_3" });
            Assert.Equal(1, Rows(f, b));

            // Avanmälan hos A (tom klasslista) frigör gruppen.
            SqlRegistrationStore.ProjectNationalStarts(f.Db, a, Member, new string[0]);
            Assert.Equal(0, Rows(f, a));
            SqlRegistrationStore.ProjectNationalStarts(f.Db, b, Member, new[] { "RT_C_2", "RT_B_3" });
            Assert.Equal(2, Rows(f, b));
        }

        [SqlFact]
        public void Vardanspraket_ar_idempotent_och_id_sparas()
        {
            using var f = new SiteSqlFixture();
            const int nat = 2147480777, club = 2147480778;

            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.ClaimHost(f.Db, nat, club));
            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.ClaimHost(f.Db, nat, club));   // andra anspråket skapar ingen ny rad
            Assert.Equal(1, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubId = @1", nat, club));
            Assert.Contains(club, HpskSite.Services.Competitions.NationalHostRows.HostsWithoutCompetition(f.Db, nat));

            HpskSite.Services.Competitions.NationalHostRows.MarkCreating(f.Db, nat, club);
            Assert.NotNull(f.Db.ExecuteScalar<DateTime?>("SELECT CreatingAt FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubId = @1", nat, club));

            HpskSite.Services.Competitions.NationalHostRows.SetDefaultCompetition(f.Db, nat, club, 4242);
            Assert.Equal(4242, HpskSite.Services.Competitions.NationalHostRows.ClaimHost(f.Db, nat, club));
            Assert.Null(f.Db.ExecuteScalar<DateTime?>("SELECT CreatingAt FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubId = @1", nat, club));
            Assert.DoesNotContain(club, HpskSite.Services.Competitions.NationalHostRows.HostsWithoutCompetition(f.Db, nat));
        }

        [SqlFact]
        public void Klubbens_paslag_sparas_per_klubb_och_klubbens_starter_raknas_over_alla_tillfallen()
        {
            using var f = new SiteSqlFixture();
            const int nat = 2147480611, club = 2147480612, otherClub = 2147480613;
            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.Surcharge(f.Db, nat, club));   // ingen rad = inget påslag

            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.SetSurcharge(f.Db, nat, club, 30));   // svarar det tidigare påslaget
            Assert.Equal(30, HpskSite.Services.Competitions.NationalHostRows.Surcharge(f.Db, nat, club));
            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.Surcharge(f.Db, nat, otherClub));   // en annan klubbs påslag är inte detta
            Assert.Equal(30, HpskSite.Services.Competitions.NationalHostRows.SetSurcharge(f.Db, nat, club, 0));
            Assert.Equal(0, HpskSite.Services.Competitions.NationalHostRows.Surcharge(f.Db, nat, club));
            Assert.Empty(HpskSite.Services.Competitions.NationalHostRows.Surcharges(f.Db, nat));   // 0 lagras som NULL och räknas inte

            // Klubbens starter: en per skytt och vapengrupp, hos klubbens alla tillfällen, aldrig en annan klubbs.
            var occasion1 = NewHost(f, nat, club, 1);
            var occasion2 = NewHost(f, nat, club, 2);
            var foreign = NewHost(f, nat, otherClub, 1);
            // Stefan 2026-12-19: en start = en skytt i EN klass per vapengrupp. Tre grupper (C, A, AM) plus en AP hos ett annat tillfalle = 4 starter.
            Register(f, occasion1, Member, "RT_C_2", "RT_A_2", "RT_A_M_3");
            Register(f, occasion2, Member + 2, "RT_A_P_1u");
            Register(f, occasion2, Member + 3, "RT_C_2");   // en avanmäld (inaktiv) anmälan räknas inte
            f.Db.Execute("UPDATE dbo.CompetitionRegistration SET IsActive = 0 WHERE CompetitionId = @0 AND MemberId = @1", occasion2, Member + 3);
            Register(f, foreign, Member + 1, "RT_C_2");
            Assert.Equal(4, HpskSite.Services.Competitions.NationalHostRows.ClubStarts(f.Db, nat, club));
            Assert.Equal(1, HpskSite.Services.Competitions.NationalHostRows.ClubStarts(f.Db, nat, otherClub));
            Assert.Equal(400, HpskSite.Services.Competitions.NationalFeeRules.PayableToFederation(4, 100));   // 4 × förbundets 100 kr, påslaget ingår inte
        }

        private static void Register(SiteSqlFixture f, int competitionId, int memberId, params string[] classKeys)
        {
            var id = f.Db.ExecuteScalar<int>(@"
INSERT INTO dbo.CompetitionRegistration (CompetitionId, MemberId, RegistrationDate, CreatedDate, UpdatedDate)
VALUES (@0, @1, SYSDATETIME(), SYSDATETIME(), SYSDATETIME());
SELECT CAST(SCOPE_IDENTITY() AS int);", competitionId, memberId);
            for (var i = 0; i < classKeys.Length; i++)
                f.Db.Execute("INSERT INTO dbo.CompetitionRegistrationClass (RegistrationId, SortOrder, ClassKey) VALUES (@0, @1, @2)", id, i, classKeys[i]);
        }

        private static int NewHost(SiteSqlFixture f, int nationalId, int clubId, int occasion) => f.Db.ExecuteScalar<int>(@"
INSERT INTO dbo.Competition ([Key], Name, CreateDate, UpdateDate, ClubId, NationalSeasonId, NationalOccasionNo)
VALUES (NEWID(), 'ZZ NationalFee-prov', SYSDATETIME(), SYSDATETIME(), @0, @1, @2);
SELECT CAST(SCOPE_IDENTITY() AS int);", clubId, nationalId, occasion);

        [SqlFact]
        public void Flytt_starter_klass_och_lasning_laser_ratt_rader()
        {
            using var f = new SiteSqlFixture();
            const int nat = 2147480801, club = 2147480802;
            var host = NewCompetition(f, nat);
            HpskSite.Services.Competitions.NationalHostRows.ClaimHost(f.Db, nat, club);
            HpskSite.Services.Competitions.NationalHostRows.SetDefaultCompetition(f.Db, nat, club, host);
            SqlRegistrationStore.ProjectNationalStarts(f.Db, host, Member, new[] { "RT_C_2", "RT_B_3" });

            var starts = HpskSite.Services.Competitions.NationalEntryRows.StartsFor(f.Db, nat, Member);
            Assert.Equal(2, starts.Count);
            Assert.All(starts, s => { Assert.Equal(host, s.HostCompetitionId); Assert.Equal(club, s.HostClubId); });
            Assert.Equal("RT_C_2", HpskSite.Services.Competitions.NationalEntryRows.ClassForGroup(f.Db, nat, Member, "C"));
            Assert.Null(HpskSite.Services.Competitions.NationalEntryRows.ClassForGroup(f.Db, nat, Member, "A"));

            // Inmatad serie hos värden = låst; utan resultatrad = öppet.
            Assert.False(HpskSite.Services.Competitions.NationalEntryRows.SeriesEntered(f.Db, host, Member));
            f.Db.Execute("INSERT INTO dbo.PrecisionResultEntry (CompetitionId, SeriesNumber, MemberId, TeamNumber, Position, ShootingClass, Shots, EnteredBy, EnteredAt, LastModified) VALUES (@0, 1, @1, 0, 0, 'RT_C_2', '', 0, SYSDATETIME(), SYSDATETIME())", host, Member);
            Assert.True(HpskSite.Services.Competitions.NationalEntryRows.SeriesEntered(f.Db, host, Member));
        }

        [Fact]
        public void Vardtavlingens_namn_bar_klubben()
        {
            // Namnet bär den KORTADE klubben (ClubNameHelper): "Pistolskytteförening" blir "PSF".
            Assert.Equal("Hemortens Precision 2027 – Halmstad Snöstorp PSF",
                HpskSite.Services.Competitions.NationalHostService.HostName("Hemortens Precision 2027", "Halmstad Snöstorp Pistolskytteförening"));
            Assert.Equal("Rikstävlingen Precision 2027 – Haaplinge PK",
                HpskSite.Services.Competitions.NationalHostService.HostName("Rikstävlingen Precision 2027", "Haaplinge PK"));
            Assert.Equal("Rikstävlingen Precision 2027", HpskSite.Services.Competitions.NationalHostService.HostName("Rikstävlingen Precision 2027", " "));
        }

        [SqlFact]
        public void Vanlig_tavling_projiceras_inte_och_vardraden_syns_inte_i_standardlistan()
        {
            using var f = new SiteSqlFixture();
            var ordinary = NewCompetition(f, 0);
            var host = NewCompetition(f, 1);

            SqlRegistrationStore.ProjectNationalStarts(f.Db, ordinary, Member, new[] { "RT_C_2" });
            Assert.Equal(0, Rows(f, ordinary));

            // Samma filter som SqlCompetitionStore.List utan includeNational.
            var visible = f.Db.Fetch<int>("SELECT Id FROM dbo.Competition WHERE Id IN (@0, @1) AND NationalSeasonId = 0", ordinary, host);
            Assert.Equal(new[] { ordinary }, visible);
        }
    }
}
