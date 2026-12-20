using HpskSite.Services;
using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Web.Website.Controllers;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Kontrollanterna i Redigera tävlingen (rikstävlingens värdtävling): en eller flera (Stefan 2026-12-19). Samma rätt som att redigera tävlingen
    /// (<c>CanEditCompetitionAsync</c>). Fältet finns bara på en värdtävling; på andra svarar <c>Get</c> <c>applicable:false</c> och dialogen visar ingenting.
    /// </summary>
    public class NationalCardCheckerController : SurfaceController
    {
        private readonly IScopeProvider _scopes;
        private readonly AdminAuthorizationService _auth;
        private readonly ICompetitionStore _competitions;
        private readonly IMemberService _members;

        public NationalCardCheckerController(IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory, ServiceContext services,
            AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            IScopeProvider scopes, AdminAuthorizationService auth, ICompetitionStore competitions, IMemberService members)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _scopes = scopes; _auth = auth; _competitions = competitions; _members = members;
        }

        private Task<bool> CanEdit(int competitionId) =>
            _auth.CanEditCompetitionAsync(competitionId, AdminAuthorizationService.CompetitionRead.Saved);

        private string NameOf(int memberId) => memberId > 0 ? _members.GetById(memberId)?.Name ?? $"Medlem #{memberId}" : "";

        private const string Denied = "Åtkomst nekad.";
        private const string OnlyHost = "Kontrollant finns bara på klubbens Hemortens-tävling.";

        /// <summary>Kontrollanterna på tävlingen, i den ordning de lades till.</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("CanEditCompetitionAsync (Saved)")]
        public async Task<IActionResult> Get(int competitionId)
        {
            if (competitionId <= 0 || !await CanEdit(competitionId)) return Json(new { success = false, message = Denied });
            using var scope = _scopes.CreateScope(autoComplete: true);
            if (!NationalCardCheckerRows.IsNationalHost(scope.Database, competitionId)) return Json(new { success = true, applicable = false });
            var checkers = NationalCardCheckerRows.List(scope.Database, competitionId).Select(id => new { memberId = id, name = NameOf(id) }).ToList();
            return Json(new { success = true, applicable = true, checkers });
        }

        /// <summary>Lägger till en kontrollant. Prövas mot tävlingens ledare på servern (kontrollanten får inte också leda tävlingen).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("CanEditCompetitionAsync (Saved)")]
        public async Task<IActionResult> Add(int competitionId, int memberId)
        {
            if (competitionId <= 0 || !await CanEdit(competitionId)) return Json(new { success = false, message = Denied });
            using var scope = _scopes.CreateScope();
            if (!NationalCardCheckerRows.IsNationalHost(scope.Database, competitionId)) return Json(new { success = false, message = OnlyHost });
            if (memberId <= 0 || _members.GetById(memberId) == null) return Json(new { success = false, message = "Medlemmen finns inte." });
            var managers = _competitions.GetSaved(competitionId)?.ManagerIds ?? Array.Empty<int>();
            var (ok, error) = NationalCardCheckerRows.Validate(memberId, NationalCardCheckerRows.LeaderIds(scope.Database, competitionId, managers));
            if (!ok) return Json(new { success = false, message = error });
            NationalCardCheckerRows.Add(scope.Database, competitionId, memberId);
            scope.Complete();
            return Json(new { success = true, memberId, name = NameOf(memberId) });
        }

        /// <summary>Tar bort en kontrollant. Beslut hen redan fattat står kvar, med hens namn.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [HpskSite.Services.Security.InCodeAuth("CanEditCompetitionAsync (Saved)")]
        public async Task<IActionResult> Remove(int competitionId, int memberId)
        {
            if (competitionId <= 0 || !await CanEdit(competitionId)) return Json(new { success = false, message = Denied });
            using var scope = _scopes.CreateScope();
            if (!NationalCardCheckerRows.IsNationalHost(scope.Database, competitionId)) return Json(new { success = false, message = OnlyHost });
            NationalCardCheckerRows.Remove(scope.Database, competitionId, memberId);
            scope.Complete();
            return Json(new { success = true });
        }
    }
}
