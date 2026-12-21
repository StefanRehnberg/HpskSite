using HpskSite.CompetitionTypes.Common;
using HpskSite.CompetitionTypes.Common.Utilities;
using HpskSite.Extensions;
using HpskSite.Models;
using HpskSite.Models.Kretsgranskning;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;

namespace HpskSite.Services.Kretsgranskning
{
    /// <summary>
    /// Kretskalendern (fas 4): EN tjänst läser alla källor — tävlingar, ansökningar som ännu saknar
    /// tävling och kretsens händelser — och översätter dem till <see cref="KretsCalendarEntry"/>.
    ///
    /// <para><b>⚠️ Samma tävling får aldrig stå två gånger.</b> En ansökan som fått sin tävling
    /// visas inte; tävlingen visas i stället. En godkänd ansökan utan tävling visas som godkänd —
    /// för en skytt är den lika verklig som en tävling.</para>
    ///
    /// <para><b>Vad som visas för vem:</b> kretsens egna preliminära ansökningar syns för alla (det
    /// hjälper skyttar och klubbar att planera). En grannkrets preliminära ansökningar syns bara för
    /// inloggade klubb- och kretsadministratörer. Klubbinterna tävlingar visas aldrig.</para>
    ///
    /// <para><b>Indexet över innehållsträdet cachas i 60 s</b> — ett varv genom tävlingarna per
    /// sidladdning hade gjort en öppen sida dyr. Ansökningarna läses direkt (SQL, billigt), så ett
    /// kretsbeslut syns genast.</para>
    /// </summary>
    public class KretsCalendarService
    {
        public const string IndexCacheKey = "kretskalender_index_v1";
        private const string CacheKey = IndexCacheKey;
        private readonly IUmbracoContextFactory _contextFactory;
        private readonly AppCaches _caches;
        private readonly CompetitionApplicationService _applications;
        private readonly ClubService _clubs;
        private readonly StomprogramService _stomprogram;
        private readonly ILogger<KretsCalendarService> _logger;
        private readonly HpskSite.Services.Events.IClubEventStore _events;
        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;
        private readonly HpskSite.Services.Competitions.ICompetitionSeriesStore _series;

        private readonly HpskSite.Services.Competitions.CompetitionLinks _links;
        private readonly HpskSite.Services.CompetitionCalls.CompetitionCallService _calls;
        private readonly HpskSite.Services.Competitions.NationalCalendarSource _national;

        public KretsCalendarService(IUmbracoContextFactory contextFactory, AppCaches caches,
            CompetitionApplicationService applications, ClubService clubs, StomprogramService stomprogram, ILogger<KretsCalendarService> logger,
            HpskSite.Services.Events.IClubEventStore events,
            HpskSite.Services.Competitions.ICompetitionStore competitions,
            HpskSite.Services.Competitions.ICompetitionSeriesStore series,
            HpskSite.Services.Competitions.CompetitionLinks links,
            HpskSite.Services.CompetitionCalls.CompetitionCallService calls,
            HpskSite.Services.Competitions.NationalCalendarSource national)
        {
            _national = national;
            _calls = calls;
            _links = links;
            _competitions = competitions;
            _series = series;
            _contextFactory = contextFactory;
            _caches = caches;
            _applications = applications;
            _clubs = clubs;
            _stomprogram = stomprogram;
            _logger = logger;
            _events = events;
        }

        public record RegionInfo(int Id, string Code, string Name, string Url, string Area = "");

        /// <summary><c>Reach</c> = var tävlingen visas, avgjort av tävlingsnivån (<see cref="CompetitionReach"/>): "*" hela landet, annars kretskoder.</summary>
        private record CompRow(int Id, string Name, DateTime Date, DateTime? EndDate, string Discipline, string Level,
            string Scope, int ClubId, string RegionCode, bool IsClubOnly, string Url, string Venue, string Reach);

        private record EventRow(int RegionId, int Id, string Name, DateTime Date, DateTime? EndDate, string Venue, string Url, HpskSite.Services.SitePages.SiteVisibility ReadVisibility);

        private class Index
        {
            public Dictionary<int, RegionInfo> Regions { get; } = new();
            public Dictionary<int, string> ClubRegion { get; } = new();
            public Dictionary<int, string> ClubName { get; } = new();
            public List<CompRow> Competitions { get; } = new();
            public List<EventRow> Events { get; } = new();
            public Dictionary<int, CompetitionRegionInfo> CompetitionRegion { get; } = new();
        }

