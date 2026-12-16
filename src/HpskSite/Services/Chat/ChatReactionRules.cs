using System.Globalization;
using System.Text;
using HpskSite.Services.SitePages;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Vad som får lagras som reaktion på ett chattmeddelande. Två slag, och ingenting annat:
    /// (1) de fem gamla nycklarna (<see cref="SitePostReactionKinds"/>: heart, thumbs, fire, sad, target) som nyheterna och Träningsmatcherna delar, och
    /// (2) EN emoji, lagrad som själva tecknet (Stefan 2026-12-16: reaktionerna ska ha ett helt bibliotek bakom "…").
    /// Servern bär ingen emojilista: regeln är "exakt ett tecken (en grafemkluster) som bara består av emojitecken", så att biblioteket kan växa utan att servern ändras och
    /// så att ingen text, inget märkspråk och inga bokstäver kan lagras som en reaktion. Texten visas alltid med textContent.
    /// En emoji som är samma sak som en av de fem (utan eller med variantväljaren) lagras som den nyckeln, så att 👍 ur biblioteket och 👍 ur snabbraden räknas ihop.
    /// </summary>
    public static class ChatReactionRules
    {
        /// <summary>Kolumnen <c>ClubChatReaction.Kind</c> är NVARCHAR(32). Den längsta vanliga emojin (en familj med hudtoner) är ca 25 tecken.</summary>
        public const int MaxLength = 32;

        private const int Vs16 = 0xFE0F, Zwj = 0x200D, Keycap = 0x20E3;

        /// <summary>Godkänner och normaliserar en reaktion. False = inte en reaktion vi lagrar.</summary>
        public static bool TryNormalize(string? kind, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrEmpty(kind)) return false;
            if (SitePostReactionKinds.IsValid(kind)) { normalized = kind; return true; }
            if (!IsEmoji(kind)) return false;
            var bare = StripVariant(kind);
            foreach (var (key, emoji, _) in SitePostReactionKinds.All)
                if (StripVariant(emoji) == bare) { normalized = key; return true; }
            normalized = kind;
            return true;
        }

        /// <summary>Exakt EN emoji: ett grafem, högst <see cref="MaxLength"/> tecken, bara emojitecken (inga bokstäver, siffror eller kontrolltecken, utom siffran i en knappsymbol).</summary>
        public static bool IsEmoji(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > MaxLength) return false;
            if (new StringInfo(s).LengthInTextElements != 1) return false;
            var runes = new List<Rune>();
            foreach (var r in s.EnumerateRunes()) runes.Add(r);
            if (runes.Count == 0) return false;

            // Knappsymbol: 0-9, # eller * + variantväljare + omslutande ruta (#️⃣).
            var first = runes[0].Value;
            bool keycapBase = first is '#' or '*' or (>= '0' and <= '9');
            if (keycapBase) return runes.Count is 2 or 3 && runes[^1].Value == Keycap && (runes.Count == 2 || runes[1].Value == Vs16);

            if (!IsBase(first)) return false;
            for (var i = 0; i < runes.Count; i++)
            {
                var v = runes[i].Value;
                // En sammanfogare binder två emojis och måste ha en emoji efter sig (aldrig sist, aldrig två i rad): annars är den ett osynligt tecken, inte en del av en emoji.
                if (v == Zwj) { if (i == runes.Count - 1 || !IsBase(runes[i + 1].Value)) return false; continue; }
                if (IsBase(v) || v == Vs16 || v == Keycap || v is >= 0xE0020 and <= 0xE007F) continue;   // E00xx: taggarna i flaggor som England och Skottland
                return false;
            }
            return true;
        }

        private static string StripVariant(string s) => s.Replace("️", "");

        /// <summary>Tecken som kan vara en emoji (eller ingå i en): Unicodes emojiområden. Hudtonerna (1F3FB-1F3FF) och regionindikatorerna (flaggor) ligger inom 1F000-1FAFF.</summary>
        private static bool IsBase(int v) =>
            v is 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x24C2 or 0x3030 or 0x303D or 0x3297 or 0x3299
            || v is >= 0x2194 and <= 0x21AA
            || v is >= 0x231A and <= 0x23FF
            || v is >= 0x25AA and <= 0x25FE
            || v is >= 0x2600 and <= 0x27BF
            || v is 0x2934 or 0x2935
            || v is >= 0x2B05 and <= 0x2B55
            || v is >= 0x1F000 and <= 0x1FAFF;
    }
}
