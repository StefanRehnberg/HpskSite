using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Klubbens underlag (steg 6): CSV över de godkända korten att skriva av till förbundets skjutkort.</summary>
    public class NationalCardExportTests
    {
        private static NationalPrintCard Card(string name = "Anna Å. Svensson", string club = "Haaplinge GoAss") => new(name, "C Klass 1 utan märke",
            new List<(int, string, int)> { (1, "10 9 9 X 8", 46), (2, "10 10 9 9 9", 47), (3, "X X 10 9 9", 48), (4, "9 9 9 9 9", 45), (5, "10 10 10 10 10", 50), (6, "8 8 8 8 8", 40) },
            276, 3, "Olle Kontrollant", club);

        [Fact]
        public void Speglarna_ar_serie_1_3_och_4_6()
        {
            var c = Card();
            Assert.Equal(46 + 47 + 48, c.Mirror1);
            Assert.Equal(45 + 50 + 40, c.Mirror2);
            Assert.Equal(c.Total, c.Mirror1 + c.Mirror2 + 0 * 1);
        }

        [Fact]
        public void Csv_har_rubrikrad_en_rad_per_kort_serierna_speglarna_och_totalen()
        {
            var lines = NationalCardExport.Csv(new[] { Card() }).TrimEnd().Split("\r\n");
            Assert.Equal(2, lines.Length);
            var head = lines[0].Split(';'); var row = lines[1].Split(';');
            Assert.Equal(head.Length, row.Length);
            Assert.Equal("Klass", head[0]); Assert.Equal("Totalt", head[^4]); Assert.Equal("Innertior", head[^3]); Assert.Equal("Skicka in spegel", head[^2]);
            Assert.Equal("Anna Å. Svensson", row[1]); Assert.Equal("Haaplinge GoAss", row[2]);
            Assert.Equal("10 9 9 X 8", row[3]); Assert.Equal("46", row[4]);                 // serie 1
            Assert.Equal("8 8 8 8 8", row[13]); Assert.Equal("40", row[14]);                // serie 6
            Assert.Equal(new[] { "141", "135", "276", "3", "", "Olle Kontrollant" }, row[^6..]);
        }

        [Fact]
        public void Speglar_markeras_Ja_i_csv_bara_nar_poangen_nar_klassens_grans()
        {
            var series = new List<(int, string, int)> { (1, "X", 50) };
            var at = new NationalPrintCard("A", "K", series, 274, 0, "", "", 274);
            var below = new NationalPrintCard("B", "K", series, 273, 0, "", "", 274);
            var none = new NationalPrintCard("C", "K", series, 300, 0, "", "", null);
            var rows = NationalCardExport.Csv(new[] { at, below, none }).TrimEnd().Split("\r\n").Skip(1).Select(l => l.Split(';')[^2]).ToArray();
            Assert.Equal(new[] { "Ja", "", "" }, rows);
        }

        [Theory]
        [InlineData("=SUMMA(A1)", "'=SUMMA(A1)")]
        [InlineData("+46 70", "'+46 70")]
        [InlineData("-1", "'-1")]
        [InlineData("@namn", "'@namn")]
        [InlineData("Vanlig", "Vanlig")]
        [InlineData("a;b", "\"a;b\"")]
        [InlineData("han sa \"hej\"", "\"han sa \"\"hej\"\"\"")]
        [InlineData("rad1\r\nrad2", "rad1  rad2")]
        [InlineData(null, "")]
        public void Textfalt_skyddas_mot_formler_och_delimiter(string? input, string expected) =>
            Assert.Equal(expected, NationalCardExport.Field(input));

        [Fact]
        public void Filen_borjar_med_UTF8_BOM_sa_Excel_laser_aao_ratt()
        {
            var bytes = NationalCardExport.Bytes("Åäö");
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
            Assert.Equal("Åäö", System.Text.Encoding.UTF8.GetString(bytes[3..]));
        }

        [Fact]
        public void Ett_kort_med_saknade_serier_ger_tomma_kolumner_inte_fel()
        {
            var c = new NationalPrintCard("A", "K", new List<(int, string, int)> { (1, "10 10 10 10 10", 50) }, 50, 0, "", "");
            var row = NationalCardExport.Csv(new[] { c }).TrimEnd().Split("\r\n")[1].Split(';');
            Assert.Equal("50", row[4]); Assert.Equal("", row[5]); Assert.Equal("", row[14]);
        }
    }
}
