namespace HpskSite.Services.Chat
{
    public enum ChatSiteMode { Off, Pilot, On }

    public enum ChatAvailability
    {
        Available,
        /// <summary>Sajtens nödbrytare är av (data bevaras).</summary>
        SiteOff,
        /// <summary>Läget pilot och klubben är inte vald av sajtadmin.</summary>
        NotInPilot,
        /// <summary>Klubben har inte godkänt gällande PUB-avtal (DPA).</summary>
        DpaMissing
    }

    /// <summary>
    /// Mörk lansering (Expertgruppen K12): global brytare <c>Chat:Mode</c> = off/pilot/on (förval <b>off</b>) i <c>SiteSetting</c>, plus klubbens
    /// pilotflagga och godkänt PUB-avtal. Av bevarar all data. Ren funktion — anroparen läser inställningen och DPA-läget.
    /// </summary>
    public static class ChatMode
    {
        public const string SettingKey = "Chat:Mode";

        public static ChatSiteMode Parse(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
        {
            "on" => ChatSiteMode.On,
            "pilot" => ChatSiteMode.Pilot,
            _ => ChatSiteMode.Off, // okänt värde = av (fail closed)
        };

        public static string ToText(ChatSiteMode m) => m switch { ChatSiteMode.On => "on", ChatSiteMode.Pilot => "pilot", _ => "off" };

        public static ChatAvailability Availability(ChatSiteMode mode, bool clubInPilot, bool dpaAccepted)
        {
            if (mode == ChatSiteMode.Off) return ChatAvailability.SiteOff;
            if (mode == ChatSiteMode.Pilot && !clubInPilot) return ChatAvailability.NotInPilot;
            if (!dpaAccepted) return ChatAvailability.DpaMissing;
            return ChatAvailability.Available;
        }
    }
}
