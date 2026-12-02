using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatMessageRulesTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   \n  ")]
        public void Tom_text_nekas(string? body)
        {
            Assert.Equal(ChatBodyCheck.Empty, ChatMessageRules.CheckBody(body, out _));
        }

        [Fact]
        public void Text_pa_taket_gar_over_taket_nekas()
        {
            Assert.Equal(ChatBodyCheck.Ok, ChatMessageRules.CheckBody(new string('a', 2000), out _));
            Assert.Equal(ChatBodyCheck.TooLong, ChatMessageRules.CheckBody(new string('a', 2001), out _));
        }

        [Fact]
        public void Texten_trimmas_men_radbrytningar_inuti_behalls()
        {
            ChatMessageRules.CheckBody("  hej\r\nvarlden \r ", out var clean);
            Assert.Equal("hej\nvarlden", clean);
        }

        [Fact]
        public void Kontrolltecken_tas_bort_men_radbrytning_och_tabb_stannar()
        {
            Assert.Equal("a\nb\tc", ChatMessageRules.StripControlChars("a\u0000\nb\u0007\tc"));
        }

        [Fact]
        public void Borttagning_forfattaren_eller_moderatorn_ingen_annan()
        {
            Assert.True(ChatMessageRules.CanDelete(5, 5, false));
            Assert.True(ChatMessageRules.CanDelete(9, 5, true));
            Assert.False(ChatMessageRules.CanDelete(9, 5, false));
            Assert.False(ChatMessageRules.CanDelete(5, null, false));   // systemmeddelande
            Assert.True(ChatMessageRules.CanDelete(5, null, true));
        }

        [Fact]
        public void Bara_allvarligt_gar_direkt_till_sajtadmin()
        {
            Assert.True(ChatMessageRules.GoesStraightToSiteAdmin(ChatMessageRules.CategorySerious));
            Assert.False(ChatMessageRules.GoesStraightToSiteAdmin(ChatMessageRules.CategoryInappropriate));
            Assert.False(ChatMessageRules.GoesStraightToSiteAdmin(ChatMessageRules.CategorySpam));
        }

        [Fact]
        public void Okand_kategori_ar_inte_kand()
        {
            Assert.False(ChatMessageRules.IsKnownCategory("Hot"));
            Assert.False(ChatMessageRules.IsKnownCategory(null));
            Assert.True(ChatMessageRules.IsKnownCategory("Spam"));
        }

        [Fact]
        public void Fristen_ar_sju_dagar_och_vanlig_rapport_gar_vidare_efter_den()
        {
            var t = new DateTime(2026, 12, 2, 12, 0, 0);
            var due = ChatMessageRules.DueDate(t);
            Assert.Equal(t.AddDays(7), due);
            Assert.False(ChatMessageRules.ShouldEscalate("Open", "Inappropriate", due, due.AddSeconds(-1)));
            Assert.True(ChatMessageRules.ShouldEscalate("Open", "Inappropriate", due, due));
            Assert.True(ChatMessageRules.ShouldEscalate("Open", "Spam", due, due.AddDays(1)));
        }

        [Fact]
        public void Behandlad_eller_allvarlig_eskaleras_inte_av_fristen()
        {
            var due = new DateTime(2026, 12, 9);
            Assert.False(ChatMessageRules.ShouldEscalate("Handled", "Spam", due, due.AddDays(5)));
            Assert.False(ChatMessageRules.ShouldEscalate("Escalated", "Spam", due, due.AddDays(5)));
            Assert.False(ChatMessageRules.ShouldEscalate("Open", "Serious", due, due.AddDays(5))); // gick redan direkt
        }

        [Fact]
        public void Dagar_kvar_rundas_uppat_och_gar_inte_under_noll()
        {
            var due = new DateTime(2026, 12, 9, 12, 0, 0);
            Assert.Equal(6, ChatMessageRules.DaysLeft(due, new DateTime(2026, 12, 3, 13, 0, 0)));
            Assert.Equal(0, ChatMessageRules.DaysLeft(due, due.AddDays(3)));
        }

        [Fact]
        public void Avrundning_av_fristen_till_hela_sekunder_ger_inte_en_dag_for_mycket()
        {
            var reported = new DateTime(2026, 12, 2, 12, 0, 0, 400);
            var storedDue = new DateTime(2026, 12, 9, 12, 0, 0);          // DATETIME2(0) rundade .4 s till närmaste hela sekund
            var storedDueRoundedUp = storedDue.AddSeconds(1);              // och uppåt när det var .6
            Assert.Equal(7, ChatMessageRules.DaysLeft(storedDueRoundedUp, reported.AddMilliseconds(100)));
            Assert.Equal(7, ChatMessageRules.DaysLeft(storedDue, reported));
            Assert.Equal(7, ChatMessageRules.DaysLeft(storedDue, reported.AddHours(1)));    // 6,96 dygn kvar rundas uppåt
            Assert.Equal(6, ChatMessageRules.DaysLeft(storedDue, reported.AddDays(1).AddHours(1)));
        }

        [Theory]
        [InlineData(0, "")]
        [InlineData(1, "1")]
        [InlineData(99, "99")]
        [InlineData(100, "99+")]
        [InlineData(340, "99+")]
        public void Olasta_visas_som_99_plus(int n, string label)
        {
            Assert.Equal(label, ChatMessageRules.UnreadLabel(n));
        }

        [Fact]
        public void Lasmarkoren_flyttas_bara_framat()
        {
            Assert.True(ChatMessageRules.ShouldAdvanceMarker(5, 6));
            Assert.False(ChatMessageRules.ShouldAdvanceMarker(5, 5));
            Assert.False(ChatMessageRules.ShouldAdvanceMarker(5, 3));
        }
    }
}
