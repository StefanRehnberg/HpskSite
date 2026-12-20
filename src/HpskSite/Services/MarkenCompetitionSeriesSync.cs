using HpskSite.CompetitionTypes.Common;
using HpskSite.Models;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Cms.Infrastructure.Persistence;
using Umbraco.Extensions;

namespace HpskSite.Services
{
    /// <summary>
    /// Materialises qualifying precision series shot at hosted pistol.nu competitions into
    /// <see cref="MarkenSeries"/>, so that ONE table answers "what guldserier does this shooter have".
    ///
    /// <para>
    /// Before this, a competition series was read live out of <c>PrecisionResultEntry</c> by
    /// <see cref="MarkenCandidateService"/> and existed nowhere else. Two faults followed, both
    /// reported by a club admin on 2026-08-28: the club Guldserie-ligan reads <c>MarkenSeries</c> and
    /// therefore never showed competition series, while the Guldfodring read both sources with no
    /// dedup and counted a hand-submitted competition series twice.
    /// </para>
    ///
    /// <para><b>RECONCILE, don't append.</b> Every sync recomputes what the competition results say and
    /// makes the ledger match — inserting what is missing, updating what changed and deleting rows whose
    /// source result is gone or no longer qualifies. That is what makes late corrections propagate:
    /// results are edited days after a competition, and a one-way "insert on save" hook would leave
    /// guldserier standing on scores that no longer exist. It is also idempotent, so it can run on read
    /// without piling anything up.</para>
    /// </summary>
    public class MarkenCompetitionSeriesSync
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly IUmbracoContextAccessor _umbracoContextAccessor;
        private readonly IMemberService _memberService;
        private readonly ILogger<MarkenCompetitionSeriesSync> _logger;

        private readonly HpskSite.Services.Competitions.ICompetitionStore _competitions;

        public MarkenCompetitionSeriesSync(
            IUmbracoDatabaseFactory databaseFactory,
            IUmbracoContextAccessor umbracoContextAccessor,
            IMemberService memberService,
            ILogger<MarkenCompetitionSeriesSync> logger,
            HpskSite.Services.Competitions.ICompetitionStore competitions)
        {
            _competitions = competitions;
            _databaseFactory = databaseFactory;
            _umbracoContextAccessor = umbracoContextAccessor;
            _memberService = memberService;
            _logger = logger;
        }

        /// <summary>
        /// Elitmärkets brons requirement per series (SHB 5.4). Read from the family definition so the
        /// materialisation bar cannot drift from the rule it exists to serve.
        /// </summary>
        private static int ElitBronsPerSeries =>
            MarkenFamilies.Get(MarkenFamilies.Elit)?.SeriesThreshold?[0] ?? 45;

        /// <summary>
        /// The two result tables a guldserie/snabbserie can be materialised FROM.
        /// <para>
        /// <b>PrecisionResultEntry</b> → precision series, feeding the Guldfodring's precision part and
        /// Elit's precision half. <b>DuellResultEntry</b> → snabbpistol series (snabbpistoltavla, 25 m,
        /// 3 s/shot — confirmed with Stefan 2026-08-28), feeding Elit's SPEED half only. A Duell series
        /// is NOT a tillämpningsserie and therefore does nothing for the Guldfodring's part 2, which SHB
        /// 5.1.1.1 pt 2 defines against the B100 and C30 targets.
        /// </para>
        /// </summary>
        private const string TablePrecision = "PrecisionResultEntry";
        private const string TableDuell = "DuellResultEntry";

        /// <summary>
        /// <b>NationellHelmatchResultEntry</b> → en tävling som bär BÅDA formerna. Nationell helmatch
        /// är tre deltävlingar i en: delmoment A är fyra precisionsserier, delmoment B fyra duellserier
        /// (snabbskjutning) och delmoment C fyra fält-/figurserier.
        ///
        /// ⚠️ Serierna skjuts enligt precisionens respektive duellens regler, på samma tavlor och med
        /// samma tider, och räknas därför som sådana serier — men de låg i en egen tabell och nådde
        /// alltså varken Guldfodringen eller Elit. En skytt som sköt sin bästa precisionsserie för året
        /// i en helmatch fick den inte tillgodoräknad. (Stefan 2026-09-19.)
        ///
        /// Vilka serienummer som är vilket delmoment läses ur <see cref="SeriesSegments"/> — samma
        /// karta som inmatningsremsan ritar och som särskiljningen läser, så gränsen kan inte glida.
        /// Delmoment C är varken precision eller snabbpistol och materialiseras inte alls.
        /// </summary>
        private const string TableNationellHelmatch = "NationellHelmatchResultEntry";

