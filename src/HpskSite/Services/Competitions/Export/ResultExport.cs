using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ClosedXML.Excel;

namespace HpskSite.Services.Competitions.Export
{
    /// <summary>
    /// Resultatexporten (Hemortens först): EN modell och ett register med ett format per klass (<see cref="IResultExporter"/>).
    /// Ett nytt format (till exempel förbundets egen layout) är en ny klass i <see cref="ResultExporters"/>, inget annat ändras.
    /// Modellen bär skyttens pistolkortsnummer (förbundets krav) men aldrig personnummer.
    /// </summary>
    public sealed record ResultExportShooter(int Place, string Name, string ShooterIdNumber, string Club, int ClubId, string ClassId, string ClassLabel,
        string WeaponGroup, IReadOnlyList<int> SeriesScores, int Total, int Xs);

    public sealed record ResultExportModel(string Schema, int CompetitionId, string CompetitionName, int Year, string Discipline,
        DateTime GeneratedAt, IReadOnlyList<ResultExportShooter> Shooters)
    {
        public const string CurrentSchema = "pistol.nu/results/1";
        public int MaxSeries => Shooters.Count == 0 ? 0 : Shooters.Max(s => s.SeriesScores.Count);
    }

    public interface IResultExporter
    {
        /// <summary>Stabil nyckel i adressen (<c>?format=</c>); byts aldrig.</summary>
        string Key { get; }
        string Label { get; }
        string ContentType { get; }
        string Extension { get; }
        byte[] Render(ResultExportModel model);
    }

    public static class ResultExporters
    {
        public static readonly IReadOnlyList<IResultExporter> All = new IResultExporter[]
        {
            new XlsxExporter(), new CsvExporter(), new JsonExporter(), new XmlExporter()
        };

