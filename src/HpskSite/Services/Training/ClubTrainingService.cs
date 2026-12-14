using System.Globalization;
using System.Text.Json;
using HpskSite.Models;
using HpskSite.Models.Training;
using HpskSite.Services.Firearms;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services.Training
{
    /// <summary>
    /// Fas B4: klubbens träningar — lista, skapa ett tillfälle, skapa ett schema, byta skjutledare,
    /// ställa in. Deltagandet (anmälan, upprop, gäster, betalning, QR) är INTE här: det är
    /// <see cref="ClubEventParticipationService"/> med <c>kind = Training</c>, samma kod som för en
    /// händelse.
    ///
    /// <para><b>⚠️ Ett tillfälle med deltagare eller lånevapenbokningar raderas aldrig</b> — det
    /// ställs in. En radering hade lämnat anmälningar som pekar på ingenting (raderna har ingen
    /// främmande nyckel mot träningen), och medlemmen som anmält sig hade aldrig fått veta.</para>
    /// </summary>
    public class ClubTrainingService
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;
        private readonly IMemberService _memberService;
        private readonly ILogger<ClubTrainingService> _logger;
        private readonly HpskSite.Services.WhatsHappeningService _feed;

        public ClubTrainingService(
            IUmbracoDatabaseFactory databaseFactory,
            IMemberService memberService,
            ILogger<ClubTrainingService> logger,
            HpskSite.Services.WhatsHappeningService feed)
        {
            _databaseFactory = databaseFactory;
            _memberService = memberService;
            _logger = logger;
            _feed = feed;
        }

        /// <summary>
        /// Startsidans flöde ("Det här händer") cachas i fem minuter. Utan tömning syntes en ny träning
        /// först efter upp till fem minuter, och en borttagen låg kvar och svarade "Träningen finns inte
        /// längre" (Anders, Hästveda PSK, 2026-10-11). Anropas efter varje lyckad skrivning.
        /// </summary>
        private void FeedChanged()
        {
            try { _feed.ClearCache(); } catch { /* en cache som inte går att tömma får aldrig fälla sparningen */ }
        }

        public class TrainingRow
        {
            public int Id { get; set; }
            public int? ScheduleId { get; set; }
            public string Date { get; set; } = "";
            public string? StartTime { get; set; }
            public string? EndTime { get; set; }
            public string Name { get; set; } = "";
            public string? Discipline { get; set; }
            public string DisciplineLabel { get; set; } = "";
            public string? Venue { get; set; }
            /// <summary>Skjutbanan (banans kalender). null = ingen bana vald.</summary>
            public int? RangeId { get; set; }
            /// <summary>Vallarna på skjutbanan (en eller flera). Tom = hela banan.</summary>
            public List<int> RangeSectionIds { get; set; } = new();
            public string? Description { get; set; }
            public int? SkjutledareMemberId { get; set; }
            public string SkjutledareName { get; set; } = "";
            public bool IsCancelled { get; set; }
            public bool RegistrationRequired { get; set; }
            public int? MaxParticipants { get; set; }
            /// <summary>"yyyy-MM-dd" eller tom = ingen sista anmälningsdag.</summary>
            public string RegistrationDeadline { get; set; } = "";
            public bool LoanWeaponsOffered { get; set; }
            public bool IsMandatory { get; set; }
            public int SignedUp { get; set; }
            public int Present { get; set; }
            public int Bookings { get; set; }
            /// <summary>Kommande tillfällen i samma serie EFTER det här — styr frågan "bara den här eller alla kommande".</summary>
            public int FollowingInSeries { get; set; }
            /// <summary>Seriens eget namn (ClubTrainingSchedule.Name) — skiljer två serier med samma träningsnamn åt.</summary>
            public string? SeriesName { get; set; }
        }

        private class CountRow
        {
            public int K { get; set; }
            public int SignedUp { get; set; }
            public int Present { get; set; }
        }

        private class IdCount
        {
            public int K { get; set; }
            public int V { get; set; }
        }

        public ClubTraining? Get(int id)
        {
            if (id <= 0) return null;
            using var db = _databaseFactory.CreateDatabase();
            return db.SingleOrDefault<ClubTraining>("WHERE Id = @0", id);
        }

        /// <summary>
        /// Datumen för alla klubbars träningar från <paramref name="from"/>, per klubb — för
        /// statistiken, som räknar träningar intill klubbens händelser. Inställda räknas inte: de
        /// ägde aldrig rum. EN fråga för alla klubbar. Fel ger en tom ordbok — statistiken ska visas
        /// även i en miljö där tabellen saknas.
        /// </summary>
        public Dictionary<int, List<DateTime>> DatesByClub(DateTime from)
        {
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                return db.Fetch<ClubTraining>("WHERE [Date] >= @0 AND IsCancelled = 0", from.Date)
                    .GroupBy(t => t.ClubId)
                    .ToDictionary(g => g.Key, g => g.Select(t => t.Date).ToList());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Träningarnas datum kunde inte läsas för statistiken");
                return new();
            }
        }

        /// <summary>Klubbens tillfällen i [from, to], äldst först, med antal anmälda och närvarande.</summary>
        public List<TrainingRow> List(int clubId, DateTime from, DateTime to)
        {
            using var db = _databaseFactory.CreateDatabase();
            var trainings = db.Fetch<ClubTraining>(
                "WHERE ClubId = @0 AND [Date] >= @1 AND [Date] <= @2 ORDER BY [Date], StartTime, Id",
                clubId, from.Date, to.Date);
            if (trainings.Count == 0) return new();

            var ids = trainings.Select(t => t.Id).ToList();
            var counts = new Dictionary<int, CountRow>();
            var bookings = new Dictionary<int, int>();
            // ⚠️ IN (@0) tar slut kring 2100 parametrar — ett helt års träningar ryms, men chunka ändå.
            foreach (var chunk in ids.Chunk(1000))
            {
                foreach (var c in db.Fetch<CountRow>(@"
SELECT EventId AS K,
       SUM(CASE WHEN SignedUpAt IS NOT NULL AND CancelledAt IS NULL THEN 1 ELSE 0 END) AS SignedUp,
       SUM(CASE WHEN AttendanceStatus = @1 THEN 1 ELSE 0 END) AS Present
FROM dbo.ClubEventParticipant
WHERE OccasionKind = @0 AND EventId IN (@2)
GROUP BY EventId", ClubEvents.OccasionTraining, ClubEvents.AttendancePresent, chunk))
                    counts[c.K] = c;
                try
                {
                    foreach (var b in db.Fetch<IdCount>(@"
SELECT OccasionId AS K, COUNT(*) AS V FROM dbo.FirearmBooking
WHERE OccasionKind = @0 AND OccasionId IN (@1) AND Status IN (@2) GROUP BY OccasionId",
                        FirearmOccasionKind.Training, chunk, FirearmBookingStatus.Blocking))
                        bookings[b.K] = b.V;
                }
                catch (Exception ex)
                {
                    // Lånevapnen är en sidouppgift i listan — en saknad tabell får inte ta ner den.
                    _logger.LogDebug(ex, "Lånevapenbokningar kunde inte räknas för träningslistan");
                }
            }

            var names = new Dictionary<int, string>();
            string NameOf(int? memberId)
            {
                if (memberId is not > 0) return "";
                if (names.TryGetValue(memberId.Value, out var n)) return n;
                n = _memberService.GetById(memberId.Value)?.Name ?? $"Medlem {memberId}";
                names[memberId.Value] = n;
                return n;
            }

            // Serien = tillfällen med samma ScheduleId. Räknas mot ALLA kommande tillfällen, inte bara
            // de i listans fönster — frågan gäller resten av säsongen.
            var seriesDates = db.Fetch<ClubTraining>(
                "WHERE ClubId = @0 AND ScheduleId IS NOT NULL AND [Date] >= @1", clubId, DateTime.Today)
                .GroupBy(x => x.ScheduleId!.Value).ToDictionary(g => g.Key, g => g.Select(x => x.Date.Date).ToList());
            var seriesNames = SeriesNames(db, clubId);
            var sectionsOf = RangeBookingSections.Load(db, HpskSite.Models.RangeCalendarKind.Training, trainings.Select(x => x.Id));
            int Following(ClubTraining t) => t.ScheduleId is int sid && seriesDates.TryGetValue(sid, out var ds)
                ? ds.Count(d => d > t.Date.Date) : 0;

            return trainings.Select(t => new TrainingRow
            {
                Id = t.Id,
                ScheduleId = t.ScheduleId,
                Date = t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                StartTime = t.StartTime,
                EndTime = t.EndTime,
                Name = t.Name,
                Discipline = t.Discipline,
                DisciplineLabel = ActivityDiscipline.Label(t.Discipline),
                Venue = t.Venue,
                RangeId = t.RangeId,
                RangeSectionIds = sectionsOf.GetValueOrDefault(t.Id) ?? new List<int>(),
                Description = t.Description,
                SkjutledareMemberId = t.SkjutledareMemberId,
                SkjutledareName = NameOf(t.SkjutledareMemberId),
                IsCancelled = t.IsCancelled,
                RegistrationRequired = t.RegistrationRequired,
                MaxParticipants = t.MaxParticipants,
                RegistrationDeadline = t.RegistrationDeadline?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                LoanWeaponsOffered = t.LoanWeaponsOffered,
                IsMandatory = t.IsMandatory,
                SignedUp = counts.TryGetValue(t.Id, out var c) ? c.SignedUp : 0,
                Present = counts.TryGetValue(t.Id, out var c2) ? c2.Present : 0,
                Bookings = bookings.GetValueOrDefault(t.Id),
                FollowingInSeries = Following(t),
                SeriesName = t.ScheduleId is int sn && seriesNames.TryGetValue(sn, out var nm) ? nm : null
            }).ToList();
        }

        public class TrainingInput
        {
            public int Id { get; set; }
            public int ClubId { get; set; }
            public string? Name { get; set; }
            public string? Date { get; set; }
            public string? StartTime { get; set; }
            public string? EndTime { get; set; }
            public string? Discipline { get; set; }
            public string? Venue { get; set; }
            /// <summary>
            /// Skjutbanan. ⚠️ null = RÖR INTE (en äldre klient som inte känner fältet får aldrig nolla
            /// ett val); 0 = ingen bana; &gt; 0 = den banan. Kontrollern prövar att banan finns och att
            /// vallen hör till den innan något sparas.
            /// </summary>
            public int? RangeId { get; set; }
            /// <summary>Vallarna, "12,14" (<see cref="HpskSite.Models.RangeSectionIds"/>). Läses bara när <see cref="RangeId"/> skickas; tomt = hela banan.</summary>
            public string? RangeSectionIds { get; set; }
            public string? Description { get; set; }
            public int? SkjutledareMemberId { get; set; }
            /// <summary>Strängar ("1"/"0"), eftersom "1" inte binder till bool i ASP.NET Core.</summary>
            public string? RegistrationRequired { get; set; }
            public int? MaxParticipants { get; set; }
            /// <summary>"yyyy-MM-dd". null = RÖR INTE (äldre klient); tom = ingen sista anmälningsdag.</summary>
            public string? RegistrationDeadline { get; set; }
            public string? LoanWeaponsOffered { get; set; }
            /// <summary>"following" = för över ändringen till seriens kommande tillfällen (kontrollern gör det).</summary>
            public string? Scope { get; set; }
        }

        /// <summary>Aktiva lånebara klubbvapen. 0 vid fel — dialogen varnar hellre för mycket än tiger.</summary>
        public int LoanableWeaponCount(int clubId)
        {
            try
            {
                using var db = _databaseFactory.CreateDatabase();
                return db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.Firearm WHERE ScopeKind = 'Club' AND ScopeId = @0 AND IsLoanable = 1 AND IsActive = 1", clubId);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Lånebara vapen kunde inte räknas"); return 0; }
        }

        /// <summary>Skapar eller ändrar ETT tillfälle. Returnerar id eller ett fel i klartext.</summary>
        public (int Id, string? Error) Save(TrainingInput input, int actingMemberId)
        {
            var name = (input.Name ?? "").Trim();
            if (name.Length == 0) return (0, "Ange ett namn på träningen.");
            if (!TryDate(input.Date, out var date)) return (0, "Ange ett giltigt datum.");
            if (!TryTime(input.StartTime, out var start)) return (0, "Starttiden går inte att läsa. Skriv till exempel 18 eller 18:30.");
            if (!TryTime(input.EndTime, out var end)) return (0, "Sluttiden går inte att läsa. Skriv till exempel 20 eller 20:30.");
            if (start != null && end != null && string.CompareOrdinal(end, start) <= 0)
                return (0, "Sluttiden måste vara efter starttiden.");
            if (input.MaxParticipants is < 0) return (0, "Antalet platser kan inte vara negativt.");
            DateTime? deadline = null;
            if (!string.IsNullOrWhiteSpace(input.RegistrationDeadline))
            {
                if (!TryDate(input.RegistrationDeadline, out var dl)) return (0, "Sista anmälningsdag går inte att läsa.");
                if (dl.Date > date.Date) return (0, "Sista anmälningsdag kan inte vara efter träningen.");
                deadline = dl.Date;
            }

            using var db = _databaseFactory.CreateDatabase();
            ClubTraining t;
            if (input.Id > 0)
            {
                t = db.SingleOrDefault<ClubTraining>("WHERE Id = @0", input.Id)!;
                if (t == null) return (0, "Träningen finns inte.");
                if (t.ClubId != input.ClubId) return (0, "Träningen hör till en annan klubb.");
            }
            else
            {
                t = new ClubTraining { ClubId = input.ClubId, CreatedByMemberId = actingMemberId, CreatedDate = DateTime.Now };
            }

            t.Name = name;
            t.Date = date;
            t.StartTime = start;
            t.EndTime = end;
            t.Discipline = NormaliseDiscipline(input.Discipline);
            t.Venue = Blank(input.Venue);
            var setSections = false;
            if (input.RangeId != null)
            {
                t.RangeId = input.RangeId > 0 ? input.RangeId : null;
                setSections = true;
            }
            t.Description = Blank(input.Description);
            t.SkjutledareMemberId = input.SkjutledareMemberId is > 0 ? input.SkjutledareMemberId : null;
            t.RegistrationRequired = IsTrue(input.RegistrationRequired);
            t.MaxParticipants = input.MaxParticipants is > 0 ? input.MaxParticipants : null;
            if (input.RegistrationDeadline != null) t.RegistrationDeadline = deadline;
            t.LoanWeaponsOffered = IsTrue(input.LoanWeaponsOffered);
            // ⚠️ En träning är aldrig obligatorisk för alla (Stefan 2026-10-06, efter Luleå PK):
            // obligatorisk närvaro för föreningsintyget hör till HÄNDELSER, och en kurs krav sätts på
            // kursens koppling (★). Kolumnen finns kvar men skrivs alltid 0 — en sparning nollar
            // därmed också en flagga som migrerats från en gammal händelse.
            t.IsMandatory = false;
            t.UpdatedDate = DateTime.Now;

            if (t.Id > 0) db.Update(t); else db.Insert(t);
            // Vallarna: ingen bana = inga vallar; annars de valda (kontrollern har prövat att de hör till banan).
            if (setSections)
                RangeBookingSections.Replace(db, HpskSite.Models.RangeCalendarKind.Training, t.Id,
                    t.RangeId != null ? HpskSite.Models.RangeSectionIds.Parse(input.RangeSectionIds) : new List<int>());
            FeedChanged();
            return (t.Id, null);
        }

        public class ScheduleInput
        {
            public int ClubId { get; set; }
            public string? Name { get; set; }
            public string? Discipline { get; set; }
            public string? StartTime { get; set; }
            public string? EndTime { get; set; }
            /// <summary>ISO-veckodagar, 1 = måndag.</summary>
            public List<int>? Weekdays { get; set; }
            public string? From { get; set; }
            public string? To { get; set; }
            public List<BreakInput>? Breaks { get; set; }
            public int? SkjutledareMemberId { get; set; }
            /// <summary>Turas om: medlemmarna i den ordning de tar passen. Tom = samma varje gång.</summary>
            public List<int>? Rotation { get; set; }
            public string? Venue { get; set; }
            public string? RegistrationRequired { get; set; }
            public int? MaxParticipants { get; set; }
            public string? LoanWeaponsOffered { get; set; }
        }

        public class BreakInput
        {
            public string? Label { get; set; }
            public string? From { get; set; }
            public string? To { get; set; }
        }

        public class SchedulePlan
        {
            public string? Error { get; set; }
            public int Count { get; set; }
            public string Summary { get; set; } = "";
            public string? FirstDate { get; set; }
            public string? LastDate { get; set; }
            public bool Capped { get; set; }
            internal List<TrainingSchedulePlanner.Occasion> Occasions { get; set; } = new();
            internal List<TrainingSchedulePlanner.DateRange> BreakRanges { get; set; } = new();
            internal DateTime From { get; set; }
            internal DateTime To { get; set; }
            internal List<int> Days { get; set; } = new();
            internal string? Start { get; set; }
            internal string? End { get; set; }
        }

        /// <summary>
        /// Räknar ut vad ett schema skulle skapa, utan att skriva något. Samma funktion används av
        /// förhandsvisningen ("Skapar 32 tillfällen …") och av skapandet, så siffran användaren ser
        /// är exakt den som skapas.
        /// </summary>
        public SchedulePlan Plan(ScheduleInput input)
        {
            var plan = new SchedulePlan();
            if (string.IsNullOrWhiteSpace(input.Name)) { plan.Error = "Ange ett namn på schemat."; return plan; }
            var days = (input.Weekdays ?? new()).Where(d => d is >= 1 and <= 7).Distinct().OrderBy(d => d).ToList();
            if (days.Count == 0) { plan.Error = "Välj minst en veckodag."; return plan; }
            if (!TryDate(input.From, out var from) || !TryDate(input.To, out var to))
            { plan.Error = "Ange från- och till-datum."; return plan; }
            if (to < from) { plan.Error = "Till-datumet måste vara efter från-datumet."; return plan; }
            if (!TryTime(input.StartTime, out var start) || !TryTime(input.EndTime, out var end))
            { plan.Error = "Tiderna går inte att läsa. Skriv till exempel 18 eller 18:30."; return plan; }
            if (start != null && end != null && string.CompareOrdinal(end, start) <= 0)
            { plan.Error = "Sluttiden måste vara efter starttiden."; return plan; }

            var breaks = new List<TrainingSchedulePlanner.DateRange>();
            foreach (var b in input.Breaks ?? new())
            {
                if (!TryDate(b.From, out var bf)) continue;
                var bt = TryDate(b.To, out var x) ? x : bf;
                breaks.Add(new TrainingSchedulePlanner.DateRange(bf, bt < bf ? bf : bt));
            }

            var rotation = (input.Rotation ?? new()).Where(m => m > 0).ToList();
            var occasions = TrainingSchedulePlanner.Expand(from, to, days, breaks,
                input.SkjutledareMemberId is > 0 ? input.SkjutledareMemberId : null,
                rotation.Count > 0 ? rotation : null);

            plan.Occasions = occasions;
            plan.BreakRanges = breaks;
            plan.From = from; plan.To = to; plan.Days = days; plan.Start = start; plan.End = end;
            plan.Count = occasions.Count;
            plan.Capped = occasions.Count >= TrainingSchedulePlanner.MaxOccasions;
            plan.FirstDate = occasions.FirstOrDefault()?.Date.ToString("yyyy-MM-dd");
            plan.LastDate = occasions.LastOrDefault()?.Date.ToString("yyyy-MM-dd");
            plan.Summary = Describe(plan, breaks.Count);
            return plan;
        }

        /// <summary>Skapar schemat och alla dess tillfällen i EN transaktion.</summary>
        public (int ScheduleId, int Created, string? Error) CreateSchedule(ScheduleInput input, int actingMemberId)
        {
            var plan = Plan(input);
            if (plan.Error != null) return (0, 0, plan.Error);
            if (plan.Count == 0) return (0, 0, "Schemat ger inga tillfällen — kontrollera veckodagar, period och uppehåll.");

            var rotation = (input.Rotation ?? new()).Where(m => m > 0).ToList();
            var now = DateTime.Now;
            var schedule = new ClubTrainingSchedule
            {
                ClubId = input.ClubId,
                Name = input.Name!.Trim(),
                Discipline = NormaliseDiscipline(input.Discipline),
                Weekdays = string.Join(",", plan.Days),
                StartTime = plan.Start,
                EndTime = plan.End,
                PeriodFrom = plan.From,
                PeriodTo = plan.To,
                Breaks = plan.BreakRanges.Count == 0 ? null : JsonSerializer.Serialize(
                    (input.Breaks ?? new()).Select(b => new { b.Label, b.From, b.To })),
                DefaultSkjutledareMemberId = input.SkjutledareMemberId is > 0 ? input.SkjutledareMemberId : null,
                RotatingSkjutledare = rotation.Count > 0 ? string.Join(",", rotation) : null,
                Venue = Blank(input.Venue),
                RegistrationRequired = IsTrue(input.RegistrationRequired),
                MaxParticipants = input.MaxParticipants is > 0 ? input.MaxParticipants : null,
                LoanWeaponsOffered = IsTrue(input.LoanWeaponsOffered),
                IsActive = true,
                CreatedByMemberId = actingMemberId,
                CreatedDate = now,
                UpdatedDate = now
            };

            using var db = _databaseFactory.CreateDatabase();
            using (var tx = db.GetTransaction())
            {
                db.Insert(schedule);
                foreach (var o in plan.Occasions)
                {
                    db.Insert(new ClubTraining
                    {
                        ClubId = input.ClubId,
                        ScheduleId = schedule.Id,
                        Date = o.Date,
                        StartTime = plan.Start,
                        EndTime = plan.End,
                        Discipline = schedule.Discipline,
                        Name = schedule.Name,
                        Venue = schedule.Venue,
                        SkjutledareMemberId = o.SkjutledareMemberId,
                        RegistrationRequired = schedule.RegistrationRequired,
                        MaxParticipants = schedule.MaxParticipants,
                        LoanWeaponsOffered = schedule.LoanWeaponsOffered,
                        CreatedByMemberId = actingMemberId,
                        CreatedDate = now,
                        UpdatedDate = now
                    });
                }
                tx.Complete();
            }
            FeedChanged();
            return (schedule.Id, plan.Count, null);
        }

        // ── Kopiera en träning (ersätter "Nytt träningsschema", Stefan 2026-10-05) ──────────────────
        // Man skapar först EN träning och kopierar den sedan: till en period, eller dag för dag i
        // kalendern. Kopiorna hör till samma serie (ScheduleId), så en ändring kan gälla "den här och
        // alla kommande". Ingen ny tabell: en schemarad blir seriens nyckel.

        private static Dictionary<int, string> SeriesNames(IUmbracoDatabase db, int clubId)
            => db.Fetch<ClubTrainingSchedule>("WHERE ClubId = @0", clubId)
                 .ToDictionary(s => s.Id, s => s.Name ?? "");

        /// <summary>
        /// Ett namn ingen annan serie i klubben har. Två serier med samma namn går inte att skilja åt
        /// i listan och i "Ta bort hela serien" — därför "(2)", "(3)" när förlagans namn redan är taget.
        /// </summary>
        private static string UniqueSeriesName(IUmbracoDatabase db, int clubId, string wanted, int exceptId)
        {
            var taken = db.Fetch<ClubTrainingSchedule>("WHERE ClubId = @0 AND Id <> @1", clubId, exceptId)
                .Select(s => (s.Name ?? "").Trim()).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var name = (wanted ?? "").Trim();
            if (name.Length == 0) name = "Serie";
            if (!taken.Contains(name)) return name;
            for (var i = 2; ; i++) if (!taken.Contains($"{name} ({i})")) return $"{name} ({i})";
        }

        /// <summary>
        /// Prövar ett serienamn för träningen UTAN att skriva något — så att en kopiering kan stoppas
        /// innan förlagan görs till en serie. Träningens egen serie räknas inte som krock.
        /// </summary>
        public string? SeriesNameError(int trainingId, string? name)
        {
            var t = Get(trainingId);
            if (t == null) return "Träningen finns inte.";
            var clean = (name ?? "").Trim();
            if (clean.Length == 0) return "Ange ett namn på serien.";
            if (clean.Length > 200) return "Namnet är för långt (högst 200 tecken).";
            using var db = _databaseFactory.CreateDatabase();
            var clash = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.ClubTrainingSchedule WHERE ClubId = @0 AND Id <> @1 AND Name = @2",
                t.ClubId, t.ScheduleId ?? 0, clean);
            return clash > 0 ? $"Klubben har redan en serie som heter {clean}. Välj ett annat namn, så att serierna går att skilja åt." : null;
        }

        /// <summary>Byter namn på träningens serie. Vägrar ett namn en annan serie i klubben redan har.</summary>
        public string? RenameSeries(int trainingId, string? name)
        {
            var t = Get(trainingId);
            if (t?.ScheduleId is not int sid) return "Träningen ingår inte i någon serie.";
            var error = SeriesNameError(trainingId, name);
            if (error != null) return error;
            using var db = _databaseFactory.CreateDatabase();
            db.Execute("UPDATE dbo.ClubTrainingSchedule SET Name = @1, UpdatedDate = GETDATE() WHERE Id = @0", sid, (name ?? "").Trim());
            return null;
        }

        /// <summary>Gör träningen till förlaga i en serie (om den inte redan är det) och returnerar seriens id.</summary>
        public int EnsureSeriesFor(int trainingId, int actingMemberId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var t = db.SingleOrDefault<ClubTraining>("WHERE Id = @0", trainingId);
            return t == null ? 0 : EnsureSeries(db, t, actingMemberId);
        }

        /// <summary>Ser till att träningen hör till en serie och returnerar seriens id.</summary>
        private int EnsureSeries(IUmbracoDatabase db, ClubTraining source, int actingMemberId)
        {
            if (source.ScheduleId is > 0) return source.ScheduleId.Value;
            var now = DateTime.Now;
            var iso = ((int)source.Date.DayOfWeek + 6) % 7 + 1;
            var schedule = new ClubTrainingSchedule
            {
                ClubId = source.ClubId, Name = UniqueSeriesName(db, source.ClubId, source.Name, 0), Discipline = source.Discipline,
                Weekdays = iso.ToString(CultureInfo.InvariantCulture),
                StartTime = source.StartTime, EndTime = source.EndTime,
                PeriodFrom = source.Date.Date, PeriodTo = source.Date.Date,
                DefaultSkjutledareMemberId = source.SkjutledareMemberId, Venue = source.Venue, RangeId = source.RangeId,
                RegistrationRequired = source.RegistrationRequired, MaxParticipants = source.MaxParticipants,
                LoanWeaponsOffered = source.LoanWeaponsOffered, IsActive = true,
                CreatedByMemberId = actingMemberId, CreatedDate = now, UpdatedDate = now
            };
            db.Insert(schedule);
            db.Execute("UPDATE dbo.ClubTraining SET ScheduleId = @1 WHERE Id = @0", source.Id, schedule.Id);
            source.ScheduleId = schedule.Id;
            return schedule.Id;
        }

        public class CopyResult
        {
            public List<int> CreatedIds { get; set; } = new();
            public List<string> CreatedDates { get; set; } = new();
            /// <summary>Datum där serien redan har ett tillfälle — de hoppas över, aldrig dubbleras.</summary>
            public List<string> SkippedDates { get; set; } = new();
            public string? Error { get; set; }
        }

        /// <summary>
        /// Kopierar träningen till de angivna datumen. Allt följer med utom datumet: namn, tider, gren,
        /// plats, skjutledare (om inget annat anges per datum), anmälan, platser, priser, lånevapen och
        /// obligatoriskt. Sista anmälningsdag flyttas lika många dagar som träningen. En transaktion.
        /// </summary>
        public CopyResult CopyTo(int sourceId, IEnumerable<(DateTime Date, int? Skjutledare)> targets, int actingMemberId)
        {
            var result = new CopyResult();
            using var db = _databaseFactory.CreateDatabase();
            var src = db.SingleOrDefault<ClubTraining>("WHERE Id = @0", sourceId);
            if (src == null) { result.Error = "Träningen finns inte."; return result; }
            var list = targets.GroupBy(x => x.Date.Date).Select(g => g.First()).OrderBy(x => x.Date).ToList();
            if (list.Count == 0) { result.Error = "Inga datum valda."; return result; }
            if (list.Count > TrainingSchedulePlanner.MaxOccasions)
            { result.Error = $"Högst {TrainingSchedulePlanner.MaxOccasions} tillfällen åt gången."; return result; }

            using var tx = db.GetTransaction();
            var seriesId = EnsureSeries(db, src, actingMemberId);
            var taken = db.Fetch<DateTime>("SELECT [Date] FROM dbo.ClubTraining WHERE ScheduleId = @0", seriesId)
                .Select(d => d.Date).ToHashSet();
            var now = DateTime.Now;
            foreach (var (date, leader) in list)
            {
                var day = date.Date;
                if (taken.Contains(day)) { result.SkippedDates.Add(day.ToString("yyyy-MM-dd")); continue; }
                var shift = (day - src.Date.Date).Days;
                var copy = new ClubTraining
                {
                    ClubId = src.ClubId, ScheduleId = seriesId, Date = day,
                    StartTime = src.StartTime, EndTime = src.EndTime, Discipline = src.Discipline, Name = src.Name,
                    Venue = src.Venue, RangeId = src.RangeId,
                    SkjutledareMemberId = leader is > 0 ? leader : src.SkjutledareMemberId,
                    Description = src.Description, IsCancelled = false,
                    RegistrationRequired = src.RegistrationRequired, MaxParticipants = src.MaxParticipants,
                    RegistrationDeadline = src.RegistrationDeadline?.AddDays(shift),
                    Prices = src.Prices, SwishNumber = src.SwishNumber, Audience = src.Audience,
                    LoanWeaponsOffered = src.LoanWeaponsOffered, IsMandatory = src.IsMandatory,
                    CreatedByMemberId = actingMemberId, CreatedDate = now, UpdatedDate = now
                };
                db.Insert(copy);
                RangeBookingSections.Copy(db, HpskSite.Models.RangeCalendarKind.Training, src.Id, copy.Id);
                taken.Add(day);
                result.CreatedIds.Add(copy.Id);
                result.CreatedDates.Add(day.ToString("yyyy-MM-dd"));
            }
            // Seriens period följer tillfällena (informativt — inget läser den som regel).
            db.Execute(@"UPDATE s SET PeriodFrom = x.f, PeriodTo = x.t, UpdatedDate = GETDATE()
FROM dbo.ClubTrainingSchedule s CROSS APPLY (SELECT MIN([Date]) f, MAX([Date]) t FROM dbo.ClubTraining WHERE ScheduleId = s.Id) x
WHERE s.Id = @0", seriesId);
            tx.Complete();
            FeedChanged();
            return result;
        }

        public class CopyPeriodInput
        {
            public int SourceId { get; set; }
            /// <summary>ISO-veckodagar, 1 = måndag.</summary>
            public List<int>? Weekdays { get; set; }
            public string? From { get; set; }
            public string? To { get; set; }
            public List<BreakInput>? Breaks { get; set; }
            /// <summary>Turas om. Tom = förlagans skjutledare varje gång.</summary>
            public List<int>? Rotation { get; set; }
            /// <summary>Seriens namn. Tomt = behåll (eller förlagans namn för en ny serie).</summary>
            public string? SeriesName { get; set; }
        }

        /// <summary>Räknar ut datumen för "Kopiera till en period" — samma funktion för förhandsvisning och skapande.</summary>
        public (List<TrainingSchedulePlanner.Occasion> Occasions, List<string> AlreadyInSeries, string? Error) PlanCopyPeriod(CopyPeriodInput input)
        {
            var src = Get(input.SourceId);
            if (src == null) return (new(), new(), "Träningen finns inte.");
            var days = (input.Weekdays ?? new()).Where(d => d is >= 1 and <= 7).Distinct().OrderBy(d => d).ToList();
            if (days.Count == 0) return (new(), new(), "Välj minst en veckodag.");
            if (!TryDate(input.From, out var from) || !TryDate(input.To, out var to)) return (new(), new(), "Ange från- och till-datum.");
            if (to < from) return (new(), new(), "Till-datumet måste vara efter från-datumet.");
            var breaks = new List<TrainingSchedulePlanner.DateRange>();
            foreach (var b in input.Breaks ?? new())
            {
                if (!TryDate(b.From, out var bf)) continue;
                var bt = TryDate(b.To, out var x) ? x : bf;
                breaks.Add(new TrainingSchedulePlanner.DateRange(bf, bt < bf ? bf : bt));
            }
            var rotation = (input.Rotation ?? new()).Where(m => m > 0).ToList();
            var occ = TrainingSchedulePlanner.Expand(from, to, days, breaks, src.SkjutledareMemberId, rotation.Count > 0 ? rotation : null);
            var already = new List<string>();
            if (src.ScheduleId is > 0)
            {
                using var db = _databaseFactory.CreateDatabase();
                var taken = db.Fetch<DateTime>("SELECT [Date] FROM dbo.ClubTraining WHERE ScheduleId = @0", src.ScheduleId)
                    .Select(d => d.Date).ToHashSet();
                already = occ.Where(o => taken.Contains(o.Date.Date)).Select(o => o.Date.ToString("yyyy-MM-dd")).ToList();
            }
            else already = occ.Where(o => o.Date.Date == src.Date.Date).Select(o => o.Date.ToString("yyyy-MM-dd")).ToList();
            return (occ, already, null);
        }

        /// <summary>
        /// "Den här och alla kommande": för över det som beskriver träningen till seriens senare,
        /// ännu inte passerade tillfällen. Datum, skjutledare och inställt-läge är per tillfälle och
        /// rörs aldrig; passerade tillfällen rörs aldrig. Returnerar antalet ändrade.
        /// </summary>
        public int ApplyToFollowing(int trainingId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var t = db.SingleOrDefault<ClubTraining>("WHERE Id = @0", trainingId);
            if (t?.ScheduleId is not > 0) return 0;
            // Banan och vallen följer med: en serie flyttar till en annan bana i sin helhet.
            var changed = db.Execute(@"UPDATE dbo.ClubTraining SET Name = @2, StartTime = @3, EndTime = @4, Discipline = @5,
    Venue = @6, Description = @7, RegistrationRequired = @8, MaxParticipants = @9, LoanWeaponsOffered = @10,
    IsMandatory = @11, RangeId = @12,
    RegistrationDeadline = CASE WHEN @13 IS NULL THEN NULL ELSE DATEADD(day, -CAST(@13 AS int), [Date]) END, UpdatedDate = GETDATE()
WHERE ScheduleId = @0 AND [Date] > @1 AND [Date] >= CAST(GETDATE() AS date)",
                t.ScheduleId, t.Date.Date, t.Name, t.StartTime, t.EndTime, t.Discipline, t.Venue, t.Description,
                t.RegistrationRequired, t.MaxParticipants, t.LoanWeaponsOffered, t.IsMandatory, t.RangeId,
                // Dagar före träningen följer med, så "dagen före" gäller varje tillfälle i serien.
                t.RegistrationDeadline is DateTime rd ? (object)(t.Date.Date - rd.Date).Days : DBNull.Value);
            // Vallarna följer med (en vall-lista per tillfälle).
            var mine = RangeBookingSections.Load(db, HpskSite.Models.RangeCalendarKind.Training, new[] { t.Id }).GetValueOrDefault(t.Id) ?? new List<int>();
            foreach (var fid in db.Fetch<int>("SELECT Id FROM dbo.ClubTraining WHERE ScheduleId = @0 AND [Date] > @1 AND [Date] >= CAST(GETDATE() AS date)", t.ScheduleId, t.Date.Date))
                RangeBookingSections.Replace(db, HpskSite.Models.RangeCalendarKind.Training, fid, t.RangeId != null ? mine : new List<int>());
            FeedChanged();
            return changed;
        }

        /// <summary>Klubbens träningar att kopiera från: en rad per serie (senaste tillfället) och varje fristående träning.</summary>
        public List<TrainingRow> CopySources(int clubId)
        {
            var all = List(clubId, DateTime.Today.AddMonths(-6), DateTime.Today.AddYears(2));
            return all.GroupBy(r => r.ScheduleId is > 0 ? "s" + r.ScheduleId : "t" + r.Id)
                .Select(g => g.OrderBy(r => r.Date).Last())
                .OrderBy(r => r.Name, StringComparer.Create(new CultureInfo("sv-SE"), true)).ToList();
        }

        /// <summary>Byter skjutledare för ett tillfälle. null = ingen utsedd.</summary>
        public string? SetSkjutledare(int trainingId, int? memberId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var n = db.Execute("UPDATE dbo.ClubTraining SET SkjutledareMemberId = @1, UpdatedDate = GETDATE() WHERE Id = @0",
                trainingId, memberId is > 0 ? memberId : null);
            FeedChanged();
            return n == 1 ? null : "Träningen finns inte.";
        }

        public string? SetCancelled(int trainingId, bool cancelled)
        {
            using var db = _databaseFactory.CreateDatabase();
            var n = db.Execute("UPDATE dbo.ClubTraining SET IsCancelled = @1, UpdatedDate = GETDATE() WHERE Id = @0",
                trainingId, cancelled);
            FeedChanged();
            return n == 1 ? null : "Träningen finns inte.";
        }

        /// <summary>Raderar ett tillfälle — bara när ingen är anmäld och inget vapen bokat.</summary>
        /// <summary>Vad som hänger på ett tillfälle — det en borttagning tar med sig.</summary>
        public record DeleteImpact(int People, int Bookings, int OutBookings)
        {
            public bool IsEmpty => People == 0 && Bookings == 0;
        }

        public DeleteImpact Impact(int trainingId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var people = db.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM dbo.ClubEventParticipant WHERE OccasionKind = @0 AND EventId = @1",
                ClubEvents.OccasionTraining, trainingId);
            int bookings = 0, outBookings = 0;
            try
            {
                bookings = db.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM dbo.FirearmBooking WHERE OccasionKind = @0 AND OccasionId = @1 AND Status IN (@2)",
                    FirearmOccasionKind.Training, trainingId, FirearmBookingStatus.Blocking);
                outBookings = db.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM dbo.FirearmBooking WHERE OccasionKind = @0 AND OccasionId = @1 AND Status = @2",
                    FirearmOccasionKind.Training, trainingId, FirearmBookingStatus.Utlamnad);
            }
            catch { /* tabellen saknas — inga bokningar */ }
            return new DeleteImpact(people, bookings, outBookings);
        }

        /// <summary>
        /// Tar bort ett tillfälle. Har det anmälda eller lånevapenbokningar krävs <paramref name="force"/>
        /// (Stefan 2026-10-05: det ska gå, men med rekommendationen att ställa in i stället). Då följer
        /// anmälningarna och närvaron med, och reserverade lånevapen AVBOKAS — en bokning får aldrig
        /// fortsätta blockera ett vapen för ett tillfälle som inte finns.
        /// ⚠️ Ett UTLÄMNAT vapen stoppar alltid: vapnet är ute, och utan tillfället tappar registret spåret
        /// av vem som har det. Återlämningen registreras först.
        /// Kursens serier (TrainingScores/MarkenSeries) är medlemmarnas egna skott och står kvar;
        /// bara kopplingen till tillfället tas bort.
        /// </summary>
        public string? Delete(int trainingId, bool force = false, int actorMemberId = 0)
        {
            var impact = Impact(trainingId);
            if (impact.OutBookings > 0)
                return $"Ett lånevapen är utlämnat för träningen. Registrera återlämningen i valvet innan träningen tas bort.";
            if (!impact.IsEmpty && !force)
                return $"Träningen har {impact.People} anmälda och {impact.Bookings} lånevapenbokningar. Ställ in den i stället — då får de som anmält sig se det.";

            using var db = _databaseFactory.CreateDatabase();
            using var tx = db.GetTransaction();
            if (impact.Bookings > 0)
                db.Execute(@"UPDATE dbo.FirearmBooking SET Status = @0, CancelledAt = GETDATE(), CancelledByMemberId = @1,
                                    CancelReason = N'Träningen togs bort'
                             WHERE OccasionKind = @2 AND OccasionId = @3 AND Status = @4",
                    FirearmBookingStatus.Avbokad, actorMemberId, FirearmOccasionKind.Training, trainingId, FirearmBookingStatus.Reserverad);
            db.Execute("DELETE FROM dbo.ClubEventParticipant WHERE OccasionKind = @0 AND EventId = @1", ClubEvents.OccasionTraining, trainingId);
            db.Execute("DELETE FROM dbo.TrainingCourseNote WHERE TrainingId = @0", trainingId);
            db.Execute("DELETE FROM dbo.TrainingCourseSeries WHERE TrainingId = @0", trainingId);
            RangeBookingSections.Delete(db, HpskSite.Models.RangeCalendarKind.Training, trainingId);
            var n = db.Execute("DELETE FROM dbo.ClubTraining WHERE Id = @0", trainingId);
            tx.Complete();
            if (n == 1 && !impact.IsEmpty)
                _logger.LogInformation("Träning {Id} borttagen med {People} anmälda och {Bookings} lånevapenbokningar av medlem {Actor}",
                    trainingId, impact.People, impact.Bookings, actorMemberId);
            FeedChanged();
            return n == 1 ? null : "Träningen finns inte.";
        }

        public class DeleteManyResult
        {
            public List<int> DeletedIds { get; } = new();
            /// <summary>Tillfällen som inte kan tas bort alls (utlämnat lånevapen), med skälet.</summary>
            public List<string> Blocked { get; } = new();
            /// <summary>Tillfällen med anmälda/bokningar som väntar på bekräftelse (force).</summary>
            public List<string> NeedsConfirm { get; } = new();
        }

        /// <summary>
        /// Tar bort flera träningar i en klubb, med samma regler som <see cref="Delete"/>. Utan
        /// <paramref name="force"/> tas bara tomma tillfällen bort och de med anmälda räknas upp i
        /// NeedsConfirm. Id:n utanför klubben ignoreras (anroparen har prövat behörigheten för klubben).
        /// En serie som blir tom tas bort med sina tillfällen.
        /// </summary>
        public DeleteManyResult DeleteMany(int clubId, IEnumerable<int> ids, bool force = false, int actorMemberId = 0)
        {
            var result = new DeleteManyResult();
            var wanted = ids.Where(i => i > 0).Distinct().ToList();
            if (wanted.Count == 0) return result;
            using var db = _databaseFactory.CreateDatabase();
            var sv = CultureInfo.GetCultureInfo("sv-SE");
            var schedules = new HashSet<int>();
            // Chunkat: IN (@0) tar slut kring 2100 parametrar och gör det tyst.
            foreach (var chunk in wanted.Chunk(500))
            {
                var rows = db.Fetch<ClubTraining>("WHERE ClubId = @0 AND Id IN (@1)", clubId, chunk);
                foreach (var t in rows.OrderBy(r => r.Date))
                {
                    var label = $"{t.Date.ToString("ddd d MMM", sv)} {t.Name}";
                    var impact = Impact(t.Id);
                    // Anmälda/bokningar utan bekräftelse: inget tas bort, men tillfället räknas upp så att
                    // ytan kan fråga EN gång för alla och sedan skicka samma urval med force.
                    if (impact.OutBookings == 0 && !impact.IsEmpty && !force)
                    {
                        result.NeedsConfirm.Add($"{label} — {impact.People} anmälda" +
                            (impact.Bookings > 0 ? $", {impact.Bookings} lånevapen" : ""));
                        continue;
                    }
                    var error = Delete(t.Id, force, actorMemberId);
                    if (error == null)
                    {
                        result.DeletedIds.Add(t.Id);
                        if (t.ScheduleId is int sid) schedules.Add(sid);
                    }
                    else result.Blocked.Add($"{label}: {error}");
                }
            }
            foreach (var sid in schedules)
            {
                try
                {
                    db.Execute(@"DELETE FROM dbo.ClubTrainingSchedule WHERE Id = @0
                                 AND NOT EXISTS (SELECT 1 FROM dbo.ClubTraining WHERE ScheduleId = @0)", sid);
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Tom träningsserie {Id} kunde inte tas bort", sid); }
            }
            return result;
        }

        /// <summary>Id:n i träningens serie — alla, eller bara från och med träningen.</summary>
        public List<int> SeriesIds(int trainingId, bool fromThisOn)
        {
            var t = Get(trainingId);
            if (t == null) return new();
            if (t.ScheduleId is not int sid) return new() { t.Id };
            using var db = _databaseFactory.CreateDatabase();
            return fromThisOn
                ? db.Fetch<int>("SELECT Id FROM dbo.ClubTraining WHERE ScheduleId = @0 AND [Date] >= @1", sid, t.Date.Date)
                : db.Fetch<int>("SELECT Id FROM dbo.ClubTraining WHERE ScheduleId = @0", sid);
        }

        private static readonly string[] DayNames = { "", "mån", "tis", "ons", "tor", "fre", "lör", "sön" };

        private static string Describe(SchedulePlan p, int breakCount)
        {
            if (p.Count == 0) return "Schemat ger inga tillfällen.";
            var sv = CultureInfo.GetCultureInfo("sv-SE");
            var days = string.Join(" och ", p.Days.Select(d => DayNames[d]));
            var range = $"{p.From.ToString("d MMM", sv)}–{p.To.ToString("d MMM", sv)}";
            var brk = breakCount == 0 ? "" : breakCount == 1 ? ", utan uppehållet" : $", utan {breakCount} uppehåll";
            var cap = p.Capped ? $" (högst {TrainingSchedulePlanner.MaxOccasions} — kortare period?)" : "";
            return $"Skapar {p.Count} tillfällen ({days}, {range}{brk}){cap}.";
        }

        private static string? NormaliseDiscipline(string? raw)
        {
            var c = ActivityDiscipline.Canonical(raw);
            return c.Length == 0 ? null : c;
        }

        private static bool TryDate(string? s, out DateTime d)
            => DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

        /// <summary>Tom = inget klockslag (giltigt). Annars "11", "1130", "11.30", "11:30" → "HH:mm"
        /// (<see cref="ClockTime"/> — samma tolkning som fältet i webbläsaren).</summary>
        private static bool TryTime(string? s, out string? time) => ClockTime.TryNormalize(s, out time);

        private static bool IsTrue(string? v)
            => v != null && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase));

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