        /// <summary>
        /// <b>SportpistolResultEntry</b> och <b>StandardpistolResultEntry</b> (Stefan 2026-11-27, efter
        /// felrapport från Åmåls PK). Samma form som helmatch: tabellen bär flera sorters serier och
        /// serienumret avgör — <see cref="SeriesSegments.KindOf"/> är den enda kartan.
        /// <list type="bullet">
        /// <item>Sportpistol serie 1–6 = precisionsserier (Guldfordringens del 1, Elits precisionshalva),
        /// serie 7–12 = duellserier (Elits snabbhalva).</item>
        /// <item>Standardpistol serie 1–4 (150 s) = precisionsserier. 20 s och 10 s räknas inte.</item>
        /// </list>
        /// Policy utan SPSF-text: SHB 2026 nämner inte grenarna. Tävlingen måste ha exakt 12 serier.
        /// </summary>
        private const string TableSportpistol = "SportpistolResultEntry";
        private const string TableStandardpistol = "StandardpistolResultEntry";

        /// <summary>
        /// EN lista över källtabellerna — upptäckten av skyttar och läsningen av rader byggs ur den, så att en
        /// glömd tabell inte kan finnas på ett ställe men inte på ett annat (klubbytorna såg annars inte en
        /// skytt som bara skjutit en av de nya grenarna).
        /// </summary>
        private static readonly string[] SourceTables =
            { TablePrecision, TableDuell, TableNationellHelmatch, TableSportpistol, TableStandardpistol };

        /// <summary>
        /// De två nya källorna materialiseras bara från detta år (Stefan 2026-11-27). Märken är enkelriktade
        /// och kan inte dras tillbaka automatiskt, så äldre år tas in först på begäran.
        /// </summary>
        public const int NewSourcesFromYear = 2026;

        /// <summary>Källtabellerna, för spärrtestet mot <see cref="CompetitionResultTables.AllTables"/>.</summary>
        public static IReadOnlyList<string> SourceTableNames => SourceTables;

        private static bool IsNewSource(string table) => table == TableSportpistol || table == TableStandardpistol;

        /// <summary>
        /// Vad märkessystemet gör med en serie ur <paramref name="sourceTable"/>. Precision- och Duell-tabellerna
        /// ger svaret själva; övriga läser serienumret mot <see cref="SeriesSegments"/>. Publik för att kunna
        /// provas direkt.
        /// </summary>
        public static SeriesSegments.MarkenSeriesKind KindOf(string sourceTable, int seriesNumber, int numberOfSeries)
            => sourceTable switch
            {
                TablePrecision => SeriesSegments.MarkenSeriesKind.Precision,
                TableDuell => SeriesSegments.MarkenSeriesKind.Speed,
                TableNationellHelmatch => SeriesSegments.KindOf("NationellHelmatch", seriesNumber, numberOfSeries),
                TableSportpistol => SeriesSegments.KindOf("Sportpistol", seriesNumber, numberOfSeries),
                TableStandardpistol => SeriesSegments.KindOf("Standardpistol", seriesNumber, numberOfSeries),
                _ => SeriesSegments.MarkenSeriesKind.None
            };

        /// <summary>Radens etikett: tävlingens namn, och för de nya grenarna också gren, halva och serienummer.</summary>
        public static string LabelFor(string competitionName, string sourceTable, int seriesNumber, SeriesSegments.MarkenSeriesKind kind)
            => sourceTable switch
            {
                TableSportpistol => $"{competitionName} · Sportpistol, {(kind == SeriesSegments.MarkenSeriesKind.Speed ? "duellhalvan" : "precisionshalvan")}, serie {seriesNumber}",
                TableStandardpistol => $"{competitionName} · Standardpistol, 150 s, serie {seriesNumber}",
                _ => competitionName
            };

