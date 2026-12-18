using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Controllers
{
    /// <summary>
    /// <c>/hemortens</c> utan år (länken i huvudmenyn Tävling): skickar vidare till landningssidan för det år som är aktuellt, det vill säga
    /// det närmaste året som inte slutade för mer än tre månader sedan, annars det senaste året. Finns inget synligt år hamnar besökaren på
    /// tävlingslistan. Temporär omdirigering: svaret ändras när året byts.
    /// </summary>
    [Route("hemortens")]
    public class NationalIndexController : Controller
    {
        private readonly IScopeProvider _scopes;
        public NationalIndexController(IScopeProvider scopes) { _scopes = scopes; }

        [HttpGet("")]
        [HpskSite.Services.Security.PublicEndpoint("Skickar vidare till Hemortens landningssida för det aktuella året; inga data lämnas ut")]
        public IActionResult Index()
        {
            using var scope = _scopes.CreateScope();
            var current = NationalHostRows.Listed(scope.Database, DateTime.Today.AddMonths(-3)).OrderBy(n => n.SeasonYear).FirstOrDefault()
                          ?? NationalHostRows.Listed(scope.Database, new DateTime(2000, 1, 1)).OrderByDescending(n => n.SeasonYear).FirstOrDefault();
            scope.Complete();
            return Redirect(current == null ? "/tavlingar/" : $"/hemortens/{current.SeasonYear}/");
        }
    }
}
