using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatReachRulesTests
    {
        [Fact]
        public void Vuxen_med_amne_pa_och_prenumeration_nas()
            => Assert.Equal(ChatReachBucket.Reachable, ChatReachRules.Classify(true, false, ChatAgeStatus.Adult, true, true));

        [Fact]
        public void Utan_prenumeration_och_amne_av_skiljs_at()
        {
            Assert.Equal(ChatReachBucket.NoSubscription, ChatReachRules.Classify(true, false, ChatAgeStatus.Adult, true, false));
            Assert.Equal(ChatReachBucket.TopicOff, ChatReachRules.Classify(true, false, ChatAgeStatus.Adult, false, true));
            Assert.Equal(ChatReachBucket.TopicOff, ChatReachRules.Classify(true, false, ChatAgeStatus.Adult, false, false));
        }

        [Theory]
        [InlineData(ChatAgeStatus.Missing, ChatReachBucket.MissingPersonNumber)]
        [InlineData(ChatAgeStatus.Minor, ChatReachBucket.Minor)]
        [InlineData(ChatAgeStatus.Invalid, ChatReachBucket.InvalidPersonNumber)]
        public void Den_som_inte_far_komma_in_raknas_aldrig_som_nad(ChatAgeStatus age, ChatReachBucket expected)
            => Assert.Equal(expected, ChatReachRules.Classify(true, false, age, true, true));

        [Fact]
        public void Ej_godkand_eller_last_gar_fore_aldern()
        {
            Assert.Equal(ChatReachBucket.NoAccount, ChatReachRules.Classify(false, false, ChatAgeStatus.Missing, true, true));
            Assert.Equal(ChatReachBucket.NoAccount, ChatReachRules.Classify(true, true, ChatAgeStatus.Adult, true, true));
        }

        [Fact]
        public void Summan_stammer_och_CanUse_ar_de_som_kan_komma_in()
        {
            var s = ChatReachRules.Summarize(new[]
            {
                ChatReachBucket.Reachable, ChatReachBucket.Reachable, ChatReachBucket.NoSubscription, ChatReachBucket.TopicOff,
                ChatReachBucket.MissingPersonNumber, ChatReachBucket.Minor, ChatReachBucket.InvalidPersonNumber, ChatReachBucket.NoAccount,
            });
            Assert.Equal(8, s.Total);
            Assert.Equal(2, s.Reachable);
            Assert.Equal(4, s.CanUse);
            Assert.Equal(1, s.MissingPersonNumber);
            Assert.Equal(s.Total, s.CanUse + s.MissingPersonNumber + s.InvalidPersonNumber + s.Minor + s.NoAccount);
        }
    }
}
