using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Kanalens medlemsomfång (kretschatten K0): okänt värde faller på det snävaste, och en person utanför omfånget är aldrig inbjudningsbar.</summary>
    public class ChatMemberScopeTests
    {
        [Theory]
        [InlineData("Club", ChatMemberScope.Club)]
        [InlineData("Region", ChatMemberScope.Region)]
        [InlineData("Any", ChatMemberScope.Any)]
        [InlineData(null, ChatMemberScope.Club)]
        [InlineData("", ChatMemberScope.Club)]
        [InlineData("region", ChatMemberScope.Club)]   // skiftlägeskänsligt: lagrade strängar byts aldrig, ett avvikande värde är ett fel och får inte bli bredare
        [InlineData("Everyone", ChatMemberScope.Club)]
        public void Okant_varde_faller_pa_det_snavaste(string? stored, ChatMemberScope expected)
            => Assert.Equal(expected, ChatMemberScopes.Parse(stored));

        [Fact]
        public void Lagrad_form_gar_runt()
        {
            foreach (var s in Enum.GetValues<ChatMemberScope>())
                Assert.Equal(s, ChatMemberScopes.Parse(ChatMemberScopes.ToStored(s)));
        }

        [Theory]
        [InlineData(ChatChannelKind.Club, ChatMemberScope.Club)]
        [InlineData(ChatChannelKind.Board, ChatMemberScope.Club)]
        [InlineData(ChatChannelKind.Custom, ChatMemberScope.Club)]
        [InlineData(ChatChannelKind.Unknown, ChatMemberScope.Club)]
        [InlineData(ChatChannelKind.Region, ChatMemberScope.Region)]
        [InlineData(ChatChannelKind.RegionBoard, ChatMemberScope.Region)]
        public void Forval_per_kanalsort(ChatChannelKind kind, ChatMemberScope expected)
            => Assert.Equal(expected, ChatMemberScopes.DefaultFor(kind));

        [Theory]
        [InlineData(ChatMemberScope.Club, true, true, true)]
        [InlineData(ChatMemberScope.Club, false, true, false)]    // i kretsen men inte i klubben: utanför en klubbkanal
        [InlineData(ChatMemberScope.Region, false, true, true)]   // i kretsen räcker för en kretskanal
        [InlineData(ChatMemberScope.Region, true, false, false)]  // klubben ensam räcker inte om kretsen inte stämmer
        [InlineData(ChatMemberScope.Any, true, true, false)]      // reserverad: släpper inget igenom
        public void Omfanget_avgor_vem_som_far_bjudas_in(ChatMemberScope scope, bool inClub, bool inRegion, bool expected)
            => Assert.Equal(expected, ChatMemberScopes.InScope(scope, inClub, inRegion));
    }
}
