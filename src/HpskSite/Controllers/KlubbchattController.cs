using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Klubbchattens sida, /klubbchatt (routad controller, ingen backoffice-nod — som /styrelse). Sidan är bara skalet: inloggning krävs, allt
    /// innehåll och varje åtkomstprövning ligger i <see cref="ClubChatController"/> (JSON) och prövas per anrop. En inloggad medlem utan
    /// åtkomst får en förklarande sida av klienten, aldrig en tom lista.
    /// </summary>
    [Route("klubbchatt")]
    public class KlubbchattController : Controller
    {
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly IMemberManager _memberManager;

        public KlubbchattController(IUmbracoContextAccessor umbracoContextAccessor, IMemberManager memberManager)
        {
            _umbracoContextAccessor = umbracoContextAccessor;
            _memberManager = memberManager;
        }

        [HttpGet("")]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem (annars omdirigering till inloggning); all åtkomst prövas av ClubChatController per anrop")]
        public async Task<IActionResult> Index(int? clubId)
        {
            if (!_umbracoContextAccessor.TryGetUmbracoContext(out var ctx) || ctx.Content == null)
                return StatusCode(500, "Umbraco-kontext saknas.");
            var rootNode = ctx.Content.GetAtRoot().FirstOrDefault();
            if (rootNode == null) return StatusCode(500, "Ingen rotnod hittades.");

            var current = await _memberManager.GetCurrentMemberAsync();
            if (current?.Email == null)
                return Redirect($"/login-register/?tab=login&returnUrl={Uri.EscapeDataString("/klubbchatt" + (clubId.HasValue ? "?clubId=" + clubId.Value : ""))}");

            ViewData["KlubbchattClubId"] = clubId ?? 0;
            return View("Klubbchatt", rootNode);
        }
    }
}
