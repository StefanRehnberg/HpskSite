namespace HpskSite.Services.Chat
{
    /// <summary>EN fråga för "är klubbchatten öppen för klubben?": klubben har godkänt PUB-avtalet. Används av JSON-ytan och pushutskicket.</summary>
    public class ChatAvailabilityService
    {
        private readonly DpaAcceptanceService _dpa;

        public ChatAvailabilityService(DpaAcceptanceService dpa)
        {
            _dpa = dpa;
        }

        public async Task<ChatAvailability> AvailabilityAsync(int clubId)
            => ChatMode.Availability((await _dpa.GetStatusForClubAsync(clubId)).Accepted);
    }
}
