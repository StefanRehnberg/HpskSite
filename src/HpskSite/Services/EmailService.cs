using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using HpskSite.Services.Mail;

namespace HpskSite.Services
{
    /// <summary>
    /// Service for sending email notifications
    /// </summary>
    public partial class EmailService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<EmailService> _logger;
        private readonly string _smtpHost;
        private readonly int _smtpPort;
        private readonly bool _useSsl;
        private readonly string _username;
        private readonly string _password;
        private readonly string _fromAddress;
        private readonly string _fromName;
        private readonly string _adminEmail;

        /// <summary>
        /// The intro text shown above the Swish QR code in a payment / reminder mail when no
        /// custom message is supplied. Plain text — it goes through <see cref="FormatIntroMessage"/>
        /// like an operator-entered message, so the tutorial URL becomes a link either way.
        /// `InvoiceAdminController.DefaultReminderMessage` aliases this so the reminder modal
        /// prefills exactly what the server would fall back to.
        /// </summary>
        public const string DefaultPaymentIntroMessage =
            "För att slutföra din anmälan, betala tävlingsavgiften med Swish genom att scanna QR-koden nedan.\n\n"
            + "Din klubb kan också betala flera anmälningar samlat från klubbens sida under Administration → Fakturor. "
            + "Så här gör klubben: https://pistol.nu/tutorials/?tutorial=tutorial-samlingsfaktura";

        public EmailService(IConfiguration configuration, ILogger<EmailService> logger)
        {
            _configuration = configuration;
            _logger = logger;

            // Load SMTP settings from appsettings.json
            _smtpHost = _configuration["Email:SmtpHost"] ?? "";
            _smtpPort = int.Parse(_configuration["Email:SmtpPort"] ?? "587");
            _useSsl = bool.Parse(_configuration["Email:UseSsl"] ?? "true");
            _username = _configuration["Email:Username"] ?? "";
            _password = _configuration["Email:Password"] ?? "";
            _fromAddress = _configuration["Email:FromAddress"] ?? "noreply@pistol.nu";
            _fromName = _configuration["Email:FromName"] ?? "Pistol.nu";
            _adminEmail = _configuration["Email:AdminEmail"] ?? "";
        }

