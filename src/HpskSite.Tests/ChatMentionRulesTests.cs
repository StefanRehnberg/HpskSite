using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>@-omnämnanden: token i Body, namn vid läsning, maskade namn, tak och skydd mot påhittade id:n (steg 2b, 2026-12-11).</summary>
    public class ChatMentionRulesTests
    {
        private static string? Names(int id) => id switch { 1 => "Per Holm", 2 => "Eva Berg", _ => null };

        [Fact]
        public void Extract_ger_unika_id_i_ordning_och_ignorerar_trasiga_token()
        {
            Assert.Equal(new[] { 2, 1 }, ChatMentionRules.Extract("hej @[m:2] och @[m:1] och @[m:2] igen"));
            Assert.Empty(ChatMentionRules.Extract("@[m:] @[m:abc] @m:3 @[x:4] @[m:0]"));
            Assert.Empty(ChatMentionRules.Extract(null));
        }

        [Fact]
        public void Render_ersatter_token_med_namn_och_maskar_okanda_och_utTradda()
        {
            Assert.Equal("Hej @Per Holm, ses @tidigare medlem!", ChatMentionRules.Render("Hej @[m:1], ses @[m:99]!", Names));
            Assert.Equal("ingen token", ChatMentionRules.Render("ingen token", Names));
            Assert.Equal("", ChatMentionRules.Render(null, Names));
            Assert.Equal("@tidigare medlem", ChatMentionRules.Render("@[m:1]", _ => "  "));   // tomt namn maskas
        }

        [Fact]
        public void Sanitize_behaller_bara_kanalens_medlemmar_och_skriver_resten_som_vanlig_text()
        {
            var allowed = new HashSet<int> { 1, 2 };
            Assert.Equal("@[m:1] @tidigare medlem", ChatMentionRules.Sanitize("@[m:1] @[m:777]", allowed));
            Assert.Equal("@[m:1] @[m:1]", ChatMentionRules.Sanitize("@[m:1] @[m:1]", allowed));   // samma medlem två gånger = ett omnämnande
        }

        [Fact]
        public void Sanitize_har_tak_pa_antalet_olika_omnamnanden()
        {
            var allowed = Enumerable.Range(1, 30).ToHashSet();
            var body = string.Join(" ", Enumerable.Range(1, 15).Select(ChatMentionRules.MakeToken));
            var clean = ChatMentionRules.Sanitize(body, allowed);
            Assert.Equal(ChatMentionRules.MaxPerMessage, ChatMentionRules.Extract(clean).Count);
            Assert.Equal(5, clean.Split("@" + ChatMentionRules.MaskedName).Length - 1);
        }

        [Fact]
        public void Parts_delar_texten_och_summan_ar_Render()
        {
            var body = "a @[m:1] b @[m:99] c";
            var parts = ChatMentionRules.Parts(body, Names);
            Assert.Equal(ChatMentionRules.Render(body, Names), string.Concat(parts.Select(p => p.Text)));
            Assert.Equal(1, parts.Single(p => p.MemberId.HasValue).MemberId);   // maskat omnämnande bär inget id
            Assert.Empty(ChatMentionRules.Parts("", Names));
        }

        [Fact]
        public void MakeToken_ar_en_rundtur_med_Extract()
            => Assert.Equal(new[] { 42 }, ChatMentionRules.Extract(ChatMentionRules.MakeToken(42)));
    }
}
