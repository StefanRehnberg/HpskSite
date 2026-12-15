using HpskSite.Models;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services
{
    /// <summary>
    /// Reads and writes <see cref="ClubDpaAcceptance"/> rows — a club's electronic
    /// acceptance of the Personuppgiftsbiträdesavtal (DPA). Acceptance is per club,
    /// per contract version. A club is "current" when it has accepted
    /// <see cref="DpaInfo.Version"/>.
    /// </summary>
    public class DpaAcceptanceService
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly ILogger<DpaAcceptanceService> _logger;

        public DpaAcceptanceService(
            IUmbracoDatabaseFactory databaseFactory,
            ILogger<DpaAcceptanceService> logger)
        {
            _databaseFactory = databaseFactory;
            _logger = logger;
        }

        public record DpaStatus(
            bool Accepted,            // true when the club has accepted the CURRENT version
            string CurrentVersion,
            string? AcceptedVersion,  // the latest version the club has accepted (any)
            DateTime? AcceptedDate,
            string? AcceptedByName);

        /// <summary>
        /// Returns the club's acceptance status against the current contract version.
        /// Defensive: any DB error (e.g. table not yet created) is treated as "not accepted"
        /// so the gate never hard-fails the club admin panel.
        /// </summary>
        public async Task<DpaStatus> GetStatusForClubAsync(int clubId)
        {
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                var rows = await db.FetchAsync<ClubDpaAcceptance>(
                    "WHERE ClubId = @0 ORDER BY AcceptedDate DESC", clubId);

                var latest = rows.FirstOrDefault();
                var current = rows.FirstOrDefault(r => r.DpaVersion == DpaInfo.Version);

                if (current != null)
                    return new DpaStatus(true, DpaInfo.Version, current.DpaVersion,
                        current.AcceptedDate, current.AcceptedByName);

                return new DpaStatus(false, DpaInfo.Version, latest?.DpaVersion,
                    latest?.AcceptedDate, latest?.AcceptedByName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not read ClubDpaAcceptance for club {ClubId} — treating as not accepted. " +
                    "Has create-club-dpa-acceptance-table.sql been run?", clubId);
                return new DpaStatus(false, DpaInfo.Version, null, null, null);
            }
        }

        /// <summary>
        /// Kretsens status mot den aktuella avtalsversionen (samma avtal som klubbarna). Ett fel (till exempel att tabellen
        /// ännu inte finns) räknas som "inte godkänt" — fail closed, kretschatten förblir stängd.
        /// </summary>
        public async Task<DpaStatus> GetStatusForRegionAsync(int regionId)
        {
            if (regionId <= 0) return new DpaStatus(false, DpaInfo.Version, null, null, null);
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                var rows = await db.FetchAsync<RegionDpaAcceptance>("WHERE RegionId = @0 ORDER BY AcceptedDate DESC", regionId);
                var latest = rows.FirstOrDefault();
                var current = rows.FirstOrDefault(r => r.DpaVersion == DpaInfo.Version);
                if (current != null)
                    return new DpaStatus(true, DpaInfo.Version, current.DpaVersion, current.AcceptedDate, current.AcceptedByName);
                return new DpaStatus(false, DpaInfo.Version, latest?.DpaVersion, latest?.AcceptedDate, latest?.AcceptedByName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read RegionDpaAcceptance for region {RegionId} — treating as not accepted. Has create-region-dpa-acceptance-table.sql been run?", regionId);
                return new DpaStatus(false, DpaInfo.Version, null, null, null);
            }
        }

        /// <summary>Alla kretsars status, nycklat på kretsnodens id. Kretsar som aldrig godkänt saknas i ordlistan.</summary>
        public async Task<IReadOnlyDictionary<int, DpaStatus>> GetAllRegionStatusesAsync()
        {
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                var rows = await db.FetchAsync<RegionDpaAcceptance>("ORDER BY AcceptedDate DESC");
                return rows.GroupBy(r => r.RegionId).ToDictionary(g => g.Key, g =>
                {
                    var latest = g.First();
                    var current = g.FirstOrDefault(r => r.DpaVersion == DpaInfo.Version);
                    return current != null
                        ? new DpaStatus(true, DpaInfo.Version, current.DpaVersion, current.AcceptedDate, current.AcceptedByName)
                        : new DpaStatus(false, DpaInfo.Version, latest.DpaVersion, latest.AcceptedDate, latest.AcceptedByName);
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read RegionDpaAcceptance overview — treating as none accepted.");
                return new Dictionary<int, DpaStatus>();
            }
        }

        /// <summary>Som <see cref="RecordAcceptanceAsync"/> men för en krets. Returnerar true vid kretsens FÖRSTA godkännande av versionen.</summary>
        public async Task<bool> RecordRegionAcceptanceAsync(int regionId, int memberId, string? memberName, string? ipAddress)
        {
            if (regionId <= 0) throw new ArgumentOutOfRangeException(nameof(regionId));
            using var db = _databaseFactory.CreateDatabase();
            var existing = await db.SingleOrDefaultAsync<RegionDpaAcceptance>("WHERE RegionId = @0 AND DpaVersion = @1", regionId, DpaInfo.Version);
            if (existing != null)
            {
                existing.AcceptedByMemberId = memberId;
                existing.AcceptedByName = memberName;
                existing.AcceptedDate = DateTime.Now;
                existing.IpAddress = ipAddress;
                await db.UpdateAsync(existing);
            }
            else
            {
                await db.InsertAsync(new RegionDpaAcceptance
                {
                    RegionId = regionId, DpaVersion = DpaInfo.Version, AcceptedByMemberId = memberId,
                    AcceptedByName = memberName, AcceptedDate = DateTime.Now, IpAddress = ipAddress,
                });
            }
            _logger.LogInformation("Region {RegionId} accepted DPA version {Version} (by member {MemberId}).", regionId, DpaInfo.Version, memberId);
            return existing == null;
        }

        /// <summary>
        /// Returns the acceptance status for every club that has at least one acceptance
        /// row, keyed by ClubId. A single table read (no per-club queries) — the caller
        /// joins this against the club list from the content cache. Clubs absent from the
        /// dictionary have never accepted any version (treat as not accepted).
        /// Defensive: any DB error (e.g. table not yet created) yields an empty dictionary.
        /// </summary>
        public async Task<IReadOnlyDictionary<int, DpaStatus>> GetAllStatusesAsync()
        {
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                var rows = await db.FetchAsync<ClubDpaAcceptance>("ORDER BY AcceptedDate DESC");

                return rows
                    .GroupBy(r => r.ClubId)
                    .ToDictionary(g => g.Key, g =>
                    {
                        var latest = g.First(); // group preserves source order → newest first
                        var current = g.FirstOrDefault(r => r.DpaVersion == DpaInfo.Version);

                        if (current != null)
                            return new DpaStatus(true, DpaInfo.Version, current.DpaVersion,
                                current.AcceptedDate, current.AcceptedByName);

                        return new DpaStatus(false, DpaInfo.Version, latest.DpaVersion,
                            latest.AcceptedDate, latest.AcceptedByName);
                    });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not read ClubDpaAcceptance overview — treating as none accepted. " +
                    "Has create-club-dpa-acceptance-table.sql been run?");
                return new Dictionary<int, DpaStatus>();
            }
        }

        /// <summary>
        /// Records (or refreshes) the club's acceptance of the current contract version.
        /// Idempotent on (ClubId, DpaInfo.Version): a repeat accept just updates the
        /// timestamp / acceptor on the existing row rather than creating duplicates.
        /// </summary>
        /// <returns>true när det är klubbens FÖRSTA godkännande av den aktuella versionen (en förnyad bekräftelse ger false).</returns>
        public async Task<bool> RecordAcceptanceAsync(int clubId, int memberId, string? memberName, string? ipAddress)
        {
            using var db = _databaseFactory.CreateDatabase();

            var existing = await db.SingleOrDefaultAsync<ClubDpaAcceptance>(
                "WHERE ClubId = @0 AND DpaVersion = @1", clubId, DpaInfo.Version);

            if (existing != null)
            {
                existing.AcceptedByMemberId = memberId;
                existing.AcceptedByName = memberName;
                existing.AcceptedDate = DateTime.Now;
                existing.IpAddress = ipAddress;
                await db.UpdateAsync(existing);
            }
            else
            {
                await db.InsertAsync(new ClubDpaAcceptance
                {
                    ClubId = clubId,
                    DpaVersion = DpaInfo.Version,
                    AcceptedByMemberId = memberId,
                    AcceptedByName = memberName,
                    AcceptedDate = DateTime.Now,
                    IpAddress = ipAddress
                });
            }

            _logger.LogInformation(
                "Club {ClubId} accepted DPA version {Version} (by member {MemberId}).",
                clubId, DpaInfo.Version, memberId);
            return existing == null;
        }
    }
}
