using HpskSite.Services.ClubAdminRequests;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Reglerna för "Be om adminrättigheter". Gränsen är 30 dagar (Stefan 2026-12-16): en admin som inte setts på 30 dagar är inaktiv,
    /// och bara en klubb där ALLA admin är inaktiva (eller saknas) tar emot förfrågningar.
    /// </summary>
    public class ClubAdminRequestRulesTests
    {
        private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Gransen_ar_30_dagar()
        {
            Assert.Equal(30, ClubAdminRequestRules.InactiveAfterDays);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(29, true)]
        [InlineData(30, true)]    // exakt 30 dygn räknas ännu som aktiv
        [InlineData(31, false)]
        [InlineData(200, false)]
        public void En_admin_ar_aktiv_hogst_30_dagar(int daysAgo, bool expected)
        {
            Assert.Equal(expected, ClubAdminRequestRules.IsActive(Now.AddDays(-daysAgo), Now));
        }

        [Fact]
        public void Aldrig_sedd_ar_inaktiv()
        {
            Assert.False(ClubAdminRequestRules.IsActive(null, Now));
        }

        [Fact]
        public void Klubb_utan_admin_har_ingen_aktiv_admin()
        {
            Assert.False(ClubAdminRequestRules.ClubHasActiveAdmin(Array.Empty<DateTime?>(), Now));
        }

        [Fact]
        public void En_aktiv_admin_racker_for_att_klubben_ar_aktiv()
        {
            var seen = new DateTime?[] { Now.AddDays(-400), null, Now.AddDays(-3) };
            Assert.True(ClubAdminRequestRules.ClubHasActiveAdmin(seen, Now));
        }

        [Fact]
        public void Bara_inaktiva_admin_ger_en_inaktiv_klubb()
        {
            var seen = new DateTime?[] { Now.AddDays(-40), null };
            Assert.False(ClubAdminRequestRules.ClubHasActiveAdmin(seen, Now));
        }

        [Theory]
        // (aktiv medlem, admin, öppen förfrågan, klubben har aktiv admin) → läge
        [InlineData(false, false, false, false, "not-member")]
        [InlineData(false, true, false, false, "not-member")]   // medlemskapet först: en icke-medlem får ingen annan väg in
        [InlineData(true, true, false, true, "is-admin")]
        [InlineData(true, true, true, false, "is-admin")]
        [InlineData(true, false, true, false, "pending")]
        [InlineData(true, false, true, true, "pending")]        // en redan ställd förfrågan står kvar även om en admin dyker upp
        [InlineData(true, false, false, true, "ask-admin")]
        [InlineData(true, false, false, false, "can-request")]
        public void Laget_foljer_reglerna(bool member, bool admin, bool open, bool activeAdmin, string expected)
        {
            Assert.Equal(expected, ClubAdminRequestRules.StateFor(member, admin, open, activeAdmin));
        }

        [Fact]
        public void Bara_can_request_far_ställa_en_forfragan()
        {
            Assert.Null(ClubAdminRequestRules.WhyNotSubmit("can-request"));
            foreach (var state in new[] { "not-member", "is-admin", "pending", "ask-admin", "okänt" })
                Assert.False(string.IsNullOrWhiteSpace(ClubAdminRequestRules.WhyNotSubmit(state)), state);
        }

        [Fact]
        public void En_aktiv_klubb_hanvisar_till_adminen()
        {
            Assert.Contains("aktiv admin", ClubAdminRequestRules.WhyNotSubmit("ask-admin"));
        }

        [Fact]
        public void Texten_trimmas_och_kortas()
        {
            Assert.Equal("hej", ClubAdminRequestRules.CleanText("  hej  ", 10));
            Assert.Equal("", ClubAdminRequestRules.CleanText(null, 10));
            Assert.Equal(5, ClubAdminRequestRules.CleanText(new string('x', 50), 5).Length);
        }
    }
}