        public record CompetitionRegionInfo(int CompetitionId, string RegionCode, DateTime? Date, DateTime? EndDate, string Name);

        /// <summary>
        /// The hosting krets of a competition (its own regionalFederation, else the club's krets,
        /// else the parent series'), with its node id. Null when no krets can be resolved.
        /// </summary>
        public (RegionInfo Region, CompetitionRegionInfo Competition)? CompetitionRegion(int competitionId)
        {
            var idx = GetIndex();
            if (!idx.CompetitionRegion.TryGetValue(competitionId, out var c)) return null;
            var r = idx.Regions.Values.FirstOrDefault(x => x.Code.Equals(c.RegionCode, StringComparison.OrdinalIgnoreCase));
            return r == null ? null : (r, c);
        }

        public RegionInfo? Region(int regionId) => GetIndex().Regions.GetValueOrDefault(regionId);

        /// <summary>Alla kretsar, i namnordning.</summary>
        public List<RegionInfo> AllRegions() => GetIndex().Regions.Values.OrderBy(r => r.Name).ToList();

        /// <summary>Alla tävlingar i indexet med värdkrets och datum.</summary>
        public List<CompetitionRegionInfo> AllCompetitions() => GetIndex().CompetitionRegion.Values.ToList();

        /// <summary>Alla tävlingar (även inaktiva och odaterade) vars värdkrets är <paramref name="regionCode"/>.</summary>
        public List<int> CompetitionIdsInRegion(string regionCode) =>
            GetIndex().CompetitionRegion.Values
                .Where(c => c.RegionCode.Equals(regionCode ?? "", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.CompetitionId).ToList();

        public RegionInfo? RegionByCode(string code) =>
            GetIndex().Regions.Values.FirstOrDefault(r => r.Code.Equals(code ?? "", StringComparison.OrdinalIgnoreCase));

        /// <summary>Kretsnodens id för en klubb (trädet: regionalPage &gt; clubsPage &gt; club).</summary>
        public int RegionIdForClub(int clubId)
        {
            var idx = GetIndex();
            return idx.ClubRegion.TryGetValue(clubId, out var code)
                ? idx.Regions.Values.FirstOrDefault(r => r.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Id ?? 0
                : 0;
        }

        /// <summary>Klubbarna i kretsen (id → namn).</summary>
        public Dictionary<int, string> ClubsInRegion(int regionId)
        {
            var idx = GetIndex();
            var r = idx.Regions.GetValueOrDefault(regionId);
            if (r == null) return new();
            return idx.ClubRegion.Where(kv => kv.Value.Equals(r.Code, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(kv => kv.Key, kv => idx.ClubName.GetValueOrDefault(kv.Key, ""));
        }

        /// <summary>
        /// Kretsens grannar, som noder: kretsens eget val om det finns
        /// (<c>RegionCalendarSettings.NeighbourOverrides</c>), annars <see cref="RegionAdjacency"/>.
        /// </summary>
        public List<RegionInfo> Neighbours(int regionId)
        {
            var idx = GetIndex();
            var r = idx.Regions.GetValueOrDefault(regionId);
            if (r == null) return new();
            string? overrides = null;
            try { overrides = _applications.Settings(regionId)?.NeighbourOverrides; }
            catch (Exception ex) { _logger.LogWarning(ex, "Kretsens grannkretsval kunde inte läsas för {Region}.", regionId); }
            var codes = RegionNeighbourSetting.Resolve(r.Code, overrides);
            return idx.Regions.Values.Where(x => codes.Contains(x.Code, StringComparer.OrdinalIgnoreCase))
                .OrderBy(x => x.Name).ToList();
        }

        /// <summary>
        /// Kalenderns poster för en krets i ett intervall.
        /// </summary>
        /// <param name="withNeighbours">Lägg in grannkretsarnas tävlingar och ansökningar.</param>
        /// <param name="viewerIsAdmin">Inloggad klubb- eller kretsadministratör: ser grannarnas preliminära ansökningar.</param>
        /// <param name="planning">
        /// Planeringskalendern (adminpanelerna): preliminära ansökningar, Förbundets stomprogram och
        /// krockvarningar. Den PUBLIKA kalendern (kretssidan) visar bara det kretsen publicerat —
        /// tävlingar, godkända ansökningar och kretsens händelser — utan krockar: en skytt har ingen
        /// nytta av "samma gren samma dag i grannkretsen", och en preliminär ansökan är inget löfte.
        /// </param>
        /// <param name="viewerManagesCalls">Tittaren får utlysa åt kretsen (CanManageCallsForRegion): ser även utlysningar som bara är planering.</param>
        public List<KretsCalendarEntry> Build(int regionId, DateTime from, DateTime to, bool withNeighbours, bool viewerIsAdmin, bool planning, HpskSite.Services.SitePages.SiteViewer viewer,
            bool viewerManagesCalls = false)
        {
            var idx = GetIndex();
            var region = idx.Regions.GetValueOrDefault(regionId);
            if (region == null) return new();

            var neighbours = withNeighbours ? Neighbours(regionId) : new List<RegionInfo>();
            var regionByCode = idx.Regions.Values.GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var list = new List<KretsCalendarEntry>();

            // Tävlingar. SM i hela landet tas med som krockbakgrund även utan grannar.
            foreach (var c in idx.Competitions)
            {
                if (c.IsClubOnly) continue;
                var end = (c.EndDate ?? c.Date).Date;
                if (end < from.Date || c.Date.Date > to.Date) continue;

                var own = c.RegionCode.Equals(region.Code, StringComparison.OrdinalIgnoreCase);
                var isNeighbour = !own && neighbours.Any(n => n.Code.Equals(c.RegionCode, StringComparison.OrdinalIgnoreCase));
                var isSm = c.Scope == CompetitionScopeHelper.SvensktMasterskap;
                // Tävlingsnivån avgör: nationell/rikstävling (hela landet) och landsdelstävling i den här landsdelen visas även utan att vara grannens.
                var reaches = !own && !isNeighbour && CompetitionReach.Reaches(c.Reach, region.Code);
                if (!own && !isNeighbour && !isSm && !reaches) continue;

                var rinfo = regionByCode.GetValueOrDefault(c.RegionCode);
                list.Add(new KretsCalendarEntry
                {
                    Kind = "competition", Id = c.Id, // competitionstore-ok: kalenderpostens sort, inte doktypens alias
 Name = c.Name, Date = c.Date, EndDate = c.EndDate,
                    Discipline = c.Discipline, DisciplineLabel = ActivityDiscipline.Label(c.Discipline),
                    Level = c.Level,
                    Organiser = c.ClubId > 0 ? idx.ClubName.GetValueOrDefault(c.ClubId, "") : (rinfo?.Name ?? ""),
                    Place = c.Venue, Url = c.Url,
                    Status = KretsCalendarStatus.Tavling, StatusLabel = KretsCalendarStatus.Label(KretsCalendarStatus.Tavling),
                    RegionCode = c.RegionCode, RegionName = rinfo?.Name ?? c.RegionCode,
                    IsNeighbour = isNeighbour || (!own && (isSm || reaches)), IsSm = isSm
                });
            }

            // Ansökningar som ännu saknar tävling.
            var regionIds = new List<int> { regionId };
            regionIds.AddRange(neighbours.Select(n => n.Id));
            List<CompetitionApplication> apps;
            try { apps = _applications.ForRegions(regionIds, from.Date, to.Date); }
            catch (Exception ex)
            {
                // En saknad tabell får inte ta ner hela kalendern — tävlingarna visas ändå.
                _logger.LogWarning(ex, "Kretskalendern kunde inte läsa ansökningarna för krets {Region}.", regionId);
                apps = new();
            }
            foreach (var a in apps)
            {
                if (a.CompetitionId is > 0) continue;
                var prelim = CompetitionApplicationStatus.Preliminary.Contains(a.Status);
                var granted = a.Status == CompetitionApplicationStatus.Beviljad;
                if (!prelim && !granted) continue;
                var isNeighbour = a.RegionId != regionId;
                if (prelim && !planning) continue;
                if (isNeighbour && prelim && !viewerIsAdmin) continue;

                var rinfo = idx.Regions.GetValueOrDefault(a.RegionId);
                var status = granted ? KretsCalendarStatus.Godkand : KretsCalendarStatus.Preliminar;
                list.Add(new KretsCalendarEntry
                {
                    Kind = "application", Id = a.Id, Name = a.Name, Date = a.EffectiveDate, EndDate = a.EndDate,
                    Discipline = a.Discipline, DisciplineLabel = ActivityDiscipline.Label(a.Discipline),
                    Level = a.Level,
                    Organiser = a.ClubId > 0 ? idx.ClubName.GetValueOrDefault(a.ClubId, "") : (rinfo?.Name ?? ""),
                    Place = a.Place ?? "",
                    Status = status, StatusLabel = KretsCalendarStatus.Label(status),
                    RegionCode = rinfo?.Code ?? "", RegionName = rinfo?.Name ?? "",
                    IsNeighbour = isNeighbour
                });
            }

            // Kretsens utlysningar (F5) — den fjärde källan. Läses direkt (SQL), så en utlysning eller ett utseende syns genast.
            // Vem som ser vad och att en publicerad tävling ersätter sin utlysning avgörs av CompetitionCallRules.CalendarStatus.
            List<HpskSite.Models.CompetitionCalls.CompetitionCall> calls;
            try { calls = _calls.ForCalendar(regionIds, from, to); }
            catch (Exception ex)
            {
                // Saknas tabellerna får kalendern inte falla — tävlingarna visas ändå.
                _logger.LogWarning(ex, "Kretskalendern kunde inte läsa utlysningarna för krets {Region}.", regionId);
                calls = new();
            }
            foreach (var c in calls)
            {
                var own = c.RegionId == regionId;
                var published = c.CompetitionId is > 0 && idx.CompetitionRegion.ContainsKey(c.CompetitionId.Value);
                var status = HpskSite.Services.CompetitionCalls.CompetitionCallRules.CalendarStatus(c, planning, own, viewerIsAdmin, viewerManagesCalls && own, published);
                if (status == null) continue;
                var rinfo = idx.Regions.GetValueOrDefault(c.RegionId);
                var awarded = status == KretsCalendarStatus.Utsedd;
                list.Add(new KretsCalendarEntry
                {
                    Kind = "call", Id = c.Id, Name = c.Name, Date = c.CompetitionDate!.Value,
                    Discipline = ActivityDiscipline.Canonical(c.Discipline ?? ""), DisciplineLabel = ActivityDiscipline.Label(c.Discipline ?? ""),
                    Level = c.Level,
                    Organiser = c.AwardedClubId is > 0 ? idx.ClubName.GetValueOrDefault(c.AwardedClubId.Value, "") : (awarded ? "" : (rinfo?.Name ?? "")),
                    Place = awarded ? "Detaljer kommer" : "",
                    Status = status, StatusLabel = KretsCalendarStatus.Label(status),
                    RegionCode = rinfo?.Code ?? "", RegionName = rinfo?.Name ?? "",
                    IsNeighbour = !own
                });
            }

            // Rikstävlingen (hemortens banor): EN rad för hela tävlingen, aldrig en per klubbs värdtävling (de är dolda ur List()).
            // Gäller alla kretsar; siffran är klubbarna i den krets som tittar. En period, så den tar och ger inga krockar.
            List<HpskSite.Services.Competitions.NationalCalendarSource.Item> nationals;
            try { nationals = _national.Range(from, to).ToList(); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kretskalendern kunde inte läsa rikstävlingen.");
                nationals = new();
            }
            foreach (var n in nationals)
            {
                var inRegion = n.HostClubIds.Count(id => idx.ClubRegion.TryGetValue(id, out var code) && code.Equals(region.Code, StringComparison.OrdinalIgnoreCase));
                list.Add(new KretsCalendarEntry
                {
                    Kind = "national", Id = n.National.Id,
                    Name = HpskSite.Services.Competitions.NationalCalendarSource.Title(n.National, inRegion),
                    Date = n.National.PeriodStart!.Value, EndDate = n.National.PeriodEnd,
                    Discipline = ActivityDiscipline.Canonical(n.National.Discipline), DisciplineLabel = ActivityDiscipline.Label(n.National.Discipline),
                    Organiser = "Rikstävling", Place = "På klubbarnas egna banor", Url = n.Url,
                    Status = KretsCalendarStatus.Tavling, StatusLabel = KretsCalendarStatus.Label(KretsCalendarStatus.Tavling),
                    RegionCode = "", RegionName = "Hela landet"
                });
            }

            // Kretsens egna händelser (möten, utbildningar).
            // Indexet delas och byggs för alla, så händelsens synlighet prövas här: tittarens nivå avgör (SiteAccess.CanSee): utloggad ser bara Alla,
            // inloggad även Inloggade, kretsmedlem även Medlemmar, kretsstyrelsen även Styrelse och admin allt.
            foreach (var e in idx.Events.Where(e => e.RegionId == regionId
                && HpskSite.Services.SitePages.SiteAccess.CanSee(e.ReadVisibility, viewer)))
            {
                var end = (e.EndDate ?? e.Date).Date;
                if (end < from.Date || e.Date.Date > to.Date) continue;
                list.Add(new KretsCalendarEntry
                {
                    Kind = "event", Id = e.Id, Name = e.Name, Date = e.Date, EndDate = e.EndDate,
                    Place = e.Venue, Url = e.Url, Organiser = region.Name,
                    Status = KretsCalendarStatus.Handelse, StatusLabel = KretsCalendarStatus.Label(KretsCalendarStatus.Handelse),
                    RegionCode = region.Code, RegionName = region.Name
                });
            }

            // Förbundets stomprogram — bakgrund och krockkälla, för alla kretsar.
            List<StomprogramItem> fixedDates;
            try { fixedDates = planning ? _stomprogram.Range(from.Date, to.Date) : new(); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kretskalendern kunde inte läsa stomprogrammet.");
                fixedDates = new();
            }
            foreach (var s in fixedDates)
            {
                list.Add(new KretsCalendarEntry
                {
                    Kind = "stomprogram", Id = s.Id, Name = s.Name, Date = s.StartDate, EndDate = s.EndDate,
                    Discipline = s.Discipline ?? "", DisciplineLabel = StomprogramDisciplines.Label(s.Discipline), IsPeriod = s.IsPeriod,
                    Organiser = "Förbundet", Place = s.Note ?? "",
                    Status = KretsCalendarStatus.Stomprogram, StatusLabel = KretsCalendarStatus.Label(KretsCalendarStatus.Stomprogram),
                    RegionCode = "", RegionName = "Förbundet"
                });
            }

            KretsCalendarConflicts.Mark(list);
            if (!planning) foreach (var e in list) e.Conflicts.Clear();
            return list.OrderBy(e => e.Date).ThenBy(e => e.IsNeighbour).ThenBy(e => e.Name).ToList();
        }

        public record ChampionshipRow(int Id, string Name, DateTime Date, string DisciplineLabel, string Venue, string Organiser);

        /// <summary>
        /// Kretsens kretsmästerskap ett år — Förbundets instruktion säger att kretsen för in dem på
        /// sammanställningen, så att Förbundet kan undvika krockar i rikskalendern.
        /// </summary>
        public List<ChampionshipRow> Kretsmasterskap(int regionId, int year)
        {
            var idx = GetIndex();
            var r = idx.Regions.GetValueOrDefault(regionId);
            if (r == null) return new();
            return idx.Competitions
                .Where(c => c.Scope == CompetitionScopeHelper.Kretsmasterskap && c.Date.Year == year
                            && c.RegionCode.Equals(r.Code, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.Date)
                .Select(c => new ChampionshipRow(c.Id, c.Name, c.Date, ActivityDiscipline.Label(c.Discipline), c.Venue,
                    c.ClubId > 0 ? idx.ClubName.GetValueOrDefault(c.ClubId, "") : r.Name))
                .ToList();
        }

        /// <summary>Töm indexet — efter att en tävling skapats ur en ansökan ska kalendern visa den genast.</summary>
        public void Invalidate()
        {
            _caches.RuntimeCache.Clear(CacheKey);
            HpskSite.Services.Hosting.CacheSignals.Notify(HpskSite.Services.Hosting.CacheSignals.KretsCalendar);
        }

        // ── Indexet ─────────────────────────────────────────────────────────────────────────

        private Index GetIndex()
            => _caches.RuntimeCache.GetCacheItem(CacheKey, BuildIndex, TimeSpan.FromSeconds(60)) ?? new Index();

        private Index BuildIndex()
        {
            var idx = new Index();
            try
            {
                using var cref = _contextFactory.EnsureUmbracoContext();
                var content = cref.UmbracoContext.Content;
                var root = content?.GetAtRoot().FirstOrDefault();
                if (root == null) return idx;

                foreach (var r in root.Children().Where(c => c.ContentType.Alias == "regionalPage"))
                {
                    var code = r.Value<string>("regionCode") ?? "";
                    idx.Regions[r.Id] = new RegionInfo(r.Id, code, r.Value<string>("regionName") ?? r.Name ?? code, r.Url(), r.Value<string>("area") ?? "");

                    foreach (var club in r.Descendants().Where(d => d.ContentType.Alias == "club"))
                    {
                        idx.ClubRegion[club.Id] = code;
                        idx.ClubName[club.Id] = club.Value<string>("clubName") ?? club.Name ?? "";
                    }
                    // Kretsens egna händelser genom händelselagringen (sajtstrukturen fas 2a).
                    foreach (var ev in _events.ListForOwner(r.Id, HpskSite.Services.Events.EventViewer.System))
                    {
                        if (ev.StartsAt is not { } d) continue;
                        idx.Events.Add(new EventRow(r.Id, ev.Id, ev.DisplayName,
                            d, ev.EndsAt, ev.Venue, ev.Url, ev.ReadVisibility));
                    }
                }

                // Klubbar som inte ligger under en krets i trädet men bär regionalFederation.
                foreach (var club in root.Descendants().Where(d => d.ContentType.Alias == "club" && !idx.ClubRegion.ContainsKey(d.Id)))
                {
                    var code = club.Value<string>("regionalFederation") ?? "";
                    if (string.IsNullOrEmpty(code)) continue;
                    idx.ClubRegion[club.Id] = code;
                    idx.ClubName[club.Id] = club.Value<string>("clubName") ?? club.Name ?? "";
                }

                // Tävlingarna genom tävlingslagringen (C3-planen S3); noden bara för adressen.
                foreach (var c in _competitions.List())
                {
                    var clubId = c.ClubId;
                    var regionCode = c.RegionalFederation ?? "";
                    if (string.IsNullOrEmpty(regionCode) && clubId > 0) idx.ClubRegion.TryGetValue(clubId, out regionCode);
                    // ⚠️ En serieomgång utan egen värd ÄRVER seriens krets (som i kretsavgiften).
                    if (string.IsNullOrEmpty(regionCode) && c.SeriesId is int sid)
                        regionCode = _series.Get(sid)?.RegionalFederation ?? "";
                    // Var tävlingen VISAS avgör tävlingsnivån: ett SM utan kretsvärd (eller med en klubb som arrangör) når hela landet.
                    var effLevel = CompetitionReach.LevelOf(c.CompetitionLevel, c.CompetitionScope, c.IsClubOnly, clubId > 0, !string.IsNullOrEmpty(regionCode));
                    var reach = CompetitionReach.ReachOf(effLevel, regionCode, idx.Regions.Values.Select(rg => (rg.Code, (string?)rg.Area)));
                    if (string.IsNullOrEmpty(regionCode) && reach != CompetitionReach.Nationwide) continue;

                    var realDate = c.CompetitionDate;
                    var realEnd = c.CompetitionEndDate;
                    var name = c.CompetitionName ?? c.Name ?? "";
                    // Every competition, active or not, for CompetitionRegion (the review gate) — den behöver en krets.
                    if (!string.IsNullOrEmpty(regionCode))
                        idx.CompetitionRegion[c.Id] = new CompetitionRegionInfo(c.Id, regionCode ?? "", realDate, realEnd, name);

                    if (realDate is null) continue;
                    if (!c.IsVisible) continue;
                    idx.Competitions.Add(new CompRow(
                        c.Id,
                        name,
                        realDate.Value,
                        realEnd,
                        ActivityDiscipline.Canonical(c.CompetitionType),
                        CompetitionLevel.Normalize(c.CompetitionLevel),
                        CompetitionScopeHelper.NormalizeScopeValue(c.CompetitionScope),
                        clubId,
                        regionCode ?? "",
                        c.IsClubOnly,
                        _links.Url(c.Id), // C3-planen §5d: utan nod
                        c.Venue ?? "",
                        reach));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kretskalenderns index kunde inte byggas.");
            }
            return idx;
        }

        private static string SafeUrl(IPublishedContent c)
        {
            try { return c.CompetitionUrl(); } catch { return c.Url(); }
        }
    }
}
