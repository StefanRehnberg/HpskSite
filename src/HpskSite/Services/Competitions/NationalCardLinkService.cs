using Microsoft.AspNetCore.DataProtection;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Länken/QR:en till kontrollantens kö på telefonen, utan konto (wireframens tavla 6, samma idé som Märkenas QR). Signerad (Data Protection,
    /// egen purpose — byt aldrig strängen) och tidsbegränsad. Token bär <b>vem som är kontrollant</b>; den gäller bara så länge den personen
    /// fortfarande är värdtävlingens valda kontrollant, så att ett byte av kontrollant dödar den gamla länken (prövas i <see cref="Authorize"/>).
    /// </summary>
    public sealed class NationalCardLinkService
    {
        private const string Purpose = "NationalCardCheck.v1";
        public static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);
        private readonly ITimeLimitedDataProtector _p;
        private readonly IConfiguration _config;

        public NationalCardLinkService(IDataProtectionProvider dp, IConfiguration config)
        {
            _p = dp.CreateProtector(Purpose).ToTimeLimitedDataProtector();
            _config = config;
        }

        public string Token(int hostCompetitionId, int checkerMemberId) => _p.Protect($"chk|{hostCompetitionId}|{checkerMemberId}", Lifetime);

        public string Url(int hostCompetitionId, int checkerMemberId, string? baseUrl = null) =>
            $"{(string.IsNullOrWhiteSpace(baseUrl) ? (_config["SiteUrl"] ?? "https://pistol.nu").TrimEnd('/') : baseUrl.TrimEnd('/'))}/hemortens/kontroll?t={Uri.EscapeDataString(Token(hostCompetitionId, checkerMemberId))}";

        /// <summary>Null = ogiltig, utgången eller manipulerad.</summary>
        public (int HostCompetitionId, int MemberId)? Parse(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            try
            {
                var parts = _p.Unprotect(token).Split('|');
                if (parts.Length == 3 && parts[0] == "chk" && int.TryParse(parts[1], out var h) && int.TryParse(parts[2], out var m) && h > 0 && m > 0)
                    return (h, m);
            }
            catch { /* ogiltig eller utgången */ }
            return null;
        }

        /// <summary>
        /// Rena regler: får <paramref name="actingMemberId"/> arbeta i kön för en värdtävling vars valda kontrollant är <paramref name="currentCheckerId"/>?
        /// Bara den valda kontrollanten. 0 = ingen vald eller ingen inloggad: aldrig.
        /// </summary>
        public static bool Authorize(int currentCheckerId, int actingMemberId) => currentCheckerId > 0 && actingMemberId == currentCheckerId;
    }
}
