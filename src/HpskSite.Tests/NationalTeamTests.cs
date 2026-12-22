using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens lag (steg 5): rena regler (utan databas) och SQL (HPSK_TEST_SQL, transaktion som rullas tillbaka).</summary>
    public class NationalTeamRulesTests
    {
        private static NationalTeamRules.Candidate Ok(int id) => new(id, true, true, null);
        private static Dictionary<int, NationalTeamRules.Candidate> Cands(params int[] ids) => ids.ToDictionary(i => i, Ok);
        private static NationalTeamKind A => NationalTeamRules.Kind("Precision", "A")!;

        [Fact]
        public void Eget_namn_ersatter_det_harledda_och_tomt_ger_forslaget()
        {
            Assert.Equal("Skarpa", NationalTeamRules.DisplayName("Haaplinge PK", A, "  Skarpa "));
            Assert.Equal("Haaplinge PK Lag A", NationalTeamRules.DisplayName("Haaplinge PK", A, "   "));
            Assert.Equal("Haaplinge PK Lag A", NationalTeamRules.DisplayName("Haaplinge PK", A, null));
            Assert.Equal("Skarpa Skyttar", NationalTeamRules.NormalizeName("Skarpa   Skyttar"));
        }

        [Fact]
        public void Namnet_far_inte_finnas_tva_ganger_i_foreningen_oavsett_versaler()
        {
            Assert.Null(NationalTeamRules.NameError("Skarpa", "Skarpa", new[] { "Haaplinge PK Lag B" }));
            Assert.NotNull(NationalTeamRules.NameError("skarpa", "skarpa", new[] { "Skarpa" }));
            // Ett eget namn kan inte heta som ett annat lags härledda namn.
            Assert.NotNull(NationalTeamRules.NameError("Haaplinge PK Lag B", "Haaplinge PK Lag B", new[] { "Haaplinge PK Lag B" }));
            Assert.NotNull(NationalTeamRules.NameError(new string('x', 61), new string('x', 61), Array.Empty<string>()));
        }

        [Fact]
        public void Fyra_lagtavlingar_i_ordning_och_damlaget_namnges_inte()
        {
            Assert.Equal(new[] { "A", "B", "C", "CDam" }, NationalTeamRules.Kinds.Select(k => k.Key));
            Assert.All(NationalTeamRules.Kinds.Where(k => k.Key != "CDam"), k => { Assert.True(k.Named); Assert.Equal(3, k.CoreMembers); Assert.Equal(2, k.MaxSpares); });
            Assert.False(NationalTeamRules.Kind("Precision", "CDam")!.Named);
            Assert.Equal("C", NationalTeamRules.Kind("Precision", "CDam")!.WeaponGroup);   // damlaget är vapengrupp C
            Assert.Null(NationalTeamRules.Kind("Precision", "Lagre"));                       // Lägre klasser anmäls inte
        }

        [Fact]
        public void Lagets_namn_harleds_ur_foreningen_och_lagtavlingen()
        {
            Assert.Equal("Haaplinge PK Lag A", NationalTeamRules.TeamName("Haaplinge PK", A));
            Assert.Equal("Haaplinge PK Lag C – Dam", NationalTeamRules.TeamName(" Haaplinge PK ", NationalTeamRules.Kind("Precision", "CDam")!));
        }

        [Fact]
        public void Fullt_lag_med_tva_reserver_godkanns_och_ofullstandigt_lag_sparas_anda()
        {
            Assert.Null(NationalTeamRules.Validate(A, new[] { 1, 2, 3, 4, 5 }, new[] { 4, 5 }, Cands(1, 2, 3, 4, 5)));
            Assert.Null(NationalTeamRules.Validate(A, new[] { 1 }, Array.Empty<int>(), Cands(1)));                       // ofullständigt: ändå sparat
            Assert.Null(NationalTeamRules.Validate(A, new[] { 1, 2, 3 }, Array.Empty<int>(), Cands(1, 2, 3)));         // utan reserver
            Assert.Equal(2, NationalTeamRules.Missing(A, 1));
            Assert.Equal(0, NationalTeamRules.Missing(A, 3));
            Assert.Equal(0, NationalTeamRules.Missing(NationalTeamRules.Kind("Precision", "CDam")!, 0));
        }

        [Fact]
        public void Fel_antal_och_fel_skyttar_vagras_med_en_text_som_kan_visas()
        {
            Assert.Contains("minst en", NationalTeamRules.Validate(A, Array.Empty<int>(), Array.Empty<int>(), Cands())!);
            Assert.Contains("högst 3 ordinarie", NationalTeamRules.Validate(A, new[] { 1, 2, 3, 4 }, Array.Empty<int>(), Cands(1, 2, 3, 4))!);
            Assert.Contains("högst 2 reserver", NationalTeamRules.Validate(A, new[] { 1, 2, 3, 4, 5, 6 }, new[] { 4, 5, 6 }, Cands(1, 2, 3, 4, 5, 6))!);
            Assert.Contains("två gånger", NationalTeamRules.Validate(A, new[] { 1, 1 }, Array.Empty<int>(), Cands(1))!);
            Assert.Contains("också vara vald", NationalTeamRules.Validate(A, new[] { 1 }, new[] { 9 }, Cands(1))!);
            Assert.Contains("minst en ordinarie", NationalTeamRules.Validate(A, new[] { 1, 2 }, new[] { 1, 2 }, Cands(1, 2))!);
        }

        [Fact]
        public void Skytt_som_inte_tavlar_for_foreningen_saknar_start_eller_redan_ingar_i_ett_lag_vagras()
        {
            var notClub = new Dictionary<int, NationalTeamRules.Candidate> { [1] = new(1, false, true, null) };
            Assert.Contains("tävlar inte för", NationalTeamRules.Validate(A, new[] { 1 }, Array.Empty<int>(), notClub)!);
            var noStart = new Dictionary<int, NationalTeamRules.Candidate> { [1] = new(1, true, false, null) };
            Assert.Contains("ingen start i vapengrupp A", NationalTeamRules.Validate(A, new[] { 1 }, Array.Empty<int>(), noStart)!);
            var blocked = new Dictionary<int, NationalTeamRules.Candidate> { [1] = new(1, true, true, "Åsa ingår redan i Haaplinge PK Lag B.") };
            Assert.Equal("Åsa ingår redan i Haaplinge PK Lag B.", NationalTeamRules.Validate(A, new[] { 1 }, Array.Empty<int>(), blocked));
            Assert.Contains("tävlar inte för", NationalTeamRules.Validate(A, new[] { 7 }, Array.Empty<int>(), Cands(1))!);   // okänd skytt
        }

        [Fact]
        public void Damlaget_namnges_inte_inga_skyttar_far_skickas_med()
        {
            var dam = NationalTeamRules.Kind("Precision", "CDam")!;
            Assert.Null(NationalTeamRules.Validate(dam, Array.Empty<int>(), Array.Empty<int>(), Cands()));
            Assert.Contains("namnges inte", NationalTeamRules.Validate(dam, new[] { 1 }, Array.Empty<int>(), Cands(1))!);
        }

        [Fact]
        public void Anmalan_av_lag_stanger_efter_forbundets_sista_dag_hela_dagen_men_inte_for_sajtadmin()
        {
            var n = new NationalCompetitionInfo { Status = "Open", PeriodStart = new DateTime(2027, 4, 24), PeriodEnd = new DateTime(2027, 6, 6), RegistrationClosesAt = new DateTime(2027, 4, 15, 23, 59, 59) };
            Assert.Null(NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 15, 23, 0, 0)));
            var utanPeriod = new NationalCompetitionInfo { Status = "Open" };   // visad men datum meddelas: inga lag än
            Assert.Equal("Anmälan har inte öppnat. Datum meddelas.", NationalTeamRules.ClosedText(utanPeriod, new DateTime(2027, 4, 1)));
            Assert.Null(NationalTeamRules.ClosedText(utanPeriod, new DateTime(2027, 4, 1), isSiteAdmin: true));
            Assert.Equal("Anmälan av lag stängde 15 apr 2027.", NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 16, 0, 1, 0)));
            Assert.Null(NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 20), isSiteAdmin: true));
            n.Status = "Closed";
            Assert.StartsWith("Anmälan av lag stängde", NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 1))!);
            n.Status = "Published";
            Assert.StartsWith("Anmälan av lag stängde", NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 1))!);
            n.Status = "Draft";
            Assert.Equal("Anmälan har inte öppnat.", NationalTeamRules.ClosedText(n, new DateTime(2027, 4, 1)));
            n.Status = "Open"; n.RegistrationClosesAt = null;
            Assert.Null(NationalTeamRules.ClosedText(n, new DateTime(2027, 12, 1)));   // utan satt dag är den öppen så länge läget är Open
        }

        [Fact]
        public void Lagavgiften_och_antalet_lagstarter()
        {
            Assert.Equal("Lagavgiften är 70 kr. Klubben betalar den till förbundet tillsammans med skyttarnas anmälningar (se Att betala till förbundet).", NationalTeamRules.FeeSentence(70));
            Assert.Null(NationalTeamRules.FeeSentence(null));
            Assert.Null(NationalTeamRules.FeeSentence(0));
            Assert.Equal(3, NationalTeamRules.FeeUnits("Precision", new[] { "A", "C", "CDam" }));   // damlaget är en lagstart
            Assert.Equal(0, NationalTeamRules.FeeUnits("Precision", new[] { "Lagre" }));            // lägre klasser kostar inget
        }
    }

    [Collection(SiteSqlCollection.Name)]
    public class NationalTeamSqlTests
    {
        private const int Nat = 2147480801, Club = 2147480802, M1 = 2147480811, M2 = 2147480812, M3 = 2147480813;

        [SqlFact]
        public void Ett_lag_per_forening_och_lagtavling_och_skyttarna_ligger_i_ordning()
        {
            using var f = new SiteSqlFixture();
            var id = NationalTeamRows.Create(f.Db, Nat, Club, "A", new[] { M1, M2, M3 }, new[] { M2 });
            Assert.True(id > 0);
            Assert.Equal(0, NationalTeamRows.Create(f.Db, Nat, Club, "A", new[] { M1 }, Array.Empty<int>()));        // samma förening och lagtävling
            Assert.True(NationalTeamRows.Create(f.Db, Nat, Club, "B", new[] { M1 }, Array.Empty<int>()) > 0);        // annan lagtävling går bra

            var ms = NationalTeamRows.Members(f.Db, new[] { id });
            Assert.Equal(new[] { M1, M3, M2 }, ms.Select(m => m.MemberId));                                           // ordinarie först, reserven sist
            Assert.Equal(new[] { false, false, true }, ms.Select(m => m.IsSpare));

            NationalTeamRows.ReplaceMembers(f.Db, id, new[] { M3 }, Array.Empty<int>());
            Assert.Equal(new[] { M3 }, NationalTeamRows.Members(f.Db, new[] { id }).Select(m => m.MemberId));
        }

        [SqlFact]
        public void Borttaget_lag_tar_med_sina_skyttar_och_skyttens_lag_slas_upp_per_vapengrupp()
        {
            using var f = new SiteSqlFixture();
            var a = NationalTeamRows.Create(f.Db, Nat, Club, "A", new[] { M1, M2 }, Array.Empty<int>());
            var c = NationalTeamRows.Create(f.Db, Nat, Club, "C", new[] { M1 }, Array.Empty<int>());
            var teams = NationalTeamRows.MemberTeams(f.Db, Nat, new[] { M1, M2 });
            Assert.Equal(3, teams.Count);
            Assert.Contains((M1, c, "C"), teams);

            NationalTeamRows.Delete(f.Db, a);
            Assert.Empty(NationalTeamRows.Members(f.Db, new[] { a }));
            Assert.Equal(1, NationalTeamRows.MemberTeams(f.Db, Nat, new[] { M1, M2 }).Count);
            Assert.Empty(NationalTeamRows.MemberTeams(f.Db, Nat, Array.Empty<int>()));
        }

        [SqlFact]
        public void Lagen_listas_i_lagtavlingarnas_ordning_och_damlaget_har_inga_skyttar()
        {
            using var f = new SiteSqlFixture();
            NationalTeamRows.Create(f.Db, Nat, Club, "CDam", Array.Empty<int>(), Array.Empty<int>());
            NationalTeamRows.Create(f.Db, Nat, Club, "C", new[] { M1 }, Array.Empty<int>());
            NationalTeamRows.Create(f.Db, Nat, Club, "A", new[] { M1 }, Array.Empty<int>());
            Assert.Equal(new[] { "A", "C", "CDam" }, NationalTeamRows.Teams(f.Db, Nat).Select(t => t.TeamKind));
            Assert.Equal(3, NationalTeamRows.Teams(f.Db, Nat, Club).Count);
            Assert.Empty(NationalTeamRows.Teams(f.Db, Nat, Club + 1));
        }
    }
}
