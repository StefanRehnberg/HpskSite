using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatModeTests
    {
        [Theory]
        [InlineData(null, ChatSiteMode.Off)]
        [InlineData("", ChatSiteMode.Off)]
        [InlineData("off", ChatSiteMode.Off)]
        [InlineData("OFF", ChatSiteMode.Off)]
        [InlineData("pilot", ChatSiteMode.Pilot)]
        [InlineData(" On ", ChatSiteMode.On)]
        [InlineData("paa", ChatSiteMode.Off)]
        [InlineData("true", ChatSiteMode.Off)]
        public void Okant_eller_tomt_varde_ar_av(string? raw, ChatSiteMode expected) => Assert.Equal(expected, ChatMode.Parse(raw));

        [Fact]
        public void Av_stanger_allt_oavsett_pilot_och_dpa()
        {
            Assert.Equal(ChatAvailability.SiteOff, ChatMode.Availability(ChatSiteMode.Off, true, true));
        }

        [Fact]
        public void Pilot_kraver_vald_klubb_och_dpa()
        {
            Assert.Equal(ChatAvailability.NotInPilot, ChatMode.Availability(ChatSiteMode.Pilot, false, true));
            Assert.Equal(ChatAvailability.DpaMissing, ChatMode.Availability(ChatSiteMode.Pilot, true, false));
            Assert.Equal(ChatAvailability.Available, ChatMode.Availability(ChatSiteMode.Pilot, true, true));
        }

        [Fact]
        public void Pa_kraver_dpa_men_inte_pilotflagga()
        {
            Assert.Equal(ChatAvailability.DpaMissing, ChatMode.Availability(ChatSiteMode.On, false, false));
            Assert.Equal(ChatAvailability.Available, ChatMode.Availability(ChatSiteMode.On, false, true));
        }

        [Fact]
        public void Text_rundar_runt()
        {
            foreach (var m in Enum.GetValues<ChatSiteMode>())
                Assert.Equal(m, ChatMode.Parse(ChatMode.ToText(m)));
        }
    }
}
