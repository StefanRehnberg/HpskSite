namespace HpskSite.Services
{
    /// <summary>
    /// Vad som är en emoji, för all text som tar emot emojis: reaktionerna (<c>ChatReactionRules</c>) och rensningen av osynliga tecken i meddelanden och kommentarer
    /// (<c>SiteCommentRules.Validate</c>). EN avgränsning, så att "vad är en emoji" aldrig skiljer sig mellan det som lagras som reaktion och det som skrivs i en text.
    /// </summary>
    public static class EmojiText
    {
        public const int ZeroWidthJoiner = 0x200D;

        /// <summary>Tecken som kan vara en emoji (eller ingå i en): Unicodes emojiområden. Hudtonerna (1F3FB-1F3FF) och regionindikatorerna (flaggor) ligger inom 1F000-1FAFF.</summary>
        public static bool IsBase(int v) =>
            v is 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x24C2 or 0x3030 or 0x303D or 0x3297 or 0x3299
            || v is >= 0x2194 and <= 0x21AA
            || v is >= 0x231A and <= 0x23FF
            || v is >= 0x25AA and <= 0x25FE
            || v is >= 0x2600 and <= 0x27BF
            || v is 0x2934 or 0x2935
            || v is >= 0x2B05 and <= 0x2B55
            || v is >= 0x1F000 and <= 0x1FAFF;

        /// <summary>
        /// Är tecknet på <paramref name="index"/> en sammanfogare (U+200D) som binder två emojis (👩‍💻, 👨‍👩‍👧, 🏳️‍🌈)? Då ska den vara kvar. En sammanfogare var som helst annars
        /// är ett osynligt tecken som kan dölja eller förvirra text, och rensas som förut. Villkoret: en emoji strax före (med eller utan variantväljare) och en emoji direkt efter.
        /// </summary>
        public static bool IsJoinerBetweenEmojis(string s, int index)
        {
            if (index <= 0 || index >= s.Length - 1 || s[index] != (char)ZeroWidthJoiner) return false;
            var before = index - 1;
            if (s[before] == '️' && before > 0) before--;                       // variantväljaren sitter före sammanfogaren (🏳️‍🌈)
            var prev = char.IsLowSurrogate(s[before]) && before > 0 && char.IsHighSurrogate(s[before - 1]) ? char.ConvertToUtf32(s[before - 1], s[before]) : s[before];
            var next = char.IsHighSurrogate(s[index + 1]) && index + 2 < s.Length && char.IsLowSurrogate(s[index + 2]) ? char.ConvertToUtf32(s[index + 1], s[index + 2]) : s[index + 1];
            return IsBase(prev) && IsBase(next);
        }
    }
}
