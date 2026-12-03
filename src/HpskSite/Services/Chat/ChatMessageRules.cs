namespace HpskSite.Services.Chat
{
    public enum ChatBodyCheck { Ok, Empty, TooLong }

    /// <summary>Rena regler för meddelanden, rapporter och olästa i klubbchatten (etapp 1a). Ingen databas, ingen klocka.</summary>
    public static class ChatMessageRules
    {
        public const int MaxBodyLength = 2000;
        public const int MaxCommentLength = 500;
        public const int ReportDueDays = 7;
        public const int UnreadCap = 99;

        /// <summary>Texten trimmas (radbrytningar inuti behålls) och får inte vara tom eller över taket.</summary>
        public static ChatBodyCheck CheckBody(string? body, out string clean)
        {
            clean = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (clean.Length == 0) return ChatBodyCheck.Empty;
            if (clean.Length > MaxBodyLength) return ChatBodyCheck.TooLong;
            return ChatBodyCheck.Ok;
        }

        /// <summary>Kontrolltecken (utom radbrytning/tabb) tas bort — de gör ingen nytta i en chatt och kan förvirra visningen.</summary>
        public static string StripControlChars(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var ch in s)
                if (!char.IsControl(ch) || ch is '\n' or '\t') sb.Append(ch);
            return sb.ToString();
        }

        /// <summary>Vem får ta bort ett meddelande: författaren själv, eller den som modererar kanalen.</summary>
        public static bool CanDelete(int actorMemberId, int? authorMemberId, bool actorModerates)
            => actorModerates || (authorMemberId.HasValue && authorMemberId.Value == actorMemberId);

        /// <summary>Hur länge efter att det skickats författaren får ändra texten.</summary>
        public static readonly TimeSpan EditWindow = TimeSpan.FromHours(24);

        /// <summary>
        /// Får <paramref name="actorMemberId"/> ändra texten i meddelandet nu? Bara författaren, bara ett riktigt användarmeddelande, inte borttaget, inom <see cref="EditWindow"/> och utan rapport.
        /// Ingen annan får ändra någons ord, inte heller den som modererar (hen kan ta bort det).
        /// </summary>
        public static bool CanEdit(int actorMemberId, int? authorMemberId, string kind, DateTime createdDate, DateTime now, bool deleted, bool reported)
            => kind == "User" && !deleted && !reported && authorMemberId.HasValue && authorMemberId.Value == actorMemberId
               && now - createdDate <= EditWindow && now >= createdDate;

        /// <summary>Ett systemmeddelande (inget författar-id) kan bara tas bort av den som modererar.</summary>
        public static bool IsRealUser(int? authorMemberId) => authorMemberId.HasValue;

        // ── Rapporter ──

        public const string CategoryInappropriate = "Inappropriate";
        public const string CategorySpam = "Spam";
        public const string CategorySerious = "Serious";

        public static bool IsKnownCategory(string? c) => c is CategoryInappropriate or CategorySpam or CategorySerious;

        /// <summary>Allvarligt/olagligt går direkt till sajtadmin och dolds för alla i kanalen tills det är granskat.</summary>
        public static bool GoesStraightToSiteAdmin(string category) => category == CategorySerious;

        public static DateTime DueDate(DateTime reportedAt) => reportedAt.AddDays(ReportDueDays);

        /// <summary>En öppen vanlig rapport går vidare till sajtadmin när fristen gått ut.</summary>
        public static bool ShouldEscalate(string state, string category, DateTime dueDate, DateTime now)
            => state == "Open" && category != CategorySerious && now >= dueDate;

        /// <summary>Hela dagar kvar, rundat uppåt. Toleransen (~86 s) tar bort avrundningen i DATETIME2(0): fristen lagras på hela sekunder och kan
        /// annars ligga en halv sekund över sju dygn, så en rapport som just gjorts visade "8 dagar kvar".</summary>
        public static int DaysLeft(DateTime dueDate, DateTime now)
            => Math.Max(0, (int)Math.Ceiling((dueDate - now).TotalDays - 0.001));

        // ── Olästa ──

        /// <summary>Antal olästa som visas: "99+" över taket. <paramref name="unread"/> är räknat över högst TOP 100.</summary>
        public static string UnreadLabel(int unread) => unread <= 0 ? "" : unread > UnreadCap ? "99+" : unread.ToString();

        /// <summary>Läsmarkören flyttas bara framåt.</summary>
        public static bool ShouldAdvanceMarker(int current, int proposed) => proposed > current;
    }
}
