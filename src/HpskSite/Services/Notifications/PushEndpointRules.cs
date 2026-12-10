namespace HpskSite.Services.Notifications
{
    /// <summary>
    /// Vilka adresser en push-prenumeration får peka på. Servern skickar en HTTP-förfrågan (med vår VAPID-signatur) till adressen en webbläsare angav vid prenumerationen;
    /// utan kontroll kunde en inloggad medlem ange en intern adress eller en annan webbplats och få servern att anropa den, för varje chattmeddelande. Bara https mot
    /// webbläsarnas egna pushtjänster släpps igenom: Google (Chrome, Samsung Internet, Edge på Android), Mozilla, Microsoft (Edge) och Apple (Safari, hemskärmsappar).
    /// </summary>
    public static class PushEndpointRules
    {
        private static readonly string[] ExactHosts =
        {
            "fcm.googleapis.com",
            "android.googleapis.com",
            "web.push.apple.com",
            "updates.push.services.mozilla.com",
        };

        // Delade domäner där pushtjänsten har egna underdomäner (regionala adresser).
        private static readonly string[] Suffixes =
        {
            ".push.services.mozilla.com",
            ".push.apple.com",
            ".notify.windows.com",
        };

        public static bool IsAllowed(string? endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 2000) return false;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;                 // https://google.com@intern/ …
            if (!uri.IsDefaultPort) return false;                                  // pushtjänsterna svarar på 443
            var host = uri.IdnHost.ToLowerInvariant();
            if (host.Length == 0 || System.Net.IPAddress.TryParse(host, out _)) return false;   // inga rena IP-adresser, privata eller andra
            if (ExactHosts.Contains(host)) return true;
            return Suffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal) && host.Length > s.Length);
        }
    }
}
