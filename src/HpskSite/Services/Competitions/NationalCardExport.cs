using System.Globalization;
using System.Text;

namespace HpskSite.Services.Competitions
{
    /// <summary>Ett godkänt skjutkort för utskrift och export. Speglarna är serie 1–3 och 4–6 (inbjudan 2026: "två speglar, 3+3 serier").</summary>
    public record NationalPrintCard(string Name, string ClassLabel, List<(int Series, string Shots, int Sum)> Series, int Total, int Xs, string CheckedBy,
        string Club = "", int? MirrorLimit = null)
    {
        /// <summary>Ska spegeln skickas in till förbundet? Poängen är minst klassens gräns (<see cref="HpskSite.Models.NationalMirrorLimits"/>).</summary>
        public bool SendMirror => MirrorLimit is int limit && Total >= limit;

        /// <summary>Summan av serierna 1–3.</summary>
        public int Mirror1 => Series.Where(s => s.Series <= 3).Sum(s => s.Sum);
        /// <summary>Summan av serierna 4–6.</summary>
        public int Mirror2 => Series.Where(s => s.Series > 3).Sum(s => s.Sum);
    }

    /// <summary>
    /// Klubbens underlag att skriva av till förbundets skjutkort (steg 6): de godkända korten som en CSV-fil som öppnas i Excel (semikolon, UTF-8 med BOM,
    /// decimaler behövs inte). Rena funktioner.
    /// </summary>
    public static class NationalCardExport
    {
        public const int SeriesColumns = 6;

        /// <summary>Ett textfält: citerat vid behov, och ett fält som börjar med = + - @ får en apostrof först så att Excel inte tolkar det som en formel.</summary>
        public static string Field(string? value)
        {
            var v = (value ?? "").Replace("\r", " ").Replace("\n", " ");
            if (v.Length > 0 && "=+-@\t".Contains(v[0])) v = "'" + v;
            return v.Contains(';') || v.Contains('"') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        public static string Csv(IEnumerable<NationalPrintCard> cards)
        {
            var sb = new StringBuilder();
            var header = new List<string> { "Klass", "Namn", "Förening" };
            for (var i = 1; i <= SeriesColumns; i++) { header.Add($"Serie {i} skott"); header.Add($"Serie {i} poäng"); }
            header.AddRange(new[] { "Spegel 1 (serie 1–3)", "Spegel 2 (serie 4–6)", "Totalt", "Innertior", "Skicka in spegel", "Kontrollant" });
            sb.Append(string.Join(';', header)).Append("\r\n");
            foreach (var c in cards)
            {
                var row = new List<string> { Field(c.ClassLabel), Field(c.Name), Field(c.Club) };
                for (var i = 1; i <= SeriesColumns; i++)
                {
                    var s = c.Series.FirstOrDefault(x => x.Series == i);
                    row.Add(s.Series == i ? Field(s.Shots) : "");
                    row.Add(s.Series == i ? s.Sum.ToString(CultureInfo.InvariantCulture) : "");
                }
                row.Add(c.Mirror1.ToString(CultureInfo.InvariantCulture));
                row.Add(c.Mirror2.ToString(CultureInfo.InvariantCulture));
                row.Add(c.Total.ToString(CultureInfo.InvariantCulture));
                row.Add(c.Xs.ToString(CultureInfo.InvariantCulture));
                row.Add(c.SendMirror ? "Ja" : "");
                row.Add(Field(c.CheckedBy));
                sb.Append(string.Join(';', row)).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>Filens byte: UTF-8 med BOM, så Excel läser å, ä och ö rätt.</summary>
        public static byte[] Bytes(string csv) => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
    }
}
