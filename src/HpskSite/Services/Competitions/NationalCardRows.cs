using System.Security.Cryptography;
using System.Text;
using HpskSite.Models;
using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>Var ett skjutkort står i kontrollen.</summary>
    public enum NationalCardState
    {
        /// <summary>Väntar på kontroll (ingen kontroll, eller resultatet har ändrats sedan kontrollen).</summary>
        Pending,
        /// <summary>Godkänt av kontrollanten och oförändrat sedan dess: visas i resultatlistan.</summary>
        Approved,
        /// <summary>Avvisat och oförändrat sedan dess: "Att rätta" hos skjutledaren.</summary>
        Rejected
    }

    /// <summary>
    /// Rikstävlingens skjutkortskontroll (steg 4, Stefans beslut 2026-12-17): ett resultat visas inte förrän kontrollanten godkänt det, och
    /// ingen "ej kontrollerat"-märkning visas. Ett kort = skyttens alla serier i en klass hos värdtävlingen. Godkännandet gäller bara det som
    /// kontrollerades: <c>ResultHash</c> räknas om vid varje läsning, så en ändring efter godkännandet gör kortet till "väntar på kontroll" igen.
    /// Rena SQL-satser och rena regler, prövbara mot SQL/utan databas.
    /// </summary>
    public static class NationalCardRows
    {
        public sealed class Card
        {
            public int MemberId { get; set; }
            public string CardClass { get; set; } = "";
            public string ResultHash { get; set; } = "";
            public NationalCardState State { get; set; }
            public string? Reason { get; set; }
            public string DecidedByName { get; set; } = "";
            public DateTime? DecidedAt { get; set; }
            /// <summary>Serierna i ordning: (serienummer, skott).</summary>
            public List<(int Series, string Shots)> Series { get; set; } = new();
        }

        private sealed class EntryRow { public int MemberId { get; set; } public string ShootingClass { get; set; } = ""; public int SeriesNumber { get; set; } public string Shots { get; set; } = ""; }
        private sealed class CheckRow
        {
            public int MemberId { get; set; } public string CardClass { get; set; } = ""; public string Status { get; set; } = "";
            public string ResultHash { get; set; } = ""; public string? Reason { get; set; } public string DecidedByName { get; set; } = ""; public DateTime DecidedAt { get; set; }
        }

        /// <summary>Kontrollsumman över en skjutkorts serier (serienummer och skott, i serieordning). Samma serier ger alltid samma summa.</summary>
        public static string Hash(IEnumerable<(int Series, string Shots)> series)
        {
            var sb = new StringBuilder();
            foreach (var (n, shots) in series.OrderBy(s => s.Series)) sb.Append(n).Append(':').Append((shots ?? "").Trim()).Append('|');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        /// <summary>Poängen i en serie ("X 10 9 9 8" = 46; X räknas som 10). Ett skott som inte går att läsa räknas som 0 — kontrollanten ser skotten själv.</summary>
        public static int SumOf(string? shots) => Shots(shots).Sum(s => s == "X" ? 10 : int.TryParse(s, out var v) && v is >= 0 and <= 10 ? v : 0);

        /// <summary>Antal X i en serie.</summary>
        public static int XOf(string? shots) => Shots(shots).Count(s => s == "X");

        /// <summary>Skotten ur en serie. SaveResult lagrar dem som en JSON-array (["10","9","X"]); äldre och handskrivna värden är text med blanksteg/komma.</summary>
        private static IEnumerable<string> Shots(string? shots) =>
            (shots ?? "").Split(new[] { ' ', ',', ';', '[', ']', '"' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToUpperInvariant());

        /// <summary>Skotten som läsbar text ("10 9 9 X 8") för kontrollantens kort och utskriften.</summary>
        public static string Text(string? shots) => string.Join(" ", Shots(shots));

        /// <summary>Kortets läge ur den lagrade kontrollen och den aktuella kontrollsumman. Rena regler.</summary>
        public static NationalCardState StateOf(string? storedStatus, string? storedHash, string currentHash)
        {
            if (storedStatus == null || !string.Equals(storedHash, currentHash, StringComparison.OrdinalIgnoreCase)) return NationalCardState.Pending;
            return storedStatus == "Approved" ? NationalCardState.Approved : storedStatus == "Rejected" ? NationalCardState.Rejected : NationalCardState.Pending;
        }

        /// <summary>Alla skjutkort hos värdtävlingen med serier och läge, sorterade på klass och skytt.</summary>
        public static IReadOnlyList<Card> Cards(IDatabase db, int hostCompetitionId)
        {
            var entries = db.Fetch<EntryRow>(
                "SELECT MemberId, ShootingClass, SeriesNumber, Shots FROM " + NationalResultTables.AllEntries + " r WHERE CompetitionId = @0 ORDER BY ShootingClass, MemberId, SeriesNumber", hostCompetitionId);
            var checks = db.Fetch<CheckRow>(
                "SELECT MemberId, CardClass, Status, ResultHash, Reason, DecidedByName, DecidedAt FROM dbo.NationalCardCheck WHERE HostCompetitionId = @0", hostCompetitionId)
                .ToDictionary(c => (c.MemberId, Norm(c.CardClass)));

            var cards = new List<Card>();
            foreach (var g in entries.GroupBy(e => (e.MemberId, Class: Norm(e.ShootingClass))))
            {
                var series = g.Select(e => (e.SeriesNumber, e.Shots)).OrderBy(s => s.SeriesNumber).ToList();
                var hash = Hash(series);
                checks.TryGetValue((g.Key.MemberId, g.Key.Class), out var check);
                cards.Add(new Card
                {
                    MemberId = g.Key.MemberId, CardClass = g.First().ShootingClass, ResultHash = hash, Series = series,
                    State = StateOf(check?.Status, check?.ResultHash, hash),
                    Reason = check != null && StateOf(check.Status, check.ResultHash, hash) == NationalCardState.Rejected ? check.Reason : null,
                    DecidedByName = check?.DecidedByName ?? "", DecidedAt = check?.DecidedAt
                });
            }
            return cards.OrderBy(c => c.CardClass, StringComparer.Ordinal).ThenBy(c => c.MemberId).ToList();
        }

        /// <summary>Skyttar vars kort i klassen är godkänt och oförändrat: det som får visas i resultatlistan.</summary>
        public static IReadOnlySet<(int MemberId, string CardClass)> ApprovedCards(IDatabase db, int hostCompetitionId) =>
            Cards(db, hostCompetitionId).Where(c => c.State == NationalCardState.Approved).Select(c => (c.MemberId, Norm(c.CardClass))).ToHashSet();

        /// <summary>
        /// Kontrollantens beslut på ett kort. Skytten får aldrig kontrollera sitt eget kort. Avvisa kräver en orsak (blir "Att rätta" hos skjutledaren).
        /// Beslutet gäller kortets resultat just nu (kontrollsumman lagras). Svarar (true, null) eller (false, text som kan visas).
        /// </summary>
        public static (bool Ok, string? Error) Decide(IDatabase db, int hostCompetitionId, int memberId, string cardClass, bool approve,
            int deciderMemberId, string deciderName, string? reason, string? seenHash = null)
        {
            if (deciderMemberId > 0 && deciderMemberId == memberId) return (false, "Du kan inte kontrollera ditt eget skjutkort.");
            if (!approve && string.IsNullOrWhiteSpace(reason)) return (false, "Skriv vad som ska rättas.");

            var card = Cards(db, hostCompetitionId).FirstOrDefault(c => c.MemberId == memberId && Norm(c.CardClass) == Norm(cardClass));
            if (card == null) return (false, "Skjutkortet finns inte (inga inmatade serier).");

            // Kontrollanten godkänner det hen såg: har kortet ändrats sedan hen öppnade det vägras beslutet.
            if (!string.IsNullOrEmpty(seenHash) && !string.Equals(seenHash, card.ResultHash, StringComparison.OrdinalIgnoreCase))
                return (false, "Skjutkortet har ändrats medan du tittade. Öppna det igen och kontrollera de nya värdena.");

            db.Execute(@"
IF EXISTS (SELECT 1 FROM dbo.NationalCardCheck WITH (UPDLOCK, HOLDLOCK) WHERE HostCompetitionId = @0 AND MemberId = @1 AND CardClass = @2)
    UPDATE dbo.NationalCardCheck SET Status = @3, ResultHash = @4, DecidedByMemberId = @5, DecidedByName = @6, DecidedAt = SYSDATETIME(), Reason = @7
    WHERE HostCompetitionId = @0 AND MemberId = @1 AND CardClass = @2
ELSE
    INSERT INTO dbo.NationalCardCheck (HostCompetitionId, MemberId, CardClass, Status, ResultHash, DecidedByMemberId, DecidedByName, Reason)
    VALUES (@0, @1, @2, @3, @4, @5, @6, @7);",
                hostCompetitionId, memberId, card.CardClass, approve ? "Approved" : "Rejected", card.ResultHash,
                deciderMemberId > 0 ? deciderMemberId : (object?)null, Trunc(deciderName, 200), approve ? null : Trunc(reason!.Trim(), 500));
            return (true, null);
        }

        /// <summary>Klassnamnet utan blanksteg och skiftläge: resultatraden och kontrollen kan skriva det olika ("C 1" och "C1").</summary>
        /// <summary>
        /// Nyckeln för en klass när ett skjutkort, en start och en kontrollantpost ska hitta varandra. ⚠️ En resultatrad lagrar registrets NAMN ("C Klass 1 utan märke",
        /// "C2 Dam"), en start och ett kort kan bära ID ("C_1u") eller det gamla "RT_…"-id:t — alla fyra formerna ger samma nyckel (registrets kanoniska namn). Okänd text
        /// jämförs som förut: utan mellanslag och skiftläge.
        /// </summary>
        public static string Norm(string s) => ShootingClasses.NormalizeKey(s ?? "").Replace(" ", "").ToUpperInvariant();

        private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
    }
}
