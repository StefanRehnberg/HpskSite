using HpskSite.Services.SiteSettings;

namespace HpskSite.Services.Chat
{
    /// <summary>EN fråga för "är klubbchatten öppen för klubben?": sajtens brytare + klubbens pilotflagga + godkänt PUB-avtal. Används av JSON-ytan och pushutskicket.</summary>
    public class ChatAvailabilityService
    {
        private readonly SiteSettingService _settings;
        private readonly ChatStore _store;
        private readonly DpaAcceptanceService _dpa;

        public ChatAvailabilityService(SiteSettingService settings, ChatStore store, DpaAcceptanceService dpa)
        {
            _settings = settings; _store = store; _dpa = dpa;
        }

        public ChatSiteMode Mode() => ChatMode.Parse(_settings.Get(ChatMode.SettingKey, "off"));

        public async Task<ChatAvailability> AvailabilityAsync(int clubId)
        {
            var mode = Mode();
            if (mode == ChatSiteMode.Off) return ChatAvailability.SiteOff;
            var pilot = mode == ChatSiteMode.Pilot && _store.IsPilotEnabled(clubId);
            var dpa = (await _dpa.GetStatusForClubAsync(clubId)).Accepted;
            return ChatMode.Availability(mode, pilot, dpa);
        }
    }
}
