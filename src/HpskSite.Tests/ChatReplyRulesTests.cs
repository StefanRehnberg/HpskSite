using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Signalplanen 2a / Expertgruppen K10: ett citat läcker aldrig mer än betraktaren själv får läsa.</summary>
    public class ChatReplyRulesTests
    {
        private static readonly DateTime Floor = new(2026, 12, 1);

        [Fact]
        public void Ett_synligt_meddelande_citeras_med_forfattare_och_utdrag()
        {
            var q = ChatReplyRules.Resolve(7, false, Floor.AddDays(1), false, "Per Holm", false, "Är någon på banan?", false, Floor);
            Assert.Equal(ChatQuoteState.Visible, q.State);
            Assert.Equal("Per Holm", q.AuthorName);
            Assert.Equal("Är någon på banan?", q.Snippet);
        }

        [Fact]
        public void Ett_meddelande_fran_fore_historikgolvet_ger_inget_innehall()
        {
            var q = ChatReplyRules.Resolve(7, false, Floor.AddDays(-1), false, "Per Holm", false, "Hemligt", false, Floor);
            Assert.Equal(ChatQuoteState.BeforeHistory, q.State);
            Assert.Null(q.AuthorName);
            Assert.Null(q.Snippet);
        }

        [Fact]
        public void Borttaget_eller_dolt_eller_system_ger_inget_innehall()
        {
            Assert.Equal(ChatQuoteState.Removed, ChatReplyRules.Resolve(1, false, Floor.AddDays(1), true, "A", false, "x", false, Floor).State);
            Assert.Equal(ChatQuoteState.Removed, ChatReplyRules.Resolve(1, true, Floor.AddDays(1), false, "A", false, "x", false, Floor).State);
            Assert.Null(ChatReplyRules.Resolve(1, false, Floor.AddDays(1), true, "A", false, "x", false, Floor).Snippet);
        }

        [Fact]
        public void En_tidigare_medlems_namn_maskas_i_citatet()
            => Assert.Equal("Tidigare medlem", ChatReplyRules.Resolve(1, false, Floor.AddDays(1), false, "Per Holm", true, "hej", false, Floor).AuthorName);

        [Fact]
        public void Utdraget_kortas_och_radbrytningar_blir_mellanslag_och_en_bild_utan_text_heter_Bild()
        {
            var longText = new string('a', 300);
            var s = ChatReplyRules.Snippet(longText, false);
            Assert.True(s.Length <= ChatReplyRules.SnippetLength + 1);
            Assert.EndsWith("…", s);
            Assert.Equal("rad ett rad två", ChatReplyRules.Snippet("rad ett\r\n\r\nrad två", false));
            Assert.Equal("Bild", ChatReplyRules.Snippet("  ", true));
        }

        [Theory]
        [InlineData(5, 5, false, false, 1, true)]    // samma kanal, synligt, efter golvet
        [InlineData(5, 6, false, false, 1, false)]   // ANNAN kanal: aldrig
        [InlineData(5, 5, true, false, 1, false)]    // systemrad
        [InlineData(5, 5, false, true, 1, false)]    // borttaget/dolt
        [InlineData(5, 5, false, false, -1, false)]  // före golvet
        public void Svarsmalet_prövas(int channel, int targetChannel, bool system, bool removed, int daysFromFloor, bool expected)
            => Assert.Equal(expected, ChatReplyRules.CanReplyTo(channel, targetChannel, system, removed, Floor.AddDays(daysFromFloor), Floor));
    }
}
