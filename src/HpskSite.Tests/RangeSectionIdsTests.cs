using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Tävlingens banor på skjutbanan (Michael 2026-11-30) — läsningen är EN ren funktion.</summary>
    public class RangeSectionIdsTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Tomt_betyder_hela_skjutbanan(string? text) => Assert.Empty(RangeSectionIds.Parse(text));

        [Fact]
        public void Sorterar_och_tar_bort_dubbletter()
            => Assert.Equal(new[] { 3, 12, 14 }, RangeSectionIds.Parse("14, 3,12,3"));

        [Theory]
        [InlineData("abc")]
        [InlineData("0,-4")]
        [InlineData(",,")]
        public void Skrap_blir_inga_banor_och_aldrig_fler_an_valda(string text) => Assert.Empty(RangeSectionIds.Parse(text));

        [Fact]
        public void Skrap_bland_riktiga_id_tappar_bara_skrapet()
            => Assert.Equal(new[] { 5 }, RangeSectionIds.Parse("x,5,-1"));

        [Fact]
        public void Format_ger_null_for_inga_banor_och_annars_sorterad_lista()
        {
            Assert.Null(RangeSectionIds.Format(Array.Empty<int>()));
            Assert.Null(RangeSectionIds.Format(new[] { 0, -2 }));
            Assert.Equal("2,9", RangeSectionIds.Format(new[] { 9, 2, 9 }));
        }

        [Fact]
        public void En_bana_fran_en_tidigare_skjutbana_raknas_inte()
        {
            // Tävlingen låg på skjutbana A (bana 10, 11) och flyttades till skjutbana B (bana 20, 21): 10 och 11 hör inte hit.
            var ofB = new HashSet<int> { 20, 21 };
            Assert.Empty(RangeSectionIds.ForRange("10,11", ofB));
            Assert.Equal(new[] { 21 }, RangeSectionIds.ForRange("10,21", ofB));
        }
    }
}
