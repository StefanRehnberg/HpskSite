namespace HpskSite.Services.Chat
{
    public enum ChatAvailability
    {
        Available,
        /// <summary>Klubben har inte godkänt gällande PUB-avtal (DPA).</summary>
        DpaMissing
    }

    /// <summary>
    /// Klubbchatten är öppen för varje klubb som har godkänt PUB-avtalet (personuppgiftsbiträdesavtalet). Det finns ingen sajtbrytare och inga pilotklubbar
    /// (Stefan 2026-12-03). Ren funktion — anroparen läser DPA-läget.
    /// </summary>
    public static class ChatMode
    {
        public static ChatAvailability Availability(bool dpaAccepted)
            => dpaAccepted ? ChatAvailability.Available : ChatAvailability.DpaMissing;
    }
}