        /// <summary>Samma skott i samma ordning (och minst ett skott) — samma regel som vid inskick.</summary>
        public static bool SameShots(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                var xa = System.Text.Json.JsonSerializer.Deserialize<List<string>>(a);
                var xb = System.Text.Json.JsonSerializer.Deserialize<List<string>>(b);
                if (xa == null || xb == null || xa.Count == 0 || xa.Count != xb.Count) return false;
                for (int i = 0; i < xa.Count; i++)
                    if (!string.Equals((xa[i] ?? "").Trim(), (xb[i] ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                        return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>What one reconciliation did. Returned so callers can log or assert on it.</summary>
        public record SyncResult(int Inserted, int Updated, int Deleted)
        {
            public static readonly SyncResult None = new(0, 0, 0);
            public bool Changed => Inserted > 0 || Updated > 0 || Deleted > 0;
            public override string ToString() => $"+{Inserted} ~{Updated} -{Deleted}";
        }

        /// <summary>Reconcile one member's materialised series for one year.</summary>
        public Task<SyncResult> SyncMemberYearAsync(int memberId, int year)
            => SyncManyAsync(new[] { memberId }, year);

        /// <summary>
        /// Reconcile EVERY shooter who has precision results, for one year. Used by the club surfaces
        /// (the Guldserie-ligan and the club Märken summary), which must show a member's competition
        /// series even if that member never logs in.
        /// <para>
        /// ⚠️ The member list is discovered from the RESULT table, deliberately not from a club roster
        /// or from <c>GetAllActiveMemberIdsAsync</c>: a shooter whose only guldserier come from
        /// competitions has no badge, no qualification and no submitted series, so any roster built out
        /// of märken data would miss exactly the case this class exists to fix.
        /// </para>
        /// <para>
        /// Bounded but not free (one member lookup each, for birth year and club), so callers cache it —
        /// see <c>MarkenController.EnsureCompetitionSeriesSyncedAsync</c>. 49 shooters / 24 competitions
        /// in dev; a krets-scale site is the same order.
        /// </para>
        /// </summary>
        public async Task<SyncResult> SyncYearFromResultsAsync(int year)
        {
            // Per tabell, med egen try/catch: en tabell som inte går att läsa kostar inte de andra deras synk.
            // (Medlemmar som bara finns i den tabellen ingår då inte alls — och ingenting raderas för dem,
            // eftersom raderingen bara gäller medlemmar som är med i anropet.)
            var ids = new HashSet<int>();
            using var db = _databaseFactory.CreateDatabase();
            foreach (var table in SourceTables)
            {
                try
                {
                    ids.UnionWith(await db.FetchAsync<int>($"SELECT DISTINCT MemberId FROM [{table}] WHERE MemberId > 0"));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Marken competition-series sync could not list shooters in {Table}", table);
                }
            }
            return await SyncManyAsync(ids, year);
        }

        /// <summary>
        /// Reconcile a whole roster for one year in ONE pass — two reads plus writes only where
        /// something actually differs. The club Guldserie-ligan and the club Märken summary both need
        /// every member's series to be materialised before they read, and doing that member by member
        /// would be two queries per member on a page load.
        /// </summary>
        public async Task<SyncResult> SyncManyAsync(IEnumerable<int> memberIds, int year)
        {
            var ids = memberIds?.Where(i => i > 0).Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return SyncResult.None;

            if (!_umbracoContextAccessor.TryGetUmbracoContext(out var ctx) || ctx.Content == null)
            {
                // No published cache (a background thread without an UmbracoContext). Competition year
                // and club are only resolvable through it, so do nothing rather than guess — the next
                // read from a real request reconciles.
                _logger.LogDebug("Marken competition-series sync skipped: no UmbracoContext");
                return SyncResult.None;
            }

            List<ResultRow> rows;
            HashSet<string> failedTables;
            List<MarkenSeries> existing;
            List<MarkenSeries> handEntered;
            try
            {
                (rows, failedTables) = await ReadResultRowsAsync(ids);
                existing = await ReadMaterialisedAsync(ids, year);
                handEntered = await ReadHandEnteredAsync(ids, year);
            }
            catch (Exception ex)
            {
                // A missing column (migration not run) must not take down the page that reads märken.
                _logger.LogWarning(ex, "Marken competition-series sync could not read its inputs");
                return SyncResult.None;
            }

            // Resolve each competition once: year, name, and the shooter-independent club.
            // NumberOfSeries: de nya grenarnas indelning gäller bara vid exakt 12 serier (SeriesSegments.KindOf).
            // unreadableComps: en tävling som inte gick att hämta är OKÄND, inte "år 0" — raderna som hör till den
            // får inte raderas av en övergående miss (och en admins "Räkna inte" går då inte förlorad).
            var comps = new Dictionary<int, (int Year, string Name, DateTime? Date, int NumberOfSeries)>();
            var unreadableComps = new HashSet<int>();
            foreach (var r in rows)
            {
                if (comps.ContainsKey(r.CompetitionId)) continue;
                var node = _competitions.Get(r.CompetitionId);
                if (node == null) { comps[r.CompetitionId] = (0, "", null, 0); unreadableComps.Add(r.CompetitionId); continue; }
                var compDate = node.CompetitionDate;
                comps[r.CompetitionId] = (compDate?.Year ?? 0, node.Name ?? "Tävling", compDate, node.NumberOfSeriesOrStations);
            }

            // Birth year drives the age-adjusted gold threshold, so it decides whether a series
            // qualifies at all. One lookup per member, not per row.
            var birthYears = ids.ToDictionary(id => id, id =>
            {
                var m = _memberService.GetById(id);
                return Marken.BirthYearFromPersonNumber(m?.GetValue("personNumber")?.ToString(), year);
            });
            var clubIds = ids.ToDictionary(id => id, GetPrimaryClubId);

            // The highest base valör each member held BEFORE this year (see PrecisionWorthRecording).
            Dictionary<int, int> heldBefore;
            try { heldBefore = await ReadHeldBaseValorBeforeAsync(ids, year); }
            catch (Exception ex)
            {
                // Unknown holdings must not make the sync write brons/silver rows for everyone (or
                // delete them): fall back to "holds guld", which records exactly what it did before.
                _logger.LogWarning(ex, "Marken competition-series sync could not read held valörer");
                heldBefore = ids.ToDictionary(id => id, _ => Marken.LevelOrdinal(Marken.LevelGuld));
            }

            // ⚠️ Keyed on (SourceTable, SourceResultId), never on the id alone — the two result tables
            // have independent identity columns, so the same integer names a different row in each.
            var desired = new Dictionary<(string Table, int Id), MarkenSeries>();
            foreach (var r in rows)
            {
                if (!comps.TryGetValue(r.CompetitionId, out var ci) || ci.Year != year) continue;

                // Sportpistol/Standardpistol: bara från NewSourcesFromYear (märken är enkelriktade).
                if (IsNewSource(r.SourceTable) && ci.Year < NewSourcesFromYear) continue;

                var group = Marken.WeaponGroup(r.ShootingClass);
                if (group == null) continue;

                // Vilken SORTS serie raden är — inte vilken tabell den låg i. En helmatchs tolv
                // rader bär fyra precisionsserier, fyra duellserier och fyra fältserier, och bara
                // de två första sorterna finns det något att materialisera för. Samma karta
                // (SeriesSegments) läser Sportpistol och Standardpistol.
                var kind = KindOf(r.SourceTable, r.SeriesNumber, ci.NumberOfSeries);
                if (kind == SeriesSegments.MarkenSeriesKind.None) continue;

                int total = SumShots(r.Shots);
                bool isDuell = kind == SeriesSegments.MarkenSeriesKind.Speed;

                // ── What is worth materialising ──
                // Not every series: a precision competition holds 7-10 per shooter, and rows that can
                // never count toward anything would just bury the ledger. The bar is the LOWEST
                // threshold any consumer of that series type cares about.
                //
                // PRECISION serves two badges with different bars:
                //   · Guldfodring — the age-adjusted guldkrav (A 43 / B 45 / C 46, less age concessions)
                //   · Elitmärket  — 45 p/serie for brons (SHB 5.4); Stefan confirmed 2026-08-28 that a
                //     series shot in competition may serve as an elitprov.
                // For weapon group C the guldkrav is 46 while Elit brons asks 45, so keying only on the
                // guldkrav would silently withhold every C-shooter's 45s from their Elit.
                //
                // A DUELL series (snabbpistoltavla, 25 m, 3 s/shot) serves ONLY Elit's speed half, so its
                // single bar is Elit brons. It is not a tillämpningsserie and does nothing for the
                // Guldfodring's part 2, which SHB 5.1.1.1 pt 2 defines against the B100 / C30 targets.
                int birthYear = birthYears.GetValueOrDefault(r.MemberId);
                int threshold = isDuell
                    ? ElitBronsPerSeries
                    : Marken.PrecisionThreshold(group, year, birthYear);
                string? valor = isDuell ? null : Marken.ValorFor(total, group, year, birthYear);
                if (isDuell
                        ? total < ElitBronsPerSeries
                        : !PrecisionWorthRecording(total, threshold, valor, heldBefore.GetValueOrDefault(r.MemberId)))
                    continue;

                desired[(r.SourceTable, r.Id)] = new MarkenSeries
                {
                    MemberId = r.MemberId,
                    // No club VALIDATED this series — the range officer's entry at the competition is the
                    // validation. The column therefore carries the shooter's OWN club here, which is what
                    // makes the club liga member-based (Stefan's call 2026-08-28): it lists the club's
                    // members' series wherever they were shot, not the series shot at its competitions.
                    ClubId = clubIds.GetValueOrDefault(r.MemberId),
                    BadgeFamily = Marken.FamilyPistolskytte,
                    SeriesType = isDuell ? Marken.SeriesTypeSpeed : Marken.SeriesTypePrecision,
                    Target = isDuell ? Marken.SpeedTargetSnabbpistol : null,
                    Year = year,
                    // The COMPETITION's date, not EnteredAt: a range officer may type the row days later,
                    // and the series was shot on the day of the competition.
                    SeriesDate = ci.Date ?? r.EnteredAt,
                    WeaponGroup = group,
                    // Both kinds claim the valör the score actually reaches: precision via Marken.ValorFor
                    // (age concession on every level, as SubmitSeries), snabbpistol via the 49/48/45 ladder.
                    ClaimedLevel = isDuell ? SnabbpistolLevel(total) : valor ?? "",
                    Shots = r.Shots ?? "[]",
                    Total = total,
                    Threshold = threshold,
                    // ⚠️ Qualifies means "reaches the threshold this series is judged against", which for
                    // precision is the GULDKRAV — what the Guldfodring filters on. It is NOT the same
                    // question as "is worth materialising" (see the bar above): a 45 in weapon group C is
                    // Elit-brons evidence but under the 46 guldkrav, so it is stored Qualifies = false and
                    // stays out of the Guldfodring while still counting for Elit.
                    Qualifies = total >= threshold,
                    Status = Marken.StatusVerified,
                    ValidatedDate = r.EnteredAt,
                    Notes = LabelFor(ci.Name, r.SourceTable, r.SeriesNumber, kind),
                    SourceResultId = r.Id,
                    SourceTable = r.SourceTable,
                    SourceCompetitionId = r.CompetitionId,
                    CountsTowardGuldfodring = true
                };
            }

            int inserted = 0, updated = 0, deleted = 0;
            using var db = _databaseFactory.CreateDatabase();

            foreach (var (key, want) in desired)
            {
                var have = existing.FirstOrDefault(e => e.SourceResultId == key.Id && e.SourceTable == key.Table);
                if (have == null)
                {
                    // ⚠️ Omvänd dubblettkontroll. Inskicket varnar bara när tävlingsraden redan finns; skickade
                    // skytten in serien för hand FÖRE resultatet matades in kom tävlingskopian hit och räknades en
                    // andra gång. Samma fysiska serie = samma skytt, dag, vapengrupp, poäng och skott. Det är
                    // TÄVLINGSRADEN som inte räknas (handraden är skyttens eget, validerade underlag), och
                    // flaggan består — den skrivs aldrig över vid uppdatering. En funktionär kan slå på den.
                    if (want.SeriesType == Marken.SeriesTypePrecision && handEntered.Any(h =>
                            h.MemberId == want.MemberId && h.WeaponGroup == want.WeaponGroup
                            && h.Total == want.Total && h.SeriesDate.Date == want.SeriesDate.Date
                            && SameShots(h.Shots, want.Shots)))
                        want.CountsTowardGuldfodring = false;

                    want.CreatedAt = DateTime.Now;
                    want.UpdatedAt = DateTime.Now;
                    try { await db.InsertAsync(want); inserted++; }
                    catch (Exception ex)
                    {
                        // The unique index is the backstop: a concurrent sync inserting the same source
                        // row loses here, which is exactly right — one result, one series.
                        _logger.LogDebug(ex, "Marken series for {Table} row {ResultId} already materialised", key.Table, key.Id);
                    }
                    continue;
                }

                // A corrected result must move the series with it.
                if (have.Total == want.Total && have.Threshold == want.Threshold
                    && have.Qualifies == want.Qualifies
                    && have.WeaponGroup == want.WeaponGroup && have.SeriesDate.Date == want.SeriesDate.Date
                    && have.ClubId == want.ClubId && have.Shots == want.Shots
                    && have.Status == want.Status && have.SourceTable == want.SourceTable
                    && have.SeriesType == want.SeriesType && have.Target == want.Target
                    && have.ClaimedLevel == want.ClaimedLevel
                    && have.Notes == want.Notes) continue;

                // ⚠️ RIKTAD UPDATE av just de kolumner synken äger — aldrig `UpdateAsync(have)`, som skriver HELA
                // raden med värdena från läsningen. Synken över ett helt år är en lång slinga, och en funktionär
                // som under tiden tryckt "Räkna inte" (en riktad UPDATE av CountsTowardGuldfodring i ledgern)
                // fick sitt beslut överskrivet. CountsTowardGuldfodring ingår därför aldrig här.
                // A result row cannot change which discipline it is, but keeping SeriesType/Target/ClaimedLevel
                // in sync means a row written by an older build converges instead of staying half-formed.
                await db.ExecuteAsync(
                    @"UPDATE MarkenSeries SET Total = @0, Threshold = @1, Qualifies = @2, WeaponGroup = @3,
                          SeriesDate = @4, ClubId = @5, Shots = @6, Status = @7, Notes = @8,
                          SourceCompetitionId = @9, SourceTable = @10, SeriesType = @11, Target = @12,
                          ClaimedLevel = @13, UpdatedAt = @14
                      WHERE Id = @15",
                    want.Total, want.Threshold, want.Qualifies, want.WeaponGroup,
                    want.SeriesDate, want.ClubId, want.Shots, want.Status, want.Notes,
                    want.SourceCompetitionId, want.SourceTable, want.SeriesType, want.Target,
                    want.ClaimedLevel, DateTime.Now, have.Id);
                updated++;
            }

            // Whatever the results no longer support must go: the result row was deleted, the score was
            // corrected below the krav, the class was changed to a weapon group with a higher krav, or a
            // personnummer arrived and moved the threshold. Leaving it would keep a guldserie standing on
            // a score that does not exist.
            //
            // ⚠️ Men aldrig på grund av en MISS: en tabell som inte gick att läsa (failedTables) eller en tävling
            // som inte gick att hämta (unreadableComps) betyder "vet inte", inte "finns inte". Utan det
            // raderade en övergående timeout på EN tabell varje märkesserie från den för alla i anropet, och
            // vid återskapandet var en admins "Räkna inte" borta.
            foreach (var stale in existing.Where(e => e.SourceResultId.HasValue
                                                     && !desired.ContainsKey((e.SourceTable ?? TablePrecision, e.SourceResultId.Value))
                                                     && !failedTables.Contains(e.SourceTable ?? TablePrecision)
                                                     && !(e.SourceCompetitionId.HasValue && unreadableComps.Contains(e.SourceCompetitionId.Value))))
            {
                await db.ExecuteAsync("DELETE FROM MarkenSeries WHERE Id = @0", stale.Id);
                deleted++;
            }

            updated += await ReconcileHandEnteredThresholdsAsync(db, ids, year, birthYears);

            var result = new SyncResult(inserted, updated, deleted);
            if (result.Changed)
                _logger.LogInformation("Marken competition-series sync {Result} for {Count} member(s), year {Year}",
                    result, ids.Count, year);
            return result;
        }

        /// <summary>
        /// Recompute <c>Threshold</c> and <c>Qualifies</c> on HAND-ENTERED precision series.
        ///
        /// <para>
        /// ⚠️ A competition series is reconciled on every read, but a hand-submitted or backlog-entered
        /// one froze its threshold at insert time and was never looked at again. Three things move that
        /// threshold after the fact: a personnummer arriving (0 → a real birth year), the shooter
        /// crossing 56 or 66, and a correction to the rule itself. The 2026-09-16 correction to the 65+
        /// concession is exactly the third case — without this pass, Torbjörn Andreasson's series from
        /// competitions would say "krav 44" while his hand-entered one from the same year still said 40.
        /// </para>
        ///
        /// <para>
        /// ⚠️ Pistolskyttemärkets precision series ONLY. An Elit proof series lives in the same table
        /// with <c>BadgeFamily = Elit</c> and is judged against Elit brons (45), not the guldkrav —
        /// rewriting its threshold here would silently re-grade someone's Elit evidence.
        /// </para>
        ///
        /// <para>Never touches <c>CountsTowardGuldfodring</c> or <c>Status</c>: those are a functionary's
        /// decisions, and this pass is about the arithmetic only.</para>
        /// </summary>
        private async Task<int> ReconcileHandEnteredThresholdsAsync(
            Umbraco.Cms.Infrastructure.Persistence.IUmbracoDatabase db,
            List<int> ids, int year, Dictionary<int, int> birthYears)
        {
            List<MarkenSeries> rows;
            try
            {
                rows = new List<MarkenSeries>();
                foreach (var chunk in Chunk(ids, 1000))
                    rows.AddRange(await db.FetchAsync<MarkenSeries>(
                        @"WHERE MemberId IN (@0) AND [Year] = @1 AND SourceResultId IS NULL
                           AND SeriesType = @2 AND BadgeFamily = @3",
                        chunk, year, Marken.SeriesTypePrecision, Marken.FamilyPistolskytte));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Marken hand-entered threshold reconcile could not read its rows");
                return 0;
            }

            int changed = 0;
            foreach (var s in rows)
            {
                if (string.IsNullOrWhiteSpace(s.WeaponGroup)) continue;
                int birthYear = birthYears.GetValueOrDefault(s.MemberId);
                int threshold = Marken.PrecisionThreshold(s.WeaponGroup, year, birthYear);
                bool qualifies = s.Total >= threshold;
                // The valör label follows the same arithmetic. Rows written before 2026-10-04 all say
                // "Guld" whatever they scored; this converges them.
                string level = Marken.ValorFor(s.Total, s.WeaponGroup, year, birthYear) ?? "";
                if (s.Threshold == threshold && s.Qualifies == qualifies && s.ClaimedLevel == level) continue;

                _logger.LogInformation(
                    "Marken series {Id} (member {MemberId}, {Group} {Total} p) threshold {Old} → {New}, qualifies {WasQ} → {IsQ}, valör {OldL} → {NewL}",
                    s.Id, s.MemberId, s.WeaponGroup, s.Total, s.Threshold, threshold, s.Qualifies, qualifies, s.ClaimedLevel, level);

                s.Threshold = threshold;
                s.Qualifies = qualifies;
                s.ClaimedLevel = level;
                s.UpdatedAt = DateTime.Now;
                await db.UpdateAsync(s);
                changed++;
            }
            return changed;
        }

        /// <summary>
        /// Whether a competition PRECISION series belongs in the ledger.
        ///
        /// <para>Two reasons to record one, either is enough:</para>
        /// <list type="bullet">
        /// <item>It reaches the lowest bar a guld consumer cares about — the age-adjusted guldkrav, or
        /// Elit brons (45), whichever is lower. Unchanged from before brons/silver existed.</item>
        /// <item>It reaches a valör the member did NOT hold before the series' year (beslut 2026-10-03:
        /// brons- och silverserier loggas för den som saknar valören, även från tävling). A member who
        /// already holds silver needs no brons series; one who lacks it needs every one that reaches it.</item>
        /// </list>
        ///
        /// <para>⚠️ "Before the year", never "now". The sync RECONCILES — it deletes rows whose reason
        /// has gone. Judged against what the member holds today, the brons series would be deleted the
        /// moment the brons badge they prove is awarded, i.e. the evidence would vanish with the award.
        /// A badge carries only its year, so a badge earned THIS year does not count as held.</para>
        /// </summary>
        public static bool PrecisionWorthRecording(int total, int guldThreshold, string? valor, int heldOrdinalBeforeYear)
        {
            if (total >= Math.Min(guldThreshold, ElitBronsPerSeries)) return true;
            return valor != null && Marken.LevelOrdinal(valor) > heldOrdinalBeforeYear;
        }

        /// <summary>
        /// Highest verified Pistolskyttemärke base valör (ordinal 1–3, 0 = none) per member, counting
        /// only badges from years BEFORE <paramref name="year"/>. One query per 1000 members.
        /// </summary>
        private async Task<Dictionary<int, int>> ReadHeldBaseValorBeforeAsync(List<int> ids, int year)
        {
            var result = ids.ToDictionary(id => id, _ => 0);
            using var db = _databaseFactory.CreateDatabase();
            foreach (var chunk in Chunk(ids, 1000))
            {
                var badges = await db.FetchAsync<MemberBadge>(
                    @"WHERE BadgeFamily = @0 AND Status = @1 AND Level IN (@2) AND AchievedYear < @3 AND MemberId IN (@4)",
                    Marken.FamilyPistolskytte, Marken.StatusVerified,
                    new[] { Marken.LevelBrons, Marken.LevelSilver, Marken.LevelGuld }, year, chunk);
                foreach (var b in badges)
                    result[b.MemberId] = Math.Max(result.GetValueOrDefault(b.MemberId), Marken.LevelOrdinal(b.Level));
            }
            return result;
        }

        /// <summary>
        /// The valör a snabbpistol series reaches — the same 49/48/45 ladder <c>SubmitSeries</c> applies
        /// to a hand-entered one, so a Duell competition series and a submitted one are graded alike.
        /// </summary>
        private static string SnabbpistolLevel(int total) =>
            total >= 49 ? Marken.LevelGuld : total >= 48 ? Marken.LevelSilver : Marken.LevelBrons;

        // ── Reads ────────────────────────────────────────────────────────────────────────────────
        // One row per SERIES (5 shots), from BOTH result tables. Chunked because IN (@0) runs out at
        // ~2100 parameters and does so silently.
        //
        // ⚠️ DuellResultEntry has the same shape as PrecisionResultEntry (it derives from it) and its own
        // identity column, so each row is tagged with the table it came from — see MarkenSeries.SourceTable.
        private async Task<(List<ResultRow> Rows, HashSet<string> FailedTables)> ReadResultRowsAsync(List<int> ids)
        {
            var all = new List<ResultRow>();
            // Tabeller som inte gick att läsa — anroparen får INTE tolka deras frånvarande rader som "borta".
            var failed = new HashSet<string>();
            using var db = _databaseFactory.CreateDatabase();
            foreach (var table in SourceTables)
            {
                foreach (var chunk in Chunk(ids, 1000))
                {
                    List<ResultRow> rows;
                    try
                    {
                        rows = await db.FetchAsync<ResultRow>(
                            $"SELECT Id, CompetitionId, MemberId, ShootingClass, SeriesNumber, Shots, EnteredAt FROM [{table}] WHERE MemberId IN (@0)",
                            chunk);
                    }
                    catch (Exception ex)
                    {
                        // One discipline's table missing must not cost the other its sync.
                        _logger.LogWarning(ex, "Marken competition-series sync could not read {Table}", table);
                        failed.Add(table);
                        break;   // resten av tabellens delar läggs inte till — den är hel eller okänd
                    }
                    try
                    {
                        // Deploy 0: ett okontrollerat Hemortens-kort ger ingen "verifierad" serie (märken är enkelriktade).
                        rows = Competitions.NationalCardResultGate.OnlyCounted(db, rows, r => r.CompetitionId, r => r.MemberId, r => r.ShootingClass);
                    }
                    catch (Exception ex)
                    {
                        // Grinden gick inte att läsa: tabellen är OKÄND (hamnar i failed), aldrig "ej godkänd" som raderar serier.
                        _logger.LogWarning(ex, "Marken competition-series sync could not read the card gate for {Table}", table);
                        failed.Add(table);
                        break;
                    }
                    foreach (var r in rows) { r.SourceTable = table; all.Add(r); }
                }
            }
            return (all, failed);
        }

        /// <summary>
        /// Handinlagda precisionsserier (inget resultat bakom) som räknas — underlaget för den omvända
        /// dubblettkontrollen vid insert. Avvisade och redan undantagna räknas inte: de skyddar ingenting.
        /// </summary>
        private async Task<List<MarkenSeries>> ReadHandEnteredAsync(List<int> ids, int year)
        {
            var all = new List<MarkenSeries>();
            using var db = _databaseFactory.CreateDatabase();
            foreach (var chunk in Chunk(ids, 1000))
                all.AddRange(await db.FetchAsync<MarkenSeries>(
                    @"WHERE MemberId IN (@0) AND [Year] = @1 AND SourceResultId IS NULL AND BadgeFamily = @2
                        AND SeriesType = @3 AND Status <> @4 AND CountsTowardGuldfodring = 1",
                    chunk, year, Marken.FamilyPistolskytte, Marken.SeriesTypePrecision, Marken.StatusRejected));
            return all;
        }

        private async Task<List<MarkenSeries>> ReadMaterialisedAsync(List<int> ids, int year)
        {
            var all = new List<MarkenSeries>();
            using var db = _databaseFactory.CreateDatabase();
            foreach (var chunk in Chunk(ids, 1000))
                all.AddRange(await db.FetchAsync<MarkenSeries>(
                    "WHERE MemberId IN (@0) AND [Year] = @1 AND SourceResultId IS NOT NULL", chunk, year));
            return all;
        }

        private static IEnumerable<List<int>> Chunk(List<int> ids, int size)
        {
            for (int i = 0; i < ids.Count; i += size) yield return ids.GetRange(i, Math.Min(size, ids.Count - i));
        }

        private int GetPrimaryClubId(int memberId)
        {
            // ⚠️ primaryClubId is a STRING property on the member type — GetValue<int> yields 0 without
            // converting, which is how walk-in registrations ended up with clubId=0 for months.
            var m = _memberService.GetById(memberId);
            var raw = m?.GetValue("primaryClubId")?.ToString();
            return int.TryParse(raw, out var id) ? id : 0;
        }

        private static int SumShots(string? shotsJson)
        {
            if (string.IsNullOrWhiteSpace(shotsJson)) return 0;
            try
            {
                var shots = System.Text.Json.JsonSerializer.Deserialize<List<string>>(shotsJson);
                if (shots == null) return 0;
                int total = 0;
                foreach (var s in shots)
                {
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    if (s.Trim().Equals("X", StringComparison.OrdinalIgnoreCase)) total += 10;
                    else if (int.TryParse(s.Trim(), out var v)) total += v;
                }
                return total;
            }
            catch { return 0; }
        }

        private class ResultRow
        {
            public int Id { get; set; }
            public int CompetitionId { get; set; }
            public int MemberId { get; set; }
            public string ShootingClass { get; set; } = "";
            public int SeriesNumber { get; set; }
            public string Shots { get; set; } = "";
            public DateTime EnteredAt { get; set; }

            /// <summary>
            /// Set by the reader, not by the query — which table this row came out of. Not mapped: the
            /// SELECT lists its columns explicitly, so NPoco never tries to fill this.
            /// </summary>
            public string SourceTable { get; set; } = "";
        }
    }
}
