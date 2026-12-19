using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ClosedXML.Excel;
using HpskSite.Services.Competitions;
using HpskSite.Services.Competitions.Export;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Resultatexporten: en modell, fyra format. Pistolkortsnumret ska med, personnummer aldrig.</summary>
    public class ResultExportTests
    {
        private static ResultExportShooter S(int place, string name, string card = "12345", string club = "Haaplinge GoAss", int total = 276, int xs = 3) =>
            new(place, name, card, club, 7, "C-1B", "C Klass 1 Bronsmärke", "C", new[] { 46, 47, 48, 45, 50, 40 }, total, xs);

        private static ResultExportModel M(params ResultExportShooter[] s) =>
            new(ResultExportModel.CurrentSchema, 5, "Hemortens Banor Precision 2027", 2027, "Precision", new DateTime(2027, 6, 1, 12, 0, 0), s);

        [Fact]
        public void Registret_har_fyra_format_med_unika_nycklar_och_hittar_dem_utan_skiftlage()
        {
            Assert.Equal(new[] { "xlsx", "csv", "json", "xml" }, ResultExporters.All.Select(e => e.Key));
            Assert.Equal(ResultExporters.All.Count, ResultExporters.All.Select(e => e.Key).Distinct().Count());
            Assert.Same(ResultExporters.All[1], ResultExporters.Find(" CSV "));
            Assert.Null(ResultExporters.Find("pdf"));
            Assert.Null(ResultExporters.Find(null));
        }

        [Fact]
        public void Csv_bar_pistolkortsnumret_BOM_semikolon_och_formelskydd()
        {
            var bytes = new CsvExporter().Render(M(S(1, "=HYPERLINK(\"x\")", "98765")));
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            var lines = text.TrimEnd().Split("\r\n");
            Assert.Equal(2, lines.Length);
            Assert.Contains("Pistolkortsnummer", lines[0]);
            Assert.StartsWith("Plats;Namn;Pistolkortsnummer;", lines[0]);
            Assert.Contains(";98765;", lines[1]);
            Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", lines[1]);   // apostrof före =, citerat eftersom det innehåller "
        }

        [Fact]
        public void Json_ar_versionerat_och_bar_pistolkortsnumret_men_inget_personnummer()
        {
            using var doc = JsonDocument.Parse(new JsonExporter().Render(M(S(1, "Anna Å. Svensson", "98765"))));
            var root = doc.RootElement;
            Assert.Equal("pistol.nu/results/1", root.GetProperty("schema").GetString());
            var s = root.GetProperty("shooters")[0];
            Assert.Equal("98765", s.GetProperty("shooterIdNumber").GetString());
            Assert.Equal("Anna Å. Svensson", s.GetProperty("name").GetString());   // å/ä/ö oescapade
            Assert.Equal(276, s.GetProperty("total").GetInt32());
            Assert.Equal(6, s.GetProperty("series").GetArrayLength());
            Assert.False(s.TryGetProperty("personalNumber", out _));
            Assert.DoesNotContain("personnummer", root.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Xml_ar_giltig_aven_med_styrtecken_i_namnet()
        {
            var bytes = new XmlExporter().Render(M(S(1, "Ada\u0001 Ö", "98765")));
            var doc = XDocument.Parse(Encoding.UTF8.GetString(bytes));   // kastar om filen är ogiltig
            var sh = doc.Root!.Element("shooters")!.Element("shooter")!;
            Assert.Equal("Ada Ö", sh.Element("name")!.Value);
            Assert.Equal("98765", sh.Element("shooterIdNumber")!.Value);
            Assert.Equal(6, sh.Element("series")!.Elements().Count());
        }

        [Fact]
        public void Excel_har_rubrikrad_siffror_som_tal_och_text_som_text()
        {
            var bytes = new XlsxExporter().Render(M(S(1, "=SUM(A1)", "0012345"), S(2, "Bo", "", "")));
            using var wb = new XLWorkbook(new MemoryStream(bytes));
            var ws = wb.Worksheet("Resultat");
            Assert.Equal("Pistolkortsnummer", ws.Cell(1, 3).GetString());
            Assert.Equal("=SUM(A1)", ws.Cell(2, 2).GetString());
            Assert.Equal(XLDataType.Text, ws.Cell(2, 2).DataType);          // aldrig en formel
            Assert.Equal("0012345", ws.Cell(2, 3).GetString());              // inledande nollor bevaras
            Assert.Equal(XLDataType.Number, ws.Cell(2, 7).DataType);
            Assert.Equal(276, ws.Cell(2, 13).GetValue<int>());
            Assert.True(wb.Worksheets.Contains("Tävlingsinfo"));
        }

        [Fact]
        public void Filnamnet_ar_ett_ASCII_namn_med_ar_och_andelse()
        {
            Assert.Equal("resultat-hemortens-banor-precision-2027.csv", ResultExporters.FileName(M(), new CsvExporter()));
            Assert.Equal("resultat-tavling-2027.xml", ResultExporters.FileName(M() with { CompetitionName = "" }, new XmlExporter()));
        }

        [Fact]
        public void Tom_lista_ger_giltiga_filer_i_alla_format()
        {
            foreach (var e in ResultExporters.All) Assert.NotEmpty(e.Render(M()));
        }
    }
}
