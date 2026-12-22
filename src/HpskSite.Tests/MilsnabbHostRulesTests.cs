using HpskSite.Models;
using HpskSite.Models.Competitions;
using HpskSite.Services.Competitions;
using HpskSite.Services.Registrations;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens Militär snabbmatch: klasser, starter, regler, sortering, listor och lag.</summary>
    public class MilsnabbHostRulesTests
    {
        private const string Ms = "MilSnabb";

        private static CompetitionInfo Host => new() { NationalSeasonId = 7, CompetitionType = "Milsnabb" };

        [Fact]
        public void Klasser_slas_aldrig_samman_pa_en_vardtavling_i_militar_snabbmatch()
        {
            Assert.False(NationalDisciplines.MergingApplies(7, "Milsnabb"));
            Assert.True(NationalDisciplines.MergingApplies(0, "Milsnabb"));
            Assert.False(NationalDisciplines.MergingApplies(0, "MagnumPrecision"));
            Assert.True(NationalDisciplines.MergingApplies(7, "Precision"));
        }

        [Fact]
        public void Klasserna_ar_registrets_egna_i_A_AOpt_B_C_och_R_och_inget_annat()
        {
            Assert.Equal(new[] { WeaponClass.A, WeaponClass.A_Opt, WeaponClass.B, WeaponClass.C, WeaponClass.R },
                NationalStartClasses.Milsnabb.Select(c => c.Weapon).Distinct());
            Assert.All(NationalStartClasses.Milsnabb, c => Assert.False(c.IsRiksClass));
            foreach (var id in new[] { "A1", "A_opt_2", "B3", "C1", "C2_Dam", "C_Jun", "C_Vet_Y", "C_Vet_A", "R1" })
                Assert.NotNull(NationalStartClasses.Resolve(Ms, id));
            foreach (var id in new[] { "M1", "A_m_1", "C_1u", "L1", "" })
                Assert.Null(NationalStartClasses.Resolve(Ms, id));
        }

        [Fact]
        public void En_start_per_vapengrupp_och_alla_C_klasser_delar_en_start()
        {
            var starts = NationalStartProjection.Project(new[] { "A1", "C1", "C_Vet_Y", "R2", "M1" }, Ms);
            Assert.Equal(new[] { ("A", "A1"), ("C", "C1"), ("R", "R2") }, starts.Select(s => (s.StartSlot, s.ClassKey)));
        }

        [Fact]
        public void Vardtavlingen_vagrar_tva_klasser_i_samma_grupp_och_frammande_klasser()
        {
            Assert.Null(CompetitionClassMenu.Refusal(Host, new[] { "A1", "A_opt_1", "B1", "C1_Dam", "R1" }));
            Assert.Contains("vapengrupp", CompetitionClassMenu.Refusal(Host, new[] { "C1", "C_Jun" }));
            Assert.Contains("finns inte", CompetitionClassMenu.Refusal(Host, new[] { "M1" }));
            Assert.Contains("finns inte", CompetitionClassMenu.Refusal(Host, new[] { "C_1u" }));
        }

        [Fact]
        public void Reglerna_har_tolv_serier_bara_for_militar_snabbmatch()
        {
            Assert.Equal(12, NationalRules.For(2027, Ms)!.Series);
            Assert.Equal(600, NationalRules.For(2027, Ms)!.MaxPoints);
            Assert.Equal(2, NationalRules.For(2027, Ms)!.CountBackSeries);
            Assert.Equal(6, NationalRules.For(2027, "Precision")!.Series);
            Assert.Equal(6, NationalRules.For(2027, "Magnumprecision")!.Series);
            Assert.Null(NationalRules.For(2028, Ms));
        }

        [Fact]
        public void Inga_speglar_skickas_in_aven_nar_klass_id_ar_detsamma_som_i_Precision()
        {
            Assert.NotNull(NationalMirrorLimits.ForClassId(2027, "C2", "Precision"));
            Assert.Null(NationalMirrorLimits.ForClassId(2027, "C2", Ms));
            Assert.False(NationalMirrorLimits.MustSendClassId(2027, "C2", 600, Ms));
        }

        [Fact]
        public void Lika_poang_avgors_pa_de_tio_sista_skotten_inte_pa_sista_serien()
        {
            // Samma totalsumma. A har bäst SISTA serie, B har bäst sista TIO skott (serie 11 + 12).
            var a = new[] { 45, 45, 45, 45, 45, 45, 45, 45, 45, 45, 40, 50 };
            var b = new[] { 45, 45, 45, 45, 45, 45, 45, 45, 40, 44, 47, 49 };
            Assert.Equal(a.Sum(), b.Sum());
            Assert.True(NationalListRows.CountBack(a, b, 1) > 0);   // Precisionsregeln: sista serien
            Assert.True(NationalListRows.CountBack(a, b, 2) < 0);   // J.6.11.2.1: serie 11 + 12

            var rows = new[] { new NationalListRow(1, "C1", 1, a.Sum(), 0, 0, a, 0), new NationalListRow(2, "C1", 1, b.Sum(), 0, 0, b, 0) };
            Assert.Equal(2, NationalListRows.Rank(rows, 2)[0].MemberId);
            // Fler innertior går före återräkningen.
            var withX = new[] { rows[0] with { Xs = 3 }, rows[1] with { Xs = 2 } };
            Assert.Equal(1, NationalListRows.Rank(withX, 2)[0].MemberId);
        }

        [Fact]
        public void Lika_pa_allt_delar_placering()
        {
            var s = Enumerable.Repeat(45, 12).ToArray();
            var ranked = NationalListRows.Rank(new[] { new NationalListRow(1, "A1", 1, 540, 4, 0, s, 0), new NationalListRow(2, "A1", 1, 540, 4, 0, s, 0) }, 2);
            Assert.Equal(new[] { 1, 1 }, ranked.Select(r => r.Place));
        }

        [Fact]
        public void Resultatradens_klassnamn_hittas_och_heter_ratt_i_sin_gren()
        {
            Assert.Equal("A1", NationalResultTables.ClassIdOf("A1"));
            Assert.Equal("C_Jun", NationalResultTables.ClassIdOf("C Jun"));
            Assert.Equal("R2", NationalResultTables.ClassIdOf("R2"));
            Assert.Equal("C2", NationalResultTables.LabelOf("C2", Ms));
            Assert.NotEqual("C2", NationalResultTables.LabelOf("C2", "Precision"));
            Assert.Contains("MilsnabbResultEntry", NationalResultTables.AllEntries);
        }

        [Fact]
        public void Lagen_ar_fyra_tremannalag_och_tre_tvamannalag_alla_namngivna()
        {
            var kinds = NationalTeamRules.KindsFor(Ms);
            Assert.Equal(new[] { "A", "B", "C", "R", "CJun", "CVet", "CDam" }, kinds.Select(k => k.Key));
            Assert.All(kinds, k => Assert.True(k.Named));
            Assert.Equal(new[] { (3, 2), (3, 2), (3, 2), (3, 2), (2, 1), (2, 1), (2, 1) }, kinds.Select(k => (k.CoreMembers, k.MaxSpares)));
            // Alla C-lag delar startplatsen C: en skytt kan bara ingå i ett av dem.
            Assert.All(kinds.Where(k => k.Key is "C" or "CJun" or "CVet" or "CDam"), k => Assert.Equal("C", k.StartSlot));
            // "CDam" är ett annat lag i Precision (namnges inte).
            Assert.False(NationalTeamRules.Kind("Precision", "CDam")!.Named);
            Assert.True(NationalTeamRules.Kind(Ms, "CDam")!.Named);
            Assert.Null(NationalTeamRules.Kind("Precision", "R"));
            Assert.Equal(3, NationalTeamRules.FeeUnits(Ms, new[] { "R", "CJun", "CDam", "M1" }));
            Assert.Equal("C", NationalTeamResultRows.SlotOf("C_Jun"));
            Assert.Equal("R", NationalTeamResultRows.SlotOf("R1"));
        }

        [Fact]
        public void Skjutkortets_csv_har_tolv_serier_tre_omgangar_och_inga_speglar()
        {
            var series = Enumerable.Range(1, 12).Select(i => (i, "10 10 10 10 X", 50)).ToList();
            var card = new NationalPrintCard("Anna", "C1", series, 600, 12, "Olle", "Klubben", null, Milsnabb: true);
            var lines = NationalCardExport.Csv(new[] { card }).TrimEnd().Split("\r\n");
            var head = lines[0].Split(';'); var row = lines[1].Split(';');
            Assert.Equal(head.Length, row.Length);
            Assert.Contains("Serie 12 skott", head);
            Assert.DoesNotContain(head, h => h.Contains("Spegel", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(new[] { "200", "200", "200", "600", "12", "Olle" }, row[^6..]);
        }
    }
}
