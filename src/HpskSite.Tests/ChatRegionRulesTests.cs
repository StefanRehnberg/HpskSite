using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Kretsens kanalsorter (K0/K1a): Kretsstyrelsen läses bara av styrelsen, kretsadmin är aldrig med, okänd sort faller stängt.</summary>
    public class ChatRegionRulesTests
    {
        private static ChatChannelFacts Ch(ChatChannelKind kind) => new(kind, ChatWriteMode.All, true, false);

        private static ChatViewerFacts Vw(bool board = false, bool admin = false, bool member = false, bool resp = false,
            ChatAccessDecision a = ChatAccessDecision.Allowed)
            => new(a, board, admin, member, resp, true);

        [Fact]
        public void Kretsstyrelsen_lases_bara_av_styrelsen()
        {
            Assert.True(ChatChannelRules.CanRead(Ch(ChatChannelKind.RegionBoard), Vw(board: true)));
            Assert.False(ChatChannelRules.CanRead(Ch(ChatChannelKind.RegionBoard), Vw()));
        }

        [Fact]
        public void Kretsadmin_lases_aldrig_in_i_kretsstyrelsen()
        {
            var admin = Vw(admin: true);
            Assert.False(ChatChannelRules.CanRead(Ch(ChatChannelKind.RegionBoard), admin));
            Assert.False(ChatChannelRules.IsModerator(Ch(ChatChannelKind.RegionBoard), admin));
        }

        [Fact]
        public void Ej_tillaten_lasar_inte_ens_som_styrelse()
        {
            foreach (var a in new[] { ChatAccessDecision.NotApproved, ChatAccessDecision.Locked, ChatAccessDecision.NotMember, ChatAccessDecision.Minor, ChatAccessDecision.AgeUnknown })
                Assert.False(ChatChannelRules.CanRead(Ch(ChatChannelKind.RegionBoard), Vw(board: true, a: a)));
        }

        [Fact]
        public void Styrelsen_modererar_kretsstyrelsen()
        {
            Assert.True(ChatChannelRules.CanModerate(Ch(ChatChannelKind.RegionBoard), Vw(board: true)));
            Assert.True(ChatChannelRules.CanWrite(Ch(ChatChannelKind.RegionBoard), Vw(board: true)));
        }

        [Theory]
        [InlineData("Region", ChatChannelKind.Region)]
        [InlineData("RegionBoard", ChatChannelKind.RegionBoard)]
        [InlineData("region", ChatChannelKind.Unknown)]
        [InlineData("Planning", ChatChannelKind.Unknown)]
        public void Parse_av_kretssorter(string s, ChatChannelKind expected) => Assert.Equal(expected, ChatChannelKinds.Parse(s));

        [Fact]
        public void Historiken_for_kretsstyrelsen_foljer_styrelseuppdraget()
        {
            var since = new DateTime(2020, 1, 1); var assigned = new DateTime(2024, 5, 5);
            Assert.Equal(assigned, ChatChannelRules.HistoryFloor(ChatChannelKind.RegionBoard, since, null, null, assigned));
            // Samma regel som klubbens Board: utan styrelsedatum gäller medlemsdatumet; utan något alls faller det stängt.
            Assert.Equal(since, ChatChannelRules.HistoryFloor(ChatChannelKind.RegionBoard, since, null, null, null));
            Assert.Equal(DateTime.MaxValue, ChatChannelRules.HistoryFloor(ChatChannelKind.RegionBoard, null, null, null, null));
        }
    }
}
