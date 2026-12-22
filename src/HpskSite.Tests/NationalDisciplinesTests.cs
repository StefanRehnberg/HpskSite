using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Hemortens Banor har tre grenar; adressen bär grenen (/hemortens/{år}/{gren}/). Bara Precision är byggd.</summary>
    public class NationalDisciplinesTests
    {
        [Fact]
        public void Tre_grenar_med_unika_adresser_och_Precision_och_Magnum_ar_byggda()
        {
            Assert.Equal(new[] { "precision", "magnum", "milsnabb" }, NationalDisciplines.All.Select(d => d.Slug));
            Assert.Equal(3, NationalDisciplines.All.Select(d => d.Key).Distinct().Count());
            Assert.Equal(new[] { "Precision", "Magnumprecision", "MilSnabb" }, NationalDisciplines.All.Where(d => d.Supported).Select(d => d.Key));
        }

        /// <summary>
        /// Värdtävlingen skrivs med TypeId, aldrig Key ("MilSnabb" mot tävlingstypens "Milsnabb"): läsarna jämför exakt skiftläge
        /// och en fel skriven typ läser tyst Precisions tabell. Varje gren ska ha en riktig tävlingstyp med egen resultattabell.
        /// </summary>
        [Fact]
        public void Varje_grens_TypeId_ar_en_riktig_tavlingstyp_med_egen_tabell()
        {
            foreach (var d in NationalDisciplines.All)
            {
                Assert.NotNull(HpskSite.Models.CompetitionTypes.All.SingleOrDefault(t => t.Id == d.TypeId));   // exakt skiftläge
                Assert.True(HpskSite.CompetitionTypes.Common.CompetitionResultTables.TryFor(d.TypeId, out var table));
                Assert.Equal(d.TypeId == "Precision" ? "PrecisionResultEntry" : d.TypeId + "ResultEntry", table);
                Assert.Equal(d.TypeId, NationalDisciplines.TypeIdFor(d.Key));
            }
            Assert.Equal(3, NationalDisciplines.All.Select(d => d.TypeId).Distinct().Count());
            Assert.Throws<ArgumentException>(() => NationalDisciplines.TypeIdFor("Okänd"));
        }

        [Fact]
        public void Gren_slas_upp_pa_adress_och_pa_databasvarde_utan_hansyn_till_versaler()
        {
            Assert.Equal("MilSnabb", NationalDisciplines.BySlug("MilSnabb")!.Key);
            Assert.Equal("magnum", NationalDisciplines.ByKey("magnumprecision")!.Slug);
            Assert.Null(NationalDisciplines.BySlug("okand"));
            Assert.Null(NationalDisciplines.BySlug(null));
            Assert.Null(NationalDisciplines.ByKey(""));
        }

        [Fact]
        public void Adresserna_byggs_med_gren_och_delsida()
        {
            var p = NationalDisciplines.Precision;
            Assert.Equal("/hemortens/2027/precision/", NationalDisciplines.Path(2027, p));
            Assert.Equal("/hemortens/2027/precision/regler/", NationalDisciplines.Path(2027, p, "regler"));
            Assert.Equal("/hemortens/2027/precision/", NationalDisciplines.PathFor(new NationalCompetitionInfo { SeasonYear = 2027, Discipline = "Precision" }));
            Assert.Equal("/hemortens/2027/", NationalDisciplines.PathFor(new NationalCompetitionInfo { SeasonYear = 2027, Discipline = "Okänd" }));   // okänd gren: landningssidan
        }
    }
}