        /// <summary>
        /// Compute HMAC-SHA256 signature using the SMTP password as key
        /// </summary>
        private string ComputeHmac(string data)
        {
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_password));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// Generate a quick-approve URL for a pending member
        /// </summary>
        public string GenerateQuickApproveUrl(int memberId)
        {
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var sig = ComputeHmac($"{memberId}:{ts}");
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            return $"{siteUrl}/umbraco/surface/Member/QuickApprove?memberId={memberId}&ts={ts}&sig={sig}";
        }

        /// <summary>
        /// Validate a quick-approve HMAC signature. Returns true if valid and not expired (7-day window).
        /// </summary>
        public bool ValidateQuickApproveSignature(int memberId, long timestamp, string signature)
        {
            if (string.IsNullOrEmpty(signature)) return false;

            // Check 7-day expiry
            var issued = DateTimeOffset.FromUnixTimeSeconds(timestamp);
            if (DateTimeOffset.UtcNow - issued > TimeSpan.FromDays(7)) return false;

            // Recompute and compare
            var expected = ComputeHmac($"{memberId}:{timestamp}");
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes(signature));
        }

        /// <summary>
        /// Send confirmation email to admin when a member has been approved
        /// </summary>
        public async Task SendApprovalConfirmationToAdminAsync(string memberName, string memberEmail, string clubName, string approvedBy)
        {
            if (string.IsNullOrEmpty(_adminEmail))
            {
                _logger.LogWarning("Admin email not configured. Cannot send approval confirmation.");
                return;
            }

            var subject = $"Medlem godk&#228;nd: {memberName}";
            var body = $@"
<html>
<body>
    <h2>Medlem godk&#228;nd</h2>
    <p>F&#246;ljande medlem har godk&#228;nts:</p>
    <p><strong>Namn:</strong> {memberName}<br/>
    <strong>E-post:</strong> {memberEmail}<br/>
    <strong>Klubb:</strong> {clubName ?? "Ingen klubb"}</p>
    <p><strong>Godk&#228;nd av:</strong> {approvedBy}</p>
    <p>Medlemmen har f&#229;tt ett e-postmeddelande med en inloggningsl&#228;nk.</p>
</body>
</html>";

            await SendEmailAsync(_adminEmail, subject, body, MailReplyTo.To(memberEmail, memberName));
        }

        /// <summary>
        /// Send email notification when a new user registers
        /// </summary>
        public async Task SendRegistrationNotificationToAdminAsync(
            string memberName, string memberEmail, string clubName,
            List<string>? notifiedClubAdmins = null,
            List<string>? notifiedRegionalAdmins = null,
            string? regionName = null,
            int? pendingMemberId = null)
        {
            if (string.IsNullOrEmpty(_adminEmail))
            {
                _logger.LogWarning("Admin email not configured. Cannot send registration notification.");
                return;
            }

            var subject = $"Ny medlemsregistrering: {memberName}";

            var notifiedSection = "";
            if (notifiedClubAdmins != null || notifiedRegionalAdmins != null)
            {
                var clubAdminList = notifiedClubAdmins != null && notifiedClubAdmins.Any()
                    ? string.Join(", ", notifiedClubAdmins)
                    : "Inga tilldelade";
                var regionalAdminList = notifiedRegionalAdmins != null && notifiedRegionalAdmins.Any()
                    ? string.Join(", ", notifiedRegionalAdmins)
                    : "Inga tilldelade";
                var regionDisplay = !string.IsNullOrEmpty(regionName) ? $" ({regionName})" : "";

                notifiedSection = $@"
    <hr/>
    <h3>Aviserade administrat&#246;rer</h3>
    <p><strong>Klubbadministrat&#246;rer:</strong> {clubAdminList}</p>
    <p><strong>Regionala administrat&#246;rer{regionDisplay}:</strong> {regionalAdminList}</p>";
            }

            var approveButtonHtml = "";
            if (pendingMemberId.HasValue)
            {
                var approveUrl = GenerateQuickApproveUrl(pendingMemberId.Value);
                approveButtonHtml = $@"
    <div style=""text-align: center; margin: 20px 0;"">
        <a href=""{approveUrl}"" style=""display: inline-block; background-color: #28a745; color: white; padding: 14px 30px; text-decoration: none; border-radius: 5px; font-weight: bold; font-size: 16px;"">Godk&#228;nn medlem</a>
    </div>
    <p style=""color: #666; font-size: 13px;""><em>L&#228;nken &#228;r giltig i 7 dagar.</em></p>";
            }

            var body = $@"
<html>
<body>
    <h2>Ny medlemsregistrering</h2>
    <p>En ny medlem har registrerat sig och v&#228;ntar p&#229; godk&#228;nnande.</p>
    <p><strong>Namn:</strong> {memberName}<br/>
    <strong>E-post:</strong> {memberEmail}<br/>
    <strong>Klubb:</strong> {clubName ?? "Ingen klubb vald"}</p>
    {approveButtonHtml}
    <p>Logga in p&#229; administrationspanelen f&#246;r att godk&#228;nna eller avsl&#229; ans&#246;kan.</p>
    {notifiedSection}
</body>
</html>";

            await SendEmailAsync(_adminEmail, subject, body, MailReplyTo.To(memberEmail, memberName));
        }

        /// <summary>
        /// Send registration notification to a club admin
        /// </summary>
        public async Task SendRegistrationNotificationToClubAdminAsync(
            string adminEmail, string adminName, string memberName, string memberEmail, string clubName,
            int? pendingMemberId = null, bool reminder = false)
        {
            var subject = (reminder ? "Påminnelse: " : "")
                + $"Ny medlemsregistrering i {clubName}: {memberName}";

            var approveButtonHtml = "";
            if (pendingMemberId.HasValue)
            {
                var approveUrl = GenerateQuickApproveUrl(pendingMemberId.Value);
                approveButtonHtml = $@"
    <div style=""text-align: center; margin: 20px 0;"">
        <a href=""{approveUrl}"" style=""display: inline-block; background-color: #28a745; color: white; padding: 14px 30px; text-decoration: none; border-radius: 5px; font-weight: bold; font-size: 16px;"">Godk&#228;nn medlem</a>
    </div>
    <p style=""color: #666; font-size: 13px;""><em>L&#228;nken &#228;r giltig i 7 dagar.</em></p>";
            }

            var reminderHtml = reminder
                ? "<p><strong>P&#229;minnelse:</strong> den h&#228;r ans&#246;kan v&#228;ntar fortfarande p&#229; godk&#228;nnande.</p>"
                : "";

            var body = $@"
<html>
<body>
    <h2>Ny medlemsregistrering i {clubName}</h2>
    <p>Hej {adminName},</p>
    {reminderHtml}
    <p><strong>{memberName}</strong> vill registrera sig som medlem i <strong>{clubName}</strong> och inv&#228;ntar godk&#228;nnande.</p>
    <p><strong>Namn:</strong> {memberName}<br/>
    <strong>E-post:</strong> {memberEmail}</p>
    {approveButtonHtml}
    <p>Logga in p&#229; administrationspanelen f&#246;r att godk&#228;nna eller avsl&#229; ans&#246;kan.</p>
    <p>Med v&#228;nliga h&#228;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(adminEmail, subject, body, MailReplyTo.To(memberEmail, memberName));
        }

        /// <summary>
        /// Send registration notification to a regional admin.
        /// Content varies depending on whether the club has club admins.
        /// </summary>
        public async Task SendRegistrationNotificationToRegionalAdminAsync(
            string adminEmail, string adminName, string memberName, string memberEmail,
            string clubName, bool hasClubAdmins, List<string> clubAdminNames,
            int? pendingMemberId = null, bool reminder = false)
        {
            var subject = (reminder ? "Påminnelse: " : "")
                + $"Ny medlemsregistrering i {clubName}: {memberName}";
            var reminderHtml = reminder
                ? "<p><strong>P&#229;minnelse:</strong> den h&#228;r ans&#246;kan v&#228;ntar fortfarande p&#229; godk&#228;nnande.</p>"
                : "";

            string statusBox;
            if (!hasClubAdmins)
            {
                statusBox = $@"
    <div style='background-color: #fff3cd; border-left: 4px solid #ffc107; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0; color: #856404;'><strong>OBS: {clubName} har inga klubbadministrat&#246;rer!</strong></p>
        <p style='margin: 10px 0 0 0; color: #856404;'>
            Du som regional administrat&#246;r beh&#246;ver hantera denna ans&#246;kan eftersom klubben saknar tilldelade administratr&#246;rer.
            Inga klubbadministrat&#246;rer har aviserats.
        </p>
    </div>";
            }
            else
            {
                var adminList = string.Join(", ", clubAdminNames);
                statusBox = $@"
    <div style='background-color: #d4edda; border-left: 4px solid #28a745; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0; color: #155724;'><strong>Klubbadministrat&#246;rer har aviserats</strong></p>
        <p style='margin: 10px 0 0 0; color: #155724;'>
            F&#246;ljande klubbadministrat&#246;rer har f&#229;tt en avisering: {adminList}.
            Du beh&#246;ver inte prim&#228;rt agera, men kan godk&#228;nna ans&#246;kan sj&#228;lv om det beh&#246;vs.
        </p>
    </div>";
            }

            var approveButtonHtml = "";
            if (pendingMemberId.HasValue)
            {
                var approveUrl = GenerateQuickApproveUrl(pendingMemberId.Value);
                approveButtonHtml = $@"
    <div style=""text-align: center; margin: 20px 0;"">
        <a href=""{approveUrl}"" style=""display: inline-block; background-color: #28a745; color: white; padding: 14px 30px; text-decoration: none; border-radius: 5px; font-weight: bold; font-size: 16px;"">Godk&#228;nn medlem</a>
    </div>
    <p style=""color: #666; font-size: 13px;""><em>L&#228;nken &#228;r giltig i 7 dagar.</em></p>";
            }

            var body = $@"
<html>
<body>
    <h2>Ny medlemsregistrering i {clubName}</h2>
    <p>Hej {adminName},</p>
    {reminderHtml}
    <p><strong>{memberName}</strong> vill registrera sig som medlem i <strong>{clubName}</strong> och inv&#228;ntar godk&#228;nnande.</p>
    <p><strong>Namn:</strong> {memberName}<br/>
    <strong>E-post:</strong> {memberEmail}</p>
    {statusBox}
    {approveButtonHtml}
    <p>Logga in p&#229; administrationspanelen f&#246;r att godk&#228;nna eller avsl&#229; ans&#246;kan.</p>
    <p>Med v&#228;nliga h&#228;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(adminEmail, subject, body, MailReplyTo.To(memberEmail, memberName));
        }

        /// <summary>
        /// Send email confirmation to user after registration
        /// </summary>
        public async Task SendRegistrationConfirmationToUserAsync(string memberEmail, string memberName, string clubName,
            MailReplyTo replyTo)
        {
            var subject = "Välkommen till Pistol.nu - Registrering mottagen";
            var body = $@"
<html>
<body>
    <h2>Välkommen till Pistol.nu, {memberName}!</h2>
    <p>Tack för din registrering. Din ansökan har tagits emot och väntar nu på godkännande.</p>
    <p><strong>Nästa steg:</strong></p>
    <ul>
        <li>En administratör för {clubName ?? "din klubb"} kommer att granska din ansökan</li>
        <li>Du får ett nytt e-postmeddelande när ditt konto har godkänts</li>
        <li>Efter godkännande kan du logga in och använda alla funktioner på sidan</li>
    </ul>
    <p>Om du har frågor, kontakta din klubbadministratör eller webbansvarig.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Inbjudan till en revisor.
        ///
        /// <para><b>⚠️ Svarsadressen är FÖRENINGEN, inte sajten.</b> En revisor som svarar på
        /// inbjudan har en fråga till den som utsett hen — inte till oss. Att låta svaret landa
        /// hos sajtägaren är precis det fel hela Reply-To-arbetet byggde bort.</para>
        ///
        /// <para><b>⚠️ Länken är en bärarnyckel och skrivs därför bara som en länk</b> — aldrig
        /// som klartext att kopiera, och aldrig upprepad i fotnoten. Den som vidarebefordrar
        /// mejlet vidarebefordrar åtkomsten, och det säger texten rakt ut.</para>
        /// </summary>
        public async Task<bool> SendAuditorInviteAsync(
            string auditorEmail, string auditorName, string ownerName,
            string inviteUrl, DateTime expiresLocal, MailReplyTo replyTo)
        {
            var subject = $"Du är utsedd till revisor för {ownerName}";

            var body = $@"
<html>
<body>
    <h2>Hej {auditorName},</h2>
    <p><strong>{ownerName}</strong> har utsett dig till revisor och ger dig läsrätt till
       föreningens räkenskaper på pistol.nu.</p>

    <p style=""margin:26px 0"">
        <a href=""{inviteUrl}""
           style=""background:#0b63ce;color:#fff;padding:12px 22px;border-radius:6px;
                  text-decoration:none;font-weight:600;display:inline-block"">
            Ta emot uppdraget
        </a>
    </p>

    <p><strong>Du kommer åt:</strong></p>
    <ul>
        <li>Resultat- och balansräkning, och bokslutets steg</li>
        <li>Varje verifikation med sitt underlag — kvitton och fakturor</li>
        <li>Avstämningen mot bankens kontoutdrag</li>
        <li>Budget mot utfall</li>
    </ul>

    <p>Du kan läsa allt och ladda ner underlagen, men inte ändra någonting.</p>

    <p>Inbjudan gäller till <strong>{expiresLocal:d MMMM yyyy}</strong> — ett revisorsuppdrag
       löper till nästa årsmöte. Föreningen kan avsluta åtkomsten när som helst.</p>

    <p style=""color:#5b6672"">Länken är personlig. Skicka den inte vidare — den som öppnar den
       kan ta emot uppdraget i ditt ställe.</p>

    <p>Med vänliga hälsningar,<br/>{ownerName} via Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(auditorEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Till den som fått rätten att arbeta med föreningens ekonomi.
        ///
        /// <para><b>⚠️ Mejlet FÖRKLARAR rätten</b> (Stefan 2026-09-24: "Viktigt att det framgår hur det
        /// fungerar när rätten ges"): vad hen kan göra, till när, vem som gav den, att kassören ser
        /// det och att allt hen bokför visar hens namn. En rätt man inte vet omfattningen av
        /// används antingen inte alls eller för mycket.</para>
        ///
        /// <para>⚠️ Svarsadressen är den som GAV rätten — frågorna går till hen, inte till oss.</para>
        /// </summary>
        public async Task<bool> SendWriteGrantedAsync(
            string toEmail, string toName, string ownerName, string grantedByName, string grantedByRole,
            DateTime endsDate, string? reason, string ekonomiUrl, MailReplyTo replyTo)
        {
            var subject = $"Du kan nu arbeta med ekonomin för {ownerName}";
            var why = string.IsNullOrWhiteSpace(reason) ? "" :
                $"<p><strong>Anledning:</strong> {System.Net.WebUtility.HtmlEncode(reason)}</p>";

            var body = $@"
<html>
<body>
    <h2>Hej {System.Net.WebUtility.HtmlEncode(toName)},</h2>
    <p><strong>{System.Net.WebUtility.HtmlEncode(grantedByName)}</strong> ({System.Net.WebUtility.HtmlEncode(grantedByRole.ToLowerInvariant())})
       har gett dig rätt att arbeta med <strong>{System.Net.WebUtility.HtmlEncode(ownerName)}s</strong> ekonomi på pistol.nu
       — till och med <strong>{endsDate:d MMMM yyyy}</strong>.</p>
    {why}
    <p><strong>Det här betyder att du kan göra samma sak som kassören:</strong></p>
    <ul>
        <li>bokföra kvitton, utgifter och betalningar,</li>
        <li>stämma av mot banken,</li>
        <li>göra bokslutet och ta fram resultat- och balansräkningen.</li>
    </ul>
    <p><strong>Bra att veta:</strong></p>
    <ul>
        <li>Allt du bokför visar ditt namn. En bokförd post kan inte ändras eller tas bort — ett fel rättas med en ny post.</li>
        <li>Kassören ser att du har fått rätten, och kassören eller den som gav den kan avsluta den när som helst.</li>
        <li>Du kan inte själv ge någon annan rätten.</li>
        <li>Rätten upphör av sig själv efter {endsDate:d MMMM yyyy}.</li>
    </ul>
    <p style=""margin:26px 0"">
        <a href=""{ekonomiUrl}""
           style=""background:#0b63ce;color:#fff;padding:12px 22px;border-radius:6px;
                  text-decoration:none;font-weight:600;display:inline-block"">
            Öppna ekonomin
        </a>
    </p>
    <p>Frågor? Svara på det här mejlet — det går till {System.Net.WebUtility.HtmlEncode(grantedByName)}.</p>
    <p>Med vänliga hälsningar,<br/>{System.Net.WebUtility.HtmlEncode(ownerName)} via Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Till KASSÖREN när någon ANNAN gett en person rätten att arbeta med ekonomin.
        ///
        /// <para><b>⚠️ Varför:</b> ordföranden och administratören får ge rätten när kassören inte
        /// är nåbar — men då ska kassören få veta det. Ingen ska tyst kunna gå förbi hen.</para>
        /// </summary>
        public async Task<bool> SendWriteGrantNoticeToTreasurerAsync(
            string toEmail, string toName, string ownerName, string grantedToName,
            string grantedByName, string grantedByRole, DateTime endsDate, string? reason,
            string ekonomiUrl, MailReplyTo replyTo)
        {
            var subject = $"{grantedToName} har fått rätt att arbeta med ekonomin i {ownerName}";
            var why = string.IsNullOrWhiteSpace(reason) ? "" :
                $"<p><strong>Anledning:</strong> {System.Net.WebUtility.HtmlEncode(reason)}</p>";

            var body = $@"
<html>
<body>
    <h2>Hej {System.Net.WebUtility.HtmlEncode(toName)},</h2>
    <p>Du får det här eftersom du är kassör i {System.Net.WebUtility.HtmlEncode(ownerName)}.</p>
    <p><strong>{System.Net.WebUtility.HtmlEncode(grantedByName)}</strong> ({System.Net.WebUtility.HtmlEncode(grantedByRole.ToLowerInvariant())})
       har gett <strong>{System.Net.WebUtility.HtmlEncode(grantedToName)}</strong> rätt att arbeta med föreningens ekonomi
       till och med <strong>{endsDate:d MMMM yyyy}</strong> — samma rätt som du har, till exempel att bokföra och göra bokslutet.</p>
    {why}
    <p>Allt hen bokför visar hens namn. Stämmer det här inte kan du avsluta rätten under
       <strong>Ekonomi → Inställningar → Vilka får arbeta med ekonomin?</strong></p>
    <p style=""margin:26px 0"">
        <a href=""{ekonomiUrl}""
           style=""background:#0b63ce;color:#fff;padding:12px 22px;border-radius:6px;
                  text-decoration:none;font-weight:600;display:inline-block"">
            Öppna inställningarna
        </a>
    </p>
    <p>Frågor? Svara på det här mejlet — det går till {System.Net.WebUtility.HtmlEncode(grantedByName)}.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send welcome email for quick-created members (created by admin at competition).
        /// Includes temporary password.
        /// </summary>
        public async Task SendQuickCreateWelcomeEmailAsync(string memberEmail, string memberName, string creatorName, string clubName, string tempPassword,
            MailReplyTo replyTo)
        {
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var subject = "Ditt konto på Pistol.nu har skapats";
            var body = $@"
<html>
<body style=""font-family: Arial, sans-serif; line-height: 1.6; color: #333;"">
    <h2>Hej {memberName}!</h2>
    <p>Ditt konto på Pistol.nu har skapats av {creatorName}.</p>
    <p><strong>Dina inloggningsuppgifter:</strong></p>
    <ul>
        <li><strong>E-post:</strong> {memberEmail}</li>
        <li><strong>Tillfälligt lösenord:</strong> {tempPassword}</li>
    </ul>
    <p>Du har registrerats som medlem i <strong>{clubName}</strong>.</p>
    <p><strong>Viktigt:</strong> Logga in på <a href=""{siteUrl}/login-register"">{siteUrl}</a> och byt ditt lösenord så snart som möjligt.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send email when a member's registration is approved
        /// Includes auto-login token for one-click login
        /// </summary>
        /// <returns>Om mejlet faktiskt skickades — ytan får aldrig påstå det annars.</returns>
        public async Task<bool> SendApprovalNotificationAsync(string memberEmail, string memberName, string autoLoginToken,
            MailReplyTo replyTo)
        {
            var subject = "Ditt Pistol.nu-konto har godkänts!";

            // Build auto-login URL with token and URL-encoded email
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var encodedEmail = Uri.EscapeDataString(memberEmail);
            var autoLoginUrl = $"{siteUrl}/umbraco/surface/Member/AutoLogin?token={autoLoginToken}&email={encodedEmail}";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #007bff;
            color: white !important;
            padding: 14px 30px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
            font-size: 16px;
        }}
        .button:hover {{ background-color: #0056b3; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Grattis {memberName}!</h2>
    <p>Ditt medlemskap på Pistol.nu har godkänts av en klubbadministratör!</p>

    <p><strong>Klicka på knappen nedan för att logga in direkt:</strong></p>
    <p style=""text-align: center; margin: 30px 0;"">
        <a href=""{autoLoginUrl}"" class=""button"">Logga in nu</a>
    </p>
    <p class=""notice"">
        <em>Länken är giltig i 7 dagar och kan endast användas en gång.
        Du förblir inloggad i 90 dagar så du slipper logga in igen.</em>
    </p>

    <p>Nu kan du:</p>
    <ul>
        <li>Anmäla dig till tävlingar</li>
        <li>Registrera dina träningsresultat</li>
        <li>Delta i träningsprogrammet Skyttetrappan</li>
        <li>Se och delta i klubbaktiviteter</li>
    </ul>

    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send email when a member's registration is rejected
        /// </summary>
        public async Task SendRejectionNotificationAsync(string memberEmail, string memberName, MailReplyTo replyTo,
            string? reason = null)
        {
            var subject = "Angående din Pistol.nu-registrering";
            var body = $@"
<html>
<body>
    <h2>Hej {memberName},</h2>
    <p>Tyvärr kunde vi inte godkänna din registrering på Pistol.nu i nuläget.</p>
    {(string.IsNullOrEmpty(reason) ? "" : $"<p><strong>Anledning:</strong> {reason}</p>")}
    <p>Om du har frågor om detta, kontakta din klubbadministratör eller webbansvarig.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send invitation email to member to set their password
        /// Includes invitation token for password setup
        /// </summary>
        public async Task SendMemberInvitationAsync(string memberEmail, string memberName, string invitationToken,
            MailReplyTo replyTo, string clubName = "din klubb")
        {
            var subject = "Du har blivit inbjuden till Pistol.nu!";

            // Build invitation URL with token and URL-encoded email
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var encodedEmail = Uri.EscapeDataString(memberEmail);
            var invitationUrl = $"{siteUrl}/umbraco/surface/Member/AcceptInvitation?token={invitationToken}&email={encodedEmail}";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #28a745;
            color: white !important;
            padding: 14px 30px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
            font-size: 16px;
        }}
        .button:hover {{ background-color: #218838; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Välkommen {memberName}!</h2>
    <p>Du har blivit inbjuden att bli medlem på sidan för {clubName} på sajten pistol.nu.</p>

    <p><strong>För att aktivera ditt konto behöver du sätta ett lösenord:</strong></p>
    <p style=""text-align: center; margin: 30px 0;"">
        <a href=""{invitationUrl}"" class=""button"">Sätt ditt lösenord</a>
    </p>
    <p class=""notice"">
        <em>Länken är giltig i 7 dagar och kan endast användas en gång.</em>
    </p>

    <p>När du har satt ditt lösenord kan du:</p>
    <ul>
        <li>Anmäla dig till tävlingar</li>
        <li>Registrera dina träningsresultat</li>
        <li>Delta i träningsprogrammet Skyttetrappan</li>
        <li>Se och delta i klubbaktiviteter</li>
    </ul>

    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send notification to club admins when a non-admin (skjutledare/competition manager)
        /// quick-registers a new member in their club.
        /// </summary>
        public async Task SendMemberAddedByNonAdminAsync(
            List<string> clubAdminEmails,
            string newMemberName,
            string addedByName,
            string clubName,
            MailReplyTo replyTo)
        {
            if (clubAdminEmails == null || !clubAdminEmails.Any())
            {
                _logger.LogWarning("No club admin emails provided for SendMemberAddedByNonAdminAsync");
                return;
            }

            var subject = $"Ny medlem tillagd i {clubName}: {newMemberName}";
            var body = $@"
<html>
<body>
    <h2>Ny medlem tillagd i {clubName}</h2>
    <p><strong>{addedByName}</strong> har lagt till en ny medlem (<strong>{newMemberName}</strong>) i <strong>{clubName}</strong> via snabbregistrering vid en tävling.</p>
    <p>Gå till klubbadmin-sidan för att granska medlemmen.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            foreach (var email in clubAdminEmails)
            {
                try
                {
                    await SendEmailAsync(email, subject, body, replyTo);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send member-added notification to {Email}", email);
                }
            }
        }

        /// <summary>
        /// Send confirmation email to admin when an invitation is sent to a member
        /// Notifies both the sending admin and the general admin email
        /// </summary>
        public async Task SendInvitationConfirmationAsync(
            string recipientEmail,
            string senderName,
            string memberName,
            string memberEmail,
            string clubName,
            bool wasSuccessful,
            string? failureReason = null)
        {
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            string subject;
            string statusColor;
            string statusIcon;
            string statusText;
            string additionalInfo;

            if (wasSuccessful)
            {
                subject = $"Inbjudan skickad till {memberName}";
                statusColor = "#28a745";
                statusIcon = "&#10003;";
                statusText = "Inbjudan skickad";
                additionalInfo = @"
                    <div style='background-color: #d4edda; border-left: 4px solid #28a745; padding: 15px; margin: 20px 0;'>
                        <p style='margin: 0; color: #155724;'><strong>Inbjudan skickad!</strong></p>
                        <p style='margin: 10px 0 0 0; color: #155724;'>
                            Medlemmen har f&aring;tt ett e-postmeddelande med en l&auml;nk f&ouml;r att s&auml;tta sitt l&ouml;senord.
                            L&auml;nken &auml;r giltig i 7 dagar.
                        </p>
                    </div>";
            }
            else
            {
                subject = $"Inbjudan till {memberName} misslyckades";
                statusColor = "#dc3545";
                statusIcon = "&#10007;";
                statusText = "Inbjudan misslyckades";
                var escapedReason = System.Net.WebUtility.HtmlEncode(failureReason ?? "Ok&auml;nt fel");
                additionalInfo = $@"
                    <div style='background-color: #f8d7da; border-left: 4px solid #dc3545; padding: 15px; margin: 20px 0;'>
                        <p style='margin: 0; color: #721c24;'><strong>Inbjudan kunde inte skickas</strong></p>
                        <p style='margin: 10px 0 0 0; color: #721c24;'>
                            <strong>Orsak:</strong> {escapedReason}
                        </p>
                        <p style='margin: 10px 0 0 0; color: #721c24;'>
                            F&ouml;rs&ouml;k igen eller kontakta webbansvarig om problemet kvarst&aring;r.
                        </p>
                    </div>";
            }

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .header {{ background-color: {statusColor}; color: white; padding: 20px; text-align: center; border-radius: 5px 5px 0 0; }}
        .content {{ background-color: #f8f9fa; padding: 30px; border: 1px solid #dee2e6; }}
        .info-box {{ background-color: white; padding: 20px; border-left: 4px solid #0d6efd; margin: 20px 0; }}
        .info-item {{ margin: 10px 0; }}
        .info-label {{ font-weight: bold; color: #495057; }}
        .info-value {{ color: #212529; }}
        .footer {{ margin-top: 20px; padding: 15px; background-color: #e9ecef; border-radius: 0 0 5px 5px; font-size: 12px; color: #6c757d; text-align: center; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h2>{statusIcon} {statusText}</h2>
        </div>
        <div class='content'>
            <p>Hej,</p>

            <p>Detta &auml;r en bekr&auml;ftelse p&aring; att en inbjudan har {(wasSuccessful ? "skickats" : "f&ouml;rs&ouml;kt skickas")} till en medlem.</p>

            <div class='info-box'>
                <h4 style='margin-top: 0; color: #0d6efd;'>Medlemsinformation</h4>
                <div class='info-item'>
                    <span class='info-label'>Namn:</span>
                    <span class='info-value'>{System.Net.WebUtility.HtmlEncode(memberName)}</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>E-post:</span>
                    <span class='info-value'>{System.Net.WebUtility.HtmlEncode(memberEmail)}</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Klubb:</span>
                    <span class='info-value'>{System.Net.WebUtility.HtmlEncode(clubName)}</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Skickad av:</span>
                    <span class='info-value'>{System.Net.WebUtility.HtmlEncode(senderName)}</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Tidpunkt:</span>
                    <span class='info-value'>{timestamp}</span>
                </div>
            </div>

            {additionalInfo}

            <p>Med v&auml;nliga h&auml;lsningar,<br/>Pistol.nu</p>
        </div>
        <div class='footer'>
            <p>Detta &auml;r ett automatiskt meddelande fr&aring;n Pistol.nu.</p>
        </div>
    </div>
</body>
</html>";

            await SendEmailAsync(recipientEmail, subject, body, MailReplyTo.To(memberEmail, memberName));
        }

        /// <summary>
        /// Send email notification about missing club request
        /// </summary>
        public async Task SendMissingClubRequestAsync(string clubName, string clubLocation, string contactPerson,
            string requestorEmail, string additionalNotes)
        {
            if (string.IsNullOrEmpty(_adminEmail))
            {
                _logger.LogWarning("Admin email not configured. Cannot send missing club request.");
                return;
            }

            var subject = $"Förfrågan om att lägga till klubb: {clubName}";
            var body = $@"
<html>
<body>
    <h2>Förfrågan om saknad klubb</h2>
    <p>En användare har begärt att följande klubb ska läggas till i systemet:</p>
    <p><strong>Klubbnamn:</strong> {clubName}<br/>
    <strong>Ort/Plats:</strong> {clubLocation ?? "Ej angiven"}<br/>
    <strong>Kontaktperson:</strong> {contactPerson ?? "Ej angiven"}<br/>
    <strong>Användare som begärde:</strong> {requestorEmail}</p>
    {(string.IsNullOrEmpty(additionalNotes) ? "" : $"<p><strong>Ytterligare information:</strong><br/>{additionalNotes}</p>")}
    <p><strong>OBS:</strong> Kontakta klubbens kontaktperson enligt Svenska Pistolskytteförbundets register innan klubben läggs till.</p>
</body>
</html>";

            await SendEmailAsync(_adminEmail, subject, body, MailReplyTo.To(requestorEmail, contactPerson));
        }

        /// <summary>
        /// Notifies a Banläggare that a specific operator has requested their approval of a
        /// Fältskytte-konfiguration. The link goes straight into the editor — the Banläggare
        /// can then read the configuration and either approve or reject.
        /// </summary>
        public async Task SendFaltkonfigApprovalRequestAsync(
            string toEmail, string toName, string requestedByName, string configName,
            string? configDescription, int configId, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendFaltkonfigApprovalRequestAsync skipped — no email address for Banläggare {Name}", toName);
                return;
            }

            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var url = $"{siteUrl}/faltkonfig/{configId}/redigera";
            var subject = $"Begäran om godkännande: {configName}";

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeRequester = System.Web.HttpUtility.HtmlEncode(requestedByName);
            var safeConfigName = System.Web.HttpUtility.HtmlEncode(configName);
            var safeDescription = string.IsNullOrWhiteSpace(configDescription)
                ? ""
                : $"<blockquote style=\"border-left:3px solid #ccc; margin:10px 0; padding:5px 10px; color:#555;\">{System.Web.HttpUtility.HtmlEncode(configDescription)}</blockquote>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #198754;
            color: white !important;
            padding: 14px 30px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
            font-size: 16px;
        }}
        .button:hover {{ background-color: #146c43; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p><strong>{safeRequester}</strong> har bett dig att granska och godkänna en Fältskytte-konfiguration på pistol.nu:</p>
    <p><strong>{safeConfigName}</strong></p>
    {safeDescription}
    <p style=""text-align: center; margin: 30px 0;"">
        <a href=""{url}"" class=""button"">Öppna konfigurationen</a>
    </p>
    <p class=""notice"">
        Som certifierad Banläggare har du rätt att godkänna eller avslå begäran. När du godkänner låses konfigurationsdatan och ditt namn visas på konfigurationen som godkännare.
    </p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Omgång 3 (tävlingsplaneringen, 3.3): Banläggarens beslut om en fältkonfiguration till ägaren — godkänd, eller
        /// skickad tillbaka med en kommentar om vad som ska ändras. Svaret går till banläggaren.
        /// </summary>
        public async Task<bool> SendFaltkonfigDecisionAsync(string toEmail, string toName, string byName, string configName,
            int configId, bool approved, string? comment, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var url = $"{siteUrl}/faltkonfig/{configId}/redigera";
            var subject = approved ? $"Godkänd: {configName}" : $"Skickad tillbaka: {configName}";
            var h = (string? s) => System.Web.HttpUtility.HtmlEncode(s ?? "");
            var what = approved
                ? $"<p><strong>{h(byName)}</strong> har godkänt fältkonfigurationen <strong>{h(configName)}</strong>. Banan är nu låst; vill du ändra något väljer du <i>Begär ändring</i> i konfiguratorn.</p>"
                : $"<p><strong>{h(byName)}</strong> har skickat tillbaka fältkonfigurationen <strong>{h(configName)}</strong> med en kommentar:</p>"
                  + $"<blockquote style=\"border-left:3px solid #ccc; margin:10px 0; padding:5px 10px; white-space:pre-wrap\">{h(comment)}</blockquote>"
                  + "<p>Ändra det som behövs och begär godkännande igen. Svarar du på mejlet når svaret banläggaren.</p>";
            var body = $@"<html><body style=""font-family: Arial, sans-serif; line-height: 1.6; color: #333;"">
<h2>Hej {h(toName)},</h2>
{what}
<p style=""margin: 24px 0;""><a href=""{url}"" style=""background:#198754;color:#fff;padding:12px 24px;text-decoration:none;border-radius:5px;font-weight:bold"">Öppna konfigurationen</a></p>
</body></html>";
            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>Notify a member that a site admin has granted them full access to ALL course
        /// material (reviewer) — for proofreading/verification. Best-effort; no-op without an email.</summary>
        public async Task SendCourseReviewerGrantedAsync(string toEmail, string toName, string? grantedByName = null)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendCourseReviewerGrantedAsync skipped — no email address for {Name}", toName);
                return;
            }

            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var url = $"{siteUrl}/utbildning";
            var subject = "Du har fått tillgång till allt kursmaterial på pistol.nu";

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeBy = string.IsNullOrWhiteSpace(grantedByName)
                ? ""
                : $" av <strong>{System.Web.HttpUtility.HtmlEncode(grantedByName)}</strong>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #198754;
            color: white !important;
            padding: 14px 30px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
            font-size: 16px;
        }}
        .button:hover {{ background-color: #146c43; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p>Du har fått <strong>granskaråtkomst</strong> till utbildningsmaterialet på pistol.nu{safeBy}.</p>
    <p>Det innebär att du nu kan se <strong>allt kursmaterial i alla kurser</strong> – samtliga moduler, även de som ännu inte är publicerade – så att du kan läsa och granska dem.</p>
    <p style=""text-align: center; margin: 30px 0;"">
        <a href=""{url}"" class=""button"">Öppna Utbildning</a>
    </p>
    <p class=""notice"">
        Materialet är upphovsrättsskyddat och avsett för instruktörer och granskare – sprid det inte vidare. Har du synpunkter på innehållet, hör gärna av dig till den som gav dig åtkomsten.
    </p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(toEmail, subject, body, MailReplyTo.SiteAdmin);
        }

        /// <summary>
        /// Notify a regional admin that a club has requested a certification for a member whose
        /// issuing instructor is not on pistol.nu. The approver verifies the candidate against
        /// the SPSF registry, then approves/rejects in the Certifieringar tab.
        /// </summary>
        public async Task SendCertificationRequestSubmittedAsync(
            string toEmail, string toName, string requesterName, string candidateName,
            string certificationTypeLabel, string clubName, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendCertificationRequestSubmittedAsync skipped — no email address for {Name}", toName);
                return;
            }

            var subject = $"Ny certifieringsförfrågan: {certificationTypeLabel}";
            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeRequester = System.Web.HttpUtility.HtmlEncode(requesterName);
            var safeCandidate = System.Web.HttpUtility.HtmlEncode(candidateName);
            var safeCert = System.Web.HttpUtility.HtmlEncode(certificationTypeLabel);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p><strong>{safeRequester}</strong> ({safeClub}) har begärt att <strong>{safeCandidate}</strong> ska registreras som <strong>{safeCert}</strong> på pistol.nu.</p>
    <p>Förfrågan innehåller personens namn, e-post och Pistolkortnummer så att du kan verifiera den mot SPSF-registret innan du godkänner.</p>
    <p>Logga in och öppna kretsens <em>Certifieringar</em>-flik för att granska och godkänna eller avslå förfrågan.</p>
    <p class=""notice"">Certifieringen utfärdas först när du godkänner förfrågan.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Notify the club admin who submitted a certification request that it was approved or
        /// rejected by an approver.
        /// </summary>
        public async Task SendCertificationRequestDecisionAsync(
            string toEmail, string toName, string candidateName, string certificationTypeLabel,
            bool approved, string? note, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendCertificationRequestDecisionAsync skipped — no email address for {Name}", toName);
                return;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeCandidate = System.Web.HttpUtility.HtmlEncode(candidateName);
            var safeCert = System.Web.HttpUtility.HtmlEncode(certificationTypeLabel);
            var outcome = approved ? "godkänd" : "avslagen";
            var subject = $"Certifieringsförfrågan {outcome}: {certificationTypeLabel}";

            var safeNote = string.IsNullOrWhiteSpace(note)
                ? ""
                : $"<blockquote style=\"border-left:3px solid #ccc; margin:10px 0; padding:5px 10px; color:#555;\">{System.Web.HttpUtility.HtmlEncode(note)}</blockquote>";

            var statusLine = approved
                ? $"Din förfrågan om <strong>{safeCert}</strong> för <strong>{safeCandidate}</strong> har godkänts och certifieringen är nu registrerad."
                : $"Din förfrågan om <strong>{safeCert}</strong> för <strong>{safeCandidate}</strong> har avslagits.";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p>{statusLine}</p>
    {safeNote}
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Tell the club that a member has asked for a föreningsintyg.
        ///
        /// <para><b>⚠️ Utan det här mejlet fanns ingen avisering alls.</b> Förfrågan syntes bara som
        /// en siffra inne på den flik mottagaren skulle behöva besöka för att upptäcka att det fanns
        /// något att besöka. Klubbsekreteraren fick i praktiken höra det på skjutbanan.</para>
        ///
        /// <para><b>⚠️ Inga vapenuppgifter i mejlet.</b> Aliaset är medlemmens eget klartextnamn på
        /// vapnet; fabrikat, kaliber och modell är krypterade och läses genom grinden med en
        /// loggrad. Ett mejl är en okontrollerad kopia och får aldrig bära dem.</para>
        /// </summary>
        /// <summary>
        /// Kretsgranskning fas 1: en medlem vill ha ett av kretsens uppdrag (Resultatgranskare,
        /// Bangranskare, Tävlingsansvarig). Går till kretsadministratörerna och kretsens ordförande,
        /// som bekräftar med ett klick på länken — då tilldelas uppdraget.
        ///
        /// <para>Svarsadressen är MEDLEMMEN: den som läser "Kalle vill bli resultatgranskare" vill
        /// kunna svara Kalle.</para>
        /// </summary>
        public async Task<bool> SendKretsUppdragRequestAsync(
            string toEmail, string toName, string regionName, string requesterName,
            string roleLabel, string? message, string confirmUrl, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;

            var subject = $"{requesterName} vill bli {roleLabel.ToLowerInvariant()} i {regionName}";
            var h = (Func<string?, string>)(s => System.Web.HttpUtility.HtmlEncode(s ?? ""));
            var note = string.IsNullOrWhiteSpace(message)
                ? ""
                : $"<p>Meddelande:</p><blockquote style=\"border-left:3px solid #ccc;margin:0;padding-left:10px;\">{h(message).Replace("\n", "<br/>")}</blockquote>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .btn {{ display:inline-block; background:#0d6efd; color:#fff !important; padding:10px 18px; border-radius:6px; text-decoration:none; font-weight:bold; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {h(toName)},</h2>
    <p><strong>{h(requesterName)}</strong> vill bli <strong>{h(roleLabel.ToLowerInvariant())}</strong> i {h(regionName)} på pistol.nu.</p>
    {note}
    <p>Håller du med räcker det med ett klick. Du loggar in, ser förfrågan och bekräftar — då får
       {h(requesterName)} uppdraget direkt, och klubbarnas ärenden går till hen i stället för via mejl.</p>
    <p><a class=""btn"" href=""{confirmUrl}"">Visa förfrågan</a></p>
    <p class=""notice"">Uppdraget syns sedan under Styrelsearbete → Styrelsen → Kretsens uppdrag, och tas
       bort där. Länken gäller i 30 dagar. Du får det här mejlet för att du är kretsadministratör
       eller kretsens ordförande.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Kretsgranskningens mejl (ansökan, beslut, komplettering, "be kretsen komma igång"): EN
        /// layout med en knapp, så de sex meddelandetyperna inte bär var sin kopia av HTML:en.
        ///
        /// <para><b>⚠️ <paramref name="paragraphs"/> är OSKYDDAD text</b> — metoden HTML-kodar varje
        /// stycke själv. Skicka aldrig in färdig HTML; en klubbs fritext hamnar annars rakt i mejlet.</para>
        /// </summary>
        public async Task<bool> SendKretsgranskningAsync(string toEmail, string toName, string subject,
            IEnumerable<string> paragraphs, string? buttonText, string? buttonUrl, string? notice, MailReplyTo replyTo,
            string? secondaryText = null, string? secondaryUrl = null)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;
            static string H(string? s) => System.Web.HttpUtility.HtmlEncode(s ?? "").Replace("\n", "<br/>");

            var paras = string.Join("\n", paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => $"<p>{H(p)}</p>"));
            var button = string.IsNullOrWhiteSpace(buttonUrl) || string.IsNullOrWhiteSpace(buttonText)
                ? ""
                : $"<p><a class=\"btn\" href=\"{System.Web.HttpUtility.HtmlAttributeEncode(buttonUrl)}\">{H(buttonText)}</a></p>";
            var foot = string.IsNullOrWhiteSpace(notice) ? "" : $"<p class=\"notice\">{H(notice)}</p>";
            var second = string.IsNullOrWhiteSpace(secondaryUrl) || string.IsNullOrWhiteSpace(secondaryText)
                ? ""
                : $"<p><a href=\"{System.Web.HttpUtility.HtmlAttributeEncode(secondaryUrl)}\">{H(secondaryText)}</a></p>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .btn {{ display:inline-block; background:#0d6efd; color:#fff !important; padding:10px 18px; border-radius:6px; text-decoration:none; font-weight:bold; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 14px; }}
    </style>
</head>
<body>
    <h2>{(string.IsNullOrWhiteSpace(toName) ? "Hej!" : $"Hej {H(toName)},")}</h2>
    {paras}
    {button}
    {second}
    {foot}
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";
            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        public async Task<bool> SendForeningsintygRequestSubmittedAsync(
            string toEmail, string toName, string memberName, string kindLabel,
            string firearmLabel, string clubName, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendForeningsintygRequestSubmittedAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var subject = $"Ny förfrågan om föreningsintyg: {memberName}";
            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeMember = System.Web.HttpUtility.HtmlEncode(memberName);
            var safeKind = System.Web.HttpUtility.HtmlEncode(kindLabel);
            var safeFirearm = System.Web.HttpUtility.HtmlEncode(firearmLabel);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p><strong>{safeMember}</strong> har begärt ett föreningsintyg av {safeClub}.</p>
    <p>Det gäller <strong>{safeKind}</strong> — {safeFirearm}.</p>
    <p>Logga in på pistol.nu, gå till klubbens <em>Administration</em> och välj
       <strong>Föreningsintyg</strong> i menyn. Där ligger förfrågan med knappen
       <em>Skriv intyget</em>, som öppnar blanketten med medlemmens uppgifter och
       aktivitetsunderlag ifyllda.</p>
    <p class=""notice"">Du får det här mejlet för att du är utsedd till föreningsintygsansvarig i
       klubben. Beslutet att utfärda fattas av styrelsen.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Remind the club's föreningsintyg handlers that requests are still waiting.
        ///
        /// <para><b>ETT mejl som räknar, inte N som upprepar.</b> Att skicka om varje
        /// ursprungsmejl hade gett fem likadana brev när fem ärenden väntar — och den som redan
        /// ignorerat ett brev ignorerar fem. Antalet, åldern på det äldsta och vilka som väntar är
        /// vad som gör påminnelsen värd att läsa.</para>
        ///
        /// <para><b>⚠️ Namnen är medlemmar som väntar, inga vapenuppgifter.</b> Samma regel som
        /// övriga mejl i det här flödet.</para>
        /// </summary>
        public async Task<bool> SendForeningsintygReminderAsync(
            string toEmail, string toName, string clubName, int count,
            DateTime oldest, List<string> memberNames)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendForeningsintygReminderAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);
            var days = (int)Math.Floor((DateTime.Now - oldest).TotalDays);

            var subject = count == 1
                ? "Påminnelse: en förfrågan om föreningsintyg väntar"
                : $"Påminnelse: {count} förfrågningar om föreningsintyg väntar";

            var waitLine = days <= 0
                ? "Den äldsta kom in idag."
                : days == 1
                    ? "Den äldsta har väntat <strong>1 dag</strong>."
                    : $"Den äldsta har väntat <strong>{days} dagar</strong>.";

            var list = (memberNames == null || memberNames.Count == 0)
                ? ""
                : "<ul>" + string.Join("", memberNames
                        .Select(n => $"<li>{System.Web.HttpUtility.HtmlEncode(n)}</li>")) + "</ul>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .notice {{ color: #666; font-size: 13px; margin-top: 10px; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p>{safeClub} har <strong>{count}</strong> obehandlad{(count == 1 ? "" : "e")} förfrågning{(count == 1 ? "" : "ar")}
       om föreningsintyg. {waitLine}</p>
    <p>Följande medlemmar väntar:</p>
    {list}
    <p>Logga in på pistol.nu, gå till klubbens <em>Administration</em> och välj
       <strong>Föreningsintyg</strong> i menyn. Varje förfrågan har en knapp
       <em>Skriv intyget</em>, som öppnar blanketten färdigt ifylld.</p>
    <p class=""notice"">Den här påminnelsen skickades av någon i klubben. Vill du inte få mejl om
       föreningsintyg kan du stänga av det under <em>Föreningsintyg → Åtgärder → Vem får läsa
       medlemmarnas vapeninnehav</em>.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, MailReplyTo.SiteAdmin);
        }

        /// <summary>
        /// Tell the member what the club decided about their föreningsintyg request.
        ///
        /// <para><b>⚠️ Ett avslag måste bära sitt skäl.</b> Utan det blir avslaget ett supportärende
        /// till klubben och medlemmen har ingen väg vidare.</para>
        /// </summary>
        public async Task<bool> SendForeningsintygRequestDecisionAsync(
            string toEmail, string toName, string clubName, string firearmLabel,
            bool issued, string? note, MailReplyTo replyTo, int? issuedIntygId = null)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendForeningsintygRequestDecisionAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);
            var safeFirearm = System.Web.HttpUtility.HtmlEncode(firearmLabel);
            var subject = issued
                ? "Ditt föreningsintyg är utfärdat"
                : "Din förfrågan om föreningsintyg har avslagits";

            var safeNote = string.IsNullOrWhiteSpace(note)
                ? ""
                : $"<blockquote style=\"border-left:3px solid #ccc; margin:10px 0; padding:5px 10px; color:#555;\">{System.Web.HttpUtility.HtmlEncode(note)}</blockquote>";

            var statusLine = issued
                ? $"{safeClub} har utfärdat ett föreningsintyg för <strong>{safeFirearm}</strong>."
                : $"{safeClub} har avslagit din förfrågan om föreningsintyg för <strong>{safeFirearm}</strong>.";

            // ⚠️ Länken kräver inloggning (som /foreningsintyg/{id} alltid gjort) — intyget bär
            // personnummer, så ingen signerad öppen länk. Utan id (äldre anrop) faller texten
            // tillbaka på vägen via Min sida.
            var intygLink = issued && issuedIntygId is int iid && iid > 0
                ? $"<p><a href=\"{(_configuration["SiteUrl"] ?? "https://pistol.nu").TrimEnd('/')}/foreningsintyg/{iid}\">Öppna intyget</a> (du loggar in först).</p>"
                : "";

            var nextStep = issued
                ? intygLink + @"<p>Du hittar det också under <em>Min sida → Vapen</em>, på vapnets kort.
                     Klubben lämnar ut det undertecknade originalet — hör av dig till styrelsen om hur ni gör det.</p>"
                : "<p>Hör av dig till styrelsen om du har frågor om beslutet.</p>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p>{statusLine}</p>
    {safeNote}
    {nextStep}
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Klubben ber medlemmen komplettera sin förfrågan om föreningsintyg.
        ///
        /// <para><b>⚠️ DETTA ÄR INTE ETT AVSLAG.</b> Ärendet lever, och mejlet måste säga det —
        /// annars läser medlemmen det som ett nej och slutar vänta. Texten säger vad som saknas, att
        /// förfrågan ligger kvar, och var uppgifterna fylls i.</para>
        ///
        /// <para><b>⚠️ Skälet är OBLIGATORISKT här</b> (till skillnad från beslutsmejlet, där en tom
        /// notering bara utelämnar citatet). "Komplettera något" utan att säga vad är ett
        /// supportärende, inte ett besked.</para>
        ///
        /// <para>Returnerar utfallet av utskicket. <b>Anta aldrig att det gick igenom</b> — ett
        /// kvitto som påstår att medlemmen fått ett mejl som fastnade lämnar den enda som kan göra
        /// något utan att veta.</para>
        /// </summary>
        public async Task<bool> SendForeningsintygCompletionRequestAsync(
            string toEmail, string toName, string clubName, string firearmLabel, string note,
            MailReplyTo replyTo, string? replyUrl = null)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning(
                    "SendForeningsintygCompletionRequestAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);
            var safeFirearm = System.Web.HttpUtility.HtmlEncode(firearmLabel);
            var safeNote = System.Web.HttpUtility.HtmlEncode(note ?? "");

            // ⚠️ SVARA-I-APPEN ÄR HELA POÄNGEN MED MEJLET, inte en extra länk. Medlemmen svarade
            // förut på mejlet — som kom från sajtens adress — och klubben satt kvar med "Väntar på
            // medlemmen" medan svaret låg hos sajtägaren. Knappen leder till ett fält där svaret
            // hamnar PÅ förfrågan, byter status och aviserar handläggaren.
            //
            // ⚠️ SAKNAS LÄNKEN SÄGS DET, i stället för att raden tystnar. Utan den meningen står
            // medlemmen med ett mejl som ber om något och ingen anvisning om hur hen svarar.
            var replyBlock = string.IsNullOrWhiteSpace(replyUrl)
                ? "<p>Hör av dig till styrelsen om något är oklart.</p>"
                : $@"<p style=""margin:22px 0;"">
        <a href=""{replyUrl}"" style=""display:inline-block;background:#0d6efd;color:#ffffff;
           padding:12px 22px;text-decoration:none;border-radius:6px;font-weight:bold;"">
            Svara klubben
        </a>
    </p>
    <p style=""font-size:13px;color:#555;"">Knappen öppnar ett fält där du kan skriva till klubben.
       Ditt svar hamnar direkt på din förfrågan, så den som handlägger den ser det.</p>";

            const string subject = "Din förfrågan om föreningsintyg behöver kompletteras";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p>{safeClub} behöver fler uppgifter innan de kan skriva ditt föreningsintyg för
       <strong>{safeFirearm}</strong>.</p>
    <p><strong>Det här behöver kompletteras:</strong></p>
    <blockquote style=""border-left:3px solid #ffc107; margin:10px 0; padding:5px 10px; color:#555;"">
        {safeNote}
    </blockquote>
    <p><strong>Din förfrågan ligger kvar</strong> — den är inte avslagen. Så snart du fyllt i
       uppgifterna kan klubben skriva intyget.</p>
    <p>Personuppgifter fyller du i under <em>Min sida → Profil</em>. Uppgifter om vapnet ändrar du
       under <em>Min sida → Vapen</em>.</p>
    {replyBlock}
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Medlemmen har svarat på en kompletteringsbegäran — säg det till den som väntar.
        ///
        /// <para><b>⚠️ SVARET STÅR I MEJLET, inte bara bakom en länk.</b> Handläggaren ska kunna
        /// läsa det i inkorgen och avgöra om det räcker; att tvinga ett inloggat sidbesök för en
        /// mening är precis den friktion som gör att ärendet ligger kvar.</para>
        ///
        /// <para>Returnerar om mejlet FAKTISKT gick ut. Ett kvitto som påstår att handläggaren
        /// aviserats om ett svar hen aldrig fick lämnar medlemmen väntande en andra gång.</para>
        /// </summary>
        public async Task<bool> SendForeningsintygMemberReplyAsync(
            string toEmail, string toName, string memberName, string clubName,
            string firearmLabel, string replyBody, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning(
                    "SendForeningsintygMemberReplyAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeMember = System.Web.HttpUtility.HtmlEncode(memberName);
            var safeClub = System.Web.HttpUtility.HtmlEncode(clubName);
            var safeFirearm = System.Web.HttpUtility.HtmlEncode(firearmLabel);
            var safeBody = System.Web.HttpUtility.HtmlEncode(replyBody ?? "")
                .Replace("\r\n", "\n").Replace("\n", "<br/>");

            var subject = $"{memberName} har svarat om sitt föreningsintyg";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p><strong>{safeMember}</strong> har svarat på {safeClub}s begäran om komplettering för
       <strong>{safeFirearm}</strong>.</p>
    <p><strong>Medlemmens svar:</strong></p>
    <blockquote style=""border-left:3px solid #0d6efd; margin:10px 0; padding:5px 10px; color:#555;"">
        {safeBody}
    </blockquote>
    <p>Svaret ligger också på förfrågan under <em>Klubbadministration → Föreningsintyg</em>, där du
       kan skriva intyget eller be om mer.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Medlemmen försökte svara men svaret gick inte att spara — säg det till klubben, och bär
        /// medlemmens text.
        ///
        /// <para><b>⚠️ MEJLET ÄR DEN ENDA KOPIAN.</b> Databasen tog inte emot svaret, så texten
        /// finns ingen annanstans. Skriv ut den i sin helhet — utan den vet klubben bara att någon
        /// försökt och måste ringa och be medlemmen upprepa sig.</para>
        ///
        /// <para><b>⚠️ Säg vad klubben ska GÖRA.</b> Ett larm utan nästa steg blir en oro, inte en
        /// åtgärd: svara medlemmen direkt (Reply-To är hen) och hör av dig till pistol.nu.</para>
        /// </summary>
        public async Task<bool> SendForeningsintygFailedReplyAsync(
            string toEmail, string toName, string memberName, string clubName,
            string firearmLabel, string replyBody, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning(
                    "SendForeningsintygFailedReplyAsync skipped — no email address for {Name}", toName);
                return false;
            }

            var safeName = System.Web.HttpUtility.HtmlEncode(toName);
            var safeMember = System.Web.HttpUtility.HtmlEncode(memberName);
            var safeFirearm = System.Web.HttpUtility.HtmlEncode(firearmLabel);
            var safeBody = System.Web.HttpUtility.HtmlEncode(replyBody ?? "")
                .Replace("\r\n", "\n").Replace("\n", "<br/>");

            var subject = $"{memberName} försökte svara — svaret kunde inte sparas";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {safeName},</h2>
    <p><strong>{safeMember}</strong> försökte svara på er begäran om komplettering för
       <strong>{safeFirearm}</strong>, men <strong>svaret kunde inte sparas hos oss</strong>.
       Det är ett tekniskt fel på pistol.nu — inte något medlemmen gjort.</p>
    <p><strong>Det här skrev medlemmen:</strong></p>
    <blockquote style=""border-left:3px solid #dc3545; margin:10px 0; padding:5px 10px; color:#555;"">
        {safeBody}
    </blockquote>
    <p><strong>Svaret syns INTE på förfrågan</strong> — det här mejlet är enda kopian, så spara det
       tills ärendet är avgjort.</p>
    <p>Du kan svara medlemmen direkt på det här mejlet. Hör gärna också av dig till pistol.nu så att
       felet blir åtgärdat.</p>
    <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
</body>
</html>";

            return await SendEmailAsync(toEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Besked i styrelsearbetet: ärendekön och motionerna (2026-10-08). En mall för alla, så att
        /// beskeden ser likadana ut; innehållet är färdiga, redan HTML-kodade stycken.
        ///
        /// <para><b>⚠️ Svarsadressen väljs av anroparen och är MOTPARTEN:</b> ett besked till
        /// sekreteraren om ett nytt ärende svarar till den som anmälde det, ett besked till den som
        /// anmälde svarar till sekreteraren. Returnerar om mejlet faktiskt gick iväg.</para>
        /// </summary>
        public async Task<bool> SendBoardWorkNoticeAsync(string toEmail, string toName, string subject,
            IEnumerable<string> htmlParagraphs, string? linkUrl, string? linkLabel, MailReplyTo replyTo)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;
            var safeName = System.Web.HttpUtility.HtmlEncode(string.IsNullOrWhiteSpace(toName) ? "" : toName);
            var sb = new System.Text.StringBuilder();
            sb.Append("<html><head><style>body { font-family: Arial, sans-serif; line-height: 1.6; color: #333; }</style></head><body>");
            sb.Append(safeName.Length > 0 ? $"<h2>Hej {safeName},</h2>" : "<h2>Hej,</h2>");
            foreach (var p in htmlParagraphs) sb.Append("<p>").Append(p).Append("</p>");
            if (!string.IsNullOrWhiteSpace(linkUrl))
            {
                var safeUrl = System.Web.HttpUtility.HtmlAttributeEncode(linkUrl);
                var safeLabel = System.Web.HttpUtility.HtmlEncode(linkLabel ?? "Öppna på pistol.nu");
                sb.Append($"<p><a href=\"{safeUrl}\" style=\"display:inline-block;background:#0d6efd;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none;\">{safeLabel}</a></p>");
            }
            sb.Append("<p>Med vänliga hälsningar,<br/>Pistol.nu</p></body></html>");
            return await SendEmailAsync(toEmail, subject, sb.ToString(), replyTo);
        }

        /// <summary>
        /// Send a single formatted HTML email through the site SMTP, but presented as coming from a
        /// club/region (display name) with replies routed to their own address. Lets clubs without
        /// Brevo still send nice HTML member mail. From address stays the authenticated site address
        /// (for SPF/DKIM); only the display name + Reply-To reflect the club. Returns true on success.
        /// </summary>
        public async Task<bool> SendHtmlEmailAsync(
            string toEmail, string subject, string htmlBody,
            string? fromDisplayName = null, string? replyToEmail = null, string? replyToName = null)
        {
            if (string.IsNullOrEmpty(_smtpHost))
            {
                _logger.LogWarning("SMTP host not configured. Email not sent to {Email}.", toEmail);
                return false;
            }

            try
            {
                // ⚠️ Går genom SAMMA kuvert som allt annat. Metoden hade sin egen Reply-To-hantering
                // och var länge det ENDA stället på sajten som satte en svarsadress; parametrarna
                // finns kvar för anroparna, men beslutet uttrycks nu som ett MailReplyTo.
                var replyTo = string.IsNullOrWhiteSpace(replyToEmail)
                    ? (string.IsNullOrWhiteSpace(fromDisplayName)
                        ? MailReplyTo.SiteAdmin
                        : MailReplyTo.FromClub(fromDisplayName, null))
                    : MailReplyTo.To(replyToEmail, replyToName,
                        string.IsNullOrWhiteSpace(fromDisplayName) ? null : $"{fromDisplayName} via Pistol.nu");

                using var message = new MailMessage();
                ApplyEnvelope(message, replyTo);
                message.To.Add(toEmail);
                message.Subject = subject;
                message.Body = AppendReplyFooter(htmlBody, replyTo);
                message.IsBodyHtml = true;

                using var smtpClient = new SmtpClient(_smtpHost, _smtpPort)
                {
                    EnableSsl = _useSsl,
                    UseDefaultCredentials = false,
                    Credentials = new NetworkCredential(_username, _password)
                };
                await smtpClient.SendMailAsync(message);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send HTML email to {Email}", toEmail);
                return false;
            }
        }

        /// <summary>
        /// C3-planen F6: larmet på Critical. En lista med Critical-rader till <c>Email:AdminEmail</c>.
        /// Returnerar om mejlet faktiskt gick iväg — raderna markeras som mejlade bara då.
        /// </summary>
        public async Task<bool> SendOpsAlertAsync(IReadOnlyList<string> entries)
        {
            if (string.IsNullOrEmpty(_adminEmail) || entries.Count == 0) return false;
            var sb = new System.Text.StringBuilder();
            sb.Append("<html><head><style>body { font-family: Arial, sans-serif; line-height: 1.5; color: #333; } pre { white-space: pre-wrap; background:#f3f4f6; padding:8px 10px; border-radius:6px; }</style></head><body>");
            sb.Append("<h2>Larm från pistol.nu</h2>");
            sb.Append($"<p>{entries.Count} {(entries.Count == 1 ? "rad" : "rader")} på nivån Critical har loggats. Varje rad är ett fel som behöver åtgärdas. Alla larm finns under Admin → Underhåll → Driftskoll.</p>");
            foreach (var e in entries) sb.Append("<pre>").Append(WebUtility.HtmlEncode(e)).Append("</pre>");
            sb.Append("</body></html>");
            return await SendEmailAsync(_adminEmail, $"[Larm] pistol.nu: {entries.Count} Critical", sb.ToString(), MailReplyTo.NoReply);
        }

        /// <summary>
        /// Send the admin an oversight copy of a member mailing (one copy per campaign, not per
        /// recipient). Goes to the configured Email:AdminEmail (admin@pistol.nu). No-op if unset.
        /// </summary>
        public async Task SendMemberMailAdminCopyAsync(string senderLabel, int recipientCount, string subject, string htmlBody)
        {
            if (string.IsNullOrEmpty(_adminEmail)) return;

            var note = $@"<div style='background:#f3f4f6;padding:10px 12px;border-radius:6px;margin-bottom:14px;font-size:13px;color:#555;'>
                Kopia av medlemsutskick från <strong>{WebUtility.HtmlEncode(senderLabel)}</strong> till {recipientCount} mottagare.
            </div>";
            await SendHtmlEmailAsync(_adminEmail, "[Kopia] " + subject, note + htmlBody);
        }

        // ── Kuvertet: From, Reply-To och fotnoten ───────────────────────────────────────────────
        //
        // ⚠️⚠️ ALLA FYRA SÄNDVÄGAR I DEN HÄR FILEN MÅSTE GÅ GENOM `ApplyEnvelope`. Det finns fyra
        //    ställen som bygger ett `MailMessage` själva (kärnvägen, SendHtmlEmailAsync,
        //    Swish-QR-mejlet med sin bilaga, och testaccess-förfrågan). Fram till 2026-09-09 satte
        //    alla fyra bara `From` och ingen `Reply-To` — och därför gick VARJE svar på VARJE mejl
        //    appen skickar till admin@pistol.nu, där ingen på klubben såg det. Lägger du till en
        //    femte sändväg: anropa den här.

        /// <summary>
        /// Sätter avsändare och svarsadress på ett meddelande.
        ///
        /// <para><b>⚠️ From-ADRESSEN ÄR ALLTID SAJTENS.</b> <c>pistol.nu</c> har SPF <c>-all</c> och
        /// DMARC <c>p=reject</c>, så en klubbs egen adress i <c>From</c> studsar hos varje mottagare
        /// som kontrollerar. Bara visningsnamnet och <c>Reply-To</c> speglar den verkliga
        /// avsändaren.</para>
        /// </summary>
        private void ApplyEnvelope(MailMessage message, MailReplyTo replyTo)
        {
            var display = string.IsNullOrWhiteSpace(replyTo?.FromDisplayName)
                ? _fromName
                : replyTo!.FromDisplayName!;
            message.From = new MailAddress(_fromAddress, display);

            var target = ResolveReplyAddress(replyTo);
            if (target is null) return;

            // ⚠️ En ogiltig adress får inte fälla utskicket. Mejlet utan Reply-To är sämre än
            // inget mejl — men bara marginellt, och beskedet är det viktiga.
            try { message.ReplyToList.Add(new MailAddress(target.Value.Email, target.Value.Name)); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ogiltig svarsadress {Email} — mejlet skickas utan Reply-To.",
                    target.Value.Email);
            }
        }

        /// <summary>
        /// Den faktiska svarsadressen, eller null när mejlet inte ska ha någon.
        ///
        /// <para><c>SiteAdmin</c> löses upp här därför att bara <c>EmailService</c> känner
        /// <c>Email:AdminEmail</c>. Är den inte konfigurerad blir det ingen <c>Reply-To</c> —
        /// samma utfall som före det här arbetet, men nu loggat.</para>
        /// </summary>
        private (string Email, string Name)? ResolveReplyAddress(MailReplyTo? replyTo)
        {
            var r = replyTo ?? MailReplyTo.SiteAdmin;

            switch (r.Kind)
            {
                case MailReplyTo.ReplyKind.NoReply:
                    return null;

                case MailReplyTo.ReplyKind.Address:
                    return (r.Email, r.Name);

                default:
                    if (string.IsNullOrWhiteSpace(_adminEmail))
                    {
                        _logger.LogDebug("Email:AdminEmail är inte konfigurerad — inget Reply-To sattes.");
                        return null;
                    }
                    return (_adminEmail, string.IsNullOrWhiteSpace(r.Name) ? _fromName : r.Name);
            }
        }

        /// <summary>
        /// Skriver in en rad före <c>&lt;/body&gt;</c> som säger vart ett svar hamnar.
        ///
        /// <para><b>⚠️ RADEN ÄR INTE DEKORATION.</b> <c>Reply-To</c> respekteras av alla vanliga
        /// klienter, men mottagaren SER den inte — och den som undrar "når det här någon?" ska
        /// kunna läsa svaret i mejlet. För <c>NoReply</c> säger raden det rakt ut, så ingen sitter
        /// och väntar på svar från en obevakad brevlåda.</para>
        ///
        /// <para>Kropparna i den här filen är hela <c>&lt;html&gt;</c>-dokument, så raden fogas in
        /// före den SISTA <c>&lt;/body&gt;</c>. Saknas taggen läggs den sist — då blir det fult i
        /// stället för borta.</para>
        /// </summary>
        private string AppendReplyFooter(string htmlBody, MailReplyTo? replyTo)
        {
            var r = replyTo ?? MailReplyTo.SiteAdmin;
            var target = ResolveReplyAddress(r);

            string text;
            if (target is null)
            {
                text = "Det här mejlet går inte att svara på.";
            }
            else
            {
                var who = WebUtility.HtmlEncode(
                    string.IsNullOrWhiteSpace(target.Value.Name) ? target.Value.Email : target.Value.Name);
                var addr = WebUtility.HtmlEncode(target.Value.Email);
                text = $"Svarar du på det här mejlet går svaret till {who} ({addr}).";
            }

            var footer =
                "<hr style=\"border:none;border-top:1px solid #e5e7eb;margin:22px 0 10px;\"/>"
                + "<p style=\"font-size:12px;color:#6b7280;margin:0;\">" + text + "</p>";

            var idx = htmlBody.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return idx < 0 ? htmlBody + footer : htmlBody.Insert(idx, footer);
        }

        /// <summary>
        /// Core method to send an email
        /// </summary>
        /// <remarks>
        /// Returns <c>true</c> only when the message actually left via SMTP. Failures are still
        /// swallowed (never thrown) so a dead mail server can't break registration/approval flows —
        /// but callers that record "email sent" in an audit trail MUST check the return value.
        /// Assuming success here is what made Betalningshistorik claim "Betalningsbekräftelse
        /// skickad" for confirmations that never went out.
        ///
        /// <para><b>⚠️⚠️ <paramref name="replyTo"/> HAR INGET STANDARDVÄRDE, med flit.</b> Varje
        /// mejltyp MÅSTE välja vart ett svar ska landa, och kompilatorn är det enda som kan tvinga
        /// fram valet. Ge den aldrig ett default: då blir "glömde välja" omöjligt att skilja från
        /// "valde sajtens adress", och det är precis den tystnaden som gjorde att en medlems svar
        /// på en kompletteringsbegäran aldrig nådde klubben. Är sajtägaren rätt mottagare skriver
        /// du <c>MailReplyTo.SiteAdmin</c> — uttryckligen.</para>
        /// </remarks>
        /// <summary>
        /// Skickar Swish-uppgifterna för ett evenemang till betalaren, med QR-koden som bilaga.
        ///
        /// <para><b>⚠️ SVARSADRESSEN ÄR ARRANGÖREN.</b> Mejlet går från klubben till medlemmen,
        /// och ett svar ("jag har swishat", "beloppet stämmer inte") hör hemma hos den som tar
        /// emot pengarna — inte hos sajtägaren.</para>
        ///
        /// <para><b>⚠️ QR-KODEN ÄR EN BILAGA, inte en länk.</b> En bild som hämtas från sajten
        /// kräver att mottagaren är inloggad när hen öppnar mejlet, och de flesta läser det i
        /// telefonen. Numret och beloppet står dessutom i KLARTEXT, så mejlet fungerar även när
        /// bilagan blockeras.</para>
        /// </summary>
        public async Task<bool> SendEventSwishCodeAsync(
            string toEmail, string toName, string eventName, string organiserName,
            string swishNumber, decimal amount, string reference, string? organiserEmail)
        {
            if (string.IsNullOrWhiteSpace(toEmail)) return false;

            var subject = $"Betalning för {eventName}";
            var body = $@"
<p>Hej {System.Net.WebUtility.HtmlEncode(toName)},</p>
<p>Här är uppgifterna för att betala din anmälan till
   <strong>{System.Net.WebUtility.HtmlEncode(eventName)}</strong>.</p>
<table cellpadding=""6"" style=""border-collapse:collapse"">
  <tr><td><strong>Swish-nummer</strong></td><td>{System.Net.WebUtility.HtmlEncode(swishNumber)}</td></tr>
  <tr><td><strong>Belopp</strong></td><td>{amount:0.00} kr</td></tr>
  <tr><td><strong>Meddelande</strong></td><td>{System.Net.WebUtility.HtmlEncode(reference)}</td></tr>
</table>
<p>Skriv meddelandet exakt som det står — det är så {System.Net.WebUtility.HtmlEncode(organiserName)}
   ser vilken anmälan betalningen gäller.</p>
<p>Du kan också skanna QR-koden i bilagan med Swish-appen.</p>
<p style=""color:#666;font-size:.9em"">
  Öppna gärna sidan för evenemanget och tryck <em>Jag har betalat</em> när du swishat,
  så vet arrangören att pengarna är på väg.</p>";

            return await SendEmailAsync(
                toEmail, subject, body,
                MailReplyTo.FromClub(organiserName, organiserEmail));
        }

        private async Task<bool> SendEmailAsync(string toEmail, string subject, string htmlBody,
            MailReplyTo replyTo, string? bccEmail = null)
        {
            // If SMTP is not configured, log and return
            if (string.IsNullOrEmpty(_smtpHost))
            {
                _logger.LogWarning("SMTP host not configured. Email not sent to {Email} with subject: {Subject}", toEmail, subject);
                return false;
            }

            try
            {
                using (var message = new MailMessage())
                {
                    ApplyEnvelope(message, replyTo);
                    message.To.Add(toEmail);
                    if (!string.IsNullOrWhiteSpace(bccEmail)
                        && !string.Equals(bccEmail, toEmail, StringComparison.OrdinalIgnoreCase))
                    {
                        message.Bcc.Add(bccEmail);
                    }
                    message.Subject = subject;
                    message.Body = AppendReplyFooter(htmlBody, replyTo);
                    message.IsBodyHtml = true;

                    using (var smtpClient = new SmtpClient(_smtpHost, _smtpPort))
                    {
                        smtpClient.EnableSsl = _useSsl;
                        smtpClient.UseDefaultCredentials = false;
                        smtpClient.Credentials = new NetworkCredential(_username, _password);
                        // Standard är 100 s. Ett SMTP som inte svarar höll förut hela svepet (veckomejlet skickar ett i taget) i minuter
                        // per mottagare — 30 s räcker gott för ett vanligt mejl.
                        smtpClient.Timeout = 30_000;

                        await smtpClient.SendMailAsync(message);
                        _logger.LogInformation("Email sent successfully to {Email} with subject: {Subject}", toEmail, subject);
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send email to {Email} with subject: {Subject}", toEmail, subject);
                // Don't throw - we don't want email failures to break registration/approval flows
                return false;
            }
        }

        /// <summary>
        /// Send bug report email to admin
        /// </summary>
        public async Task SendBugReportAsync(
            string reporterName,
            string reporterEmail,
            string description,
            List<Microsoft.AspNetCore.Http.IFormFile>? images,
            string? memberName,
            string? memberEmail,
            string pageUrl)
        {
            if (string.IsNullOrEmpty(_adminEmail))
            {
                _logger.LogWarning("Admin email not configured. Cannot send bug report.");
                return;
            }

            var subject = $"[Felrapport] Bug Report from {reporterName}";

            var userType = !string.IsNullOrEmpty(memberName) ? $"Inloggad medlem: {memberName} ({memberEmail})" : "Gäst";
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            var body = $@"
                <html>
                <head>
                    <style>
                        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
                        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
                        .header {{ background-color: #dc3545; color: white; padding: 15px; border-radius: 5px 5px 0 0; }}
                        .content {{ background-color: #f8f9fa; padding: 20px; border: 1px solid #dee2e6; }}
                        .field {{ margin-bottom: 15px; }}
                        .field-label {{ font-weight: bold; color: #495057; }}
                        .field-value {{ margin-top: 5px; padding: 10px; background-color: white; border-left: 3px solid #dc3545; }}
                        .description {{ white-space: pre-wrap; word-wrap: break-word; }}
                        .footer {{ margin-top: 20px; padding: 15px; background-color: #e9ecef; border-radius: 0 0 5px 5px; font-size: 12px; color: #6c757d; }}
                        .image-section {{ margin-top: 20px; }}
                        img {{ max-width: 100%; height: auto; margin: 10px 0; border: 1px solid #dee2e6; }}
                    </style>
                </head>
                <body>
                    <div class='container'>
                        <div class='header'>
                            <h2>🐛 Felrapport från Pistol.nu</h2>
                        </div>
                        <div class='content'>
                            <div class='field'>
                                <div class='field-label'>Rapportör:</div>
                                <div class='field-value'>{reporterName} ({reporterEmail})</div>
                            </div>
                            <div class='field'>
                                <div class='field-label'>Användare:</div>
                                <div class='field-value'>{userType}</div>
                            </div>
                            <div class='field'>
                                <div class='field-label'>Datum/Tid:</div>
                                <div class='field-value'>{timestamp}</div>
                            </div>
                            <div class='field'>
                                <div class='field-label'>Sida:</div>
                                <div class='field-value'>{pageUrl}</div>
                            </div>
                            <div class='field'>
                                <div class='field-label'>Beskrivning:</div>
                                <div class='field-value description'>{System.Net.WebUtility.HtmlEncode(description)}</div>
                            </div>";

            // Add image attachments section if images are provided
            if (images != null && images.Count > 0)
            {
                body += @"
                            <div class='image-section'>
                                <div class='field-label'>Bifogade bilder:</div>";

                foreach (var image in images)
                {
                    try
                    {
                        using (var memoryStream = new System.IO.MemoryStream())
                        {
                            await image.CopyToAsync(memoryStream);
                            var imageBytes = memoryStream.ToArray();
                            var base64Image = Convert.ToBase64String(imageBytes);
                            var mimeType = image.ContentType;

                            body += $@"
                                <div style='margin: 10px 0;'>
                                    <p><strong>{System.Net.WebUtility.HtmlEncode(image.FileName)}</strong> ({image.Length / 1024} KB)</p>
                                    <img src='data:{mimeType};base64,{base64Image}' alt='{System.Net.WebUtility.HtmlEncode(image.FileName)}' />
                                </div>";
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to embed image {FileName} in bug report", image.FileName);
                        body += $"<p><em>Kunde inte bifoga bild: {System.Net.WebUtility.HtmlEncode(image.FileName)}</em></p>";
                    }
                }

                body += "</div>";
            }

            body += @"
                        </div>
                        <div class='footer'>
                            <p>Detta är en automatisk felrapport från Pistol.nu.</p>
                            <p>Svara på detta mail för att kontakta rapportören direkt.</p>
                        </div>
                    </div>
                </body>
                </html>";

            await SendEmailAsync(_adminEmail, subject, body, MailReplyTo.To(reporterEmail, reporterName));
        }

        /// <summary>
        /// Send password reset email with secure token link
        /// </summary>
        public async Task SendPasswordResetEmailAsync(string memberEmail, string memberName, string resetToken)
        {
            var siteUrl = _configuration["Email:SiteUrl"] ?? "https://pistol.nu";

            // URL encode the token and email
            var encodedToken = System.Web.HttpUtility.UrlEncode(resetToken);
            var encodedEmail = System.Web.HttpUtility.UrlEncode(memberEmail);

            // Build reset link
            var resetLink = $"{siteUrl}/password-reset?token={encodedToken}&email={encodedEmail}";

            var subject = "Återställ ditt lösenord - Pistol.nu";
            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .header {{ background-color: #0d6efd; color: white; padding: 20px; text-align: center; border-radius: 5px 5px 0 0; }}
        .content {{ background-color: #f8f9fa; padding: 30px; border: 1px solid #dee2e6; }}
        .button {{ display: inline-block; padding: 12px 30px; background-color: #0d6efd; color: white; text-decoration: none; border-radius: 5px; margin: 20px 0; }}
        .button:hover {{ background-color: #0b5ed7; }}
        .warning {{ background-color: #fff3cd; border-left: 4px solid #ffc107; padding: 15px; margin: 20px 0; }}
        .footer {{ margin-top: 20px; padding: 15px; background-color: #e9ecef; border-radius: 0 0 5px 5px; font-size: 12px; color: #6c757d; text-align: center; }}
        .code {{ background-color: #e9ecef; padding: 2px 6px; border-radius: 3px; font-family: monospace; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h2>🔐 Återställ ditt lösenord</h2>
        </div>
        <div class='content'>
            <p>Hej {memberName}!</p>

            <p>Vi har mottagit en begäran om att återställa lösenordet för ditt Pistol.nu-konto.</p>

            <p>Klicka på knappen nedan för att skapa ett nytt lösenord:</p>

            <div style='text-align: center;'>
                <a href='{resetLink}' class='button'>Återställ mitt lösenord</a>
            </div>

            <p style='font-size: 12px; color: #6c757d;'>
                Om knappen inte fungerar, kopiera och klistra in följande länk i din webbläsare:<br/>
                <span class='code'>{resetLink}</span>
            </p>

            <div class='warning'>
                <strong>⏰ Viktigt:</strong> Denna länk är giltig i endast <strong>1 timme</strong> av säkerhetsskäl.
            </div>

            <div class='warning'>
                <strong>🛡️ Säkerhetsvarning:</strong>
                <ul style='margin: 10px 0; padding-left: 20px;'>
                    <li>Om du <strong>inte</strong> begärde denna återställning, ignorera detta e-postmeddelande</li>
                    <li>Dela <strong>aldrig</strong> denna länk med någon annan</li>
                    <li>Vi kommer <strong>aldrig</strong> be dig att skicka ditt lösenord via e-post</li>
                    <li>Vid misstanke om obehörig åtkomst, kontakta administratören omedelbart</li>
                </ul>
            </div>

            <p>Om du har frågor, kontakta din klubbadministratör eller webbansvarig.</p>

            <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
        </div>
        <div class='footer'>
            <p>Detta är ett automatiskt meddelande från Pistol.nu.</p>
            <p>Svara inte på detta e-postmeddelande.</p>
        </div>
    </div>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, MailReplyTo.NoReply);
        }

        /// <summary>
        /// Notify a member that their account was temporarily locked after too many failed login
        /// attempts. The lock is temporary (see MemberIdentityComposer), but the member can log in
        /// immediately by resetting their password — so the email both informs (a security signal)
        /// and points to the recovery path.
        /// </summary>
        public async Task SendAccountLockedEmailAsync(string memberEmail, string memberName)
        {
            var siteUrl = _configuration["Email:SiteUrl"] ?? "https://pistol.nu";
            var loginUrl = $"{siteUrl}/login-register/";

            var subject = "Ditt konto har låsts - Pistol.nu";
            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .header {{ background-color: #ffc107; color: #333; padding: 20px; text-align: center; border-radius: 5px 5px 0 0; }}
        .content {{ background-color: #f8f9fa; padding: 30px; border: 1px solid #dee2e6; }}
        .button {{ display: inline-block; padding: 14px 30px; background-color: #0d6efd; color: white; text-decoration: none; border-radius: 5px; margin: 20px 0; font-size: 16px; }}
        .button:hover {{ background-color: #0b5ed7; }}
        .warning {{ background-color: #fff3cd; border-left: 4px solid #ffc107; padding: 15px; margin: 20px 0; }}
        .footer {{ margin-top: 20px; padding: 15px; background-color: #e9ecef; border-radius: 0 0 5px 5px; font-size: 12px; color: #6c757d; text-align: center; }}
        .code {{ background-color: #e9ecef; padding: 2px 6px; border-radius: 3px; font-family: monospace; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h2>🔒 Ditt konto har låsts</h2>
        </div>
        <div class='content'>
            <p>Hej {memberName}!</p>

            <p>Vi har låst ditt Pistol.nu-konto efter för många misslyckade inloggningsförsök.
               Det är en säkerhetsåtgärd för att skydda ditt konto.</p>

            <div class='warning'>
                <strong>Så loggar du in igen:</strong> återställ ditt lösenord — då låses kontot upp direkt och du kan logga in med det nya lösenordet.
            </div>

            <div style='text-align: center;'>
                <a href='{loginUrl}' class='button'>Logga in &amp; återställ lösenord</a>
            </div>

            <p style='font-size: 12px; color: #6c757d;'>
                Om knappen inte fungerar, kopiera och klistra in följande länk i din webbläsare:<br/>
                <span class='code'>{loginUrl}</span>
            </p>

            <p>På inloggningssidan klickar du på <strong>Glömt lösenord?</strong> så skickar vi en återställningslänk till denna e-postadress.</p>

            <div class='warning'>
                <strong>🛡️ Var det inte du?</strong> Om du inte har försökt logga in kan någon ha försökt gissa ditt lösenord.
                Vi rekommenderar att du återställer lösenordet och väljer ett nytt som du inte använder någon annanstans.
            </div>

            <p>Om du har frågor, kontakta din klubbadministratör eller webbansvarig.</p>

            <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
        </div>
        <div class='footer'>
            <p>Detta är ett automatiskt meddelande från Pistol.nu.</p>
            <p>Svara inte på detta e-postmeddelande.</p>
        </div>
    </div>
</body>
</html>";

            // Copy the site admin so they get a real-time feed of lockouts (the admin sees the
            // member address in the To header). BCC keeps the admin address off the member's copy.
            await SendEmailAsync(memberEmail, subject, body, MailReplyTo.SiteAdmin, _adminEmail);
        }

        /// <summary>
        /// Generate Swish payment redirect URL (Gmail-compatible HTTPS link)
        /// </summary>
        private string GenerateSwishRedirectUrl(string swishNumber, decimal amount, string message)
        {
            // Get site URL from configuration (same as password reset)
            var siteUrl = _configuration["Email:SiteUrl"] ?? _configuration["SiteUrl"] ?? "https://pistol.nu";

            // URL encode the message parameter
            var encodedMessage = Uri.EscapeDataString(message);

            // Create HTTPS redirect URL that will be redirected server-side to swish:// URL
            // This works in Gmail and other email clients that block custom URL schemes
            return $"{siteUrl}/umbraco/surface/Swish/SwishRedirect?payee={swishNumber}&amount={amount}&message={encodedMessage}";
        }

        /// <summary>
        /// Turns an operator-entered (or default) intro message into safe email HTML:
        /// HTML-encode first, then preserve newlines and linkify bare http(s) URLs.
        /// Encoding before linkifying is what keeps this injection-safe — the anchor is built
        /// from already-encoded text, so no operator input can close the tag.
        /// </summary>
        private static string FormatIntroMessage(string message)
        {
            var encoded = System.Net.WebUtility.HtmlEncode(message ?? string.Empty);
            // Trailing punctuation must stay outside the link ("…-samlingsfaktura." would 404).
            encoded = System.Text.RegularExpressions.Regex.Replace(
                encoded,
                @"https?://[^\s<]*[^\s<.,;:!?)]",
                m => $"<a href=\"{m.Value}\" style=\"color: #0d6efd;\">{m.Value}</a>");
            return encoded.Replace("\r\n", "\n").Replace("\n", "<br>");
        }

        /// <summary>
        /// Send Swish QR code payment email with inline image attachment
        ///
        /// <para><b>⚠️ Egen sändväg</b> (bilagan kräver det), men samma kuvert som allt annat —
        /// se <c>ApplyEnvelope</c>. Svaret hör till ARRANGÖREN: den som får ett betalkrav svarar
        /// "jag har betalat via bankgiro" eller "jag ska inte vara med", och det är inte sajtägaren
        /// som kan göra något med det.</para>
        /// </summary>
        public async Task SendSwishQRCodeEmailAsync(
            string memberEmail,
            string memberName,
            string competitionName,
            byte[] qrCodeBytes,
            decimal amount,
            string shootingClasses,
            string invoiceNumber,
            string swishNumber,
            string invoiceMessage,
            MailReplyTo replyTo,
            string? customMessage = null,
            string? bgNumber = null,
            string? payeeName = null)
        {
            // If SMTP is not configured, log and return
            if (string.IsNullOrEmpty(_smtpHost))
            {
                _logger.LogWarning("SMTP host not configured. Email not sent to {Email}", memberEmail);
                return;
            }

            // Generate Swish redirect URL for mobile users (Gmail-compatible)
            var swishRedirectUrl = GenerateSwishRedirectUrl(swishNumber, amount, invoiceMessage);

            // The intro line shown above the QR code. By default it's the standard payment
            // instruction; a reminder send overrides it with the operator's own (editable)
            // message. HTML-encoded since it's operator-entered, with newlines preserved and
            // bare URLs linkified (see FormatIntroMessage).
            // `invoiceMessage` is the separate Swish *payment reference* (matches the QR), so a
            // long custom message never pollutes the Swish app's text.
            var bodyIntroMessage = FormatIntroMessage(
                string.IsNullOrWhiteSpace(customMessage) ? DefaultPaymentIntroMessage : customMessage);

            // Bankgiro alternative — clubs and kretsar normally pay by BG rather than Swish, so the
            // mail states it in full (number, payee, amount, reference) instead of only a QR code.
            var bankgiroSection = string.IsNullOrWhiteSpace(bgNumber) ? "" : $@"
            <div class='info-box' style='border-left-color: #6c757d;'>
                <h4 style='margin-top: 0; color: #495057;'>Eller betala via bankgiro</h4>
                <div class='info-item'>
                    <span class='info-label'>Bankgiro:</span>
                    <span class='info-value'>{bgNumber}</span>
                </div>
                {(string.IsNullOrWhiteSpace(payeeName) ? "" : $@"<div class='info-item'>
                    <span class='info-label'>Mottagare:</span>
                    <span class='info-value'>{payeeName}</span>
                </div>")}
                <div class='info-item'>
                    <span class='info-label'>Belopp:</span>
                    <span class='info-value'>{amount:F2} kr</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Referens (OCR/meddelande):</span>
                    <span class='info-value'>{invoiceNumber}</span>
                </div>
                <p style='margin: 10px 0 0 0; font-size: 13px; color: #6c757d;'>
                    Ange referensen så att arrangören kan matcha betalningen mot rätt faktura.
                </p>
            </div>";

            var subject = $"Swish-betalning för {competitionName} - Pistol.nu";
            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .header {{ background-color: #0d6efd; color: white; padding: 20px; text-align: center; border-radius: 5px 5px 0 0; }}
        .content {{ background-color: #f8f9fa; padding: 30px; border: 1px solid #dee2e6; }}
        .qr-code {{ text-align: center; margin: 30px 0; padding: 20px; background-color: white; border: 2px solid #0d6efd; border-radius: 10px; }}
        .qr-code img {{ max-width: 200px; width: 200px; height: 200px; display: block; margin: 0 auto; }}
        .info-box {{ background-color: white; padding: 20px; border-left: 4px solid #0d6efd; margin: 20px 0; }}
        .info-item {{ margin: 10px 0; }}
        .info-label {{ font-weight: bold; color: #495057; }}
        .info-value {{ color: #212529; }}
        .instructions {{ background-color: #e7f3ff; border-left: 4px solid #0d6efd; padding: 15px; margin: 20px 0; }}
        .footer {{ margin-top: 20px; padding: 15px; background-color: #e9ecef; border-radius: 0 0 5px 5px; font-size: 12px; color: #6c757d; text-align: center; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h2>💳 Betala din tävlingsavgift med Swish</h2>
        </div>
        <div class='content'>
            <p>Hej {memberName}!</p>

            <p>Tack för din anmälan till <strong>{competitionName}</strong>!</p>

            <p>{bodyIntroMessage}</p>

            <div class='qr-code' style='text-align: center; margin: 30px 0; padding: 20px; background-color: white; border: 2px solid #0d6efd; border-radius: 10px;'>
                <img src='cid:swishQRCode' alt='Swish QR Code' width='200' height='200'
                     style='width: 200px; height: 200px; max-width: 200px; display: block; margin: 0 auto;' />
                <p style='margin-top: 15px; color: #6c757d; font-size: 14px;'>
                    <i>📱 Scanna QR-koden med Swish-appen</i>
                </p>
            </div>

            <div style='text-align: center; margin: 30px 0; padding: 20px; background-color: #e8f5e9; border-radius: 10px;'>
                <p style='margin-bottom: 15px; color: #2e7d32; font-weight: bold; font-size: 16px;'>📱 Läser du detta på din telefon?</p>
                <table width='100%' cellpadding='0' cellspacing='0' style='margin: 0 auto;'>
                    <tr>
                        <td align='center'>
                            <a href='{swishRedirectUrl}' style='display: inline-block; background-color: #00a652; color: #ffffff; padding: 16px 40px; text-decoration: none; border-radius: 8px; font-weight: bold; font-size: 18px; font-family: Arial, sans-serif;'>
                                💳 Öppna Swish och betala
                            </a>
                        </td>
                    </tr>
                </table>
                <p style='margin-top: 15px; font-size: 14px; color: #2e7d32;'>
                    <em>Klicka på knappen så öppnas Swish-appen automatiskt<br/>med alla uppgifter redan ifyllda</em>
                </p>
            </div>

            <div class='info-box'>
                <h4 style='margin-top: 0; color: #0d6efd;'>📋 Betalningsinformation</h4>
                <div class='info-item'>
                    <span class='info-label'>Belopp:</span>
                    <span class='info-value'>{amount:F2} kr</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Klass{(shootingClasses.Contains(",") ? "er" : "")}:</span>
                    <span class='info-value'>{shootingClasses}</span>
                </div>
                <div class='info-item'>
                    <span class='info-label'>Fakturanummer:</span>
                    <span class='info-value'>{invoiceNumber}</span>
                </div>
            </div>

            {bankgiroSection}

            <div class='instructions'>
                <h5 style='margin-top: 0;'><strong>💡 Två sätt att betala</strong></h5>

                <div style='margin: 20px 0; padding: 15px; background-color: #fff; border-left: 4px solid #00a652;'>
                    <p style='margin: 0 0 10px 0;'><strong style='color: #00a652;'>📱 Om du läser detta på din telefon:</strong></p>
                    <p style='margin: 0;'>Klicka på den gröna knappen ovan så öppnas Swish automatiskt med alla uppgifter ifyllda.</p>
                </div>

                <div style='margin: 20px 0; padding: 15px; background-color: #fff; border-left: 4px solid #0d6efd;'>
                    <p style='margin: 0 0 10px 0;'><strong style='color: #0d6efd;'>💻 Om du läser detta på en dator:</strong></p>
                    <ol style='margin: 5px 0; padding-left: 20px;'>
                        <li>Öppna Swish-appen på din mobiltelefon</li>
                        <li>Välj <strong>Scanna QR-kod</strong></li>
                        <li>Scanna QR-koden ovan</li>
                        <li>Bekräfta betalningen</li>
                    </ol>
                </div>

                <p style='margin-top: 15px; padding: 10px; background-color: #fff3cd; border-radius: 5px; color: #856404;'>
                    <strong>✓</strong> Alla betalningsuppgifter är redan ifyllda – du behöver bara bekräfta!
                </p>
            </div>

            <p>När betalningen är genomförd kommer klubbadministratören att bekräfta den och din anmälan är klar.</p>

            <p>Om du har frågor, kontakta din klubbadministratör.</p>

            <p>Med vänliga hälsningar,<br/>Pistol.nu</p>
        </div>
        <div class='footer'>
            <p>Detta är ett automatiskt meddelande från Pistol.nu.</p>
            <p>Spara detta e-postmeddelande tills betalningen är bekräftad.</p>
        </div>
    </div>
</body>
</html>";

            try
            {
                using (var message = new MailMessage())
                {
                    ApplyEnvelope(message, replyTo);
                    message.To.Add(memberEmail);
                    message.Subject = subject;
                    message.Body = AppendReplyFooter(body, replyTo);
                    message.IsBodyHtml = true;

                    // Create inline attachment for QR code
                    using (var qrStream = new System.IO.MemoryStream(qrCodeBytes))
                    {
                        var qrAttachment = new System.Net.Mail.Attachment(qrStream, "swish-qr-code.png", "image/png");
                        qrAttachment.ContentId = "swishQRCode";
                        qrAttachment.ContentDisposition.Inline = true;
                        qrAttachment.ContentDisposition.DispositionType = System.Net.Mime.DispositionTypeNames.Inline;

                        message.Attachments.Add(qrAttachment);

                        using (var smtpClient = new SmtpClient(_smtpHost, _smtpPort))
                        {
                            smtpClient.EnableSsl = _useSsl;
                            smtpClient.UseDefaultCredentials = false;
                            smtpClient.Credentials = new NetworkCredential(_username, _password);

                            await smtpClient.SendMailAsync(message);
                            _logger.LogInformation("Swish QR code email sent successfully to {Email}", memberEmail);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send Swish QR code email to {Email}", memberEmail);
                // Don't throw - we don't want email failures to break the payment flow
            }
        }

        /// <summary>
        /// Send email notification when a user requests Android app test access
        /// </summary>
        public async Task SendAndroidTestAccessRequestAsync(string memberName, string memberEmail)
        {
            if (string.IsNullOrEmpty(_adminEmail))
            {
                _logger.LogWarning("Admin email not configured. Cannot send Android test access request.");
                return;
            }

            var subject = $"Android App Test - Ny förfrågan: {memberName}";
            var body = $@"
<html>
<body style='font-family: Arial, sans-serif;'>
    <h2>Ny förfrågan om Android-app testaccess</h2>
    <p>En medlem har begärt att bli tillagd som testare för Pistol.nu Träningsmatch Android-appen.</p>
    <table style='border-collapse: collapse; margin: 20px 0;'>
        <tr>
            <td style='padding: 8px; font-weight: bold;'>Namn:</td>
            <td style='padding: 8px;'>{memberName}</td>
        </tr>
        <tr>
            <td style='padding: 8px; font-weight: bold;'>E-post:</td>
            <td style='padding: 8px;'><a href='mailto:{memberEmail}'>{memberEmail}</a></td>
        </tr>
    </table>
    <h3>Åtgärd:</h3>
    <p>För att lägga till användaren som testare:</p>
    <ol>
        <li>Gå till <a href='https://play.google.com/console'>Google Play Console</a></li>
        <li>Välj Pistol.nu Träningsmatch-appen</li>
        <li>Gå till Release → Testing → Internal testing (eller Closed testing)</li>
        <li>Lägg till e-postadressen <strong>{memberEmail}</strong> i testarlistan</li>
        <li>Skicka ett bekräftelsemail till användaren med länk till testversionen</li>
    </ol>
    <hr style='margin: 20px 0;'>
    <p style='color: #666; font-size: 12px;'>Detta meddelande skickades automatiskt från Pistol.nu.</p>
</body>
</html>";

            try
            {
                // ⚠️ Svaret går till MEDLEMMEN, inte till sajtens egen adress. Mejlet är en
                // förfrågan om testaccess, och sajtägaren som läser det vill svara den som frågade
                // — inte sig själv.
                var replyTo = MailReplyTo.To(memberEmail, memberName);

                using (var message = new MailMessage())
                {
                    ApplyEnvelope(message, replyTo);
                    message.To.Add(_adminEmail);
                    message.Subject = subject;
                    message.Body = AppendReplyFooter(body, replyTo);
                    message.IsBodyHtml = true;

                    using (var smtpClient = new SmtpClient(_smtpHost, _smtpPort))
                    {
                        smtpClient.EnableSsl = _useSsl;
                        smtpClient.UseDefaultCredentials = false;
                        smtpClient.Credentials = new NetworkCredential(_username, _password);

                        await smtpClient.SendMailAsync(message);
                        _logger.LogInformation("Android test access request email sent for {MemberEmail}", memberEmail);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send Android test access request email for {MemberEmail}", memberEmail);
                throw; // Re-throw so the controller can handle it
            }
        }
        /// <summary>
        /// Send notification email when a member is added to a training group
        /// </summary>
        public async Task SendTrainingGroupMemberAddedAsync(
            string memberEmail,
            string memberName,
            string groupName,
            string trainerNames,
            string startDate,
            string clubName,
            MailReplyTo replyTo)
        {
            var subject = $"Du har lagts till i tr\u00e4ningsgruppen {groupName}";
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var trainingUrl = $"{siteUrl}/skyttetrappan/";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #0d6efd;
            color: white !important;
            padding: 12px 24px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
        }}
    </style>
</head>
<body>
    <h2>Hej {memberName}!</h2>
    <p>Du har blivit tillagd i tr&auml;ningsgruppen <strong>{groupName}</strong> p&aring; Skyttetrappan.</p>

    <div style='background-color: #e7f1ff; border-left: 4px solid #0d6efd; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0;'><strong>Gruppinformation:</strong></p>
        <ul style='margin: 10px 0 0 0;'>
            <li><strong>Grupp:</strong> {groupName}</li>
            <li><strong>Klubb:</strong> {clubName}</li>
            <li><strong>Startdatum:</strong> {startDate}</li>
            {(string.IsNullOrEmpty(trainerNames) ? "" : $"<li><strong>Tr&auml;nare:</strong> {trainerNames}</li>")}
        </ul>
    </div>

    <p>Din tr&auml;nare kan nu f&ouml;lja dina framsteg och godk&auml;nna avklarade steg i tr&auml;ningsprogrammet.</p>

    <p style='text-align: center; margin: 30px 0;'>
        <a href=""{trainingUrl}"" class=""button"">G&aring; till Skyttetrappan</a>
    </p>

    <p>Med v&auml;nliga h&auml;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send welcome email when someone is added to a training group as a trainer.
        /// Sibling of SendTrainingGroupMemberAddedAsync — same look + feel, trainer-flavoured copy.
        /// otherTrainerNames should already exclude the recipient.
        /// </summary>
        public async Task SendTrainingGroupTrainerAddedAsync(
            string memberEmail,
            string memberName,
            string groupName,
            string otherTrainerNames,
            string startDate,
            string clubName,
            MailReplyTo replyTo)
        {
            var subject = $"Du är nu tränare för träningsgruppen {groupName}";
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var trainingUrl = $"{siteUrl}/skyttetrappan/";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #0d6efd;
            color: white !important;
            padding: 12px 24px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
        }}
    </style>
</head>
<body>
    <h2>Hej {memberName}!</h2>
    <p>Du har lagts till som <strong>tr&auml;nare</strong> f&ouml;r tr&auml;ningsgruppen <strong>{groupName}</strong> p&aring; Skyttetrappan.</p>

    <div style='background-color: #e7f1ff; border-left: 4px solid #0d6efd; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0;'><strong>Gruppinformation:</strong></p>
        <ul style='margin: 10px 0 0 0;'>
            <li><strong>Grupp:</strong> {groupName}</li>
            <li><strong>Klubb:</strong> {clubName}</li>
            <li><strong>Startdatum:</strong> {startDate}</li>
            {(string.IsNullOrEmpty(otherTrainerNames) ? "" : $"<li><strong>&Ouml;vriga tr&auml;nare:</strong> {otherTrainerNames}</li>")}
        </ul>
    </div>

    <p>Som tr&auml;nare kan du nu f&ouml;lja medlemmarnas framsteg, godk&auml;nna avklarade steg och skicka gruppmeddelanden fr&aring;n gruppens sida.</p>

    <p style='text-align: center; margin: 30px 0;'>
        <a href=""{trainingUrl}"" class=""button"">&Ouml;ppna Skyttetrappan</a>
    </p>

    <p>Med v&auml;nliga h&auml;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send notification email when a training step is approved
        /// </summary>
        public async Task SendTrainingStepApprovedAsync(
            string memberEmail,
            string memberName,
            string levelName,
            string levelBadge,
            int stepNumber,
            string stepDescription,
            string approverName,
            MailReplyTo replyTo)
        {
            var subject = $"Steg godk\u00e4nt: {levelName} - Steg {stepNumber}";
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var trainingUrl = $"{siteUrl}/skyttetrappan/";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
        .button {{
            display: inline-block;
            background-color: #198754;
            color: white !important;
            padding: 12px 24px;
            text-decoration: none;
            border-radius: 5px;
            font-weight: bold;
        }}
    </style>
</head>
<body>
    <h2>Grattis {memberName}! {levelBadge}</h2>
    <p>Ett steg i Skyttetrappan har godk&auml;nts f&ouml;r dig.</p>

    <div style='background-color: #d1e7dd; border-left: 4px solid #198754; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0;'><strong>Godk&auml;nt steg:</strong></p>
        <p style='margin: 10px 0 0 0; font-size: 16px;'>
            {levelBadge} <strong>{levelName}</strong> &ndash; Steg {stepNumber}
        </p>
        <p style='margin: 5px 0 0 0; color: #555;'>{stepDescription}</p>
        <p style='margin: 10px 0 0 0; font-size: 13px; color: #666;'>Godk&auml;nd av: {approverName}</p>
    </div>

    <p style='text-align: center; margin: 30px 0;'>
        <a href=""{trainingUrl}"" class=""button"">Se dina framsteg</a>
    </p>

    <p>Forts&auml;tt tr&auml;na s&aring; ser vi dig p&aring; n&auml;sta niv&aring;!</p>
    <p>Med v&auml;nliga h&auml;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send a group message from a trainer to a training group member
        /// </summary>
        /// <summary>
        /// Instruktörens meddelande till kursens deltagare (och ev. målsman). Svaret går till
        /// instruktören via Reply-To — mejlet säger därför INTE "svara inte" (det gjorde det förut,
        /// i strid med sin egen svarsadress). Returnerar om mejlet faktiskt gick iväg, så att
        /// anroparen inte räknar ett misslyckat utskick som skickat.
        /// </summary>
        public async Task<bool> SendTrainingGroupMessageAsync(
            string recipientEmail,
            string recipientName,
            string senderName,
            string groupName,
            string messageSubject,
            string messageBody,
            MailReplyTo replyTo,
            string? asGuardianOf = null,
            string? courseUrl = null)
        {
            var subject = $"[{groupName}] {messageSubject}";
            var enc = (Func<string?, string>)(s => System.Net.WebUtility.HtmlEncode(s ?? ""));
            var escapedBody = enc(messageBody).Replace("\n", "<br/>");
            var guardianLine = string.IsNullOrWhiteSpace(asGuardianOf) ? ""
                : $"<p style='color: #666; font-size: 13px;'>Du f&aring;r meddelandet som m&aring;lsman till {enc(asGuardianOf)}.</p>";

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Meddelande fr&aring;n {enc(senderName)}</h2>
    <p style='color: #666; font-size: 13px;'>Kurs: {enc(groupName)}</p>
    {guardianLine}
    <div style='background-color: #f8f9fa; border-left: 4px solid #6c757d; padding: 15px; margin: 20px 0;'>
        {escapedBody}
    </div>
    {(string.IsNullOrWhiteSpace(courseUrl) ? "" : $"<p><a href='{enc(courseUrl)}' style='display:inline-block;background:#0d6efd;color:#fff;padding:10px 16px;border-radius:6px;text-decoration:none;'>Se kursen och alla tillf&auml;llen</a></p><p style='color:#666;font-size:12px;'>Logga in p&aring; pistol.nu f&ouml;r att se kursen.</p>")}

    <p style='color: #999; font-size: 12px;'>
        Meddelandet skickades via Pistol.nu fr&aring;n kursen {enc(groupName)}.
    </p>
</body>
</html>";

            return await SendEmailAsync(recipientEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Sends a welcome email when a member is assigned an admin role (club admin or regional admin)
        /// </summary>
        public async Task SendAdminRoleWelcomeEmailAsync(
            string memberEmail,
            string memberName,
            string roleType,
            string roleName,
            string tutorialId,
            DateTime? provisionalUntil = null)
        {
            var roleLabel = roleType == "regional" ? "kretsadministratör" : "klubbadministratör";
            // Tillfällig första klubbadmin: säg det i klartext, med datum och hur man behåller rollen.
            var provisionalSection = provisionalUntil.HasValue
                ? $@"
    <div style='background-color: #fff3cd; border-left: 4px solid #ffc107; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0 0 8px 0;'><strong>Rollen &auml;r tillf&auml;llig till att b&ouml;rja med</strong></p>
        <p style='margin: 0;'>Du &auml;r admin till och med <strong>{provisionalUntil.Value.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("sv-SE"))}</strong>. Vill du forts&auml;tta: logga in, &ouml;ppna klubbens sida, fliken <em>Admin</em>, och tryck <strong>Jag forts&auml;tter som admin</strong>. G&ouml;r du inget tas rollen bort efter det datumet.</p>
    </div>"
                : "";
            var subject = $"Du har blivit {roleLabel} för {roleName}";
            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";

            var tutorialSection = "";
            if (!string.IsNullOrEmpty(tutorialId))
            {
                var guideLabel = roleType == "regional"
                    ? "Se guide f&ouml;r kretsadministrat&ouml;rer"
                    : "Se guide f&ouml;r klubbadministrat&ouml;rer";
                // Match the existing email pattern (see Marketing/hallandsserien-invitation-email.html):
                // link to the /tutorials hub page — its filter buttons (Medlem / Klubbadmin / Admin)
                // get the recipient to the right guide. The ?tutorial= deep-link parameter
                // exists in tutorialHelper.js but has been unreliable from email clients,
                // so we keep it simple here.
                var tutorialUrl = $"{siteUrl}/tutorials";

                tutorialSection = $@"
    <div style='background-color: #e7f1ff; border-left: 4px solid #0d6efd; padding: 15px; margin: 20px 0;'>
        <p style='margin: 0 0 10px 0;'><strong>Kom ig&aring;ng snabbt!</strong></p>
        <p style='margin: 0;'>Vi har en instruktionsvideo som visar alla funktioner du har tillg&aring;ng till som {roleLabel}.</p>
        <p style='text-align: center; margin: 15px 0 0 0;'>
            <a href=""{tutorialUrl}"" style=""display: inline-block; background-color: #0d6efd; color: white !important; padding: 10px 20px; text-decoration: none; border-radius: 5px; font-weight: bold;"">{guideLabel}</a>
        </p>
    </div>";
            }

            var body = $@"
<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
    </style>
</head>
<body>
    <h2>Hej {memberName}!</h2>
    <p>Du har tilldelats rollen som <strong>{roleLabel}</strong> f&ouml;r <strong>{roleName}</strong> p&aring; Pistol.nu.</p>

    <p>Det inneb&auml;r att du nu har tillg&aring;ng till administrationsfunktioner f&ouml;r {roleName}.</p>
    {provisionalSection}
    {tutorialSection}
    <p>Ta g&auml;rna en stund och titta igenom sidan <strong>Om Pistol.nu</strong> &ndash; den ger dig en bra &ouml;verblick &ouml;ver vad Pistol.nu &auml;r och vad ni kan anv&auml;nda det till.</p>
    <p style=""text-align: center; margin: 15px 0 20px 0;"">
        <a href=""{siteUrl}/om-pistol-nu/"" style=""display: inline-block; background-color: #198754; color: white !important; padding: 10px 20px; text-decoration: none; border-radius: 5px; font-weight: bold;"">L&auml;s om Pistol.nu</a>
    </p>
    <p>Om du har fr&aring;gor om din nya roll, kontakta oss via <a href=""mailto:admin@pistol.nu"">admin@pistol.nu</a>.</p>

    <p>Med v&auml;nliga h&auml;lsningar,<br/>Pistol.nu</p>
</body>
</html>";

            await SendEmailAsync(memberEmail, subject, body, MailReplyTo.SiteAdmin);
        }

        /// <summary>
        /// Send a payment CONFIRMATION ("Betalningsbekräftelse") to the shooter after a
        /// cashier marks an invoice as paid. This is NOT the receipt — it's a lightweight
        /// confirmation that the payment was registered, and it points the shooter to
        /// Min sida → Tävlingar where they can print the actual legal "Kvitto" (the document
        /// an employer needs for friskvårdsbidrag).
        ///
        /// `actualAmount` is shown as a separate line only when it differs from `billedAmount`,
        /// so a normal exact-match payment renders one amount line.
        /// </summary>
        /// <remarks>
        /// Returns whether the confirmation actually went out. The caller writes a ReceiptSent
        /// audit row off this, so it must never be assumed true.
        /// </remarks>
        public async Task<bool> SendPaymentConfirmationAsync(
            string memberEmail,
            string memberName,
            string competitionName,
            string organizerName,
            DateTime paidAt,
            string shootingClasses,
            decimal billedAmount,
            decimal actualAmount,
            string paymentMethod,
            string reference,
            MailReplyTo replyTo)
        {
            if (string.IsNullOrEmpty(_smtpHost))
            {
                _logger.LogWarning("SMTP host not configured. Confirmation not sent to {Email}", memberEmail);
                return false;
            }

            var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
            string FormatKr(decimal v) => Math.Round(v).ToString("N0", sv) + " kr";
            var paidLabel = paidAt.ToString("yyyy-MM-dd HH:mm", sv);
            var subject = $"Betalningsbekräftelse – {competitionName}";

            var siteUrl = _configuration["SiteUrl"] ?? "https://pistol.nu";
            var receiptPageUrl = $"{siteUrl.TrimEnd('/')}/user-profile-page#tavlingar";

            // Variance line only when actual differs from billed; keeps the common case clean.
            var amountRows = Math.Abs(actualAmount - billedAmount) < 0.005m
                ? $@"<tr><td><strong>Belopp:</strong></td><td>{FormatKr(billedAmount)}</td></tr>"
                : $@"<tr><td><strong>Fakturerat belopp:</strong></td><td>{FormatKr(billedAmount)}</td></tr>
                     <tr><td><strong>Faktiskt betalt:</strong></td><td>{FormatKr(actualAmount)}</td></tr>";

            var body = $@"<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.5; color: #333; }}
        .container {{ max-width: 560px; margin: 0 auto; padding: 16px; }}
        .header {{ background:#198754; color:#fff; padding:18px; border-radius:5px 5px 0 0; }}
        .header h2 {{ margin:0; font-size:20px; }}
        .content {{ background:#f8f9fa; border:1px solid #dee2e6; padding:24px; border-radius:0 0 5px 5px; }}
        table.kv {{ width:100%; border-collapse:collapse; margin:14px 0; }}
        table.kv td {{ padding:6px 8px; border-bottom:1px solid #e9ecef; vertical-align:top; }}
        table.kv td:first-child {{ width:42%; color:#495057; }}
        .kvitto-box {{ background:#fff; border:1px solid #dee2e6; border-radius:6px; padding:16px; margin-top:16px; }}
        .btn {{ display:inline-block; background:#198754; color:#fff !important; text-decoration:none; padding:10px 18px; border-radius:6px; margin-top:6px; }}
        .footer {{ margin-top:18px; font-size:12px; color:#6c757d; text-align:center; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'><h2>✓ Betalningsbekräftelse</h2></div>
        <div class='content'>
            <p>Hej {System.Net.WebUtility.HtmlEncode(memberName)}!</p>
            <p>Vi bekräftar att din betalning till <strong>{System.Net.WebUtility.HtmlEncode(competitionName)}</strong>
               har registrerats.</p>
            <table class='kv'>
                <tr><td><strong>Skytt:</strong></td><td>{System.Net.WebUtility.HtmlEncode(memberName)}</td></tr>
                <tr><td><strong>Tävling:</strong></td><td>{System.Net.WebUtility.HtmlEncode(competitionName)}</td></tr>
                {(string.IsNullOrEmpty(organizerName) ? "" : $"<tr><td><strong>Arrangör:</strong></td><td>{System.Net.WebUtility.HtmlEncode(organizerName)}</td></tr>")}
                {(string.IsNullOrEmpty(shootingClasses) ? "" : $"<tr><td><strong>Klasser:</strong></td><td>{System.Net.WebUtility.HtmlEncode(shootingClasses)}</td></tr>")}
                <tr><td><strong>Betaldatum:</strong></td><td>{paidLabel}</td></tr>
                <tr><td><strong>Betalningsmetod:</strong></td><td>{System.Net.WebUtility.HtmlEncode(paymentMethod ?? "")}</td></tr>
                {amountRows}
                {(string.IsNullOrEmpty(reference) ? "" : $"<tr><td><strong>Referens:</strong></td><td>{System.Net.WebUtility.HtmlEncode(reference)}</td></tr>")}
            </table>
            <div class='kvitto-box'>
                <p style='margin-top:0'><strong>Behöver du ett kvitto?</strong></p>
                <p>Du kan skriva ut ett kvitto – t.ex. för friskvårdsbidrag – på <strong>Min sida</strong>
                   under fliken <strong>Tävlingar</strong>. Klicka på kvittoknappen på raden för den här tävlingen.</p>
                <a class='btn' href='{receiptPageUrl}'>Till Mina tävlingar</a>
            </div>
        </div>
        <div class='footer'>Pistol.nu — automatisk betalningsbekräftelse. Svara ej på detta mejl.</div>
    </div>
</body>
</html>";

            return await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Send a membership-fee (medlemsavgift) payment request to a member with a link to
        /// the public token-addressed pay page (/medlemsavgift/{token}). Mirrors
        /// <see cref="SendPaymentConfirmationAsync"/>: the shooter opens the link, sees the
        /// Swish QR + amount, and — if they've already paid — the "Betald" state.
        /// </summary>
        public async Task<bool> SendMembershipFeeRequestAsync(
            string memberEmail,
            string memberName,
            string clubName,
            int year,
            decimal amount,
            string payUrl,
            MailReplyTo replyTo,
            string? bgNumber = null,
            string? reference = null,
            bool hasSwish = true,
            string? typeLabel = null,
            bool needsTypeChoice = false,
            bool canChooseType = false,
            IReadOnlyList<(string Description, decimal Amount)>? lines = null)
        {
            // ⚠️ Returnerar om mejlet FAKTISKT skickades — ytan markerar avgiften som skickad bara då.
            var (subject, body) = BuildMembershipFeeRequestBody(memberName, clubName, year, amount, payUrl, bgNumber, reference, hasSwish,
                typeLabel, needsTypeChoice, canChooseType, lines);
            return await SendEmailAsync(memberEmail, subject, body, replyTo);
        }

        /// <summary>Exakt det mejl <see cref="SendMembershipFeeRequestAsync"/> skickar, utan att skicka.</summary>
        public RegionFeeMailPreview PreviewMembershipFeeRequest(
            string memberEmail, string memberName, string clubName, int year, decimal amount, string payUrl, MailReplyTo replyTo,
            string? bgNumber = null, string? reference = null, bool hasSwish = true,
            string? typeLabel = null, bool needsTypeChoice = false, bool canChooseType = false,
            IReadOnlyList<(string Description, decimal Amount)>? lines = null)
        {
            var (subject, body) = BuildMembershipFeeRequestBody(memberName, clubName, year, amount, payUrl, bgNumber, reference, hasSwish,
                typeLabel, needsTypeChoice, canChooseType, lines);
            var reply = ResolveReplyAddress(replyTo);
            return new RegionFeeMailPreview
            {
                To = memberEmail,
                FromName = string.IsNullOrWhiteSpace(replyTo?.FromDisplayName) ? _fromName : replyTo!.FromDisplayName!,
                FromAddress = _fromAddress,
                ReplyTo = reply is null ? null : $"{reply.Value.Name} <{reply.Value.Email}>",
                Subject = subject,
                Html = AppendReplyFooter(body, replyTo)
            };
        }

        /// <summary>
        /// ⚠️ Fotnoten "Svara ej på detta mejl" är borttagen: svaret går till klubben (Reply-To), och
        /// svarsfoten säger det. De två raderna sa emot varandra.
        /// </summary>
        private static (string Subject, string Body) BuildMembershipFeeRequestBody(
            string memberName, string clubName, int year, decimal amount, string payUrl, string? bgNumber, string? reference, bool hasSwish,
            string? typeLabel, bool needsTypeChoice, bool canChooseType,
            IReadOnlyList<(string Description, decimal Amount)>? lines = null)
        {
            var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
            var amountLabel = Math.Round(amount).ToString("N0", sv) + " kr";
            var enc = new Func<string, string>(System.Net.WebUtility.HtmlEncode);
            const string btn = "display:inline-block;background:#0d6efd;color:#fff;text-decoration:none;padding:11px 20px;border-radius:6px;font-size:15px";

            // ⚠️⚠️ MEDLEMSTYPEN (Stefan 2026-09-23). Saknas den ska medlemmen VÄLJA på betalsidan — mejlet visar
            //    då inget belopp och inga betalsätt (ett 0 kr-belopp läses som "gratis"). Finns den står den
            //    intill beloppet, med en väg att rätta den när klubben låter medlemmen välja.
            string amountBlock, payBlock;
            if (needsTypeChoice)
            {
                amountBlock = "";
                payBlock = canChooseType
                    ? "<p>Klubben har ingen medlemstyp registrerad för dig. Öppna betalsidan och välj din medlemstyp — då ser du avgiften och kan betala med en gång.</p>"
                      + $"<p><a href='{payUrl}' style='{btn}'>Välj medlemstyp och betala</a></p>"
                    : "<p>Klubben har ingen medlemstyp registrerad för dig. Svara på det här mejlet, så får du din avgift.</p>";
            }
            else
            {
                // Avgiftens rader (grundavgift, tillägg, avdrag) när det finns fler än en — en ensam rad säger inget mer än beloppet.
                var linesBlock = "";
                // En ensam familjerad visas också: den nämner vilka som ingår i familjeavgiften.
                if (lines is not null && HpskSite.Models.FeeLineText.WorthShowing(lines))
                    linesBlock = "<p style='margin:-8px 0 4px;font-size:14px'>Avgiften avser:</p>"
                        + "<table style='border-collapse:collapse;font-size:14px;margin:0 0 12px'>"
                        + string.Concat(lines.Select(l =>
                            $"<tr><td style='padding:2px 16px 2px 0'>{enc(l.Description)}</td>"
                            + $"<td style='padding:2px 0;text-align:right;white-space:nowrap'>{Math.Round(l.Amount).ToString("N0", sv)} kr</td></tr>"))
                        + "</table>";
                amountBlock = $"<div class='amount'>{amountLabel}</div>" + linesBlock
                    + (string.IsNullOrWhiteSpace(typeLabel) ? "" :
                       $"<p style='margin-top:-8px'>Avgiften gäller medlemstypen <strong>{enc(typeLabel)}</strong>."
                       + (canChooseType ? $" Har din medlemstyp ändrats kan du <a href='{payUrl}'>byta medlemstyp på betalsidan</a>." : "")
                       + "</p>");
                payBlock = PaymentOptionsMailBlock(payUrl, hasSwish, bgNumber, clubName, amountLabel, reference);
            }
            var subject = $"Medlemsavgift {year} – {clubName}";

            var body = $@"<html>
<head>
    <style>
        body {{ font-family: Arial, sans-serif; line-height: 1.5; color: #333; }}
        .container {{ max-width: 560px; margin: 0 auto; padding: 16px; }}
        .header {{ background:#0d6efd; color:#fff; padding:18px; border-radius:5px 5px 0 0; }}
        .header h2 {{ margin:0; font-size:20px; }}
        .content {{ background:#f8f9fa; border:1px solid #dee2e6; padding:24px; border-radius:0 0 5px 5px; }}
        .amount {{ font-size:26px; font-weight:700; color:#0d6efd; margin:8px 0 16px; }}
        .btn {{ display:inline-block; background:#0d6efd; color:#fff !important; text-decoration:none; padding:12px 22px; border-radius:6px; font-size:16px; margin-top:6px; }}
        .footer {{ margin-top:18px; font-size:12px; color:#6c757d; text-align:center; }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'><h2>Medlemsavgift {year}</h2></div>
        <div class='content'>
            <p>Hej {System.Net.WebUtility.HtmlEncode(memberName)}!</p>
            <p>Det är dags att betala medlemsavgiften till
               <strong>{System.Net.WebUtility.HtmlEncode(clubName)}</strong> för {year}.</p>
            {amountBlock}
            {payBlock}
            <p style='font-size:13px;color:#6c757d;'>När du har betalat kan du trycka <em>Jag har betalat</em> på betalsidan. Har du redan betalat ser du det där.</p>
        </div>
    </div>
</body>
</html>";

            return (subject, body);
        }

        /// <summary>
        /// Kretsavgiftens betalkrav till en klubb. <b>Raderna står i mejlet</b> — en klubbkassör som
        /// får "460 kr" utan att se att det är 23 medlemmar à 20 kr kan inte avgöra om beloppet är
        /// rätt, och det är just medlemsantalet klubben kan ha synpunkter på.
        ///
        /// <para>⚠️ Returnerar om mejlet FAKTISKT skickades. Medlemsavgiftens metod ovan kastar bort
        /// svaret, och det är den lögnen ("skickad" om ett mejl som aldrig gick) ytorna här inte får
        /// ärva.</para>
        /// </summary>
        public async Task<bool> SendRegionFeeRequestAsync(
            string clubEmail,
            string clubName,
            string regionName,
            int year,
            IReadOnlyList<(string Description, decimal Amount)> lines,
            decimal total,
            string payUrl,
            MailReplyTo replyTo,
            string? bgNumber = null,
            string? reference = null,
            bool hasSwish = true)
        {
            var (subject, body) = BuildRegionFeeRequestBody(clubName, regionName, year, lines, total, payUrl, bgNumber, reference, hasSwish);
            return await SendEmailAsync(clubEmail, subject, body, replyTo);
        }

        /// <summary>
        /// Exakt det mejl <see cref="SendRegionFeeRequestAsync"/> skickar — kuvert, ämne och kropp med
        /// svarsfoten — utan att skicka något.
        ///
        /// <para><b>⚠️ Samma byggväg som utskicket, aldrig en kopia.</b> En förhandsvisning som byggs
        /// på egen hand visar det man TROR skickas; den här visar det som skickas. Den finns för att
        /// kretsen ska kunna se mejlet innan det går till femton klubbar — och för att dev, som saknar
        /// SMTP, ska kunna visa det över huvud taget.</para>
        /// </summary>
        public RegionFeeMailPreview PreviewRegionFeeRequest(
            string clubEmail,
            string clubName,
            string regionName,
            int year,
            IReadOnlyList<(string Description, decimal Amount)> lines,
            decimal total,
            string payUrl,
            MailReplyTo replyTo,
            string? bgNumber = null,
            string? reference = null,
            bool hasSwish = true)
        {
            var (subject, body) = BuildRegionFeeRequestBody(clubName, regionName, year, lines, total, payUrl, bgNumber, reference, hasSwish);
            var reply = ResolveReplyAddress(replyTo);

            return new RegionFeeMailPreview
            {
                To = clubEmail,
                FromName = string.IsNullOrWhiteSpace(replyTo?.FromDisplayName) ? _fromName : replyTo!.FromDisplayName!,
                FromAddress = _fromAddress,
                ReplyTo = reply is null ? null : $"{reply.Value.Name} <{reply.Value.Email}>",
                Subject = subject,
                // ⚠️ Svarsfoten fogas in precis som i SendEmailAsync — utan den visar
                //    förhandsvisningen ett annat mejl än det som skickas.
                Html = AppendReplyFooter(body, replyTo)
            };
        }

        /// <summary>
        /// Betalsätten i avgiftsmejlen: <b>en rubricerad sektion och en egen knapp per sätt.</b>
        ///
        /// <para>⚠️ Skäl (Stefan 2026-09-23): en knapp följd av "du kan också betala till bankgiro" läses
        /// som "knappen = Swish, annars bankgiro för hand" — den som vill betala med bankgiro klickar
        /// aldrig och ser inte bankgiro-QR:en. Båda sätten står därför som jämbördiga sektioner, och
        /// bankgiroknappen landar på betalsidans bankgirosektion (<c>#bankgiro</c>).</para>
        ///
        /// <para>Referensen är samma som på betalsidan (MembershipFeeCharge.PaymentReference), annars går
        /// en inbetalning inte att para ihop med avgiften. Inline-stilar: många e-postklienter
        /// ignorerar &lt;style&gt;.</para>
        /// </summary>
        private static string PaymentOptionsMailBlock(
            string payUrl, bool hasSwish, string? bgNumber, string payeeName, string amountLabel, string? reference)
        {
            var enc = new Func<string, string>(System.Net.WebUtility.HtmlEncode);
            var hasBg = !string.IsNullOrWhiteSpace(bgNumber);
            const string btn = "display:inline-block;background:#0d6efd;color:#fff;text-decoration:none;padding:11px 20px;border-radius:6px;font-size:15px";
            const string box = "background:#fff;border:1px solid #dee2e6;border-radius:6px;padding:14px 16px;margin:0 0 12px";
            const string h = "margin:0 0 6px;font-size:16px";

            if (!hasSwish && !hasBg)
                return $"<p>Öppna betalsidan för att se hur du betalar.</p><p><a href='{payUrl}' style='{btn}'>Öppna betalsidan</a></p>";

            var both = hasSwish && hasBg;
            var sb = new System.Text.StringBuilder();
            if (both) sb.Append("<p style='margin:18px 0 10px'><strong>Du kan betala på två sätt — välj det som passar dig:</strong></p>");

            if (hasSwish)
            {
                sb.Append($"<div style='{box}'><h3 style='{h}'>{(both ? "1. " : "")}Betala med Swish</h3>")
                  .Append("<p style='margin:0 0 10px'>Öppna betalsidan och skanna QR-koden med Swish-appen, eller öppna Swish direkt från telefonen.</p>")
                  .Append($"<a href='{payUrl}#swish' style='{btn}'>Betala med Swish</a></div>");
            }
            if (hasBg)
            {
                const string td = "padding:2px 14px 2px 0;color:#6c757d";
                sb.Append($"<div style='{box}'><h3 style='{h}'>{(both ? "2. " : "")}Betala med bankgiro</h3>")
                  .Append("<table style='border-collapse:collapse;margin:0 0 8px'>")
                  .Append($"<tr><td style='{td}'>Bankgiro</td><td><strong>{enc(bgNumber!)}</strong></td></tr>")
                  .Append($"<tr><td style='{td}'>Mottagare</td><td>{enc(payeeName)}</td></tr>")
                  .Append($"<tr><td style='{td}'>Belopp</td><td>{amountLabel}</td></tr>");
                if (!string.IsNullOrWhiteSpace(reference))
                    sb.Append($"<tr><td style='{td}'>Referens</td><td><strong>{enc(reference)}</strong></td></tr>");
                sb.Append("</table>")
                  .Append("<p style='margin:0 0 10px'>Ange referensen när du betalar. På betalsidan finns också en QR-kod du kan skanna i din bankapp.</p>")
                  .Append($"<a href='{payUrl}#bankgiro' style='{btn}'>Betala med bankgiro</a></div>");
            }
            return sb.ToString();
        }

        private static (string Subject, string Body) BuildRegionFeeRequestBody(
            string clubName,
            string regionName,
            int year,
            IReadOnlyList<(string Description, decimal Amount)> lines,
            decimal total,
            string payUrl,
            string? bgNumber,
            string? reference,
            bool hasSwish)
        {
            var sv = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
            string Kr(decimal d) => d.ToString("N0", sv) + " kr";
            var enc = new Func<string, string>(System.Net.WebUtility.HtmlEncode);
            var payBlock = PaymentOptionsMailBlock(payUrl, hasSwish, bgNumber, regionName, Kr(total), reference);

            var subject = $"Kretsavgift {year} – {regionName}";
            var rows = string.Join("", lines.Select(l =>
                $"<tr><td style='padding:4px 12px 4px 0'>{enc(l.Description)}</td>"
              + $"<td style='padding:4px 0;text-align:right;white-space:nowrap'>{Kr(l.Amount)}</td></tr>"));

            var body = $@"<html>
<body style='font-family:Arial,sans-serif;line-height:1.5;color:#333'>
    <div style='max-width:560px;margin:0 auto;padding:16px'>
        <div style='background:#0d6efd;color:#fff;padding:18px;border-radius:5px 5px 0 0'>
            <h2 style='margin:0;font-size:20px'>Kretsavgift {year}</h2>
        </div>
        <div style='background:#f8f9fa;border:1px solid #dee2e6;padding:24px;border-radius:0 0 5px 5px'>
            <p>Hej {enc(clubName)}!</p>
            <p>Här är kretsavgiften till <strong>{enc(regionName)}</strong> för {year}.</p>
            <table style='border-collapse:collapse;margin:8px 0 4px'>{rows}
                <tr><td style='padding:8px 12px 0 0;border-top:1px solid #ccc'><strong>Att betala</strong></td>
                    <td style='padding:8px 0 0;border-top:1px solid #ccc;text-align:right'><strong>{Kr(total)}</strong></td></tr>
            </table>
            {payBlock}
            <p style='font-size:13px;color:#6c757d'>Har klubben ett annat antal medlemmar än det som står ovan kan ni
               svara på det här mejlet — svaret går till kretsen.</p>
        </div>
    </div>
</body>
</html>";

            return (subject, body);
        }
    }

    /// <summary>Ett mejl som det skulle se ut, med sitt kuvert. Se <c>PreviewRegionFeeRequest</c>.</summary>
    public class RegionFeeMailPreview
    {
        public string To { get; set; } = "";
        public string FromName { get; set; } = "";
        public string FromAddress { get; set; } = "";
        public string? ReplyTo { get; set; }
        public string Subject { get; set; } = "";
        public string Html { get; set; } = "";
    }
}
