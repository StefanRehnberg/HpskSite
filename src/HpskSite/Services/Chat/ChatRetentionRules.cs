namespace HpskSite.Services.Chat
{
    public enum ChatRetentionChange { None, Lengthen, Shorten }

    public enum ChatRetentionHealth { Ok, NeverRan, Error, Stuck, Overdue }

    /// <summary>Det hälsokontrollen behöver veta om den senaste körningen.</summary>
    public readonly record struct ChatRetentionRunFacts(string StoppedBy, DateTime StartedDate, DateTime? FinishedDate);

    /// <summary>
    /// Gallringens regler (klubbens chatt 1b-2) som rena funktioner. Gallringen raderar på riktigt och kan inte ångras.
    /// Stefans beslut 2026-12-02: klubbens val 3/6/12 månader (förval 12) gäller ALLA kanaler; en förkortning träder i kraft först efter 3 dagars karens;
    /// en anmälans text och bild släpps 90 dagar efter att den hanterats och raden efter 12 månader; en anmälan som aldrig hanterats ger larm efter 90 dagar.
    /// SQL-satserna i <see cref="ChatStore"/> tar samma konstanter som parametrar, så reglerna står på ETT ställe.
    /// </summary>
    public static class ChatRetentionRules
    {
        public const int DefaultMonths = 12;
        public const int ShorteningGraceDays = 3;
        /// <summary>Ett meddelande vars innehåll gallrats (eller som tagits bort) är ett tomt skal, och skalet hårdraderas först efter så här många dagar.</summary>
        public const int ShellDays = 30;
        public const int ReportContentDays = 90;
        public const int ReportRowMonths = 12;
        public const int UnhandledReportAlarmDays = 90;
        public static readonly TimeSpan StuckAfter = TimeSpan.FromHours(6);
        public static readonly TimeSpan OverdueAfter = TimeSpan.FromHours(36);

        public static bool IsValidMonths(int months) => months is 3 or 6 or 12;

        /// <summary>Det lagrade värdet, eller förvalet 12 när det saknas eller inte är ett av de tre tillåtna.</summary>
        public static int Effective(int? stored) => stored.HasValue && IsValidMonths(stored.Value) ? stored.Value : DefaultMonths;

        /// <summary>Äldre än så här gallras. AddMonths klämmer mot sista dagen i månaden, så gränsen aldrig hamnar på ett datum som inte finns.</summary>
        public static DateTime Cutoff(DateTime now, int months) => now.AddMonths(-months);

        /// <summary>Strikt äldre än gränsen: ett meddelande exakt på gränsen gallras inte än.</summary>
        public static bool IsExpired(DateTime created, DateTime now, int months) => created < Cutoff(now, months);

        public static ChatRetentionChange Classify(int current, int requested)
            => requested == current ? ChatRetentionChange.None : requested > current ? ChatRetentionChange.Lengthen : ChatRetentionChange.Shorten;

        /// <summary>När ändringen gäller: en förlängning direkt (inget försvinner), en förkortning efter karensen.</summary>
        public static DateTime EffectiveFrom(ChatRetentionChange change, DateTime now)
            => change == ChatRetentionChange.Shorten ? now.AddDays(ShorteningGraceDays) : now;

        public static bool PendingDue(DateTime? pendingFrom, DateTime now) => pendingFrom.HasValue && pendingFrom.Value <= now;

        /// <summary>
        /// Får skalet hårdraderas? Först 30 dagar efter att det blev ett skal, och aldrig medan en rapport eller en bild pekar på det
        /// (<c>FK_ClubChatReport_Message</c> är NO ACTION: en hanterad rapport fäller annars hela DELETE-satsen, varje natt, på samma rad).
        /// </summary>
        public static bool ShellPurgeable(DateTime? deletedDate, DateTime now, bool hasReport, bool hasImage)
            => deletedDate.HasValue && !hasReport && !hasImage && deletedDate.Value < now.AddDays(-ShellDays);

        /// <summary>En hanterad rapports text, kommentar och bildreferens släpps 90 dagar efter hanterad. En obehandlad släpper aldrig något.</summary>
        public static bool ReportContentReleasable(string state, DateTime? handledDate, DateTime now)
            => state == "Handled" && handledDate.HasValue && handledDate.Value < now.AddDays(-ReportContentDays);

        /// <summary>Raden tas bort 12 månader efter hanterad (då släpper den också sitt grepp om meddelandeskalet).</summary>
        public static bool ReportRowDeletable(string state, DateTime? handledDate, DateTime now)
            => state == "Handled" && handledDate.HasValue && handledDate.Value < now.AddMonths(-ReportRowMonths);

        /// <summary>En rapport som aldrig hanterats får inte hålla ett meddelande för alltid: larm efter 90 dagar.</summary>
        public static bool UnhandledReportAlarm(string state, DateTime created, DateTime now)
            => state != "Handled" && created < now.AddDays(-UnhandledReportAlarmDays);

        public static ChatRetentionHealth Health(ChatRetentionRunFacts? last, DateTime now)
        {
            if (last == null) return ChatRetentionHealth.NeverRan;
            var run = last.Value;
            if (run.StoppedBy == "Error") return ChatRetentionHealth.Error;
            if (run.StoppedBy == "Running") return now - run.StartedDate > StuckAfter ? ChatRetentionHealth.Stuck : ChatRetentionHealth.Ok;
            var finished = run.FinishedDate ?? run.StartedDate;
            return now - finished > OverdueAfter ? ChatRetentionHealth.Overdue : ChatRetentionHealth.Ok;
        }
    }
}
