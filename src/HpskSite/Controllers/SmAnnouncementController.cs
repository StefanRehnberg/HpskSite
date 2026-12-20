using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Web;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Fasta adresser för ett SM som förbundet kungör innan tävlingen finns som sida (Stefan 2026-12-20: SM i Magnumfält 2027 ska
    /// stå i förbundets tidning). Sidan är en rubrik tills tävlingen länkas in; den bär ingen data och ingen behörighet.
    /// <para>⚠️ Adressen är en literal route och går före <c>CompetitionPagesController.NationalPage</c> (<c>/sm/{år}/{slug}/</c>).
    /// Får en riktig SM-tävling samma slugg (<c>magnumfalt</c>) 2027 syns den inte på den adressen — ge tävlingen en annan slugg
    /// och länka till den härifrån, eller ta bort routen här.</para>
    /// </summary>
    public class SmAnnouncementController : Controller
    {
        private readonly IUmbracoContextAccessor _umbraco;

        public SmAnnouncementController(IUmbracoContextAccessor umbraco) => _umbraco = umbraco;

        [HttpGet("sm/2027/magnumfalt")]
        [HpskSite.Services.Security.PublicEndpoint("Kungörelsesida för SM i Magnumfält 2027: bara en rubrik, inga data")]
        public IActionResult MagnumFalt2027() => Page("Svenskt Mästerskap 2027", "SM i Magnumfält");

        private IActionResult Page(string kicker, string title)
        {
            if (!_umbraco.TryGetUmbracoContext(out var ctx) || ctx.Content?.GetAtRoot().FirstOrDefault() is not { } root)
                return StatusCode(500, "Umbraco-kontext saknas.");
            ViewBag.Title = $"{title} 2027";
            ViewData["SmKicker"] = kicker;
            ViewData["SmTitle"] = title;
            return View("SmAnnouncement", root);
        }
    }
}
