using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens lagresultat (steg 5): lagets poäng, reserver, rangordning, damlaget och lägre klasser. Rena regler.</summary>
    public class NationalTeamResultsTests
    {
        private static NationalMemberScore S(int id, int total, int xs, params int[] series) => new(id, total, xs, series.Length > 0 ? series : new[] { total });

        private static Func<int, (NationalCardStatus, NationalMemberScore?)> Cards(params NationalMemberScore[] approved) =>
            id => approved.FirstOrDefault(a => a.MemberId == id) is { } s ? (NationalCardStatus.Approved, s) : (NationalCardStatus.None, null);

        private static IReadOnlyList<(int, bool)> Roster(params (int, bool)[] r) => r;

        [Fact]
        public void Lagets_resultat_ar_summan_av_de_tre_ordinaries_poang_och_innertior()
        {
            var t = NationalTeamResults.CountNamed(7, 100, 3, Roster((1, false), (2, false), (3, false), (4, true), (5, true)),
                Cards(S(1, 290, 6), S(2, 285, 6), S(3, 280, 5), S(4, 299, 20)));
            Assert.True(t.Complete);
            Assert.Equal(855, t.Total);
            Assert.Equal(17, t.Xs);
            Assert.Equal(new[] { 1, 2, 3 }, t.Members.Where(m => m.Counted).Select(m => m.MemberId));   // reserven räknas inte när alla ordinarie har resultat
            Assert.Equal(290, t.MaxIndividual);
        }

        [Fact]
        public void En_ordinarie_utan_resultat_ersatts_av_nasta_reserv_med_godkant_kort_i_anmald_ordning()
        {
            var t = NationalTeamResults.CountNamed(7, 100, 3, Roster((1, false), (2, false), (3, false), (4, true), (5, true)),
                Cards(S(1, 290, 6), S(2, 285, 6), S(5, 270, 2)));   // 3 saknas, R1 (4) saknar kort, R2 (5) har
            Assert.True(t.Complete);
            Assert.Equal(845, t.Total);
            Assert.Equal(new[] { 1, 2, 5 }, t.Members.Where(m => m.Counted).Select(m => m.MemberId));
            Assert.Contains(t.Members, m => m.MemberId == 3 && !m.Counted && m.Status == NationalCardStatus.None);
        }

        [Fact]
        public void Utan_ersattare_ar_laget_ofullstandigt_och_far_ingen_placering()
        {
            var t = NationalTeamResults.CountNamed(7, 100, 3, Roster((1, false), (2, false), (3, false)), Cards(S(1, 290, 6), S(2, 285, 6)));
            Assert.False(t.Complete);
            Assert.Equal(575, t.Total);   // det som finns räknas men laget rangordnas inte
            // Ett lag med bara två ordinarie sparade är aldrig komplett, inte ens med en reserv.
            var two = NationalTeamResults.CountNamed(8, 100, 3, Roster((1, false), (2, false), (4, true)), Cards(S(1, 290, 6), S(2, 285, 6), S(4, 280, 5)));
            Assert.False(two.Complete);
        }

        [Fact]
        public void Vantar_pa_kontroll_visas_per_skytt_men_raknas_inte()
        {
            var t = NationalTeamResults.CountNamed(7, 100, 3, Roster((1, false), (2, false), (3, false)),
                id => id == 1 ? (NationalCardStatus.Approved, S(1, 290, 6)) : id == 2 ? (NationalCardStatus.Pending, null) : (NationalCardStatus.None, null));
            Assert.Equal(NationalCardStatus.Pending, t.Members.Single(m => m.MemberId == 2).Status);
            Assert.Null(t.Members.Single(m => m.MemberId == 2).Total);
            Assert.Equal(290, t.Total);
        }

        [Fact]
        public void Rangordning_poang_innertior_sista_serien_bakat_och_lika_delar_plats_ofullstandiga_sist_utan_plats()
        {
            NationalTeamResult T(int club, int total, int xs, int[] combined, int maxInd, bool complete = true) =>
                new(club, club, Array.Empty<NationalTeamMemberResult>(), total, xs, combined, maxInd, complete, 0);
            var ranked = NationalTeamResults.Rank(new[]
            {
                T(1, 855, 17, new[] { 290, 285, 280 }, 290),
                T(2, 858, 21, new[] { 290, 285, 283 }, 288),
                T(3, 855, 17, new[] { 290, 285, 280 }, 290),            // lika med lag 1 på allt: delar plats
                T(4, 855, 17, new[] { 290, 285, 281 }, 289),            // bättre sista serie än 1 och 3
                T(5, 700, 3, new[] { 300 }, 280, complete: false),
            });
            Assert.Equal(new[] { 2, 4, 1, 3, 5 }, ranked.Select(r => r.ClubId));
            Assert.Equal(new[] { 1, 2, 3, 3, 0 }, ranked.Select(r => r.Place));
        }

        [Fact]
        public void Bast_utser_poang_innertior_sedan_sista_serien_bakat()
        {
            var best = NationalTeamResults.Best(new[] { S(1, 280, 4, 140, 140), S(2, 285, 3), S(3, 280, 4, 139, 141), S(4, 270, 9) }, 3);
            Assert.Equal(new[] { 2, 3, 1 }, best.Select(b => b.MemberId));   // 3 har bättre sista serie (141 mot 140)
        }

        [Fact]
        public void Damlaget_ar_de_tre_basta_damerna_utan_dem_som_ingar_i_foreningens_Lag_C()
        {
            var dam = NationalTeamResults.Dam(100, new[] { S(1, 290, 5), S(2, 288, 5), S(3, 286, 5), S(4, 280, 5) }, new HashSet<int> { 1 })!;
            Assert.True(dam.Complete);
            Assert.Equal(new[] { 2, 3, 4 }, dam.Members.Select(m => m.MemberId));
            Assert.Equal(854, dam.Total);
            var few = NationalTeamResults.Dam(100, new[] { S(1, 290, 5), S(2, 288, 5) }, new HashSet<int> { 1 })!;
            Assert.False(few.Complete);   // en dam kvar: grått utan placering
        }

        [Fact]
        public void Lagre_klasser_ar_en_i_klass_1B_och_tva_i_klass_1U()
        {
            var t = NationalTeamResults.Lower(100, new[] { S(1, 270, 3), S(2, 275, 2) }, new[] { S(3, 260, 1), S(4, 265, 2), S(5, 250, 0) })!;
            Assert.True(t.Complete);
            Assert.Equal(new[] { 2, 4, 3 }, t.Members.Select(m => m.MemberId));   // bästa 1B, sedan de två bästa 1U
            Assert.Equal(275 + 265 + 260, t.Total);
            var incomplete = NationalTeamResults.Lower(100, Array.Empty<NationalMemberScore>(), new[] { S(3, 260, 1) })!;
            Assert.False(incomplete.Complete);
            Assert.Null(NationalTeamResults.Lower(100, Array.Empty<NationalMemberScore>(), Array.Empty<NationalMemberScore>()));
        }
    }
}
