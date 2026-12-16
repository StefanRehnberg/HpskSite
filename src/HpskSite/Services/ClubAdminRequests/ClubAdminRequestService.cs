using HpskSite.Models;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Förfrågningar om klubbadmin: lagring, tillstånd och rollen som ges vid godkännande.
    ///
    /// <para><b>⚠️ Alla tillståndsbyten är ETT villkorat UPDATE/INSERT</b> vars radantal avgör om handlingen lyckades
    /// (<c>Execute()</c>, aldrig <c>@@ROWCOUNT</c>, som NPoco gör om till en parameter). Två som godkänner samtidigt: den ena
    /// får 1 rad, den andra 0 och <see cref="LostRace"/>. Ett dubbelklick på "Be om" ger en rad (filtrerat unikt index).</para>
    ///
    /// <para><b>Behörighet hör INTE hit</b> — kontrollern prövar vem som får godkänna (<c>IsClubAdminForClub</c>: klubbens admin,
    /// kretsens admin eller sajtadmin). Tjänsten prövar bara att läget tillåter handlingen, så samma regler gäller varje väg in.</para>
    ///
    /// <para><b>Godkännandet ÄR rollen:</b> <c>ClubAdmin_{id}</c>-gruppen, samma som <c>ClubAdmin/AssignClubAdmin</c> ger. Medlemmen måste
    /// fortfarande vara aktiv i klubben vid godkännandet.</para>
    /// </summary>
    public class ClubAdminRequestService
    {
        public const string LostRace = "Någon hann före dig. Ladda om sidan.";

        private readonly IScopeProvider _scopeProvider;
        private readonly IMemberService _members;
        private readonly IContentService _content;
        private readonly ClubRosterService _roster;
        private readonly MemberActivityService _activity;
        private readonly ILogger<ClubAdminRequestService> _logger;

        public ClubAdminRequestService(IScopeProvider scopeProvider, IMemberService members, IContentService content,
            ClubRosterService roster, MemberActivityService activity, ILogger<ClubAdminRequestService> logger)
        {
            _scopeProvider = scopeProvider; _members = members; _content = content;
            _roster = roster; _activity = activity; _logger = logger;
        }

        public readonly record struct Result(ClubAdminRequest? Request, string? Error);

        /// <summary>En admin som visas för en medlem i "fråga klubbens admin".</summary>
        public sealed record AdminInfo(int MemberId, string Name, bool Active, DateTime? LastSeenUtc);

        private static readonly string[] Tables = { "ClubAdminRequest", "ClubAdminProvisional" };

        /// <summary>Saknade tabeller som text (förfrågningarna och de tillfälliga rollerna), eller null. Kastar när frågan inte kan ställas (aldrig "saknas" av misstag).</summary>
        public string? SchemaProblem()
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            var have = scope.Database.Fetch<string>("SELECT name FROM sys.tables WHERE name IN ('ClubAdminRequest','ClubAdminProvisional')");
            var missing = Tables.Where(t => !have.Contains(t)).ToList();
            return missing.Count == 0 ? null : string.Join(", ", missing);
        }

        // ── Klubbens admin och aktivitet ─────────────────────────────────────────────────────

        public List<AdminInfo> AdminsOf(int clubId)
        {
            if (clubId <= 0) return new();
            var now = DateTime.UtcNow;
            return _members.GetMembersInRole($"ClubAdmin_{clubId}")
                .Where(m => m.IsApproved)
                .Select(m =>
                {
                    var seen = _activity.Get(m.Id).Any;
                    return new AdminInfo(m.Id, NameOf(m), ClubAdminRequestRules.IsActive(seen, now), seen);
                })
                .OrderBy(a => a.Name)
                .ToList();
        }

        public bool ClubHasActiveAdmin(int clubId) => AdminsOf(clubId).Any(a => a.Active);

        public (string State, ClubAdminRequest? Open, List<AdminInfo> Admins) StateFor(int clubId, int memberId)
        {
            var admins = AdminsOf(clubId);
            var isMember = _roster.ActiveMemberIds(clubId).Contains(memberId);
            var isAdmin = admins.Any(a => a.MemberId == memberId);
            var open = OpenOf(clubId, memberId);
            var state = ClubAdminRequestRules.StateFor(isMember, isAdmin, open != null, admins.Any(a => a.Active));
            return (state, open, admins);
        }

        // ── Läsning ───────────────────────────────────────────────────────────────────────────

        public ClubAdminRequest? Get(int id)
        {
            if (id <= 0) return null;
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.SingleOrDefaultById<ClubAdminRequest>(id);
        }

        public ClubAdminRequest? OpenOf(int clubId, int memberId)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.FirstOrDefault<ClubAdminRequest>(
                "SELECT * FROM ClubAdminRequest WHERE ClubId = @0 AND MemberId = @1 AND Status = @2", clubId, memberId, ClubAdminRequestStatus.Open);
        }

        /// <summary>Alla öppna förfrågningar, äldsta först. Kontrollern filtrerar per rad efter vad den inloggade får godkänna.</summary>
        public List<ClubAdminRequest> OpenRequests()
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.Fetch<ClubAdminRequest>(
                "SELECT * FROM ClubAdminRequest WHERE Status = @0 ORDER BY CreatedAt, Id", ClubAdminRequestStatus.Open);
        }

        // ── Handlingar ────────────────────────────────────────────────────────────────────────

        /// <summary>Medlemmen ber om adminrättigheter. Reglerna prövas här, inte bara i vyn.</summary>
        public Result Submit(int clubId, int memberId, string? message)
        {
            var (state, _, _) = StateFor(clubId, memberId);
            var why = ClubAdminRequestRules.WhyNotSubmit(state);
            if (why != null) return new Result(null, why);

            var text = ClubAdminRequestRules.CleanText(message, ClubAdminRequestRules.MaxMessageLength);
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            var inserted = scope.Database.Execute(@"
                INSERT INTO ClubAdminRequest (ClubId, MemberId, Message, Status, CreatedAt)
                SELECT @0, @1, @2, @3, @4
                WHERE NOT EXISTS (SELECT 1 FROM ClubAdminRequest WHERE ClubId = @0 AND MemberId = @1 AND Status = @3)",
                clubId, memberId, text.Length == 0 ? null : text, ClubAdminRequestStatus.Open, DateTime.Now);
            if (inserted == 0) return new Result(null, ClubAdminRequestRules.WhyNotSubmit("pending"));
            return new Result(OpenOf(clubId, memberId), null);
        }

        /// <summary>Medlemmen drar tillbaka sin egen förfrågan.</summary>
        public Result Withdraw(int id, int memberId)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            var n = scope.Database.Execute(
                "UPDATE ClubAdminRequest SET Status = @0, DecidedAt = @1 WHERE Id = @2 AND MemberId = @3 AND Status = @4",
                ClubAdminRequestStatus.Withdrawn, DateTime.Now, id, memberId, ClubAdminRequestStatus.Open);
            return n == 1 ? new Result(Get(id), null) : new Result(null, "Förfrågan finns inte eller är redan avgjord.");
        }

        /// <summary>Avslå. Den som avslår anges, med en frivillig motivering.</summary>
        public Result Reject(int id, int deciderId, string deciderName, string? note)
        {
            var text = ClubAdminRequestRules.CleanText(note, ClubAdminRequestRules.MaxNoteLength);
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            var n = scope.Database.Execute(@"
                UPDATE ClubAdminRequest SET Status = @0, DecidedAt = @1, DecidedByMemberId = @2, DecidedByName = @3, DecisionNote = @4
                WHERE Id = @5 AND Status = @6",
                ClubAdminRequestStatus.Rejected, DateTime.Now, deciderId, deciderName, text.Length == 0 ? null : text,
                id, ClubAdminRequestStatus.Open);
            return n == 1 ? new Result(Get(id), null) : new Result(null, LostRace);
        }

        /// <summary>
        /// Godkänn: tar förfrågan (ETT villkorat UPDATE), ger rollen och ångrar tagningen om rollen inte gick att ge.
        /// Medlemmen måste fortfarande vara aktiv i klubben — annars avslås godkännandet och förfrågan står kvar öppen.
        /// </summary>
        public async Task<Result> ApproveAsync(int id, int deciderId, string deciderName, string? note, Func<int, string, Task<bool>> ensureGroup)
        {
            var req = Get(id);
            if (req == null || req.Status != ClubAdminRequestStatus.Open) return new Result(null, LostRace);

            var member = _members.GetById(req.MemberId);
            if (member == null) return new Result(null, "Medlemmen finns inte längre.");
            if (!_roster.ActiveMemberIds(req.ClubId).Contains(member.Id))
                return new Result(null, $"{NameOf(member)} är inte längre medlem i klubben.");

            var club = _content.GetById(req.ClubId);
            if (club == null || club.ContentType.Alias != "club") return new Result(null, "Klubben finns inte.");

            var text = ClubAdminRequestRules.CleanText(note, ClubAdminRequestRules.MaxNoteLength);
            int claimed;
            using (var scope = _scopeProvider.CreateScope(autoComplete: true))
            {
                claimed = scope.Database.Execute(@"
                    UPDATE ClubAdminRequest SET Status = @0, DecidedAt = @1, DecidedByMemberId = @2, DecidedByName = @3, DecisionNote = @4
                    WHERE Id = @5 AND Status = @6",
                    ClubAdminRequestStatus.Approved, DateTime.Now, deciderId, deciderName, text.Length == 0 ? null : text,
                    id, ClubAdminRequestStatus.Open);
            }
            if (claimed != 1) return new Result(null, LostRace);

            try
            {
                var clubName = club.GetValue<string>("clubName") ?? club.Name ?? $"Club_{req.ClubId}";
                if (!await ensureGroup(req.ClubId, clubName))
                    throw new InvalidOperationException("Gruppen ClubAdmin_" + req.ClubId + " kunde inte skapas.");
                _members.AssignRole(member.Id, $"ClubAdmin_{req.ClubId}");
                _logger.LogWarning("SEC: Klubbadmin tilldelad via förfrågan {RequestId} — medlem {MemberId} för klubb {ClubId} (godkänd av {Decider})",
                    id, member.Id, req.ClubId, deciderId);
            }
            catch (Exception ex)
            {
                // Rollen gick inte att ge: släpp tagningen så förfrågan inte ser avgjord ut utan att något hänt.
                _logger.LogError(ex, "Förfrågan {RequestId}: rollen kunde inte ges, förfrågan öppnas igen.", id);
                using var scope = _scopeProvider.CreateScope(autoComplete: true);
                scope.Database.Execute(@"
                    UPDATE ClubAdminRequest SET Status = @0, DecidedAt = NULL, DecidedByMemberId = NULL, DecidedByName = NULL, DecisionNote = NULL
                    WHERE Id = @1 AND Status = @2", ClubAdminRequestStatus.Open, id, ClubAdminRequestStatus.Approved);
                return new Result(null, "Rollen kunde inte ges. Försök igen.");
            }
            return new Result(Get(id), null);
        }

        public static string NameOf(IMember m)
        {
            var full = $"{m.GetValue<string>("firstName")} {m.GetValue<string>("lastName")}".Trim();
            return full.Length > 0 ? full : (m.Name ?? "");
        }
    }
}
