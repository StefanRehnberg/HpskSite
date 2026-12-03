using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatModeTests
    {
        [Fact]
        public void Klubben_med_godkant_PUB_avtal_har_chatten_oppen() => Assert.Equal(ChatAvailability.Available, ChatMode.Availability(true));

        [Fact]
        public void Klubben_utan_godkant_PUB_avtal_har_den_inte() => Assert.Equal(ChatAvailability.DpaMissing, ChatMode.Availability(false));
    }
}
