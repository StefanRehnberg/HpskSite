using HpskSite.Services.SitePages;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Emojis i text (chatten, förslagslistan, PQT, nyhetskommentarer): <see cref="SiteCommentRules.Validate"/> rensar osynliga tecken (bidi, nollbredd) som kan dölja eller vända text.
    /// Rensningen tog förut också emojisammanfogaren (U+200D), så 👩‍💻 blev 👩💻 och 🏳️‍🌈 blev en vit flagga och en regnbåge. Sammanfogaren mellan två emojis ska vara kvar; allt annat osynligt ska fortfarande bort.
    /// </summary>
    public class EmojiTextTests
    {
        [Theory]
        [InlineData("Bra jobb 👩‍💻")]                         // kvinna + dator
        [InlineData("🏳️‍🌈")]                                  // variantväljare före sammanfogaren
        [InlineData("❤️‍🔥")]
        [InlineData("👨‍👩‍👧‍👦 hela familjen")]
        [InlineData("🧑🏽‍🚀")]                                   // hudton + sammanfogare
        [InlineData("👍")]
        [InlineData("🇸🇪")]
        public void Sammansatta_emojis_overlever_rensningen(string text)
        {
            var (body, err) = SiteCommentRules.Validate(text);
            Assert.Null(err);
            Assert.Equal(text, body);
        }

        [Theory]
        [InlineData("a‍b", "ab")]                        // sammanfogare mellan bokstäver: osynligt, bort
        [InlineData("a​b", "ab")]                        // nollbreddsmellanrum
        [InlineData("‮abc", "abc")]                      // riktningstecken som vänder texten
        [InlineData("👍‍", "👍")]                         // sammanfogare utan efterled
        [InlineData("👍‍ x", "👍 x")]                     // efterledet är ett blanksteg, ingen emoji
        [InlineData("x‍👍", "x👍")]                       // före sammanfogaren står en bokstav
        [InlineData("‍👍", "👍")]                         // sammanfogare först
        public void Osynliga_tecken_utan_emoji_runt_omkring_rensas_som_forut(string text, string expected)
        {
            var (body, err) = SiteCommentRules.Validate(text);
            Assert.Null(err);
            Assert.Equal(expected, body);
        }
    }
}
