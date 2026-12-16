using HpskSite.Models;
using HpskSite.Services.Mail;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace HpskSite.Services.ClubAdminRequests
{
    /// <summary>
    /// Mejlen kring förfrågningar om klubbadmin. Till klubbens och kretsens admin (sajtadmin ser förfrågan på administrationssidan
    /// och får inget mejl — Stefans beslut 2026-12-16). Ett mejl som inte gick iväg får aldrig fälla handlingen: förfrågan ligger kvar
    /// på administrationssidan, så det är bara en notis som uteblev (loggas).
    /// </summary>
    public class ClubAdminRequestNotifier
    {
        private readonly EmailService _email;
        private readonly IMemberService _members;
        private readonly IContentService _content;
        private readonly ReplyContactResolver _replies;
        private readonly HpskSite.Services.Hosting.RateCounterService _rate;
        private readonly ILogger<ClubAdminRequestNotifier> _logger;

        public ClubAdminRequestNotifier(EmailService email, IMemberService members, IContentService content,
            ReplyContactResolver replies, HpskSite.Services.Hosting.RateCounterService rate, ILogger<ClubAdminRequestNotifier> logger)
        {
            _email = email; _members = members; _content = content; _replies = replies; _rate = rate; _logger = logger;
        }

        /// <summary>Förfrågan ställd → mejl till klubbens admin och kretsens admin. Antalet mejl som gick iväg returneras.</summary>
        public async Task<int> SubmittedAsync(ClubAdminRequest req, string requesterName)
        {
            var sent = 0;
            try
            {
                // Spärren tas FÖRE utskicket: att dra tillbaka och be igen får inte bli ett sätt att mejla klubbens admin om och om igen.
                // Förfrågan ligger ändå kvar på administrationssidan.
                if (!_rate.TryClaimOnce($"cadmreq:{req.ClubId}:{req.MemberId}", TimeSpan.FromDays(1))) return 0;

                var club = _content.GetById(req.ClubId);
                var clubName = club?.GetValue<string>("clubName") ?? club?.Name ?? "";
                var region = club?.GetValue<string>("regionalFederation");

                var groups = new List<string> { $"ClubAdmin_{req.ClubId}" };
                if (!string.IsNullOrWhiteSpace(region)) groups.Add($"RegionalAdmin_{region}");

                var recipients = groups
                    .SelectMany(g => _members.GetMembersInRole(g))
                    .Where(m => m.IsApproved && !string.IsNullOrWhiteSpace(m.Email) && m.Id != req.MemberId)
                    .GroupBy(m => m.Id).Select(g => g.First())
                    .ToList();

                var replyTo = _replies.ForMember(req.MemberId);
                foreach (var r in recipients)
                {
                    if (await _email.SendClubAdminRequestSubmittedAsync(r.Email!, ClubAdminRequestService.NameOf(r), requesterName, clubName, req.Message, replyTo))
                        sent++;
                }
                if (recipients.Count == 0)
                    _logger.LogInformation("Förfrågan {RequestId}: ingen klubb- eller kretsadmin att mejla — förfrågan ligger på administrationssidan.", req.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Förfrågan {RequestId}: mejlen till klubbens och kretsens admin kunde inte skickas.", req.Id);
            }
            return sent;
        }

        /// <summary>Besked till den som bad: godkänd eller avslagen. Svarsadressen är den som avgjorde.</summary>
        public async Task<bool> DecidedAsync(ClubAdminRequest req, bool approved)
        {
            try
            {
                var member = _members.GetById(req.MemberId);
                if (member == null || string.IsNullOrWhiteSpace(member.Email)) return false;
                var club = _content.GetById(req.ClubId);
                var clubName = club?.GetValue<string>("clubName") ?? club?.Name ?? "";
                var replyTo = req.DecidedByMemberId is > 0 ? _replies.ForMember(req.DecidedByMemberId.Value) : MailReplyTo.SiteAdmin;
                return await _email.SendClubAdminRequestDecisionAsync(member.Email!, ClubAdminRequestService.NameOf(member), clubName, approved, req.DecisionNote, replyTo);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Förfrågan {RequestId}: beskedet till medlemmen kunde inte skickas.", req.Id);
                return false;
            }
        }
    }
}
