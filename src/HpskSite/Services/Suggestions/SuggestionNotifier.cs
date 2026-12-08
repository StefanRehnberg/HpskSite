using HpskSite.Services.Hosting;
using HpskSite.Services.Mail;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services.Suggestions
{
    /// <summary>
    /// Skickar köade statusbesked (<c>SuggestionNotice</c> med MailState 1). Notisraderna skrevs i SAMMA transaktion som statusbytet (<see cref="SuggestionStore.SetStatus"/>) — här skickas de, aldrig i en förfrågan:
    /// ett populärt förslag kan ha hundratals röstare och ett mejl per röstare går inte att skicka medan administratören väntar.
    /// <para><b>Ett samlat mejl per medlem och dygn</b> (claim före utskick med <see cref="RateCounterService.TryClaimOnce"/>): resten ligger kvar i kön till nästa dygn. Mejlet innehåller aldrig andra medlemmars namn, kommentarer
    /// eller röstlistor — bara förslagets rubrik, ny status och administratörens motivering. Varje mejl väljer Reply-To uttryckligen (sajtens egen). Kön gallras efter 14 dagar (ett mejl som aldrig gick iväg ger upp).
    /// Ett mejl vars adress saknas markeras som ersatt, inte som skickat.</para>
    /// </summary>
    public sealed class SuggestionNotifier
    {
        public const int MaxMembersPerSweep = 50;
        public const int GiveUpDays = 14;

        private readonly IUmbracoDatabaseFactory _factory;
        private readonly IMemberService _members;
        private readonly EmailService _email;
        private readonly RateCounterService _rate;
        private readonly PublicUrls _urls;
        private readonly ILogger<SuggestionNotifier> _logger;

        public SuggestionNotifier(IUmbracoDatabaseFactory factory, IMemberService members, EmailService email, RateCounterService rate, PublicUrls urls, ILogger<SuggestionNotifier> logger)
        {
            _factory = factory; _members = members; _email = email; _rate = rate; _urls = urls; _logger = logger;
        }

        private sealed class Pending
        {
            public int Id { get; set; }
            public int MemberId { get; set; }
            public int SuggestionId { get; set; }
            public string Reason { get; set; } = "";
            public string Kind { get; set; } = "";
            public string? ToStatus { get; set; }
            public string? Note { get; set; }
            public string Title { get; set; } = "";
        }

        /// <summary>Ett varv. Ger antalet skickade mejl.</summary>
        public async Task<int> SweepAsync(DateTime now)
        {
            List<Pending> pending;
            using (var db = _factory.CreateDatabase())
            {
                db.Execute("UPDATE dbo.SuggestionNotice SET MailState = 3 WHERE MailState = 1 AND CreatedDate < @0", now.AddDays(-GiveUpDays));
                pending = db.Fetch<Pending>(
                    @"SELECT TOP (500) n.Id, n.MemberId, n.SuggestionId, n.Reason, e.Kind, e.ToStatus, e.Note, s.Title
                      FROM dbo.SuggestionNotice n
                      JOIN dbo.SuggestionEvent e ON e.Id = n.EventId
                      JOIN dbo.Suggestion s ON s.Id = n.SuggestionId
                      WHERE n.MailState = 1 ORDER BY n.MemberId, n.Id");
            }
            if (pending.Count == 0) return 0;
            var baseUrl = _urls.Base(null);
            var sent = 0;
            foreach (var group in pending.GroupBy(p => p.MemberId).Take(MaxMembersPerSweep))
            {
                var ids = group.Select(p => p.Id).ToList();
                var member = _members.GetById(group.Key);
                if (member == null || string.IsNullOrWhiteSpace(member.Email)) { Mark(ids, 3, now); continue; }
                if (!_rate.TryClaimOnce($"forslag-mail:{group.Key}", TimeSpan.FromDays(1))) continue;   // redan mejlad i dag: ligger kvar till nästa dygn
                var (subject, paragraphs) = Compose(group.ToList());
                try
                {
                    var ok = await _email.SendBoardWorkNoticeAsync(member.Email.Trim(), member.Name ?? "", subject, paragraphs,
                        baseUrl.Length == 0 ? null : baseUrl + "/forslag", baseUrl.Length == 0 ? null : "Öppna Förslagslistan", MailReplyTo.SiteAdmin);
                    if (ok) { Mark(ids, 2, now); sent++; }
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Statusbesked om förslag till medlem {MemberId} gick inte iväg.", group.Key); }
            }
            return sent;
        }

        private void Mark(List<int> ids, byte state, DateTime now)
        {
            using var db = _factory.CreateDatabase();
            foreach (var chunk in ids.Chunk(1000))
                db.Execute("UPDATE dbo.SuggestionNotice SET MailState = @0, MailDate = @1 WHERE Id IN (@2)", state, now, chunk);
        }

        /// <summary>Ämne och stycken: ingen text om andra medlemmar, allt dynamiskt HTML-kodat (<see cref="SuggestionMailText"/>).</summary>
        private static (string Subject, List<string> Paragraphs) Compose(List<Pending> items)
        {
            var lines = items.Select(p => SuggestionMailText.Line(p.Title, p.Kind, p.ToStatus, p.Note, p.Reason == "author")).ToList();
            var subject = items.Count == 1 ? "Förslag: " + items[0].Title : $"Nytt om {items.Count} förslag";
            var paragraphs = new List<string> { items.Count == 1 ? "Det finns nytt om ett förslag på pistol.nu:" : "Det finns nytt om förslag på pistol.nu:" };
            paragraphs.AddRange(lines);
            paragraphs.Add("Du får det här mejlet för att du skrivit förslaget eller röstat på det. Du får högst ett mejl om dagen. Vill du inte få fler mejl om ett förslag kan du ta tillbaka din röst på det.");
            return (subject, paragraphs);
        }
    }

    /// <summary>Texterna i statusmejlen — ren funktion, testad. Allt som kommer från en människa (rubrik, motivering) HTML-kodas.</summary>
    public static class SuggestionMailText
    {
        public static string Line(string title, string kind, string? toStatus, string? note, bool isAuthor)
        {
            var t = SuggestionAlerts.H(title);
            string what = kind switch
            {
                "merged" => isAuthor ? "Ditt förslag har slagits ihop med ett liknande förslag. Rösterna och diskussionen finns kvar där." : "Förslaget har slagits ihop med ett liknande förslag.",
                _ => (isAuthor ? "Ditt förslag" : "Förslaget du röstat på") + " är nu: <strong>" + SuggestionAlerts.H(SuggestionRules.Label(toStatus)) + "</strong>.",
            };
            var n = string.IsNullOrWhiteSpace(note) ? "" : "<br><em>" + SuggestionAlerts.H(note) + "</em>";
            return $"<strong>{t}</strong><br>{what}{n}";
        }
    }

    /// <summary>Svepet var 5:e minut. Kör bara på publiceraren (<c>MayRunScheduled</c>). Ingen brytare: mejlen går så fort funktionen är live (Stefan 2026-12-08).</summary>
    public sealed class SuggestionNotificationHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(4);
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SuggestionNotificationHostedService> _logger;

        public SuggestionNotificationHostedService(IServiceScopeFactory scopeFactory, ILogger<SuggestionNotificationHostedService> logger)
        {
            _scopeFactory = scopeFactory; _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_scopeFactory.MayRunScheduled(nameof(SuggestionNotificationHostedService)))
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var sent = await scope.ServiceProvider.GetRequiredService<SuggestionNotifier>().SweepAsync(DateTime.Now);
                        if (sent > 0) _logger.LogInformation("Förslagslistans svep: {Sent} statusmejl.", sent);
                    }
                }
                catch (Exception ex) { _logger.LogError(ex, "Förslagslistans svep föll."); }
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Gallringen en gång om dygnet: raderade kommentarer efter 30 dagar, hanterade anmälningars fria text och lästa notiser efter 90. Kör bara på publiceraren.</summary>
    public sealed class SuggestionPurgeHostedService : IsolatedBackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(13);
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SuggestionPurgeHostedService> _logger;

        public SuggestionPurgeHostedService(IServiceScopeFactory scopeFactory, ILogger<SuggestionPurgeHostedService> logger)
        {
            _scopeFactory = scopeFactory; _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_scopeFactory.MayRunScheduled(nameof(SuggestionPurgeHostedService)))
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var factory = scope.ServiceProvider.GetRequiredService<IUmbracoDatabaseFactory>();
                        using var db = factory.CreateDatabase();
                        var n = SuggestionStore.PurgeOld(db, DateTime.Now);
                        if (n > 0) _logger.LogInformation("Förslagslistan: {N} raderade kommentarer gallrades.", n);
                    }
                }
                catch (Exception ex) { _logger.LogError(ex, "Förslagslistans gallring föll."); }
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>
    /// Startkontroll: larmar Critical om Förslagslistans tabeller eller unika index saknas (utan dem ger varje sida fel, och ett saknat unikt index betyder dubbla röster).
    /// En kontroll får aldrig översätta "kunde inte fråga" till "saknas": ett fel loggas som just det. Stoppar inte starten.
    /// </summary>
    public sealed class SuggestionSchemaGuardHostedService : IsolatedBackgroundService
    {
        public static readonly IReadOnlyList<string> RequiredTables = new[]
        {
            "dbo.Suggestion", "dbo.SuggestionVote", "dbo.SuggestionComment", "dbo.SuggestionCommentReport", "dbo.SuggestionReport", "dbo.SuggestionEvent", "dbo.SuggestionNotice",
        };

        /// <summary>(tabell, index): de unika index som är domare vid dubbelklick och två flikar.</summary>
        public static readonly IReadOnlyList<(string Table, string Index)> RequiredIndexes = new[]
        {
            ("dbo.SuggestionVote", "UX_SuggestionVote_SuggestionMember"),
            ("dbo.SuggestionNotice", "UX_SuggestionNotice_EventMember"),
            ("dbo.SuggestionEvent", "UX_SuggestionEvent_IdSuggestion"),
            ("dbo.SuggestionCommentReport", "UX_SuggestionCommentReport_Comment_Reporter"),
            ("dbo.SuggestionReport", "UX_SuggestionReport_Suggestion_Reporter"),
        };

        public static List<string> MissingTables(Func<string, bool> exists) => RequiredTables.Where(t => !exists(t)).ToList();
        public static List<string> MissingIndexes(Func<string, string, bool> exists) => RequiredIndexes.Where(i => !exists(i.Table, i.Index)).Select(i => i.Index).ToList();

        private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SuggestionSchemaGuardHostedService> _logger;

        public SuggestionSchemaGuardHostedService(IServiceScopeFactory scopeFactory, ILogger<SuggestionSchemaGuardHostedService> logger)
        {
            _scopeFactory = scopeFactory; _logger = logger;
        }

        protected override async Task ExecuteIsolatedAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(StartupDelay, stoppingToken); }
            catch (OperationCanceledException) { return; }
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var factory = scope.ServiceProvider.GetRequiredService<IUmbracoDatabaseFactory>();
                using var db = factory.CreateDatabase();
                var missing = MissingTables(t => db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(@0) IS NULL THEN 0 ELSE 1 END", t) == 1);
                if (missing.Count > 0)
                {
                    _logger.LogCritical("FÖRSLAGSLISTAN: tabellerna {Tables} saknas — /forslag ger fel. Kör Migrations/create-suggestion-tables.sql (guardad, säker att köra om).", string.Join(", ", missing));
                    return;
                }
                var missingIx = MissingIndexes((t, i) => db.ExecuteScalar<int>("SELECT COUNT(*) FROM sys.indexes WHERE name = @1 AND object_id = OBJECT_ID(@0)", t, i) > 0);
                if (missingIx.Count > 0)
                    _logger.LogCritical("FÖRSLAGSLISTAN: de unika indexen {Indexes} saknas — dubbla röster och dubbla anmälningar blir möjliga. Kör Migrations/create-suggestion-tables.sql.", string.Join(", ", missingIx));
            }
            catch (Exception ex) { _logger.LogError(ex, "Startkontrollen för Förslagslistans tabeller kunde inte genomföras."); }
        }
    }
}
