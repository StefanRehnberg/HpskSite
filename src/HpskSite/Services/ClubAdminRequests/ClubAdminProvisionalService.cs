using HpskSite.Models;
using HpskSite.Services.Mail;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Den tillfälliga första klubbadmin (Stefan 2026-12-16): lagring, bekräftelse och det dagliga svepet.
    ///
    /// <para><b>⚠️ Alla tillståndsbyten är ETT villkorat UPDATE/INSERT</b> vars radantal avgör om handlingen lyckades (<c>Execute()</c>,
    /// aldrig <c>@@ROWCOUNT</c>). Påminnelsen tas med ett villkorat UPDATE på <c>ReminderSentAt IS NULL</c> FÖRE utskicket (claim före send),
    /// så två körningar mejlar aldrig samma person två gånger.</para>
    ///
    /// <para><b>Rollen tas bara bort när klubben har en annan bestående admin</b> (<see cref="ClubAdminProvisionalRules.ActionFor"/>). Är personen
    /// klubbens enda admin ligger raden kvar öppen och prövas igen nästa dygn — klubben blir aldrig tom på grund av svepet.</para>
    /// </summary>
    public class ClubAdminProvisionalService
    {
        private readonly IScopeProvider _scopeProvider;
        private readonly IMemberService _members;
        private readonly IContentService _content;
        private readonly EmailService _email;
        private readonly ILogger<ClubAdminProvisionalService> _logger;

        public ClubAdminProvisionalService(IScopeProvider scopeProvider, IMemberService members, IContentService content,
            EmailService email, ILogger<ClubAdminProvisionalService> logger)
        {
            _scopeProvider = scopeProvider; _members = members; _content = content; _email = email; _logger = logger;
        }

        public readonly record struct SweepResult(int Checked, int Reminded, int Removed, int Cancelled, int KeptNoOtherAdmin);

        // ── Läsning och handlingar ───────────────────────────────────────────────────────────

        public ClubAdminProvisional? OpenOf(int clubId, int memberId)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.FirstOrDefault<ClubAdminProvisional>(
                "SELECT * FROM ClubAdminProvisional WHERE ClubId = @0 AND MemberId = @1 AND Status = @2",
                clubId, memberId, ClubAdminProvisionalStatus.Open);
        }

        /// <summary>Gör rollen tillfällig: en ny öppen rad (en redan öppen lämnas orörd). Anropas efter att rollen getts.</summary>
        public ClubAdminProvisional? Grant(int clubId, int memberId)
        {
            var now = DateTime.Now;
            using (var scope = _scopeProvider.CreateScope(autoComplete: true))
            {
                scope.Database.Execute(@"
                    INSERT INTO ClubAdminProvisional (ClubId, MemberId, Status, GrantedAt, ExpiresAt)
                    SELECT @0, @1, @2, @3, @4
                    WHERE NOT EXISTS (SELECT 1 FROM ClubAdminProvisional WHERE ClubId = @0 AND MemberId = @1 AND Status = @2)",
                    clubId, memberId, ClubAdminProvisionalStatus.Open, now, ClubAdminProvisionalRules.ExpiresAt(now));
            }
            return OpenOf(clubId, memberId);
        }

        /// <summary>"Jag fortsätter som admin": den tillfälliga rollen blir bestående. Bara personens egen rad.</summary>
        public bool Confirm(int clubId, int memberId)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.Execute(
                "UPDATE ClubAdminProvisional SET Status = @0, EndedAt = @1 WHERE ClubId = @2 AND MemberId = @3 AND Status = @4",
                ClubAdminProvisionalStatus.Confirmed, DateTime.Now, clubId, memberId, ClubAdminProvisionalStatus.Open) == 1;
        }

        // ── Det dagliga svepet ───────────────────────────────────────────────────────────────

        public async Task<SweepResult> SweepAsync(DateTime now)
        {
            List<ClubAdminProvisional> open;
            using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                open = scope.Database.Fetch<ClubAdminProvisional>("SELECT * FROM ClubAdminProvisional WHERE Status = @0", ClubAdminProvisionalStatus.Open);

            int reminded = 0, removed = 0, cancelled = 0, kept = 0;
            foreach (var row in open)
            {
                try
                {
                    var group = $"ClubAdmin_{row.ClubId}";
                    var adminIds = _members.GetMembersInRole(group).Select(m => m.Id).ToHashSet();
                    var otherOpen = open.Where(o => o.ClubId == row.ClubId && o.Id != row.Id).Select(o => o.MemberId).ToHashSet();
                    var permanentOthers = adminIds.Count(id => id != row.MemberId && !otherOpen.Contains(id));

                    switch (ClubAdminProvisionalRules.ActionFor(now, row.ExpiresAt, row.ReminderSentAt, adminIds.Contains(row.MemberId), permanentOthers))
                    {
                        case ProvisionalAction.Cancel:
                            if (End(row.Id, ClubAdminProvisionalStatus.Cancelled)) cancelled++;
                            break;
                        case ProvisionalAction.Remove:
                            // Rollen tas bort FÖRST när raden tagits (ett villkorat UPDATE) — två körningar tar inte bort och mejlar två gånger.
                            if (End(row.Id, ClubAdminProvisionalStatus.Expired))
                            {
                                _members.DissociateRole(row.MemberId, group);
                                _logger.LogWarning("SEC: Tillfällig klubbadmin löpte ut — medlem {MemberId} för klubb {ClubId}", row.MemberId, row.ClubId);
                                removed++;
                                await MailExpiredAsync(row);
                            }
                            break;
                        case ProvisionalAction.Remind:
                            if (ClaimReminder(row.Id) && await MailReminderAsync(row)) reminded++;
                            break;
                        default:
                            if (now >= row.ExpiresAt) kept++;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Tillfällig klubbadmin {Id}: svepet kunde inte avgöra raden.", row.Id);
                }
            }
            return new SweepResult(open.Count, reminded, removed, cancelled, kept);
        }

        private bool End(int id, string status)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.Execute(
                "UPDATE ClubAdminProvisional SET Status = @0, EndedAt = @1 WHERE Id = @2 AND Status = @3",
                status, DateTime.Now, id, ClubAdminProvisionalStatus.Open) == 1;
        }

        private bool ClaimReminder(int id)
        {
            using var scope = _scopeProvider.CreateScope(autoComplete: true);
            return scope.Database.Execute(
                "UPDATE ClubAdminProvisional SET ReminderSentAt = @0 WHERE Id = @1 AND Status = @2 AND ReminderSentAt IS NULL",
                DateTime.Now, id, ClubAdminProvisionalStatus.Open) == 1;
        }

        private (string? Email, string Name, string Club) Recipient(ClubAdminProvisional row)
        {
            var m = _members.GetById(row.MemberId);
            var club = _content.GetById(row.ClubId);
            return (m?.Email, m == null ? "" : ClubAdminRequestService.NameOf(m), club?.GetValue<string>("clubName") ?? club?.Name ?? "");
        }

        private async Task<bool> MailReminderAsync(ClubAdminProvisional row)
        {
            var (email, name, club) = Recipient(row);
            if (string.IsNullOrWhiteSpace(email)) { _logger.LogWarning("Tillfällig klubbadmin {Id}: saknar e-postadress, påminnelsen kunde inte skickas.", row.Id); return false; }
            return await _email.SendClubAdminProvisionalReminderAsync(email, name, club, row.ExpiresAt);
        }

        private async Task MailExpiredAsync(ClubAdminProvisional row)
        {
            var (email, name, club) = Recipient(row);
            if (string.IsNullOrWhiteSpace(email)) return;
            await _email.SendClubAdminProvisionalExpiredAsync(email, name, club);
        }
    }
}
