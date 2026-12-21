using System.Globalization;
using HpskSite.Models;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Scoping;
using Umbraco.Extensions;

namespace HpskSite.Services
{
    /// <summary>
    /// Builds the cached, login-independent data for the "Det här händer" feed: upcoming competitions
    /// + club events (Umbraco content) and ongoing/upcoming träningsmatcher (SQL), bucketed into rolling
    /// windows and tagged with region + masking metadata. One content traversal + one DB query per build;
    /// cached for a few minutes so the public home page stays cheap. Masking/region filtering is applied
    /// later, per-request, in the view — this layer never decides who sees what.
    /// </summary>
    public class WhatsHappeningService
    {
        private readonly IUmbracoContextFactory _umbracoContextFactory;
        private readonly IScopeProvider _scopeProvider;
        private readonly ILogger<WhatsHappeningService> _logger;
        private readonly AppCaches _appCaches;
        private readonly IServiceScopeFactory _scopeFactory;

        private const string CacheKey = "WhatsHappening:Data:v1";
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
        private const int HorizonDays = 31;

        public WhatsHappeningService(
            IUmbracoContextFactory umbracoContextFactory,
            IScopeProvider scopeProvider,
            AppCaches appCaches,
            ILogger<WhatsHappeningService> logger,
            IServiceScopeFactory scopeFactory)
        {
            _umbracoContextFactory = umbracoContextFactory;
            _scopeProvider = scopeProvider;
            _appCaches = appCaches;
            _logger = logger;
            _scopeFactory = scopeFactory;
        }

        public WhatsHappeningData GetData()
            => _appCaches.RuntimeCache.GetCacheItem(CacheKey, Build, CacheTtl) ?? new WhatsHappeningData();

        /// <summary>Drop the cached aggregate so the next request rebuilds it (used after seeding/edits).</summary>
        public void ClearCache()
        {
            ClearLocal();
            HpskSite.Services.Hosting.CacheSignals.Notify(HpskSite.Services.Hosting.CacheSignals.WhatsHappening);
        }

        /// <summary>Tömmer bara den här instansens cache (anropas av cachesignalen — skalplanen D4).</summary>
        public void ClearLocal() => _appCaches.RuntimeCache.ClearByKey(CacheKey);

