using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Signalplanen K3: en kanalsort koden inte känner får aldrig bli läsbar för hela klubben.</summary>
    public class ChatChannelKindFailClosedTests
    {
        private static ChatViewerFacts Everything => new(ChatAccessDecision.Allowed, true, true, true, true, true);

        [Theory]
        [InlineData("Club", ChatChannelKind.Club)]
        [InlineData("Board", ChatChannelKind.Board)]
        [InlineData("Custom", ChatChannelKind.Custom)]
        [InlineData("Direct", ChatChannelKind.Unknown)]
        [InlineData("", ChatChannelKind.Unknown)]
        [InlineData(null, ChatChannelKind.Unknown)]
        public void Sorten_tolkas_och_okand_blir_Unknown(string? raw, ChatChannelKind expected)
            => Assert.Equal(expected, ChatChannelKinds.Parse(raw));

        [Fact]
        public void Okand_sort_kan_ingen_lasa_skriva_eller_moderera_ens_med_alla_roller()
        {
            var c = new ChatChannelFacts(ChatChannelKind.Unknown, ChatWriteMode.All, true, false);
            Assert.False(ChatChannelRules.CanRead(c, Everything));
            Assert.False(ChatChannelRules.CanWrite(c, Everything));
            Assert.False(ChatChannelRules.IsModerator(c, Everything));
            Assert.False(ChatChannelRules.CanModerate(c, Everything));
            Assert.False(ChatChannelRules.CanSeeExistence(c, Everything));
            Assert.False(ChatChannelRules.CanTakeOver(c, Everything));
        }

        [Fact]
        public void Okand_sort_har_inget_historikgolv_som_slapper_in_nagot()
            => Assert.Equal(DateTime.MaxValue, ChatChannelRules.HistoryFloor(ChatChannelKind.Unknown, DateTime.Now.AddYears(-5), DateTime.Now.AddYears(-5), DateTime.Now.AddYears(-5)));
    }
}
