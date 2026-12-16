using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Vad som får lagras som reaktion i chatten: en av de fem nycklarna eller EXAKT EN emoji (Stefan 2026-12-16). Servern bär ingen emojilista, så reglerna provas här
    /// med de svåra formerna (flaggor, familjer med osynliga sammanfogare, hudtoner, knappsymboler, England-flaggan med taggtecken) och med allt som INTE får lagras.
    /// </summary>
    public class ChatReactionRulesTests
    {
        [Theory]
        [InlineData("🎉")]                                           // enkel
        [InlineData("❤️")]                                          // med variantväljare
        [InlineData("🇸🇪")]                                    // flagga: två regionindikatorer
        [InlineData("👨‍👩‍👧‍👦")]            // familj: fyra personer + sammanfogare
        [InlineData("👍🏽")]                                    // hudton
        [InlineData("1️⃣")]                                   // knappsymbol 1
        [InlineData("#️⃣")]                                   // knappsymbol #
        [InlineData("\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F")]   // England (svart flagga + taggtecken)
        [InlineData("✅")]
        [InlineData("⭐")]
        [InlineData("🫠")]                                           // nyare tecken (Unicode 14)
        public void En_emoji_godkanns(string emoji)
        {
            Assert.True(ChatReactionRules.IsEmoji(emoji), emoji);
            Assert.True(ChatReactionRules.TryNormalize(emoji, out var n));
            Assert.False(string.IsNullOrEmpty(n));
        }

        [Theory]
        [InlineData("")]
        [InlineData("a")]
        [InlineData("A1")]
        [InlineData("1")]                                            // en siffra är ingen emoji, bara med knappsymbolens omslutande ruta
        [InlineData("#")]
        [InlineData("<b>")]
        [InlineData("<script>alert(1)</script>")]
        [InlineData("👍👍")]                                   // två emojis
        [InlineData("👍a")]
        [InlineData("a👍")]
        [InlineData("heart ")]                                       // en nyckel med blanksteg är ingen nyckel
        [InlineData("Heart")]
        [InlineData("👍​")]                                     // osynligt mellanrum
        [InlineData("‮👍")]                                     // riktningstecken
        [InlineData(" 👍")]
        [InlineData("‍")]                                       // en sammanfogare utan något att foga
        [InlineData("️")]
        [InlineData("👍‍")]                                     // sammanfogare utan efterled
        public void Allt_annat_nekas(string kind)
        {
            Assert.False(ChatReactionRules.TryNormalize(kind, out _), kind);
        }

        [Fact]
        public void Null_och_for_langt_nekas()
        {
            Assert.False(ChatReactionRules.TryNormalize(null, out _));
            Assert.False(ChatReactionRules.IsEmoji(string.Concat(Enumerable.Repeat("😀", 20))));   // 20 grafem (och 40 tecken): för många
            Assert.False(ChatReactionRules.IsEmoji(string.Join("‍", Enumerable.Repeat("👨", 12))));   // ett grafem men 35 tecken: över taket på 32
        }

        [Theory]
        [InlineData("heart", "heart")]
        [InlineData("thumbs", "thumbs")]
        [InlineData("target", "target")]
        [InlineData("❤️", "heart")]        // med variantväljare
        [InlineData("❤", "heart")]            // utan: samma reaktion
        [InlineData("👍", "thumbs")]
        [InlineData("🔥", "fire")]
        [InlineData("😢", "sad")]
        [InlineData("🎯", "target")]
        [InlineData("🎉", "🎉")]               // en annan emoji lagras som sig själv
        public void De_fem_nycklarna_och_deras_emojis_blir_samma_reaktion(string input, string expected)
        {
            Assert.True(ChatReactionRules.TryNormalize(input, out var n));
            Assert.Equal(expected, n);
        }

        [Fact]
        public void Olika_emojis_ger_olika_reaktioner()
        {
            Assert.True(ChatReactionRules.TryNormalize("🎉", out var a));
            Assert.True(ChatReactionRules.TryNormalize("🎊", out var b));
            Assert.NotEqual(a, b);
        }
    }
}
