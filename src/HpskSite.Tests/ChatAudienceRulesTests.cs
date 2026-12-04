using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatAudienceRulesTests
    {
        private static ChatViewerFacts Viewer(bool board, bool admin, ChatAccessDecision access = ChatAccessDecision.Allowed)
            => new(access, board, admin, false, false, true);

        [Fact]
        public void Bara_styrelse_och_klubbadmin_far_lagga_till_grupper()
        {
            Assert.True(ChatAudienceRules.CanAddGroups(Viewer(true, false)));
            Assert.True(ChatAudienceRules.CanAddGroups(Viewer(false, true)));
            Assert.False(ChatAudienceRules.CanAddGroups(Viewer(false, false)));
        }

        [Fact]
        public void Utan_atkomst_far_ingen_lagga_till_grupper()
        {
            foreach (var a in new[] { ChatAccessDecision.NotApproved, ChatAccessDecision.Locked, ChatAccessDecision.NotMember, ChatAccessDecision.AgeUnknown })
                Assert.False(ChatAudienceRules.CanAddGroups(Viewer(true, true, a)));
        }

        [Fact]
        public void Bara_hela_klubben_och_tranings_grupper_foljer_med()
        {
            Assert.True(ChatAudienceRules.Follows(ChatAudienceKind.Club));
            Assert.True(ChatAudienceRules.Follows(ChatAudienceKind.TrainingGroup));
            Assert.False(ChatAudienceRules.Follows(ChatAudienceKind.Board));
            Assert.False(ChatAudienceRules.Follows(ChatAudienceKind.MembershipType));
            Assert.False(ChatAudienceRules.Follows(ChatAudienceKind.NewMembers));
        }

        [Fact]
        public void Urvalen_tolkas_och_ogiltiga_slaengs()
        {
            var l = ChatAudienceRules.ParseMany("club; board;tg:12;type:Senior;new;tg:0;tg:x;type:;skräp;club");
            Assert.Equal(5, l.Count);
            Assert.Contains((ChatAudienceKind.TrainingGroup, 12, (string?)null), l);
            Assert.Contains((ChatAudienceKind.MembershipType, 0, (string?)"Senior"), l);
        }

        [Fact]
        public void Fit_tar_hogst_lediga_platser_med_lagst_id_forst_och_raknar_resten()
        {
            var (take, left) = ChatAudienceRules.Fit(new[] { 9, 3, 3, 7, 1 }, 3);
            Assert.Equal(new[] { 1, 3, 7 }, take);
            Assert.Equal(1, left);
            var (none, all) = ChatAudienceRules.Fit(new[] { 1, 2 }, -4);
            Assert.Empty(none);
            Assert.Equal(2, all);
        }
    }
}
