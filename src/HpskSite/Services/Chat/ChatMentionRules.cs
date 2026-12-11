using System.Text;
using System.Text.RegularExpressions;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// @-omnämnanden (steg 2b, 2026-12-11). Ett omnämnande lagras i <c>Body</c> som en token <c>@[m:id]</c> och blir ett namn först vid läsning, så ett namnbyte
    /// följer med och en utträdd medlems namn kan maskas utan att historiken skrivs om. Ingen notis, ingen genombrytning av tyst kanal, inget @alla (Stefans beslut).
    /// Rena funktioner, ingen databas: kontroller och namnuppslag görs av anroparen.
    /// <para>⚠️ Tokenen får aldrig läcka ut som text: allt som visar en meddelandetext för en människa (flödet, svarscitat, rapportens kopia, notis, sök) går genom
    /// <see cref="Render"/>. Redigering visar råtexten (<c>Body</c> som den är) så att omnämnandet överlever en ändring.</para>
    /// </summary>
    public static class ChatMentionRules
    {
        /// <summary>Högst så många omnämnanden i ett meddelande; fler blir vanlig text.</summary>
        public const int MaxPerMessage = 10;

        /// <summary>Visas där namnet inte får eller kan visas (utträdd medlem, saknad medlem, ogiltig token).</summary>
        public const string MaskedName = "tidigare medlem";

        private static readonly Regex Token = new(@"@\[m:(\d{1,9})\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string MakeToken(int memberId) => $"@[m:{memberId}]";

        /// <summary>Medlems-id:n som nämns, i ordning och utan dubbletter (högst <see cref="MaxPerMessage"/>).</summary>
        public static List<int> Extract(string? body)
        {
            var ids = new List<int>();
            if (string.IsNullOrEmpty(body)) return ids;
            foreach (Match m in Token.Matches(body))
            {
                var id = int.Parse(m.Groups[1].Value);
                if (id > 0 && !ids.Contains(id)) ids.Add(id);
                if (ids.Count >= MaxPerMessage) break;
            }
            return ids;
        }

        /// <summary>
        /// Vid sändning: behåll bara token för medlemmar som får nämnas (kanalens medlemmar), högst <see cref="MaxPerMessage"/> olika. Resten blir <c>@</c> + <see cref="MaskedName"/>
        /// som vanlig text, så ingen kan smuggla in ett id och få fram ett namn, och inget syns som en trasig token. Samma medlem flera gånger räknas som ett omnämnande.
        /// </summary>
        public static string Sanitize(string? body, IReadOnlySet<int> allowed)
        {
            if (string.IsNullOrEmpty(body)) return body ?? "";
            var kept = new HashSet<int>();
            return Token.Replace(body, m =>
            {
                var id = int.Parse(m.Groups[1].Value);
                if (id > 0 && allowed.Contains(id) && (kept.Contains(id) || kept.Count < MaxPerMessage))
                {
                    kept.Add(id);
                    return m.Value;
                }
                return "@" + MaskedName;
            });
        }

        /// <summary>
        /// Vid läsning: token → <c>@Namn</c>. <paramref name="nameOf"/> ger null för en utträdd eller okänd medlem (eller en som ska maskas) → <c>@tidigare medlem</c>.
        /// </summary>
        public static string Render(string? body, Func<int, string?> nameOf)
        {
            if (string.IsNullOrEmpty(body)) return body ?? "";
            return Token.Replace(body, m =>
            {
                var name = int.TryParse(m.Groups[1].Value, out var id) ? nameOf(id) : null;
                return "@" + (string.IsNullOrWhiteSpace(name) ? MaskedName : name!.Trim());
            });
        }

        /// <summary>
        /// Delar texten i bitar för flödet: vanlig text och omnämnanden (med id), så klienten kan markera dem utan att tolka tokens själv.
        /// Sammanslagen text av alla bitar = <see cref="Render"/>.
        /// </summary>
        public static List<ChatBodyPart> Parts(string? body, Func<int, string?> nameOf)
        {
            var parts = new List<ChatBodyPart>();
            if (string.IsNullOrEmpty(body)) return parts;
            int last = 0;
            foreach (Match m in Token.Matches(body))
            {
                if (m.Index > last) parts.Add(new ChatBodyPart(body.Substring(last, m.Index - last), null));
                var id = int.Parse(m.Groups[1].Value);
                var name = nameOf(id);
                parts.Add(new ChatBodyPart("@" + (string.IsNullOrWhiteSpace(name) ? MaskedName : name!.Trim()), string.IsNullOrWhiteSpace(name) ? null : id));
                last = m.Index + m.Length;
            }
            if (last < body.Length) parts.Add(new ChatBodyPart(body.Substring(last), null));
            return parts;
        }

    }

    public sealed record ChatBodyPart(string Text, int? MemberId);
}