        private WhatsHappeningData Build()
        {
            var data = new WhatsHappeningData { GeneratedAt = DateTime.Now };
            var today = DateTime.Today;
            var horizon = today.AddDays(HorizonDays);

            // clubId -> (display name, region code); reused for competitions, club events and matches.
            var clubInfo = new Dictionary<int, (string Name, string Region)>();
            var regionByCode = new Dictionary<string, WhatsHappeningRegion>(StringComparer.OrdinalIgnoreCase);
            string tmBase = "/traningsmatch/";

            // ---------- one content traversal ----------
            using (var cref = _umbracoContextFactory.EnsureUmbracoContext())
            {
                var content = cref.UmbracoContext.Content;
                if (content == null) return data;

                var all = content.GetAtRoot().SelectMany(r => r.DescendantsOrSelf()).ToList();

                foreach (var node in all)
                {
                    switch (node.ContentType.Alias)
                    {
                        case "club":
                            clubInfo[node.Id] = (
                                node.Value<string>("clubName") ?? node.Name ?? "",
                                node.Value<string>("regionalFederation") ?? "");
                            break;
                        case "regionalPage":
                            var code = node.Value<string>("regionCode") ?? "";
                            if (!string.IsNullOrWhiteSpace(code))
                                regionByCode[code] = new WhatsHappeningRegion
                                {
                                    Code = code,
                                    Name = node.Value<string>("regionName") ?? node.Name ?? code,
                                    Url = node.Url(),
                                    Area = node.Value<string>("area") ?? ""
                                };
                            break;
                    }
                }

                // ⚠️ Sidan slås upp på dokumenttypen, aldrig på adressdelen: en tävling som heter
                // "Träningsmatch" har också segmentet "traningsmatch", och då pekade varje matchlänk i
                // flödet på den tävlingen (felrapport 2026-10-15, Älmhults PK).
                var tmNode = all.FirstOrDefault(n => n.ContentType.Alias == "trainingMatch");
                if (tmNode != null) tmBase = tmNode.Url();

                // club counts per region
                foreach (var ci in clubInfo.Values)
                    if (!string.IsNullOrWhiteSpace(ci.Region) && regionByCode.TryGetValue(ci.Region, out var r))
                        r.ClubCount++;

                string RegionName(string regionCode) =>
                    regionByCode.TryGetValue(regionCode, out var r) ? r.Name : regionCode;

                // competitions
                // Tävlingarna ur tävlingslagringen (C3-planen S3); noden bara för adressen.
                // ⚠️ Tjänsten är en singleton och lagringen är scoped — hämta den ur ett eget scope, inne i
                // EnsureUmbracoContext så att den publicerade läsningen har en kontext.
                using var storeScope = _scopeFactory.CreateScope();
                var competitionStore = storeScope.ServiceProvider.GetRequiredService<HpskSite.Services.Competitions.ICompetitionStore>();
                var competitionLinks = storeScope.ServiceProvider.GetRequiredService<HpskSite.Services.Competitions.CompetitionLinks>();
                foreach (var node in competitionStore.List())
                {
                    if (!node.IsVisible) continue;

                    var date = node.CompetitionDate;
                    if (date == null || date.Value.Date < today || date.Value.Date > horizon) continue;

                    var clubId = node.ClubId;
                    var isClubOnly = node.IsClubOnly;
                    var regionCode = "";
                    var clubName = "";
                    if (clubId > 0 && clubInfo.TryGetValue(clubId, out var ci)) { regionCode = ci.Region; clubName = ci.Name; }
                    if (string.IsNullOrWhiteSpace(regionCode)) regionCode = node.RegionalFederation ?? "";

                    // Var tävlingen VISAS avgör tävlingsnivån, inte arrangören: ett SM som en enda klubb arrangerar syns i hela landet.
                    var level = HpskSite.CompetitionTypes.Common.CompetitionReach.LevelOf(node.CompetitionLevel, node.CompetitionScope,
                        isClubOnly, clubId > 0, !string.IsNullOrWhiteSpace(regionCode));
                    var reach = HpskSite.CompetitionTypes.Common.CompetitionReach.ReachOf(level, regionCode,
                        regionByCode.Values.Select(rg => (rg.Code, (string?)rg.Area)));

                    // competitionType may be a content-picker (IPublishedContent) OR a plain string
                    // (FlexibleDropdown / textstring storing the discipline name, e.g. "Precision").
                    // Read untyped + type-switch — Value<string>() would throw on a FlexibleDropdown.
                    var discipline = node.CompetitionType ?? "";
                    if (string.IsNullOrWhiteSpace(discipline)) discipline = "Tävling";

                    data.Items.Add(new FeedItem
                    {
                        Source = FeedSource.Competition,
                        Start = date.Value,
                        Window = WindowFor(date.Value, today),
                        ShowTime = false,
                        RegionCode = regionCode,
                        RegionName = RegionName(regionCode),
                        Reach = reach,
                        Masked = isClubOnly,
                        // Bärs vidare så vyn kan avgöra om just den här besökaren får
                        // öppna raden — en klubbintern tävling är bara klickbar för
                        // klubbens egna medlemmar (eller en krets-/sajtadmin).
                        ClubId = clubId,
                        SourceLabel = "Tävling",
                        TypeLabel = discipline,
                        MaskedTypeLabel = discipline,
                        Title = node.CompetitionName ?? node.Name ?? "",
                        ClubName = clubName,
                        Venue = node.Venue ?? "",
                        Url = competitionLinks.Url(node.Id)
                    });
                }

                // Rikstävlingen (hemortens banor): EN rad för hela tävlingen, aldrig en per klubbs värdtävling (de ligger utanför List()).
                // Pågår perioden visas raden från i dag; den hör till hela landet (ingen krets, ingen klubb).
                try
                {
                    var nationalSource = storeScope.ServiceProvider.GetRequiredService<HpskSite.Services.Competitions.NationalCalendarSource>();
                    foreach (var n in nationalSource.Range(today, horizon))
                    {
                        var start = n.National.PeriodStart!.Value.Date > today ? n.National.PeriodStart.Value.Date : today;
                        data.Items.Add(new FeedItem
                        {
                            Source = FeedSource.Competition,
                            Start = start,
                            Window = WindowFor(start, today),
                            ShowTime = false,
                            RegionCode = "",
                            RegionName = "",
                            Reach = HpskSite.CompetitionTypes.Common.CompetitionReach.Nationwide,   // rikstävlingen hör till hela landet
                            Masked = false,
                            ClubId = 0,
                            SourceLabel = "Rikstävling",
                            TypeLabel = n.National.Discipline,
                            MaskedTypeLabel = n.National.Discipline,
                            Title = n.National.Name,
                            ClubName = "",
                            Venue = "På klubbarnas egna banor",
                            Url = n.Url
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Det här händer: rikstävlingen kunde inte läsas.");
                }

                // club events (always masked for anonymous)
                // Genom händelselagringen (sajtstrukturen fas 2a). Tjänsten är singleton och lagringen
                // scoped, så den löses i ett eget scope — inne i Umbraco-kontexten ovan.
                IReadOnlyList<HpskSite.Models.Events.ClubEventRecord> clubEvents;
                using (var serviceScope = _scopeFactory.CreateScope())
                {
                    clubEvents = serviceScope.ServiceProvider
                        .GetRequiredService<HpskSite.Services.Events.IClubEventStore>()
                        .ListPublishedBetween(today, horizon.AddDays(1), HpskSite.Services.Events.EventViewer.System);   // cachat och delat: synligheten prövas per rad i vyn
                }
                foreach (var ev in clubEvents)
                {
                    if (!ev.IsActive) continue;

                    var date = ev.StartsAt;
                    if (date == null || date.Value.Date < today || date.Value.Date > horizon) continue;

                    // Ägaren = klubben (eller kretsen) som händelsen hör till.
                    var clubId = ev.OwnerId;
                    var regionCode = "";
                    var clubName = "";
                    if (clubInfo.TryGetValue(clubId, out var ci)) { regionCode = ci.Region; clubName = ci.Name; }

                    var eventType = string.IsNullOrEmpty(ev.EventType) ? "Träning" : ev.EventType;

                    data.Items.Add(new FeedItem
                    {
                        Source = FeedSource.ClubEvent,
                        Start = date.Value,
                        Window = WindowFor(date.Value, today),
                        ShowTime = date.Value.TimeOfDay != TimeSpan.Zero,
                        RegionCode = regionCode,
                        RegionName = RegionName(regionCode),
                        Masked = true,
                        ClubId = clubId,
                        SourceLabel = "Klubbhändelse",
                        EventOwnerType = ev.OwnerType,
                        ReadVisibility = ev.ReadVisibility,
                        TypeLabel = eventType,
                        MaskedTypeLabel = NeutralEventLabel(eventType),
                        Title = ev.DisplayName,
                        ClubName = clubName,
                        Venue = ev.Venue,
                        Url = ev.Url
                    });
                }

                // ── Fas B5: klubbarnas träningar (ClubTraining) ───────────────────────────────
                // Läggs in som klubbhändelser med typen Träning, så att flödets regler från fas C
                // gäller oförändrat: träningar i ANDRA klubbar visas inte under krets/hela Sverige,
                // och en utloggad ser inga träningar alls. url "#training-{id}" öppnar
                // träningspanelen (_TrainingPanelModal) i stället för en sida — träningar har ingen.
                // Inställda träningar tas inte med: flödet är "vad händer", och det gör inte de.
                try
                {
                    List<HpskSite.Models.Training.ClubTraining> trainings;
                    using (var tscope = _scopeProvider.CreateScope(autoComplete: true))
                    {
                        trainings = tscope.Database.Fetch<HpskSite.Models.Training.ClubTraining>(
                            "WHERE [Date] >= @0 AND [Date] <= @1 AND IsCancelled = 0", today, horizon);
                    }
                    foreach (var t in trainings)
                    {
                        var start = t.Date;
                        if (!string.IsNullOrEmpty(t.StartTime)
                            && TimeSpan.TryParse(t.StartTime, CultureInfo.InvariantCulture, out var ts))
                            start = t.Date.Add(ts);
                        var regionCode = "";
                        var clubName = "";
                        if (clubInfo.TryGetValue(t.ClubId, out var ci)) { regionCode = ci.Region; clubName = ci.Name; }
                        data.Items.Add(new FeedItem
                        {
                            Source = FeedSource.ClubEvent,
                            Start = start,
                            Window = WindowFor(start, today),
                            ShowTime = !string.IsNullOrEmpty(t.StartTime),
                            RegionCode = regionCode,
                            RegionName = RegionName(regionCode),
                            Masked = true,
                            ClubId = t.ClubId,
                            SourceLabel = "Klubbhändelse",
                            TypeLabel = "Träning",
                            MaskedTypeLabel = NeutralEventLabel("Träning"),
                            Title = t.Name,
                            ClubName = clubName,
                            Venue = t.Venue ?? "",
                            Url = $"#training-{t.Id}"
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Flödet: klubbarnas träningar kunde inte läsas");
                }

                data.Regions = regionByCode.Values
                    .OrderBy(r => r.Name, StringComparer.Create(new CultureInfo("sv-SE"), false))
                    .ToList();
            }

            // ---------- one DB query for träningsmatcher ----------
            try
            {
                List<MatchRow> rows;
                using (var scope = _scopeProvider.CreateScope(autoComplete: true))
                {
                    rows = scope.Database.Fetch<MatchRow>(@"
                        SELECT m.Id, m.MatchName, m.MatchCode, m.StartDate, m.ClubId, m.Discipline,
                               (SELECT COUNT(*) FROM TrainingMatchParticipants p WHERE p.TrainingMatchId = m.Id) AS ParticipantCount
                        FROM TrainingMatches m
                        WHERE m.Status = 'Active'");
                }

                var now = DateTime.Now;
                foreach (var m in rows)
                {
                    var ongoing = m.StartDate == null || m.StartDate.Value <= now;
                    var start = m.StartDate ?? now;
                    if (!ongoing && start.Date > horizon) continue; // future match beyond horizon

                    var regionCode = "";
                    var clubName = "";
                    if (m.ClubId.HasValue && clubInfo.TryGetValue(m.ClubId.Value, out var ci)) { regionCode = ci.Region; clubName = ci.Name; }

                    if (ongoing)
                    {
                        data.OngoingMatchTotal++;
                        if (!string.IsNullOrWhiteSpace(regionCode))
                            data.OngoingMatchCountByRegion[regionCode] =
                                data.OngoingMatchCountByRegion.GetValueOrDefault(regionCode) + 1;
                    }

                    var discipline = string.IsNullOrWhiteSpace(m.Discipline) ? "Precision" : m.Discipline!;

                    data.Items.Add(new FeedItem
                    {
                        Source = FeedSource.TrainingMatch,
                        Start = start,
                        Window = ongoing ? FeedWindow.Now : WindowFor(start, today),
                        ShowTime = !ongoing,
                        IsOngoing = ongoing,
                        RegionCode = regionCode,
                        RegionName = regionByCode.TryGetValue(regionCode, out var rn) ? rn.Name : regionCode,
                        Masked = false, // träningsmatcher are login-gated, not masked
                        ClubId = m.ClubId ?? 0,
                        SourceLabel = "Träningsmatch",
                        TypeLabel = discipline,
                        MaskedTypeLabel = discipline,
                        Title = string.IsNullOrWhiteSpace(m.MatchName) ? "Träningsmatch" : m.MatchName!,
                        ClubName = clubName,
                        Venue = "",
                        Url = $"{tmBase.TrimEnd('/')}/?join={m.MatchCode}",
                        ParticipantCount = m.ParticipantCount
                    });
                }
            }
            catch
            {
                // training-match table unavailable → feed still works with content sources
            }

            data.Items = data.Items.OrderBy(i => i.Start).ToList();
            return data;
        }

        private static FeedWindow WindowFor(DateTime start, DateTime today)
        {
            var d = start.Date;
            if (d < today.AddDays(7)) return FeedWindow.ThisWeek;
            if (d < today.AddDays(14)) return FeedWindow.NextWeek;
            return FeedWindow.ThisMonth;
        }

        private static string NeutralEventLabel(string eventType) => eventType switch
        {
            "Möte" => "Aktivitet",
            "Annat" => "Aktivitet",
            _ => eventType
        };

        private class MatchRow
        {
            public int Id { get; set; }
            public string? MatchName { get; set; }
            public string? MatchCode { get; set; }
            public DateTime? StartDate { get; set; }
            public int? ClubId { get; set; }
            public string? Discipline { get; set; }
            public int ParticipantCount { get; set; }
        }
    }
}
