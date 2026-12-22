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
    /// Kontrollanternas kö "Skjutkort att kontrollera" (steg 4, skiva 3; wireframens tavla 6). Routad MVC-controller utan Umbraco-nod, som
    /// <c>/marken/verifiera</c>. <b>Bara inloggade kontrollanter för värdtävlingen får något här</b> (<see cref="NationalCardCheckerRows.IsChecker"/>): ingen länk,
    /// ingen QR (Stefan 2026-12-19). Kontrollanterna är oftast på banan under tävlingen, men kan också räkna speglar senare, så kön är öppen för dem när
    /// som helst och varje kort visar vem som kontrollerade det. Godkänn/Avvisa går genom <see cref="NationalCardRows.Decide"/> med kontrollantens id,
    /// så en skytt kan aldrig kontrollera sitt eget kort. Alla ändpunkter prövar på servern.
    /// </summary>
    [Route("hemortens/kontroll")]
    public class NationalCardCheckController : Controller
    {
        private readonly IScopeProvider _scopes;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _members;
        private readonly AdminAuthorizationService _auth;

        private readonly ClubService _clubs;

        public NationalCardCheckController(IScopeProvider scopes, IMemberManager memberManager, IMemberService members, AdminAuthorizationService auth, ClubService clubs)
        {
            _scopes = scopes; _memberManager = memberManager; _members = members; _auth = auth; _clubs = clubs;
        }

        private async Task<int> CurrentMemberIdAsync()
        {
            var m = await _memberManager.GetCurrentMemberAsync();
            return m != null && int.TryParse(m.Id, out var id) ? id : 0;
        }

        /// <summary>Vem arbetar, och för vilken värdtävling? Den inloggade mot <paramref name="c"/>, om hen är en av tävlingens kontrollanter. Null = får inte.</summary>
        private async Task<(int Host, int Member)?> ResolveAsync(int c)
        {
            var member = await CurrentMemberIdAsync();
            if (c <= 0 || member <= 0) return null;
            using var scope = _scopes.CreateScope(autoComplete: true);
            return NationalCardCheckerRows.IsChecker(scope.Database, c, member) ? (c, member) : null;
        }

        private string NameOf(int memberId) => _members.GetById(memberId)?.Name ?? $"Medlem #{memberId}";

        private const string NotChecker = "Du är inte kontrollant för den här tävlingen, eller så är du inte inloggad.";

        [HttpGet("")]
        [HpskSite.Services.Security.PublicEndpoint("Skalet (en sida utan data); listan, kortet och beslutet prövar kontrollanten")]
        public IActionResult Index(int c = 0) => View("~/Views/NationalCardCheck.cshtml", c);

        /// <summary>Kön: ett kort per skytt och klass, med total, X och läge.</summary>
        [HttpGet("lista")]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: inloggad == en av tävlingens kontrollanter")]
        public async Task<IActionResult> List(int c = 0)
        {
            var who = await ResolveAsync(c);
            if (who == null) return StatusCode(403, new { success = false, message = NotChecker });
            using var scope = _scopes.CreateScope(autoComplete: true);
            var year = RulesYearOf(scope.Database, who.Value.Host);
            var discipline = DisciplineOf(scope.Database, who.Value.Host);
            var cards = NationalCardRows.Cards(scope.Database, who.Value.Host).Select(x => Row(x, year, discipline)).ToList();
            return Json(new { success = true, cards, me = who.Value.Member });
        }

        /// <summary>Ett kort med serierna, för kontrollen.</summary>
        [HttpGet("kort")]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: inloggad == en av tävlingens kontrollanter")]
        public async Task<IActionResult> Card(int c, int memberId, string cardClass)
        {
            var who = await ResolveAsync(c);
            if (who == null) return StatusCode(403, new { success = false, message = NotChecker });
            using var scope = _scopes.CreateScope(autoComplete: true);
            var card = NationalCardRows.Cards(scope.Database, who.Value.Host)
                .FirstOrDefault(x => x.MemberId == memberId && NationalCardRows.Norm(x.CardClass) == NationalCardRows.Norm(cardClass ?? ""));
            if (card == null) return NotFound(new { success = false, message = "Skjutkortet finns inte." });
            return Json(new
            {
                success = true,
                card = Row(card, RulesYearOf(scope.Database, who.Value.Host), DisciplineOf(scope.Database, who.Value.Host)),
                hash = card.ResultHash,
                series = card.Series.Select(s => new { number = s.Series, shots = NationalCardRows.Text(s.Shots), sum = NationalCardRows.SumOf(s.Shots) }),
                // Militär snabbmatch: kortet visas i tre omgångar med en rubrik och en delsumma var.
                rounds = NationalDisciplines.Is(DisciplineOf(scope.Database, who.Value.Host), NationalDisciplines.Milsnabb)
                    ? NationalRound.Milsnabb.Select(r => new { number = r.Number, first = r.FirstSeries, last = r.LastSeries, title = r.Title }) : null
            });
        }

        /// <summary>Godkänn eller avvisa (avvisa kräver orsak). Beslutet gäller kortets resultat just nu.</summary>
        [HttpPost("beslut")]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("ResolveAsync: inloggad == en av tävlingens kontrollanter")]
        public async Task<IActionResult> Decide(int c, int memberId, string cardClass, bool approve, string? reason, string? hash = null)
        {
            var who = await ResolveAsync(c);
            if (who == null) return StatusCode(403, new { success = false, message = NotChecker });
            using var scope = _scopes.CreateScope();
            var r = NationalCardRows.Decide(scope.Database, who.Value.Host, memberId, cardClass ?? "", approve, who.Value.Member, NameOf(who.Value.Member), reason, hash);
            if (r.Ok) scope.Complete();
            return Json(new { success = r.Ok, message = r.Error });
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
            var discipline = DisciplineOf(scope.Database, competitionId);
            return NationalCardRows.Cards(scope.Database, competitionId).Where(c => c.State == NationalCardState.Approved)
                .Select(c => new NationalPrintCard(NameOf(c.MemberId), NationalResultTables.LabelOf(c.CardClass, discipline),
                    c.Series.Select(s => (s.Series, NationalCardRows.Text(s.Shots), NationalCardRows.SumOf(s.Shots))).ToList(),
                    c.Series.Sum(s => NationalCardRows.SumOf(s.Shots)), c.Series.Sum(s => NationalCardRows.XOf(s.Shots)), c.DecidedByName,
                    clubOf.TryGetValue(c.MemberId, out var club) && club > 0 ? _clubs.GetClubNameById(club) ?? "" : "",
                    HpskSite.Models.NationalMirrorLimits.ForClassId(rulesYear, c.CardClass, discipline),
                    NationalDisciplines.Is(discipline, NationalDisciplines.Milsnabb)))
                .OrderBy(c => c.ClassLabel, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Årets regelår för värdtävlingens rikstävling (0 = okänt: då finns inga spegelgränser).</summary>
        private static int RulesYearOf(NPoco.IDatabase db, int hostCompetitionId) => db.ExecuteScalar<int?>(
            "SELECT n.RulesYear FROM dbo.NationalCompetition n WHERE n.Id = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", hostCompetitionId) ?? 0;

        /// <summary>Grenen för värdtävlingens rikstävling.</summary>
        private static string? DisciplineOf(NPoco.IDatabase db, int hostCompetitionId) => db.ExecuteScalar<string>(
            "SELECT n.Discipline FROM dbo.NationalCompetition n WHERE n.Id = (SELECT NationalSeasonId FROM dbo.Competition WHERE Id = @0)", hostCompetitionId);

        private object Row(NationalCardRows.Card c, int rulesYear, string? discipline)
        {
            var total = c.Series.Sum(s => NationalCardRows.SumOf(s.Shots));
            var limit = HpskSite.Models.NationalMirrorLimits.ForClassId(rulesYear, c.CardClass, discipline);
            return RowWith(c, limit is int l && total >= l, discipline);
        }

        private object RowWith(NationalCardRows.Card c, bool sendMirror, string? discipline) => new
        {
            sendMirror,
            memberId = c.MemberId,
            name = NameOf(c.MemberId),
            cardClass = c.CardClass,
            classLabel = NationalResultTables.LabelOf(c.CardClass, discipline),
            total = c.Series.Sum(s => NationalCardRows.SumOf(s.Shots)),
            xs = c.Series.Sum(s => NationalCardRows.XOf(s.Shots)),
            state = c.State.ToString(),
            reason = c.Reason,
            // Vem som kontrollerade kortet (och när), så att kontrollanterna ser vad som är gjort när de arbetar vid olika tillfällen.
            decidedBy = c.DecidedByName,
            decidedAt = c.DecidedAt
        };
    }
}
