using HpskSite.Services;
using HpskSite.Services.Competitions;
using HpskSite.Services.Hosting;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Kontrollantens kö "Skjutkort att kontrollera" (steg 4, skiva 3; wireframens tavla 6). Routad MVC-controller utan Umbraco-nod, som
    /// <c>/marken/verifiera</c>. Två sätt in: länken/QR:en på telefonen (<c>?t=</c>, utan konto) eller inloggad som kontrollant (<c>?c=</c>).
    /// <b>Bara värdtävlingens valda kontrollant får något här</b> (<see cref="NationalCardLinkService.Authorize"/>), och Godkänn/Avvisa går genom
    /// <see cref="NationalCardRows.Decide"/> med kontrollantens id — så en skytt kan aldrig kontrollera sitt eget kort. Alla ändpunkter prövar på servern.
    /// </summary>
    [Route("hemortens/kontroll")]
    public class NationalCardCheckController : Controller
    {
        private readonly IScopeProvider _scopes;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _members;
        private readonly NationalCardLinkService _links;
        private readonly AdminAuthorizationService _auth;

        private readonly ClubService _clubs;

        public NationalCardCheckController(IScopeProvider scopes, IMemberManager memberManager, IMemberService members, NationalCardLinkService links, AdminAuthorizationService auth, ClubService clubs)
        {
            _scopes = scopes; _memberManager = memberManager; _members = members; _links = links; _auth = auth; _clubs = clubs;
        }

        private async Task<int> CurrentMemberIdAsync()
        {
            var m = await _memberManager.GetCurrentMemberAsync();
            return m != null && int.TryParse(m.Id, out var id) ? id : 0;
        }

        /// <summary>Vem arbetar, och för vilken värdtävling? Länken bär båda; annars den inloggade mot <paramref name="c"/>. Null = får inte.</summary>
        private async Task<(int Host, int Member)?> ResolveAsync(string? t, int c)
        {
            int host, member;
            if (!string.IsNullOrWhiteSpace(t))
            {
                var parsed = _links.Parse(t);
                if (parsed == null) return null;
                (host, member) = parsed.Value;
            }
            else
            {
                host = c; member = await CurrentMemberIdAsync();
                if (host <= 0 || member <= 0) return null;
            }
            using var scope = _scopes.CreateScope(autoComplete: true);
            return NationalCardLinkService.Authorize(NationalCardCheckerRows.Get(scope.Database, host), member) ? (host, member) : null;
        }

        private string NameOf(int memberId) => _members.GetById(memberId)?.Name ?? $"Medlem #{memberId}";

        [HttpGet("")]
        [HpskSite.Services.Security.PublicEndpoint("Skalet (en sida utan data); listan, kortet och beslutet prövar kontrollanten")]
        public IActionResult Index(string? t, int c = 0) => View("~/Views/NationalCardCheck.cshtml", (t ?? "", c));

        /// <summary>Kön: ett kort per skytt och klass, med total, X och läge.</summary>
        [HttpGet("lista")]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: signerad länk eller inloggad == vald kontrollant")]
        public async Task<IActionResult> List(string? t, int c = 0)
        {
            var who = await ResolveAsync(t, c);
            if (who == null) return StatusCode(403, new { success = false, message = "Länken gäller inte längre, eller så är du inte kontrollant för den här tävlingen." });
            using var scope = _scopes.CreateScope(autoComplete: true);
            var year = RulesYearOf(scope.Database, who.Value.Host);
            var cards = NationalCardRows.Cards(scope.Database, who.Value.Host).Select(x => Row(x, year)).ToList();
            return Json(new { success = true, cards });
        }

        /// <summary>Ett kort med serierna, för kontrollen.</summary>
        [HttpGet("kort")]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: signerad länk eller inloggad == vald kontrollant")]
        public async Task<IActionResult> Card(string? t, int c, int memberId, string cardClass)
        {
            var who = await ResolveAsync(t, c);
            if (who == null) return StatusCode(403, new { success = false, message = "Länken gäller inte längre, eller så är du inte kontrollant för den här tävlingen." });
            using var scope = _scopes.CreateScope(autoComplete: true);
            var card = NationalCardRows.Cards(scope.Database, who.Value.Host)
                .FirstOrDefault(x => x.MemberId == memberId && NationalCardRows.Norm(x.CardClass) == NationalCardRows.Norm(cardClass ?? ""));
            if (card == null) return NotFound(new { success = false, message = "Skjutkortet finns inte." });
            return Json(new
            {
                success = true,
                card = Row(card, RulesYearOf(scope.Database, who.Value.Host)),
                hash = card.ResultHash,
                series = card.Series.Select(s => new { number = s.Series, shots = NationalCardRows.Text(s.Shots), sum = NationalCardRows.SumOf(s.Shots) })
            });
        }

        /// <summary>Godkänn eller avvisa (avvisa kräver orsak). Beslutet gäller kortets resultat just nu.</summary>
        [HttpPost("beslut")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: signerad länk eller inloggad == vald kontrollant")]
        public async Task<IActionResult> Decide(string? t, int c, int memberId, string cardClass, bool approve, string? reason, string? hash = null)
        {
            var who = await ResolveAsync(t, c);
            if (who == null) return StatusCode(403, new { success = false, message = "Länken gäller inte längre, eller så är du inte kontrollant för den här tävlingen." });
            using var scope = _scopes.CreateScope();
            var r = NationalCardRows.Decide(scope.Database, who.Value.Host, memberId, cardClass ?? "", approve, who.Value.Member, NameOf(who.Value.Member), reason, hash);
            if (r.Ok) scope.Complete();
            return Json(new { success = r.Ok, message = r.Error });
        }

        /// <summary>Länken och QR:en till kontrollantens kö, för den som får redigera tävlingen (skjutledaren lämnar den vidare). Svarar ingen kontrollant vald → fel.</summary>
        [HttpGet("lank")]
        [HpskSite.Services.Security.InCodeAuth("CanEditCompetitionAsync (Saved)")]
        public async Task<IActionResult> Link(int competitionId)
        {
            if (competitionId <= 0 || !await _auth.CanEditCompetitionAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved))
                return StatusCode(403, new { success = false, message = "Åtkomst nekad." });
            int checker;
            using (var scope = _scopes.CreateScope(autoComplete: true))
            {
                if (!NationalCardCheckerRows.IsNationalHost(scope.Database, competitionId)) return Json(new { success = false, message = "Kontrollant finns bara på klubbens Hemortens-tävling." });
                checker = NationalCardCheckerRows.Get(scope.Database, competitionId);
            }
            if (checker <= 0) return Json(new { success = false, message = "Välj en kontrollant först." });
            var url = _links.Url(competitionId, checker, Request.PublicBase());
            var gen = new QRCoder.QRCodeGenerator();
            using var data = gen.CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.M);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
            return Json(new { success = true, url, qr = "data:image/png;base64," + Convert.ToBase64String(png), name = NameOf(checker), days = (int)NationalCardLinkService.Lifetime.TotalDays });
        }

        /// <summary>
        /// Utskriftsvy: de GODKÄNDA skjutkorten med serierna och två underskriftsrader (skjutledare, kontrollant), som underlag för de analoga korten
        /// (Stefans beslut 2026-12-17). Personalen läser (som resultatinmatningen); okontrollerade kort finns inte med.
        /// </summary>
        [HttpGet("skriv-ut")]
        [HpskSite.Services.Security.InCodeAuth("HasCompetitionStaffAccessAsync (Saved): tävlingens personal")]
        public async Task<IActionResult> Print(int competitionId)
        {
            if (competitionId <= 0 || !await _auth.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved))
                return StatusCode(403, "Åtkomst nekad.");
            var cards = ApprovedPrintCards(competitionId);
            if (cards == null) return NotFound();
            return View("~/Views/NationalCardPrint.cshtml", cards);
        }

        /// <summary>
        /// Klubbens underlag (steg 6): de godkända korten som en CSV-fil (öppnas i Excel) att skriva av till förbundets skjutkort. Samma rätt och samma
        /// urval som utskriftsvyn: bara godkända, oförändrade kort, och bara tävlingens personal.
        /// </summary>
        [HttpGet("underlag.csv")]
        [HpskSite.Services.Security.InCodeAuth("HasCompetitionStaffAccessAsync (Saved): tävlingens personal")]
        public async Task<IActionResult> Csv(int competitionId)
        {
            if (competitionId <= 0 || !await _auth.HasCompetitionStaffAccessAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved))
                return StatusCode(403, "Åtkomst nekad.");
            var cards = ApprovedPrintCards(competitionId);
            if (cards == null) return NotFound();
            return File(NationalCardExport.Bytes(NationalCardExport.Csv(cards)), "text/csv; charset=utf-8", $"skjutkort-{competitionId}.csv");
        }

        private sealed class EntryClubRow { public int MemberId { get; set; } public int RepresentedClubId { get; set; } }

        /// <summary>De godkända kort som får skrivas ut eller exporteras, sorterade på klass och namn. Null = inte en rikstävlingsvärd.</summary>
        private List<NationalPrintCard>? ApprovedPrintCards(int competitionId)
        {
            using var scope = _scopes.CreateScope(autoComplete: true);
            if (!NationalCardCheckerRows.IsNationalHost(scope.Database, competitionId)) return null;
            var clubOf = scope.Database.Fetch<EntryClubRow>(
                "SELECT MemberId, RepresentedClubId FROM dbo.NationalEntry WHERE NationalId = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", competitionId)
                .GroupBy(x => x.MemberId).ToDictionary(g => g.Key, g => g.First().RepresentedClubId);
            var rulesYear = RulesYearOf(scope.Database, competitionId);
            return NationalCardRows.Cards(scope.Database, competitionId).Where(c => c.State == NationalCardState.Approved)
                .Select(c => new NationalPrintCard(NameOf(c.MemberId), HpskSite.Models.NationalClasses.GetById(c.CardClass)?.Label ?? c.CardClass,
                    c.Series.Select(s => (s.Series, NationalCardRows.Text(s.Shots), NationalCardRows.SumOf(s.Shots))).ToList(),
                    c.Series.Sum(s => NationalCardRows.SumOf(s.Shots)), c.Series.Sum(s => NationalCardRows.XOf(s.Shots)), c.DecidedByName,
                    clubOf.TryGetValue(c.MemberId, out var club) && club > 0 ? _clubs.GetClubNameById(club) ?? "" : "",
                    HpskSite.Models.NationalClasses.GetById(c.CardClass) is { } cls ? HpskSite.Models.NationalMirrorLimits.For(rulesYear, cls) : null))
                .OrderBy(c => c.ClassLabel, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Årets regelår för värdtävlingens rikstävling (0 = okänt: då finns inga spegelgränser).</summary>
        private static int RulesYearOf(NPoco.IDatabase db, int hostCompetitionId) => db.ExecuteScalar<int?>(
            "SELECT n.RulesYear FROM dbo.NationalCompetition n WHERE n.Id = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", hostCompetitionId) ?? 0;

        private object Row(NationalCardRows.Card c, int rulesYear)
        {
            var total = c.Series.Sum(s => NationalCardRows.SumOf(s.Shots));
            var cls = HpskSite.Models.NationalClasses.GetById(c.CardClass);
            var limit = cls == null ? null : HpskSite.Models.NationalMirrorLimits.For(rulesYear, cls);
            return RowWith(c, limit is int l && total >= l);
        }

        private object RowWith(NationalCardRows.Card c, bool sendMirror) => new
        {
            sendMirror,
            memberId = c.MemberId,
            name = NameOf(c.MemberId),
            cardClass = c.CardClass,
            classLabel = HpskSite.Models.NationalClasses.GetById(c.CardClass)?.Label ?? c.CardClass,
            total = c.Series.Sum(s => NationalCardRows.SumOf(s.Shots)),
            xs = c.Series.Sum(s => NationalCardRows.XOf(s.Shots)),
            state = c.State.ToString(),
            reason = c.Reason
        };
    }
}
