using System.Net;
using HpskSite.Services.Hosting;
using HpskSite.Services.Mail;
using Umbraco.Cms.Core.Services;

namespace HpskSite.Services.Suggestions
{
    /// <summary>
    /// Mejl till sajtadministratörerna när någon anmäler ett förslag eller en kommentar. <b>Mejlet bär varken anmälarens namn eller kommentarens text</b> (en anmälan ska inte kunna avslöja vem som anmält,
    /// och texten kan nämna personer). Svarsadressen är sajtens egen (<see cref="MailReplyTo.SiteAdmin"/>, ett medvetet val — varje mejl väljer). <b>Claim före utskick</b>
    /// (<see cref="RateCounterService.TryClaimOnce"/>): samma anmälda sak mejlas högst en gång per dygn. Skickas efter att databasscopet stängts och aldrig i <c>Task.Run</c>;
    /// ett misslyckat mejl är aldrig ett fel för den som anmäler (anmälan ligger kvar i kön på sidan).
    /// </summary>
    public sealed class SuggestionAlerts
    {
        private readonly IMemberService _members;
        private readonly EmailService _email;
        private readonly RateCounterService _rate;
        private readonly ILogger<SuggestionAlerts> _logger;

        public SuggestionAlerts(IMemberService members, EmailService email, RateCounterService rate, ILogger<SuggestionAlerts> logger)
        {
            _members = members; _email = email; _rate = rate; _logger = logger;
        }

        /// <summary>Sajtadministratörer med e-postadress, en gång per adress.</summary>
        public IReadOnlyList<(string Name, string Email)> SiteAdmins()
        {
            var list = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in _members.GetMembersInRole("Administrators"))
                if (!string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            return list;
        }

        public async Task<int> ReportedAsync(int suggestionId, int commentId, bool isComment, string baseUrl)
        {
            var key = isComment ? $"forslagalert-cmt:{suggestionId}:{commentId}" : $"forslagalert-sug:{suggestionId}";
            var to = SiteAdmins();
            if (to.Count == 0 || !_rate.TryClaimOnce(key, TimeSpan.FromDays(1))) return 0;
            var subject = isComment ? "En kommentar i Förslagslistan har anmälts" : "Ett förslag i Förslagslistan har anmälts";
            var p = new List<string>
            {
                isComment ? $"En kommentar på förslag {suggestionId} har anmälts." : $"Förslag {suggestionId} har anmälts.",
                "Öppna förslaget, läs det och dölj eller ta bort det som inte hör hemma, eller markera anmälan som hanterad.",
            };
            var url = baseUrl.TrimEnd('/') + "/forslag/" + suggestionId;
            var sent = 0;
            foreach (var (name, email) in to)
            {
                try { if (await _email.SendBoardWorkNoticeAsync(email, name, subject, p, url, "Öppna förslaget", MailReplyTo.SiteAdmin)) sent++; }
                catch (Exception ex) { _logger.LogWarning(ex, "Anmälningsbesked om ett förslag till {Email} gick inte iväg.", email); }
            }
            return sent;
        }

        public static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    }
}
