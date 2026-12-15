using System.Net;
using HpskSite.Services.Hosting;
using HpskSite.Services.Mail;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Mejl om rapporterade chattinlägg (klubbchatten 1a). Mottagare: klubbens styrelse (ingen styrelse inlagd = klubbadmin, reserven);
    /// allvarliga och eskalerade rapporter dessutom sajtadministratörerna. <b>Mejlet bär aldrig inläggets text eller rapportörens namn</b> —
    /// bara vad som väntar och en länk till chatten. Svarsadress = klubbens kontaktadress (annars sajtägaren), aldrig rapportören.
    /// Claim före utskick (<see cref="RateCounterService.TryClaimOnce"/>); ett misslyckat mejl är aldrig ett fel för den som rapporterar.
    /// </summary>
    public sealed class ChatAlerts
    {
        private readonly IMemberService _members;
        private readonly IUmbracoDatabaseFactory _factory;
        private readonly BoardWorkService _work;
        private readonly EmailService _email;
        private readonly RateCounterService _rate;
        private readonly ILogger<ChatAlerts> _logger;
        private readonly IChatRegionDirectory _regions;

        public ChatAlerts(IMemberService members, IUmbracoDatabaseFactory factory, BoardWorkService work, EmailService email, RateCounterService rate, IChatRegionDirectory regions, ILogger<ChatAlerts> logger)
        {
            _members = members; _factory = factory; _work = work; _email = email; _rate = rate; _regions = regions; _logger = logger;
        }

        private static bool IsRegion(ChatOwner o) => o.Type == ChatOwnerType.Region;
        private static string ChatWord(ChatOwner o) => IsRegion(o) ? "kretschatten" : "klubbchatten";

        /// <summary>De ansvariga för en ägare: klubbens styrelse/admin eller kretsens styrelse/kretsadmin.</summary>
        public IReadOnlyList<(string Name, string Email)> ResponsibleRecipients(ChatOwner o)
            => IsRegion(o) ? ResponsibleRecipients(o.Id, _regions.CodeOf(o.Id)) : ResponsibleRecipients(o.Id);

        /// <summary>Styrelsens ledamöter med e-post; saknas styrelsen: klubbens egna administratörer.</summary>
        public IReadOnlyList<(string Name, string Email)> ResponsibleRecipients(int clubId)
        {
            List<int> ids;
            using (var db = _factory.CreateDatabase())
                ids = db.Fetch<int>("SELECT DISTINCT MemberId FROM BoardRoles WHERE OwnerType = 0 AND OwnerId = @0 AND IsActive = 1 AND IsBoardMember = 1", clubId);
            var list = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                var m = _members.GetById(id);
                if (m != null && !string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            }
            if (list.Count == 0)
                foreach (var m in _members.GetMembersInRole($"ClubAdmin_{clubId}"))
                    if (!string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            return list;
        }

        /// <summary>
        /// Kretsens ansvariga (Stefans beslut 2026-12-15): kretsstyrelsens ledamöter med e-post (<c>BoardRoles OwnerType 1</c>); saknas styrelsen
        /// kretsens egna administratörer (<c>RegionalAdmin_{kod}</c>, aldrig sajt- eller klubbadmin). Okänd krets = ingen alls.
        /// </summary>
        public IReadOnlyList<(string Name, string Email)> ResponsibleRecipients(int regionId, string? regionCode)
        {
            var list = new List<(string, string)>();
            if (regionId <= 0 || string.IsNullOrEmpty(regionCode)) return list;
            List<int> ids;
            using (var db = _factory.CreateDatabase())
                ids = db.Fetch<int>("SELECT DISTINCT MemberId FROM BoardRoles WHERE OwnerType = 1 AND OwnerId = @0 AND IsActive = 1 AND IsBoardMember = 1", regionId);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                var m = _members.GetById(id);
                if (m != null && !string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            }
            if (list.Count == 0)
                foreach (var m in _members.GetMembersInRole($"RegionalAdmin_{regionCode}"))
                    if (!string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            return list;
        }

        public IReadOnlyList<(string Name, string Email)> SiteAdminRecipients()
        {
            var list = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in _members.GetMembersInRole("Administrators"))
                if (!string.IsNullOrWhiteSpace(m.Email) && seen.Add(m.Email.Trim())) list.Add((m.Name ?? "", m.Email.Trim()));
            return list;
        }

        /// <summary>En ny rapport: styrelsen alltid, sajtadmin dessutom när den är allvarlig.</summary>
        public Task ReportedAsync(int clubId, string clubName, int reportId, string category, string chatUrl)
            => ReportedAsync(ChatOwner.Club(clubId), clubName, reportId, category, chatUrl);

        public async Task ReportedAsync(ChatOwner owner, string clubName, int reportId, string category, string chatUrl)
        {
            var serious = ChatMessageRules.GoesStraightToSiteAdmin(category);
            var word = ChatWord(owner);
            await SendAsync(ResponsibleRecipients(owner), owner.Id, clubName, $"chat-report:{reportId}:board",
                serious ? $"Ett inlägg i {word} har rapporterats som allvarligt" : $"Ett inlägg i {word} har rapporterats",
                new List<string>
                {
                    serious
                        ? "Ett inlägg har rapporterats som olagligt eller allvarligt. Det är dolt för alla i kanalen och har gått till pistol.nu för granskning."
                        : $"Ett inlägg har rapporterats. Ni har {ChatMessageRules.ReportDueDays} dagar på er att behandla rapporten innan den går vidare till pistol.nu.",
                    $"Öppna {word} och titta under Rapporter. Den som rapporterade syns inte för författaren.",
                }, chatUrl, IsRegion(owner) ? "Öppna kretschatten" : "Öppna klubbchatten", clubReply: true, ownerType: IsRegion(owner) ? HpskSite.Models.DocumentOwnerType.Region : HpskSite.Models.DocumentOwnerType.Club);
            if (serious) await NotifySiteAdminsAsync(clubName, reportId, "allvarlig", chatUrl);
        }

        /// <summary>En vanlig rapport vars frist gått ut har gått vidare: sajtadmin får veta.</summary>
        public Task EscalatedAsync(int clubId, string clubName, int reportId, string chatUrl) => NotifySiteAdminsAsync(clubName, reportId, "obehandlad efter fristen", chatUrl);

        /// <summary>Sajtadmin har öppnat en rapport i stödläge: klubbens ansvariga får veta (åtkomsten är loggad i SiteAudit).</summary>
        public Task SupportReadAsync(int clubId, string clubName, int reportId, string chatUrl)
            => SupportReadAsync(ChatOwner.Club(clubId), clubName, reportId, chatUrl);

        public Task SupportReadAsync(ChatOwner owner, string clubName, int reportId, string chatUrl)
            => SendAsync(ResponsibleRecipients(owner), owner.Id, clubName, $"chat-report:{reportId}:support", $"pistol.nu har läst ett rapporterat inlägg i {ChatWord(owner)}",
                new List<string>
                {
                    $"En administratör på pistol.nu har öppnat ett rapporterat inlägg i {ChatWord(owner)} för granskning. Åtkomsten har loggats tillsammans med en angiven orsak.",
                    "Det är bara rapporterade inlägg som kan öppnas på det här sättet.",
                }, chatUrl, IsRegion(owner) ? "Öppna kretschatten" : "Öppna klubbchatten", clubReply: true, ownerType: IsRegion(owner) ? HpskSite.Models.DocumentOwnerType.Region : HpskSite.Models.DocumentOwnerType.Club);

        private Task NotifySiteAdminsAsync(string clubName, int reportId, string why, string chatUrl)
            => SendAsync(SiteAdminRecipients(), 0, clubName, $"chat-report:{reportId}:admin", $"Chattrapport väntar på pistol.nu: {clubName}",
                new List<string>
                {
                    $"En rapport från klubbchatten i <strong>{H(clubName)}</strong> väntar ({why}).",
                    "Inlägget öppnas bara i stödläge: du anger orsak, åtkomsten loggas och klubben får ett mejl.",
                }, chatUrl, "Öppna", clubReply: false);

        public enum ReminderOutcome { Sent, AlreadySentRecently, NoRecipients }

        /// <summary>
        /// Ansvarigas knapp "Påminn dem som inte läst": ett mejl per mottagare, högst ett utskick per klubb och dygn, högst
        /// <see cref="MailLimits.MaxRecipientsPerSend"/> mottagare. <b>Mejlet bär aldrig något meddelande</b> — bara att det finns nytt. Svar går till klubben.
        /// </summary>
        public async Task<(ReminderOutcome Outcome, int Sent, bool Capped)> UnreadReminderAsync(int clubId, string clubName,
            IReadOnlyList<(string Name, string Email)> to, string chatUrl)
        {
            if (to.Count == 0) return (ReminderOutcome.NoRecipients, 0, false);
            if (!_rate.TryClaimOnce($"chat-remind:{clubId}", TimeSpan.FromDays(1))) return (ReminderOutcome.AlreadySentRecently, 0, false);
            var sent = await DeliverAsync(to, clubId, "Det finns nytt i klubbchatten",
                new List<string>
                {
                    $"Det finns nya meddelanden i klubbchatten i <strong>{H(clubName)}</strong>. Öppna chatten för att läsa dem.",
                    "Mejlet innehåller inte själva meddelandena. Vill du inte ha påminnelser kan du stänga av notiserna från klubbchatten i din profil.",
                }, chatUrl, "Öppna klubbchatten", clubReply: true);
            return (ReminderOutcome.Sent, sent, to.Count > MailLimits.MaxRecipientsPerSend);
        }

        /// <summary>Påminnelse till EN medlem som saknar (eller har ogiltigt) personnummer. Högst en per medlem och vecka.</summary>
        public async Task<ReminderOutcome> PersonNumberReminderAsync(int clubId, string clubName, int memberId, string name, string email, string profileUrl)
        {
            if (string.IsNullOrWhiteSpace(email)) return ReminderOutcome.NoRecipients;
            if (!_rate.TryClaimOnce($"chat-pn-remind:{clubId}:{memberId}", TimeSpan.FromDays(7))) return ReminderOutcome.AlreadySentRecently;
            await DeliverAsync(new List<(string, string)> { (name, email) }, clubId, "Bekräfta att du är 18 år för att komma in i klubbchatten",
                new List<string>
                {
                    $"Klubben <strong>{H(clubName)}</strong> har klubbchatt på pistol.nu. Den är för medlemmar från 18 år, och vi vet inte din ålder än: personnumret saknas eller är inte giltigt i din profil.",
                    "Öppna klubbchatten och välj: skriv in ditt personnummer (rekommenderas, det används också till Föreningsintyg och åldersavdrag för guldserier) eller intyga att du är minst 18 år. Personnumret visas aldrig för andra medlemmar.",
                }, profileUrl, "Öppna klubbchatten", clubReply: true);
            return ReminderOutcome.Sent;
        }

        /// <summary>
        /// Mejlet till den som bjudits in till en egen kanal (tavla 8). Det säger att en inbjudan finns, vem som bjöd och kanalens namn; <b>aldrig ett meddelande</b>.
        /// Svar går till klubbens kontaktadress. Högst ett mejl per kanal och mottagare och dygn (claim före utskick). Den som inte öppnar chatten når annars aldrig inbjudan.
        /// </summary>
        public async Task<bool> ChannelInviteAsync(int clubId, string clubName, int channelId, int memberId, string toName, string toEmail,
            string inviterName, string channelName, string chatUrl)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;
            if (!_rate.TryClaimOnce($"chat-invite:{channelId}:{memberId}", TimeSpan.FromDays(1))) return false;
            var sent = await DeliverAsync(new List<(string, string)> { (toName, toEmail.Trim()) }, clubId, $"Du har blivit inbjuden till kanalen {channelName}",
                new List<string>
                {
                    $"{H(inviterName)} har bjudit in dig till kanalen <strong>{H(channelName)}</strong> i {H(clubName)}.",
                    "Öppna inbjudan på pistol.nu för att se vad kanalen är och gå med. Mejlet innehåller inga meddelanden.",
                    "Du får inget mer mejl om kanalen. Vill du inte vara med behöver du inte göra något.",
                }, chatUrl, "Se inbjudan", clubReply: true);
            return sent > 0;
        }

        /// <summary>
        /// En medlem har bett klubben starta klubbchatten. Mottagare: klubbadmin när PUB-avtalet saknas (bara de kan godkänna det), annars styrelsen och klubbadmin.
        /// Mejlet säger aldrig vem som bad. Högst ett mejl per klubb och dygn (claim före utskick). Svar går till klubbens kontaktadress.
        /// </summary>
        public async Task<int> StartRequestedAsync(int clubId, string clubName, bool dpaMissing, string chatUrl)
        {
            var to = new List<(string Name, string Email)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string? name, string? email) { if (!string.IsNullOrWhiteSpace(email) && seen.Add(email.Trim())) to.Add((name ?? "", email.Trim())); }
            foreach (var m in _members.GetMembersInRole($"ClubAdmin_{clubId}")) Add(m.Name, m.Email);
            if (!dpaMissing) foreach (var r in ResponsibleRecipients(clubId)) Add(r.Name, r.Email);
            if (to.Count == 0 || !_rate.TryClaimOnce($"chat-asktostart-club:{clubId}", TimeSpan.FromDays(1))) return 0;
            // Knappen tar mottagaren till rätt steg (chatUrl bär vyn "start"), så texten beskriver stegen i den ordning de syns på sidan.
            var steps = dpaMissing
                ? "<strong>Så här gör du (det tar ungefär två minuter):</strong><br>1. Tryck på knappen nedan. Logga in om du blir ombedd.<br>2. Läs avtalet, kryssa i rutan och tryck på <strong>Godkänn avtalet för klubben</strong>. Det är ett vanligt GDPR-avtal (personuppgiftsavtal) som klubben behöver ha med pistol.nu.<br>3. Kryssa i rutan på nästa sida och tryck på <strong>Godkänn och öppna kanalen</strong>. Då är klubbchatten startad."
                : "<strong>Så här gör du (det tar ungefär en minut):</strong><br>1. Tryck på knappen nedan. Logga in om du blir ombedd.<br>2. Kryssa i rutan och tryck på <strong>Godkänn och öppna kanalen</strong>. Då är klubbchatten startad.";
            return await DeliverAsync(to, clubId, $"En medlem i {clubName} vill ha klubbchatten",
                new List<string>
                {
                    $"En medlem i <strong>{H(clubName)}</strong> har bett om att klubben startar klubbchatten på pistol.nu, ett alternativ till en Signal- eller WhatsApp-grupp.",
                    steps,
                }, chatUrl, dpaMissing ? "Godkänn avtalet och starta klubbchatten" : "Starta klubbchatten", clubReply: true);
        }

        /// <summary>Mejl till mottagaren av en överlämning: någon vill lämna över ansvaret för en kanal. Aldrig något meddelande. Högst ett per överlämning (claim före utskick).</summary>
        public async Task<bool> DelegationProposedAsync(int clubId, string clubName, int delegationId, string toName, string toEmail, string fromName, string channelName, string url)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;
            if (!_rate.TryClaimOnce($"chat-deleg:{delegationId}", TimeSpan.FromDays(30))) return false;
            var sent = await DeliverAsync(new List<(string, string)> { (toName, toEmail.Trim()) }, clubId, $"{fromName} vill lämna över ansvaret för kanalen {channelName} till dig",
                new List<string>
                {
                    $"{H(fromName)} vill lämna över ansvaret för kanalen <strong>{H(channelName)}</strong> i {H(clubName)} till dig.",
                    "Öppna pistol.nu för att läsa vad ansvaret innebär och godkänna eller avböja. Tills du godkänt är det fortfarande " + H(fromName) + " som ansvarar och kanalen fungerar som vanligt.",
                    $"Förslaget förfaller om {ChatDelegationRules.ExpiryDays} dagar om du inte svarar.",
                }, url, "Se överlämningen", clubReply: true);
            return sent > 0;
        }

        /// <summary>Mejl till den som lämnade över: mottagaren avböjde, eller förslaget förföll utan svar. Ansvaret ligger kvar hos hen i båda fallen.</summary>
        public async Task<bool> DelegationEndedAsync(int clubId, string clubName, int delegationId, string fromName, string fromEmail, string toName, string channelName, bool declined, string url)
        {
            if (string.IsNullOrWhiteSpace(fromEmail)) return false;
            if (!_rate.TryClaimOnce($"chat-deleg-end:{delegationId}", TimeSpan.FromDays(30))) return false;
            var sent = await DeliverAsync(new List<(string, string)> { (fromName, fromEmail.Trim()) }, clubId,
                declined ? $"{toName} avböjde överlämningen av kanalen {channelName}" : $"Överlämningen av kanalen {channelName} förföll utan svar",
                new List<string>
                {
                    declined ? $"{H(toName)} avböjde att ta över ansvaret för kanalen <strong>{H(channelName)}</strong> i {H(clubName)}." : $"{H(toName)} svarade inte på överlämningen av kanalen <strong>{H(channelName)}</strong> i {H(clubName)}, så förslaget har förfallit.",
                    "Du är fortfarande ansvarig för kanalen. Du kan föreslå en annan medlem eller stänga kanalen under Om kanalen.",
                }, url, "Öppna klubbchatten", clubReply: true);
            return sent > 0;
        }

        private async Task<int> DeliverAsync(IReadOnlyList<(string Name, string Email)> to, int clubId, string subject,
            List<string> paragraphs, string url, string linkLabel, bool clubReply)
        {
            var replyTo = MailReplyTo.SiteAdmin;
            if (clubReply)
            {
                var (orgName, orgEmail) = _work.OwnerContact(HpskSite.Models.DocumentOwnerType.Club, clubId);
                if (orgEmail != null) replyTo = MailReplyTo.FromClub(orgName, orgEmail);
            }
            int sent = 0;
            foreach (var (name, email) in to.Take(MailLimits.MaxRecipientsPerSend))
            {
                try { if (await _email.SendBoardWorkNoticeAsync(email, name, subject, paragraphs, url, linkLabel, replyTo)) sent++; }
                catch (Exception ex) { _logger.LogWarning(ex, "Chattmejl till {Email} gick inte iväg.", email); }
            }
            return sent;
        }

        private async Task SendAsync(IReadOnlyList<(string Name, string Email)> to, int clubId, string clubName, string claimKey, string subject,
            List<string> paragraphs, string url, string linkLabel, bool clubReply, int ownerType = HpskSite.Models.DocumentOwnerType.Club)
        {
            if (to.Count == 0 || !_rate.TryClaimOnce(claimKey, TimeSpan.FromDays(1))) return;
            var replyTo = MailReplyTo.SiteAdmin;
            if (clubReply)
            {
                var (orgName, orgEmail) = _work.OwnerContact(ownerType, clubId);
                if (orgEmail != null) replyTo = MailReplyTo.FromClub(orgName, orgEmail);
            }
            foreach (var (name, email) in to.Take(MailLimits.MaxRecipientsPerSend))
            {
                try { await _email.SendBoardWorkNoticeAsync(email, name, subject, paragraphs, url, linkLabel, replyTo); }
                catch (Exception ex) { _logger.LogWarning(ex, "Chattmejl till {Email} gick inte iväg.", email); }
            }
        }

        private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    }
}
