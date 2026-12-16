using System.Web;
using HpskSite.Services.Mail;

namespace HpskSite.Services
{
    /// <summary>
    /// Mejl för förfrågningar om klubbadmin. Svarsadressen är MOTPARTEN (se <c>ReplyContactResolver</c>): ett svar på
    /// "X ber om adminrättigheter" går till X, och ett svar på beskedet går till den som avgjorde.
    /// </summary>
    public partial class EmailService
    {
        public Task<bool> SendClubAdminRequestSubmittedAsync(string toEmail, string toName, string requesterName, string clubName,
            string? message, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return Task.FromResult(false);
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var note = string.IsNullOrWhiteSpace(message)
                ? ""
                : $"<p style=\"border-left:3px solid #ccc;padding-left:10px;color:#555\">{HttpUtility.HtmlEncode(message)}</p>";
            var body = $@"
<html><head><style>body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }} .notice {{ color: #666; font-size: 13px; }}</style></head>
<body>
    <h2>Hej {HttpUtility.HtmlEncode(toName)},</h2>
    <p><strong>{HttpUtility.HtmlEncode(requesterName)}</strong> ber om att få bli klubbadmin för <strong>{HttpUtility.HtmlEncode(clubName)}</strong> på pistol.nu.</p>
    {note}
    <p>Förfrågan har kommit till dig för att klubben inte har någon admin som varit inne de senaste {Services.ClubAdminRequests.ClubAdminRequestRules.InactiveAfterDays} dagarna.</p>
    <p>Godkänn eller avslå den genom att logga in och öppna klubbens adminpanel (fliken <em>Medlemmar</em>), eller <a href=""{siteUrl}/admin-page/"">administrationssidan</a> (fliken <em>Medlemmar</em>).</p>
    <p class=""notice"">Personen blir admin först när någon godkänner förfrågan. Du kan svara på det här mejlet, så når svaret {HttpUtility.HtmlEncode(requesterName)}.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body></html>";
            return SendEmailAsync(toEmail, $"{requesterName} ber om adminrättigheter för {clubName}", body, replyTo);
        }

        /// <summary>Tio dagar kvar av den tillfälliga adminrollen. Svar går till sajtens adress (det är sajtadmin som utsåg personen).</summary>
        public Task<bool> SendClubAdminProvisionalReminderAsync(string toEmail, string toName, string clubName, DateTime expiresAt)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return Task.FromResult(false);
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var body = $@"
<html><head><style>body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}</style></head>
<body>
    <h2>Hej {HttpUtility.HtmlEncode(toName)},</h2>
    <p>Du är tillfällig klubbadmin för <strong>{HttpUtility.HtmlEncode(clubName)}</strong> på pistol.nu, till och med <strong>{expiresAt.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("sv-SE"))}</strong>.</p>
    <p>Vill du fortsätta som admin: <a href=""{siteUrl}"">logga in</a>, öppna klubbens sida, fliken <em>Admin</em>, och tryck <strong>Jag fortsätter som admin</strong>. Det tar några sekunder.</p>
    <p>Vill du inte vara admin behöver du inte göra något. Rollen tas då bort efter det datumet, och klubbens övriga admin finns kvar.</p>
    <p>Frågor? Svara på det här mejlet.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body></html>";
            return SendEmailAsync(toEmail, $"Din adminroll för {clubName} går snart ut", body, MailReplyTo.SiteAdmin);
        }

        /// <summary>Den tillfälliga rollen löpte ut obekräftad och togs bort.</summary>
        public Task<bool> SendClubAdminProvisionalExpiredAsync(string toEmail, string toName, string clubName)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return Task.FromResult(false);
            var body = $@"
<html><head><style>body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}</style></head>
<body>
    <h2>Hej {HttpUtility.HtmlEncode(toName)},</h2>
    <p>Din tillfälliga adminroll för <strong>{HttpUtility.HtmlEncode(clubName)}</strong> på pistol.nu har gått ut, eftersom den inte bekräftades. Du är fortfarande medlem i klubben.</p>
    <p>Behöver du adminrättigheter igen, fråga klubbens admin. Har klubben ingen aktiv admin kan du be om rollen på klubbens hemsida.</p>
    <p>Frågor? Svara på det här mejlet.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body></html>";
            return SendEmailAsync(toEmail, $"Din adminroll för {clubName} har gått ut", body, MailReplyTo.SiteAdmin);
        }

        public Task<bool> SendClubAdminRequestDecisionAsync(string toEmail, string toName, string clubName, bool approved,
            string? note, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return Task.FromResult(false);
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var noteHtml = string.IsNullOrWhiteSpace(note)
                ? ""
                : $"<p style=\"border-left:3px solid #ccc;padding-left:10px;color:#555\">{HttpUtility.HtmlEncode(note)}</p>";
            var result = approved
                ? $@"<p>Du är nu <strong>klubbadmin för {HttpUtility.HtmlEncode(clubName)}</strong>.</p>
    <p>Logga in och öppna klubbens sida, fliken <em>Klubbadmin</em>. Där finns medlemmar, tävlingar, träningar och inställningar för klubben. Börja gärna under <em>Medlemmar</em>. <a href=""{siteUrl}"">Logga in på pistol.nu</a>.</p>
    <p>Logga in då och då. En admin som inte varit inne på 30 dagar räknas som inaktiv, och då kan klubbens medlemmar be om att få ta över.</p>"
                : $"<p>Din förfrågan om att bli klubbadmin för <strong>{HttpUtility.HtmlEncode(clubName)}</strong> har avslagits.</p>{noteHtml}";
            var body = $@"
<html><head><style>body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}</style></head>
<body>
    <h2>Hej {HttpUtility.HtmlEncode(toName)},</h2>
    {result}
    <p>Frågor? Svara på det här mejlet.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body></html>";
            var subject = approved ? $"Du är nu klubbadmin för {clubName}" : $"Din förfrågan om adminrättigheter för {clubName}";
            return SendEmailAsync(toEmail, subject, body, replyTo);
        }
    }
}
