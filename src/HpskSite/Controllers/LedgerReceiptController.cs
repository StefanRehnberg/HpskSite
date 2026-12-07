using HpskSite.Models;
using HpskSite.Models.Ledger;
using HpskSite.Services;
using HpskSite.Services.Ledger;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Kvittot på en mottagen betalning, på <c>/betalkvitto/{id}</c>.
    ///
    /// <para><b>⚠️⚠️ ALLT PÅ KVITTOT LÄSES UR KVITTORADEN, ALDRIG UR NULÄGET.</b> Föreningens namn,
    /// adress, bankgiro och momsregistrering är <b>snapshots</b> tagna när kvittot skrevs. Byter
    /// klubben bankgiro i morgon ska det här kvittot fortfarande visa det som gällde den dagen —
    /// annars ändrar en utfärdad handling sig i efterhand, vilket var fel 10 i den gamla modellen.
    /// Det är också därför den här sidan inte slår upp en enda uppgift om föreningen.</para>
    ///
    /// <para><b>⚠️ Skild från <c>/kvitto/{invoiceId}</c>.</b> Den vägen hör till den gamla
    /// fakturamodellen och blir fryst historik. De två får aldrig slås ihop: numren kommer ur
    /// olika serier och betyder olika saker.</para>
    /// </summary>
    [Route("betalkvitto")]
    public class LedgerReceiptController : Controller
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _memberService;
        private readonly AdminAuthorizationService _auth;
        private readonly HpskSite.Services.Ledger.LedgerAccessService _access;
        private readonly HpskSite.Services.Ledger.LedgerSandboxService _sandbox;
        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;
        private readonly HpskSite.Services.Registrations.ICompetitionRegistrationStore _registrations;
        private readonly IPublishedUrlProvider _publishedUrlProvider;

        public LedgerReceiptController(
            IUmbracoDatabaseFactory databaseFactory,
            IUmbracoContextAccessor umbracoContextAccessor,
            IMemberManager memberManager,
            IMemberService memberService,
            AdminAuthorizationService auth,
            HpskSite.Services.Ledger.LedgerAccessService access,
            HpskSite.Services.Ledger.LedgerSandboxService sandbox,
            HpskSite.Services.Competitions.ICompetitionStore competitions,
            HpskSite.Services.Registrations.ICompetitionRegistrationStore registrations,
            IPublishedUrlProvider publishedUrlProvider)
        {
            _competitions = competitions;
            _registrations = registrations;
            _publishedUrlProvider = publishedUrlProvider;
            _access = access;
            _sandbox = sandbox;
            _databaseFactory = databaseFactory;
            _umbracoContextAccessor = umbracoContextAccessor;
            _memberManager = memberManager;
            _memberService = memberService;
            _auth = auth;
        }

        [HttpGet("{receiptId:int}")]
        public async Task<IActionResult> Index(int receiptId)
        {
            var current = await _memberManager.GetCurrentMemberAsync();
            if (current is null)
                return Redirect($"/login-register?returnUrl={Uri.EscapeDataString($"/betalkvitto/{receiptId}")}");

            using var db = _databaseFactory.CreateDatabase();

            // ⚠️⚠️ SCHEMAT VÄLJS AV KVITTOTS EGET ID, inte av en utställare — den här vägen har
            // ingen. Sandlådans identiteter är IDENTITY(-1,-1), så tecknet ÄR schemat: ett
            // negativt kvittonummer kan bara betyda sbx. Läses ett sandlådekvitto ur dbo får vi
            // tomt och svarar 404, alltså "finns inte" om en handling som finns.
            var ldb = new LedgerDb(db, receiptId);

            var receipt = ldb.SingleOrDefault<LedgerReceipt>(
                "SELECT * FROM dbo.LedgerReceipt WHERE Id = @0", receiptId);

            if (receipt is null) return NotFound();

            var payment = ldb.SingleOrDefault<LedgerPayment>(
                "SELECT * FROM dbo.LedgerPayment WHERE Id = @0", receipt.PaymentId);

            var series = ldb.SingleOrDefault<LedgerNumberSeries>(
                "SELECT * FROM dbo.LedgerNumberSeries WHERE Id = @0", receipt.SeriesId);

            // ⚠️ Betalaren ska komma åt SITT kvitto utan att vara administratör — det är hela
            // meningen med det. Föreningens administratörer ska också komma åt det, för att kunna
            // svara på en fråga om det.
            var member = _memberService.GetByEmail(current.Email ?? string.Empty);
            var isPayer = member is not null && payment?.PayerMemberId == member.Id;

            if (!isPayer && !await CanReadIssuerAsync(receipt.IssuerType, receipt.IssuerId))
                return Forbid();

            var model = new LedgerReceiptViewModel
            {
                Receipt = receipt,
                Payment = payment,
                Number = LedgerNumberAllocator.Format(series?.Prefix ?? "", receipt.Number),
                // ⚠️ Att betalningen ÄR återtagen är ett faktum om nuläget, inte om handlingen.
                // Kvittot rivs inte — det ligger hos betalaren — men sidan måste säga det, annars
                // visar vi en giltig handling om pengar som lämnats tillbaka.
                IsReversed = payment?.VoidedUtc is not null,
                ReversedReason = payment?.VoidReason,

                // ⚠️⚠️ ETT SANDLÅDEKVITTO MÅSTE SÄGA DET. Handlingen lämnar sidan — den skrivs ut,
                // mejlas, fotograferas — och tar ingen sidram med sig. Ett kvitto som ser äkta ut
                // men gäller ett test är en handling som ljuger, och den ligger hos betalaren.
                // ⚠️ Registret bor bara i dbo och skrivs aldrig om — se LedgerSchema.
                IsSandbox = ldb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM dbo.LedgerIssuer WHERE Id = @0 AND Kind = 'sandbox'",
                    receipt.IssuerId) > 0
            };

            FillContext(model, ldb, payment);

            return View("~/Views/LedgerReceipt.cshtml", model);
        }

        /// <summary>
        /// Det som gör kvittot läsbart för betalaren: logga, tävlingens namn och datum, skyttens klasser
        /// och en rad per anmälan vid en samlad betalning — som det gamla kvittot (<c>/kvitto/{faktura}</c>).
        ///
        /// <para>⚠️ Inget av det här är en uppgift OM FÖRENINGEN (de är snapshots på kvittoraden). Loggan
        /// och tävlingen läses vid visning, som tävlingens namn gjorde förut. Allt är bara ett sätt att
        /// berätta VAD betalningen avsåg — beloppet och föreningens uppgifter rörs inte. Varje uppslag
        /// får fela utan att kvittot går sönder.</para>
        /// </summary>
        private void FillContext(LedgerReceiptViewModel model, LedgerDb ldb, LedgerPayment? payment)
        {
            model.LogoUrl = ResolveLogoUrl(model.Receipt);

            if (payment?.SourceId is not int competitionId
                || (payment.SourceType != LedgerSourceType.CompetitionRegistration
                    && payment.SourceType != LedgerSourceType.TeamFee
                    && payment.SourceType != LedgerSourceType.CompetitionInvoice))
                return;

            try
            {
                var comp = _competitions.GetSaved(competitionId);
                if (comp is null) return;

                model.CompetitionName = comp.DisplayName;
                model.CompetitionDate = comp.CompetitionDate;
                model.CompetitionKind = comp.TypeId switch
                {
                    "Precision" => "Precisionstävling",
                    "Milsnabb" => "Milsnabbtävling",
                    "Duell" => "Duelltävling",
                    "NationellHelmatch" => "Nationell helmatch",
                    "Springskytte" => "Springskyttetävling",
                    "Faltskytte" => "Fältskyttetävling",
                    "MagnumPrecision" => "Magnum precisionstävling",
                    "MagnumFalt" => "Magnum fältskyttetävling",
                    "Standardpistol" => "Standardpistoltävling",
                    "Sportpistol" => "Sportpistoltävling",
                    _ => "Tävling"
                };

                if (payment.SourceType == LedgerSourceType.CompetitionRegistration && payment.SourceItemId is int regId)
                {
                    model.Classes = ClassesOf(competitionId, regId);
                }
                else if (payment.SourceType == LedgerSourceType.CompetitionInvoice && payment.ChargeId is int chargeId)
                {
                    // Samlad betalning: en rad per anmälan, annars har klubbens bokförare ett klumpbelopp
                    // som inte går att stämma av. Raderna är fakturans egna (oföränderliga).
                    var lines = ldb.Fetch<LedgerChargeLine>(
                        "SELECT * FROM dbo.LedgerChargeLine WHERE ChargeId = @0 ORDER BY Id", chargeId);
                    foreach (var l in lines)
                    {
                        var classes = l.ItemType == LedgerSourceType.CompetitionRegistration && l.ItemId is int rid
                            ? ClassesOf(competitionId, rid) : "";
                        model.CoveredLines.Add(new LedgerReceiptLine
                        {
                            Description = l.Description,
                            Classes = classes,
                            Amount = l.Amount
                        });
                    }
                }
            }
            catch
            {
                // Utan det här visas kvittot som förut.
            }
        }

        private string ClassesOf(int competitionId, int registrationId)
        {
            var reg = _registrations.Get(competitionId, registrationId);
            return reg is null
                ? ""
                : string.Join(", ", reg.ClassIds.Select(HpskSite.Models.ShootingClasses.DisplayName));
        }

        /// <summary>Utställarens logga. Sandlådan lånar ägarens (samma regel som behörigheten).</summary>
        private string ResolveLogoUrl(LedgerReceipt receipt)
        {
            try
            {
                var sb = receipt.IssuerId < 0 ? _sandbox.GetById(receipt.IssuerId) : null;
                var nodeId = sb?.OwnerId ?? receipt.IssuerId;
                if (nodeId <= 0) return "";
                if (!_umbracoContextAccessor.TryGetUmbracoContext(out var ctx) || ctx.Content == null) return "";
                var logo = ctx.Content.GetById(nodeId)?.Value<IPublishedContent>("logo");
                return logo?.Url(_publishedUrlProvider, mode: UrlMode.Absolute) ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Får den inloggade läsa föreningens räkenskaper? <b>Samma regel som resten av ekonomin</b>
        /// (<see cref="HpskSite.Services.Ledger.LedgerAccessService"/>): kassören, styrelsen och
        /// revisorn.
        ///
        /// <para>⚠️⚠️ Förut bara administratörer. Revisorn — den som ska följa kedjan verifikation →
        /// underlag → kvitto — nekades vid det sista steget, och styrelsen likaså. En egen,
        /// smalare regel här var precis den parallella kontroll som glider från den riktiga.</para>
        /// </summary>
        private async Task<bool> CanReadIssuerAsync(int issuerType, int issuerId)
        {
            var sb = issuerId < 0 ? _sandbox.GetById(issuerId) : null;
            var ownerType = sb?.OwnerType ?? issuerType;
            var ownerId = sb?.OwnerId ?? issuerId;

            try
            {
                var r = await _access.ResolveAsync(ownerType, ownerId);
                if (r.CanRead) return true;
            }
            catch
            {
                // Faller tillbaka på administratörsfrågan nedan.
            }

            return await IsIssuerAdminAsync(ownerType, ownerId);
        }

        private async Task<bool> IsIssuerAdminAsync(int issuerType, int issuerId)
        {
            if (issuerType == DocumentOwnerType.Club)
                return await _auth.IsClubAdminForClub(issuerId);

            if (issuerType == DocumentOwnerType.Region)
            {
                _umbracoContextAccessor.TryGetUmbracoContext(out var ctx);
                var regionCode = ctx?.Content?.GetById(issuerId)?.Value<string>("regionCode") ?? "";

                return !string.IsNullOrWhiteSpace(regionCode)
                       && await _auth.IsRegionalAdminForRegion(regionCode);
            }

            return false;
        }
    }

    /// <summary>Kvittot plus det lilla som INTE står på handlingen: numret och om raden är återtagen.</summary>
    public class LedgerReceiptViewModel
    {
        public LedgerReceipt Receipt { get; set; } = new();

        public LedgerPayment? Payment { get; set; }

        public string Number { get; set; } = "";

        public bool IsReversed { get; set; }

        public string? ReversedReason { get; set; }

        /// <summary>⚠️ Utfärdat i en sandlåda — handlingen måste säga det, i klartext.</summary>
        public bool IsSandbox { get; set; }

        /// <summary>Utställarens logga, "" när den saknas.</summary>
        public string LogoUrl { get; set; } = "";

        public string CompetitionKind { get; set; } = "";
        public string CompetitionName { get; set; } = "";
        public DateTime? CompetitionDate { get; set; }

        /// <summary>Skyttens klasser vid en enskild anmälan.</summary>
        public string Classes { get; set; } = "";

        /// <summary>En rad per anmälan när betalningen gäller en samlad faktura.</summary>
        public List<LedgerReceiptLine> CoveredLines { get; set; } = new();
    }

    public class LedgerReceiptLine
    {
        public string Description { get; set; } = "";
        public string Classes { get; set; } = "";
        public decimal Amount { get; set; }
    }
}
