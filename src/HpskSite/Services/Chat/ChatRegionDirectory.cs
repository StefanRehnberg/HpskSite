using HpskSite.Services.Kretsgranskning;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Vad chatten behöver veta om kretsar och klubbarnas krets. Ett smalt gränssnitt över kretsträdet, så att chatten inte
    /// beror på Umbraco-noder och så att reglerna kan provas med en falsk katalog. Kretsens id är alltid kretsnodens id
    /// (id-lagen: ett kretsid är aldrig ett klubbid, även om de ur samma räknare).
    /// </summary>
    public interface IChatRegionDirectory
    {
        /// <summary>Kretsens kod (till exempel "halland") eller null när id:t inte är en krets.</summary>
        string? CodeOf(int regionId);
        string? NameOf(int regionId);
        /// <summary>Kretsen klubben ligger i, 0 när klubben inte har någon.</summary>
        int RegionOfClub(int clubId);
        /// <summary>Klubbarna i kretsen (nod-id).</summary>
        IReadOnlyCollection<int> ClubsIn(int regionId);
    }

    public sealed class ChatRegionDirectory : IChatRegionDirectory
    {
        private readonly KretsCalendarService _krets;
        public ChatRegionDirectory(KretsCalendarService krets) { _krets = krets; }

        public string? CodeOf(int regionId) => regionId <= 0 ? null : _krets.Region(regionId)?.Code;
        public string? NameOf(int regionId) => regionId <= 0 ? null : _krets.Region(regionId)?.Name;
        public int RegionOfClub(int clubId) => clubId <= 0 ? 0 : _krets.RegionIdForClub(clubId);
        public IReadOnlyCollection<int> ClubsIn(int regionId) => regionId <= 0 ? Array.Empty<int>() : _krets.ClubsInRegion(regionId).Keys.ToList();
    }
}
