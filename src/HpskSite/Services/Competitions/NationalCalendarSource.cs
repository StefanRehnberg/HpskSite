using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingen i kalendrarna: EN rad per nationell tävling i stället för en rad per klubbs värdtävling
    /// (värdtävlingarna är dolda ur alla vanliga listor, <c>includeNational</c>). Läser SQL direkt, ingen cache.
    /// Adressen är alltid <c>/hemortens/{år}/</c>; ett utkast eller arkiverat år finns inte.
    /// </summary>
    public sealed class NationalCalendarSource
    {
        private readonly IScopeProvider _scopes;
        public NationalCalendarSource(IScopeProvider scopes) { _scopes = scopes; }

        public sealed record Item(NationalCompetitionInfo National, IReadOnlyList<int> HostClubIds)
        {
            public string Url => NationalDisciplines.PathFor(National);
        }

        /// <summary>Rikstävlingar vars period möter intervallet, med de klubbar som har en skapad värdtävling.</summary>
        public IReadOnlyList<Item> Range(DateTime from, DateTime to)
        {
            using var scope = _scopes.CreateScope(autoComplete: true);
            var rows = NationalHostRows.ForCalendar(scope.Database, from.Date, to.Date);
            return rows.Select(n => new Item(n, NationalHostRows.CreatedHosts(scope.Database, n.Id).Select(h => h.ClubId).ToList())).ToList();
        }

        /// <summary>Texten på kalenderraden. Antalet klubbar i den krets som tittar; noll klubbar ger ingen siffra.</summary>
        public static string Title(NationalCompetitionInfo n, int clubsInRegion) =>
            clubsInRegion > 0
                ? $"{n.Name} – {clubsInRegion} {(clubsInRegion == 1 ? "klubb" : "klubbar")} i kretsen"
                : n.Name;
    }
}
