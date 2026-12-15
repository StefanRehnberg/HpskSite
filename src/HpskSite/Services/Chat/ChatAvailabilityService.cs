namespace HpskSite.Services.Chat
{
    /// <summary>
    /// EN fråga för "är chatten öppen för ägaren?". Klubb: klubben har godkänt PUB-avtalet. Krets: kretsen har godkänt samma avtal OCH sajtbrytaren
    /// <c>Chat:RegionEnabled</c> är på (förval av). Okänd ägare, eller en krets utan godkännande: stängt. Används av JSON-ytan och pushutskicket.
    /// </summary>
    public class ChatAvailabilityService
    {
        private readonly DpaAcceptanceService _dpa;
        private readonly IChatRegionSwitch _regionSwitch;

        public ChatAvailabilityService(DpaAcceptanceService dpa, IChatRegionSwitch regionSwitch)
        {
            _dpa = dpa;
            _regionSwitch = regionSwitch;
        }

        /// <summary>Är sajtbrytaren för kretschatten på? Skiljer "avtalet saknas" från "funktionen är av" (det senare avslöjas aldrig för någon).</summary>
        public bool RegionEnabled => _regionSwitch.IsEnabled;

        public async Task<ChatAvailability> AvailabilityAsync(int clubId)
            => ChatMode.Availability((await _dpa.GetStatusForClubAsync(clubId)).Accepted);

        public async Task<ChatAvailability> AvailabilityAsync(ChatOwner owner)
        {
            switch (owner.Type)
            {
                case ChatOwnerType.Club:
                    return await AvailabilityAsync(owner.Id);
                case ChatOwnerType.Region:
                    if (!_regionSwitch.IsEnabled) return ChatAvailability.DpaMissing;
                    return ChatMode.Availability((await _dpa.GetStatusForRegionAsync(owner.Id)).Accepted);
                default:
                    return ChatAvailability.DpaMissing;
            }
        }
    }

    /// <summary>Sajtbrytaren för kretschatten (<c>Chat:RegionEnabled</c>, förval av). Ett gränssnitt så att reglerna kan provas utan konfiguration.</summary>
    public interface IChatRegionSwitch { bool IsEnabled { get; } }

    public sealed class ConfigChatRegionSwitch : IChatRegionSwitch
    {
        private readonly IConfiguration _config;
        public ConfigChatRegionSwitch(IConfiguration config) { _config = config; }
        public bool IsEnabled => _config.GetValue<bool>("Chat:RegionEnabled");
    }
}
