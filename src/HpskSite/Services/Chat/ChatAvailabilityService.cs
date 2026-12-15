namespace HpskSite.Services.Chat
{
    /// <summary>
    /// EN fråga för "är chatten öppen för ägaren?". Klubb: klubben har godkänt PUB-avtalet. Krets: kretsen har godkänt samma avtal (kretsadministratören godkänner).
    /// Ingen sajtbrytare. Okänd ägare, eller en krets utan godkännande: stängt. Används av JSON-ytan och pushutskicket.
    /// </summary>
    public class ChatAvailabilityService
    {
        private readonly DpaAcceptanceService _dpa;

        public ChatAvailabilityService(DpaAcceptanceService dpa)
        {
            _dpa = dpa;
        }

        public async Task<ChatAvailability> AvailabilityAsync(int clubId)
            => ChatMode.Availability((await _dpa.GetStatusForClubAsync(clubId)).Accepted);

        public async Task<ChatAvailability> AvailabilityAsync(ChatOwner owner)
        {
            switch (owner.Type)
            {
                case ChatOwnerType.Club:
                    return await AvailabilityAsync(owner.Id);
                case ChatOwnerType.Region:
                    return ChatMode.Availability((await _dpa.GetStatusForRegionAsync(owner.Id)).Accepted);
                default:
                    return ChatAvailability.DpaMissing;
            }
        }
    }
}
