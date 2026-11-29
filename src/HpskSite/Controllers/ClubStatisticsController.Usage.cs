using HpskSite.Models;
using HpskSite.Services;
using HpskSite.Services.ClubStats;
using HpskSite.Services.Hosting;
using HpskSite.Services.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Statistik-flikens delar som handlar om HUR klubben använder sajten (2026-11-29): medlemsengagemang med klickbara listor,
    /// användning per funktion, hur klubbens skyttar tävlar och standardmedaljerna.
    ///
    /// <para>Alla ändpunkter går genom <see cref="AccessAsync"/> (klubbadmin eller klubbens styrelse). E-postadresser lämnas
    /// bara ut till klubbadmin — styrelsen ser namnen. Svaren cachas fem minuter per klubb (<c>force=true</c> hoppar över
    /// cachen); cachen innehåller aldrig något som beror på VEM som frågar.</para>
    ///
    /// <para>Populationen är densamma som på resten av fliken: klubbens godkända medlemmar med klubben som HUVUDklubb.
    /// "Tävlar för" räknas på anmälan (<see cref="Services.Registrations.MemberStart.ClubId"/>), inte på huvudklubben.</para>
    /// </summary>
    public partial class ClubStatisticsController
    {
        private const int ListLimit = 500;
        private const string NoAccess = "Access denied";

        private List<ClubRosterEntry> Roster(int clubId)
            => HttpContext.RequestServices.GetRequiredService<ClubRosterService>()
                .Active(clubId).Where(m => m.IsApproved && m.IsPrimary).ToList();

        private object Cached(string key, bool force, Func<object> build)
        {
            if (!force && _memoryCache.TryGetValue(key, out object? cached) && cached != null) return cached;
            var data = build();
            _memoryCache.Set(key, data, TimeSpan.FromMinutes(5));
            return data;
        }

        // ── Medlemsengagemang ────────────────────────────────────────────────────────────────

        [HttpGet]
        [InCodeAuth("AccessAsync: klubbadmin för klubben, eller aktiv styrelseledamot i klubben (BoardWorkAccess)")]
        public async Task<IActionResult> GetClubEngagement(int clubId, bool force = false)
        {
            var access = await AccessAsync(clubId);
            if (!access.View) return Json(new { success = false, message = NoAccess });
            try
            {
                var data = Cached($"club_engagement_{clubId}", force, () =>
                {
                    var now = DateTime.UtcNow;
                    var nowLocal = DateTime.Now;
                    var seen = _activity.GetAll();
                    var counts = new int[4];
                    int never = 0, newNever = 0;
                    var members = Roster(clubId);
                    foreach (var m in members)
                    {
                        DateTime? last = seen.TryGetValue(m.MemberId, out var s) ? s.Any : null;
                        counts[(int)ClubStatsRules.BucketOf(last, now)]++;
                        if (ClubStatsRules.NeverLoggedIn(last)) never++;
                        if (ClubStatsRules.NewAndNeverLoggedIn(last, m.CreateDate, nowLocal)) newNever++;
                    }
                    return new
                    {
                        total = members.Count,
                        active = counts[(int)EngagementBucket.Active],
                        occasional = counts[(int)EngagementBucket.Occasional],
                        rare = counts[(int)EngagementBucket.Rare],
                        dormant = counts[(int)EngagementBucket.Dormant],
                        never,
                        newNotLoggedIn = newNever
                    };
                });
                return Json(new { success = true, data, canEmail = access.Admin });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbens medlemsengagemang kunde inte byggas (klubb {ClubId})", clubId);
                return Json(new { success = false, message = "Fel vid hämtning av engagemang." });
            }
        }

        /// <summary>
        /// Medlemmarna i en av engagemangets grupper. Namn och datum till alla som får se fliken; <c>email</c> bara till klubbadmin.
        /// </summary>
        [HttpGet]
        [InCodeAuth("AccessAsync: klubbadmin för klubben, eller aktiv styrelseledamot i klubben (BoardWorkAccess); e-post bara för klubbadmin")]
        public async Task<IActionResult> GetClubEngagementList(int clubId, string bucket)
        {
            var access = await AccessAsync(clubId);
            if (!access.View) return Json(new { success = false, message = NoAccess });
            if (string.IsNullOrEmpty(bucket) || !ClubStatsRules.BucketKeys.Contains(bucket))
                return Json(new { success = false, message = "Okänd grupp." });
            try
            {
                var now = DateTime.UtcNow;
                var nowLocal = DateTime.Now;
                var seen = _activity.GetAll();
                var rows = Roster(clubId)
                    .Select(m => new { m, last = seen.TryGetValue(m.MemberId, out var s) ? s.Any : (DateTime?)null })
                    .Where(x => bucket switch
                    {
                        "never" => ClubStatsRules.NeverLoggedIn(x.last),
                        "newNotLoggedIn" => ClubStatsRules.NewAndNeverLoggedIn(x.last, x.m.CreateDate, nowLocal),
                        _ => ClubStatsRules.KeyOf(ClubStatsRules.BucketOf(x.last, now)) == bucket
                    })
                    .ToList();

                var ordered = bucket is "never" or "newNotLoggedIn"
                    ? rows.OrderByDescending(x => x.m.CreateDate).ThenBy(x => x.m.Name).ToList()
                    : rows.OrderByDescending(x => x.last ?? DateTime.MinValue).ThenBy(x => x.m.Name).ToList();

                var list = ordered.Take(ListLimit).Select(x =>
                {
                    DateTime? lastLocal = x.last.HasValue ? SwedishTime.FromUtc(x.last.Value) : null;
                    return new
                    {
                        memberId = x.m.MemberId,
                        name = x.m.Name,
                        since = x.m.CreateDate.ToString("yyyy-MM-dd"),
                        lastSeen = lastLocal?.ToString("yyyy-MM-dd"),
                        ago = ClubStatsRules.AgoText(lastLocal, nowLocal),
                        email = access.Admin ? x.m.Email : null
                    };
                }).ToList();

                return Json(new { success = true, total = ordered.Count, truncated = ordered.Count > ListLimit, canEmail = access.Admin, rows = list });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbens medlemslista kunde inte byggas (klubb {ClubId}, grupp {Bucket})", clubId, bucket);
                return Json(new { success = false, message = "Fel vid hämtning av listan." });
            }
        }

        // ── Användning per funktion ──────────────────────────────────────────────────────────

        [HttpGet]
        [InCodeAuth("AccessAsync: klubbadmin för klubben, eller aktiv styrelseledamot i klubben (BoardWorkAccess)")]
        public async Task<IActionResult> GetClubUsage(int clubId, bool force = false)
        {
            if (!(await AccessAsync(clubId)).View) return Json(new { success = false, message = NoAccess });
            try
            {
                var data = Cached($"club_usage_{clubId}", force, () => BuildUsage(clubId));
                return Json(new { success = true, data });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbens användningsstatistik kunde inte byggas (klubb {ClubId})", clubId);
                return Json(new { success = false, message = "Fel vid hämtning av användning." });
            }
        }

        private object BuildUsage(int clubId)
        {
            var ids = Roster(clubId).Select(m => m.MemberId).ToList();
            var total = ids.Count;
            var since = DateTime.Now.AddDays(-30);
            var sinceUtc = DateTime.UtcNow.AddDays(-30);
            var items = new List<(string Key, string Label, int Count)>();

            void Add(string key, string label, Func<int> count)
            {
                // En tabell som saknas eller ett fel i EN källa får aldrig fälla hela kortet — källan utelämnas och loggas.
                try { items.Add((key, label, count())); }
                catch (Exception ex) { _logger.LogWarning(ex, "Användningsstatistiken: {Key} kunde inte räknas (klubb {ClubId})", key, clubId); }
            }

            using var db = _databaseFactory.CreateDatabase();
            Add("training", "Loggar träning",
                () => DistinctMembers(db, "TrainingScores", "TrainingDate >= @0", ids, since).Count);
            Add("eventSignups", "Anmäler sig till händelser",
                () => DistinctMembers(db, "ClubEventParticipant", "SignedUpAt >= @0 AND CancelledAt IS NULL", ids, since).Count);
            Add("attendance", "Närvaro på händelser",
                () => DistinctMembers(db, "ClubEventParticipant", "AttendanceStatus = 'Present' AND RecordedAt >= @0", ids, since).Count);
            Add("reactions", "Reagerar på nyheter",
                () => DistinctMembers(db, "SitePostReaction", "CreatedDate >= @0", ids, since).Count);
            Add("competitions", "Anmäler sig till tävlingar",
                () => ClubStatsRules.StartsForClub(_registrations.StartsForMembers(ids), clubId)
                        .Where(s => s.RegistrationDate >= since).Select(s => s.MemberId).Distinct().Count());
            Add("tutorials", "Ser instruktionsfilmer",
                () => DistinctMembers(db, "MemberTutorialWatch", "LastWatchedUtc >= @0", ids, sinceUtc).Count);

            // Beröm: senaste hela veckans tränande mot de 25 veckorna före. Unika per vecka kan inte summeras över delar, så
            // en klubb med fler än 1 000 medlemmar (en IN-lista) hoppar över berömmet hellre än att visa fel tal.
            object? praise = null;
            try
            {
                if (ids.Count > 0 && ids.Count <= 1000)
                {
                    var today = DateTime.Today;
                    var thisMonday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                    var start = thisMonday.AddDays(-7 * 26);
                    var inList = string.Join(",", ids.Select((_, i) => "@" + (i + 2)));
                    var args = new object[] { start, thisMonday }.Concat(ids.Cast<object>()).ToArray();
                    var rows = db.Fetch<WeekRow>(
                        $@"SELECT DATEDIFF(day, @0, TrainingDate) / 7 AS W, COUNT(DISTINCT MemberId) AS C
                           FROM TrainingScores
                           WHERE TrainingDate >= @0 AND TrainingDate < @1 AND MemberId IN ({inList})
                           GROUP BY DATEDIFF(day, @0, TrainingDate) / 7", args);
                    var byWeek = rows.ToDictionary(r => r.W, r => r.C);
                    var weekly = Enumerable.Range(0, 26).Select(w => byWeek.GetValueOrDefault(w, 0)).ToList();
                    var p = ClubStatsRules.TrainingPraise(weekly);
                    if (p.Praise) praise = new { last = p.Last, previousBest = p.PreviousBest };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Berömmet för träning kunde inte räknas (klubb {ClubId})", clubId);
            }

            return new
            {
                total,
                items = items.OrderByDescending(i => i.Count).ThenBy(i => i.Label, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), false))
                    .Select(i => new { key = i.Key, label = i.Label, count = i.Count, pct = total == 0 ? 0 : (int)Math.Round(i.Count * 100.0 / total) })
                    .ToList(),
                praise
            };
        }

        /// <summary>Unika medlemmar i <paramref name="ids"/> med en rad i <paramref name="table"/> som uppfyller <paramref name="where"/> (parametrar @0.. = <paramref name="args"/>). IN-listan delas i portioner om 1 000.</summary>
        private static HashSet<int> DistinctMembers(NPoco.IDatabase db, string table, string where, IReadOnlyCollection<int> ids, params object[] args)
        {
            var set = new HashSet<int>();
            foreach (var chunk in ids.Chunk(1000))
            {
                var inList = string.Join(",", chunk.Select((_, i) => "@" + (args.Length + i)));
                set.UnionWith(db.Fetch<int>(
                    $"SELECT DISTINCT MemberId FROM {table} WHERE {where} AND MemberId IN ({inList})",
                    args.Concat(chunk.Cast<object>()).ToArray()));
            }
            return set;
        }

        // ── Klubbens skyttar tävlar ──────────────────────────────────────────────────────────

        [HttpGet]
        [InCodeAuth("AccessAsync: klubbadmin för klubben, eller aktiv styrelseledamot i klubben (BoardWorkAccess)")]
        public async Task<IActionResult> GetClubCompetitionShooters(int clubId, bool force = false)
        {
            if (!(await AccessAsync(clubId)).View) return Json(new { success = false, message = NoAccess });
            try
            {
                var data = Cached($"club_comp_shooters_{clubId}", force, () => BuildCompetitionShooters(clubId));
                return Json(new { success = true, data });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbens skyttestatistik för tävlingar kunde inte byggas (klubb {ClubId})", clubId);
                return Json(new { success = false, message = "Fel vid hämtning av tävlingsstatistik." });
            }
        }

        private object BuildCompetitionShooters(int clubId)
        {
            var today = DateTime.Today;
            var yearStart = new DateTime(today.Year, 1, 1);
            var ids = Roster(clubId).Select(m => m.MemberId).ToList();
            var starts = ClubStatsRules.StartsForClub(_registrations.StartsForMembers(ids), clubId).ToList();

            // Tävlingarna slås upp EN gång, och bara de som en anmälan pekar på. Ett dolt utkast räknas aldrig.
            var comps = _competitions.GetMany(starts.Select(s => s.CompetitionId).Distinct().ToList())
                .Where(kv => !kv.Value.IsDraft)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            DateTime? DateOf(int competitionId) => comps.TryGetValue(competitionId, out var c) ? c.CompetitionDate : null;

            // "Tävlat" = en tävling i år som redan hållits.
            var held = starts.Where(s => DateOf(s.CompetitionId) is { } d && d >= yearStart && d.Date <= today).ToList();

            string Host(HpskSite.Models.Competitions.CompetitionInfo c)
            {
                if (c.ClubId == clubId) return "Egna klubben";
                if (c.ClubId > 0)
                {
                    if (_umbracoContextAccessor.TryGetUmbracoContext(out var ctx) && ctx.Content?.GetById(c.ClubId) is { } node)
                        return node.Name;
                    return "Annan klubb";
                }
                return "Kretsen eller förbundet";
            }

            var top = held.GroupBy(s => s.CompetitionId)
                .Select(g => new { c = comps[g.Key], shooters = g.Select(s => s.MemberId).Distinct().Count() })
                .OrderByDescending(x => x.shooters).ThenByDescending(x => x.c.CompetitionDate)
                .Take(5)
                .Select(x => new { name = x.c.DisplayName, host = Host(x.c), shooters = x.shooters })
                .ToList();

            // Disciplinen med tävlingstypens visningsnamn ("Magnum Precision" och "MagnumPrecision" förekommer båda lagrade).
            string Discipline(HpskSite.Models.Competitions.CompetitionInfo c)
                => string.IsNullOrWhiteSpace(c.CompetitionType) ? "Okänd"
                    : (HpskSite.Models.CompetitionTypes.GetFuzzy(c.CompetitionType)?.Name ?? c.CompetitionType!);

            var byDiscipline = held.GroupBy(s => Discipline(comps[s.CompetitionId]))
                .Select(g => new { discipline = g.Key, shooters = g.Select(s => s.MemberId).Distinct().Count() })
                .OrderByDescending(x => x.shooters).ThenBy(x => x.discipline)
                .ToList();

            var shooters = held.Select(s => s.MemberId).Distinct().Count();
            return new
            {
                year = today.Year,
                members = ids.Count,
                shooters,
                shootersPct = ids.Count == 0 ? 0 : (int)Math.Round(shooters * 100.0 / ids.Count),
                starts = held.Count,
                firstTimers = ClubStatsRules.FirstTimers(starts, DateOf, yearStart, today),
                topCompetitions = top,
                byDiscipline
            };
        }

        // ── Standardmedaljer ─────────────────────────────────────────────────────────────────

        [HttpGet]
        [InCodeAuth("AccessAsync: klubbadmin för klubben, eller aktiv styrelseledamot i klubben (BoardWorkAccess)")]
        public async Task<IActionResult> GetClubMedals(int clubId, int? year, bool force = false)
        {
            if (!(await AccessAsync(clubId)).View) return Json(new { success = false, message = NoAccess });
            var thisYear = DateTime.Now.Year;
            var y = year ?? thisYear;
            if (y < 2000 || y > thisYear) return Json(new { success = false, message = "Ogiltigt år." });
            try
            {
                var key = $"club_medals_{clubId}_{y}";
                object data;
                if (!force && _memoryCache.TryGetValue(key, out object? cached) && cached != null) data = cached;
                else
                {
                    var ledger = HttpContext.RequestServices.GetRequiredService<StandardMedalLedgerService>();
                    var awards = await ledger.GetAwardsForYearAsync(y);
                    var ids = Roster(clubId).Select(m => m.MemberId).ToHashSet();
                    var rows = ClubStatsRules.MedalsByDiscipline(awards, ids, StandardMedals.DisciplineDisplayName);
                    var points = ClubStatsRules.Points(rows);
                    data = new
                    {
                        year = y,
                        years = new[] { thisYear, thisYear - 1 },
                        brons = rows.Sum(r => r.Brons), bronsUnverified = rows.Sum(r => r.BronsUnverified),
                        silver = rows.Sum(r => r.Silver), silverUnverified = rows.Sum(r => r.SilverUnverified),
                        points = points.Verified, pointsUnverified = points.Unverified,
                        rows = rows.Select(r => new
                        {
                            discipline = r.DisciplineName,
                            brons = r.Brons, bronsUnverified = r.BronsUnverified,
                            silver = r.Silver, silverUnverified = r.SilverUnverified,
                            members = r.Members
                        }).ToList()
                    };
                    _memoryCache.Set(key, data, TimeSpan.FromMinutes(5));
                }
                return Json(new { success = true, data });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Klubbens standardmedaljer kunde inte byggas (klubb {ClubId}, år {Year})", clubId, y);
                return Json(new { success = false, message = "Fel vid hämtning av standardmedaljer." });
            }
        }

        private sealed class WeekRow { public int W { get; set; } public int C { get; set; } }
    }
}