        public static IResultExporter? Find(string? key) =>
            All.FirstOrDefault(e => string.Equals(e.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

        public static string FileName(ResultExportModel m, IResultExporter e)
        {
            var slug = new string((m.CompetitionName ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            while (slug.Contains("--")) slug = slug.Replace("--", "-");
            var year = m.Year.ToString(CultureInfo.InvariantCulture);
            if (slug.Length == 0) slug = "tavling";
            // Årtalet står redan i de flesta tävlingsnamn; sätt inte dit det två gånger.
            return $"resultat-{(slug.Contains(year) ? slug : slug + "-" + year)}.{e.Extension}";
        }

        /// <summary>Kolumnerna som alla tabellformat delar: samma ordning i Excel och CSV.</summary>
        internal static List<string> Header(int series)
        {
            var h = new List<string> { "Plats", "Namn", "Pistolkortsnummer", "Förening", "Klass", "Vapengrupp" };
            for (var i = 1; i <= series; i++) h.Add($"Serie {i}");
            h.Add("Totalt"); h.Add("Innertior");
            return h;
        }

        internal static List<string> Cells(ResultExportShooter s, int series)
        {
            var r = new List<string> { s.Place.ToString(CultureInfo.InvariantCulture), s.Name, s.ShooterIdNumber, s.Club, s.ClassLabel, s.WeaponGroup };
            for (var i = 0; i < series; i++) r.Add(i < s.SeriesScores.Count ? s.SeriesScores[i].ToString(CultureInfo.InvariantCulture) : "");
            r.Add(s.Total.ToString(CultureInfo.InvariantCulture)); r.Add(s.Xs.ToString(CultureInfo.InvariantCulture));
            return r;
        }
    }

    /// <summary>Semikolon och UTF-8 med BOM, så att svenska Excel öppnar filen rätt. Ett fält som börjar med = + - @ får en apostrof (formelskydd).</summary>
    public sealed class CsvExporter : IResultExporter
    {
        public string Key => "csv";
        public string Label => "CSV (Excel, semikolon)";
        public string ContentType => "text/csv; charset=utf-8";
        public string Extension => "csv";

        public byte[] Render(ResultExportModel model)
        {
            var n = model.MaxSeries;
            var sb = new StringBuilder();
            sb.Append(string.Join(';', ResultExporters.Header(n))).Append("\r\n");
            foreach (var s in model.Shooters)
                sb.Append(string.Join(';', ResultExporters.Cells(s, n).Select(NationalCardExport.Field))).Append("\r\n");
            return NationalCardExport.Bytes(sb.ToString());
        }
    }

    /// <summary>Excel med två blad: Resultat och Tävlingsinfo. Texten skrivs som text, så en cell kan aldrig tolkas som en formel.</summary>
    public sealed class XlsxExporter : IResultExporter
    {
        public string Key => "xlsx";
        public string Label => "Excel (.xlsx)";
        public string ContentType => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        public string Extension => "xlsx";

        public byte[] Render(ResultExportModel model)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Resultat");
            var n = model.MaxSeries;
            var header = ResultExporters.Header(n);
            for (var c = 0; c < header.Count; c++) ws.Cell(1, c + 1).Value = header[c];
            ws.Row(1).Style.Font.Bold = true;
            var textCols = new HashSet<int> { 2, 3, 4, 5, 6 };
            for (var r = 0; r < model.Shooters.Count; r++)
            {
                var s = model.Shooters[r];
                var cells = ResultExporters.Cells(s, n);
                for (var c = 0; c < cells.Count; c++)
                {
                    var cell = ws.Cell(r + 2, c + 1);
                    if (textCols.Contains(c + 1) || cells[c].Length == 0) cell.SetValue(cells[c]);
                    else cell.SetValue(int.Parse(cells[c], CultureInfo.InvariantCulture));
                }
            }
            ws.SheetView.FreezeRows(1);
            ws.Columns().AdjustToContents();

            var info = wb.Worksheets.Add("Tävlingsinfo");
            var rows = new (string, string)[]
            {
                ("Tävling", model.CompetitionName), ("År", model.Year.ToString(CultureInfo.InvariantCulture)), ("Gren", model.Discipline),
                ("Skapad", model.GeneratedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)), ("Format", model.Schema),
                ("Anmärkning", "Inofficiell lista från pistol.nu. Förbundet bedömer resultaten.")
            };
            for (var i = 0; i < rows.Length; i++) { info.Cell(i + 1, 1).SetValue(rows[i].Item1).Style.Font.Bold = true; info.Cell(i + 1, 2).SetValue(rows[i].Item2); }
            info.Columns().AdjustToContents();

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }
    }

    /// <summary>Versionerat JSON (<c>schema</c>), camelCase, UTF-8 utan BOM.</summary>
    public sealed class JsonExporter : IResultExporter
    {
        public string Key => "json";
        public string Label => "JSON";
        public string ContentType => "application/json; charset=utf-8";
        public string Extension => "json";

        public byte[] Render(ResultExportModel model)
        {
            var doc = new
            {
                schema = model.Schema,
                generatedAt = model.GeneratedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                competition = new { id = model.CompetitionId, name = model.CompetitionName, year = model.Year, discipline = model.Discipline },
                shooters = model.Shooters.Select(s => new
                {
                    place = s.Place, name = s.Name, shooterIdNumber = s.ShooterIdNumber,
                    club = new { id = s.ClubId, name = s.Club },
                    @class = new { id = s.ClassId, label = s.ClassLabel, weaponGroup = s.WeaponGroup },
                    series = s.SeriesScores, total = s.Total, innerTens = s.Xs
                })
            };
            return JsonSerializer.SerializeToUtf8Bytes(doc, new JsonSerializerOptions
            {
                WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
    }

    /// <summary>XML med samma innehåll som JSON. Ogiltiga XML-tecken i namn tas bort av <see cref="XmlText"/>.</summary>
    public sealed class XmlExporter : IResultExporter
    {
        public string Key => "xml";
        public string Label => "XML";
        public string ContentType => "application/xml; charset=utf-8";
        public string Extension => "xml";

        /// <summary>XML 1.0 tillåter inte styrtecken; ett sådant tecken i ett namn skulle annars göra hela filen ogiltig.</summary>
        public static string XmlText(string? s) => new string((s ?? "").Where(c => c == '\t' || c == '\n' || c == '\r' || (c >= ' ' && c != '\uFFFE' && c != '\uFFFF' && !char.IsSurrogate(c))).ToArray());

        public byte[] Render(ResultExportModel model)
        {
            var inv = CultureInfo.InvariantCulture;
            var root = new XElement("results",
                new XAttribute("schema", model.Schema),
                new XAttribute("generatedAt", model.GeneratedAt.ToString("yyyy-MM-ddTHH:mm:ss", inv)),
                new XElement("competition", new XAttribute("id", model.CompetitionId), new XElement("name", XmlText(model.CompetitionName)),
                    new XElement("year", model.Year), new XElement("discipline", XmlText(model.Discipline))),
                new XElement("shooters", model.Shooters.Select(s =>
                    new XElement("shooter", new XAttribute("place", s.Place),
                        new XElement("name", XmlText(s.Name)),
                        new XElement("shooterIdNumber", XmlText(s.ShooterIdNumber)),
                        new XElement("club", new XAttribute("id", s.ClubId), XmlText(s.Club)),
                        new XElement("class", new XAttribute("id", XmlText(s.ClassId)), new XAttribute("weaponGroup", XmlText(s.WeaponGroup)), XmlText(s.ClassLabel)),
                        new XElement("series", s.SeriesScores.Select((v, i) => new XElement("serie", new XAttribute("n", i + 1), v.ToString(inv)))),
                        new XElement("total", s.Total.ToString(inv)),
                        new XElement("innerTens", s.Xs.ToString(inv))))));
            var xml = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
            using var ms = new MemoryStream();
            using (var w = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) })) xml.Save(w);
            return ms.ToArray();
        }
    }
}
