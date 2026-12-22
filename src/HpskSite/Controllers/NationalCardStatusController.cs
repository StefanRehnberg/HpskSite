using HpskSite.Models;
using HpskSite.Services.Competitions;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Cms.Web.Website.Controllers;

namespace HpskSite.Controllers
{
    /// <summary>Skyttens egen statusrad för Hemortens-kort som inte räknas än (Märken och Mina resultat). Läser bara den inloggades egna kort.</summary>
    public class NationalCardStatusController : SurfaceController
    {
        private readonly IScopeProvider _scopes;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _members;
        private readonly ICompetitionStore _competitions;
        private readonly ILogger<NationalCardStatusController> _log;

        public NationalCardStatusController(IUmbracoContextAccessor umbracoContextAccessor, IUmbracoDatabaseFactory databaseFactory, ServiceContext services,
            AppCaches appCaches, IProfilingLogger profilingLogger, IPublishedUrlProvider publishedUrlProvider,
            IScopeProvider scopes, IMemberManager memberManager, IMemberService members, ICompetitionStore competitions, ILogger<NationalCardStatusController> log)
            : base(umbracoContextAccessor, databaseFactory, services, appCaches, profilingLogger, publishedUrlProvider)
        {
            _scopes = scopes; _memberManager = memberManager; _members = members; _competitions = competitions; _log = log;
        }

        /// <summary>GET /umbraco/surface/NationalCardStatus/Mine</summary>
        [HttpGet]
        [HpskSite.Services.Security.InCodeAuth("inloggad medlem; läser bara den inloggades egna kort")]
        public async Task<IActionResult> Mine()
        {
            var current = await _memberManager.GetCurrentMemberAsync();
            var member = current == null ? null : _members.GetByEmail(current.Email ?? string.Empty);
            if (member == null) return Json(new { success = false, message = "Inte inloggad." });
            try
            {
                using var scope = _scopes.CreateScope(autoComplete: true);
                var cards = NationalCardStatusRows.ForMember(scope.Database, member.Id).Select(c =>
                {
                    var competition = _competitions.GetSaved(c.CompetitionId);
                    var discipline = competition == null ? null : NationalDisciplines.OfHost(competition.NationalSeasonId, competition.CompetitionType)?.Key;
                    return new
                    {
                        competitionId = c.CompetitionId,
                        competitionName = competition?.Name ?? "Hemortens Banor",
                        className = NationalResultTables.LabelOf(c.CardClass, discipline),
                        state = c.State,
                        text = c.Text
                    };
                }).ToList();
                return Json(new { success = true, cards });
            }
            catch (Exception ex)
            {
                // En statusrad får aldrig stoppa sidan: utan rad syns bara resultaten som förut.
                _log.LogWarning(ex, "Kunde inte läsa skyttens Hemortens-kortstatus");
                return Json(new { success = true, cards = Array.Empty<object>() });
            }
        }
    }
}
