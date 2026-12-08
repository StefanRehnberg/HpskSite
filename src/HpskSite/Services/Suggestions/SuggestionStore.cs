using System.Text;
using Microsoft.Data.SqlClient;
using NPoco;
using HpskSite.Services.SitePages;

namespace HpskSite.Services.Suggestions
{
    /// <summary>Ett förslag som det läses ur databasen. <see cref="AuthorMemberId"/> är för servern: ett publikt svar bär aldrig id:t (vyn får <see cref="HpskSite.Models.SuggestionCardModel"/>).</summary>
    public sealed class SuggestionRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public int? AuthorMemberId { get; set; }
        public bool IsAnonymous { get; set; }
        public string Status { get; set; } = SuggestionRules.New;
        public DateTime StatusDate { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime? EditedDate { get; set; }
        public int? MergedIntoId { get; set; }
        public DateTime? HiddenDate { get; set; }
        public string? HiddenReason { get; set; }
        public int VoteCount { get; set; }
        public int CommentCount { get; set; }
        public int MyVote { get; set; }
        public int HasUnread { get; set; }
        public int OpenReports { get; set; }
        /// <summary>Hur många andra än författaren som röstat eller kommenterat (styr om texten får ändras).</summary>
        public int OthersEngaged { get; set; }
    }

    public sealed class SuggestionCommentRow
    {
        public int Id { get; set; }
        public int? AuthorMemberId { get; set; }
        public string AuthorName { get; set; } = "";
        public bool IsAuthorOfSuggestion { get; set; }
        public string Body { get; set; } = "";
        public DateTime CreatedDate { get; set; }
        public DateTime? EditedDate { get; set; }
        public DateTime? DeletedDate { get; set; }
        public int OpenReports { get; set; }
        public bool IsDeleted => DeletedDate != null;
    }

    public sealed class SuggestionEventRow
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public string? FromStatus { get; set; }
        public string? ToStatus { get; set; }
        public string? Note { get; set; }
        public bool IsPublic { get; set; }
        public int? RelatedSuggestionId { get; set; }
        public int? MovedVotes { get; set; }
        public DateTime CreatedDate { get; set; }
    }

    public sealed class SuggestionSimilarRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Status { get; set; } = "";
        public int VoteCount { get; set; }
    }

    public sealed class SuggestionVoterRow
    {
        public int MemberId { get; set; }
        public DateTime CreatedDate { get; set; }
    }

    public enum SuggestionCreateResult { Ok, TooManyToday, TooManyOpen }
    public enum SuggestionVoteResult { Ok, Closed }
    public enum SuggestionChangeResult { Ok, NotFound, Conflict, Refused }
    public enum SuggestionDeleteResult { Deleted, Withdrawn, NotFound, Refused }

    /// <summary>
    /// Förslagslistans tabeller i SQL. Röst, anmälan och statusbyte har UNIKA index respektive villkorade UPDATE — indexet och villkoret är domaren, inte koden: två flikar eller ett dubbelklick ger en rad.
    /// Varje villkor (synligt, öppet, taket, vems raden är) sitter i SAMMA sats som skrivningen. Antalet röster räknas med COUNT (ingen räknarkolumn): en medlems radering och en kontosammanslagning
    /// skriver rösterna med rå SQL som går förbi appkoden, och en röst vars medlem saknas räknas ändå (Stefan 2026-12-08). Skriv alltid inom en scope så att en åtgärds delar går i EN transaktion.
    /// </summary>
    public static class SuggestionStore
    {
        private const string OpenStatuses = "('new','considering','planned')";

        // ── Förslag ───────────────────────────────────────────────────────────
        /// <summary>
        /// Lägger in ett förslag med författarens egen röst och tidslinjens första rad. Taken (3 per dygn, 10 öppna) sitter i INSERT-satsen.
        /// Författaren röstar automatiskt på sitt eget förslag så att det inte börjar på noll och så att författaren följer med vid en sammanslagning.
        /// </summary>
        public static (SuggestionCreateResult Result, int Id) Create(IDatabase db, int memberId, string title, string body, bool anonymous, DateTime now)
        {
            var id = db.ExecuteScalar<int?>(
                $@"INSERT INTO dbo.Suggestion (Title, Body, AuthorMemberId, IsAnonymous, Status, StatusDate, CreatedDate)
                   OUTPUT INSERTED.Id
                   SELECT @0, @1, @2, @3, 'new', @4, @4
                   WHERE (SELECT COUNT(*) FROM dbo.Suggestion WHERE AuthorMemberId = @2 AND CreatedDate >= @5) < @6
                     AND (SELECT COUNT(*) FROM dbo.Suggestion WHERE AuthorMemberId = @2 AND Status IN ('new','considering') AND HiddenDate IS NULL AND MergedIntoId IS NULL) < @7",
                title, body, memberId, anonymous, now, now.AddDays(-1), SuggestionRules.NewPerDay, SuggestionRules.OpenPerMember);
            if (id == null)
            {
                var today = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.Suggestion WHERE AuthorMemberId = @0 AND CreatedDate >= @1", memberId, now.AddDays(-1));
                return (today >= SuggestionRules.NewPerDay ? SuggestionCreateResult.TooManyToday : SuggestionCreateResult.TooManyOpen, 0);
            }
            AddEvent(db, id.Value, "created", null, null, null, true, null, null, memberId, now);
            db.Execute("INSERT INTO dbo.SuggestionVote (SuggestionId, MemberId, CreatedDate) VALUES (@0, @1, @2)", id.Value, memberId, now);
            return (SuggestionCreateResult.Ok, id.Value);
        }

        private const string RowColumns = @"s.Id, s.Title, s.Body, s.AuthorMemberId, s.IsAnonymous, s.Status, s.StatusDate, s.CreatedDate, s.EditedDate, s.MergedIntoId, s.HiddenDate, s.HiddenReason,
              (SELECT COUNT(*) FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id) AS VoteCount,
              (SELECT COUNT(*) FROM dbo.SuggestionComment c WHERE c.SuggestionId = s.Id AND c.DeletedDate IS NULL) AS CommentCount,
              CASE WHEN EXISTS (SELECT 1 FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id AND v.MemberId = @0) THEN 1 ELSE 0 END AS MyVote,
              CASE WHEN EXISTS (SELECT 1 FROM dbo.SuggestionNotice n WHERE n.SuggestionId = s.Id AND n.MemberId = @0 AND n.ReadDate IS NULL) THEN 1 ELSE 0 END AS HasUnread,
              CASE WHEN @1 = 1 THEN (SELECT COUNT(*) FROM dbo.SuggestionReport r WHERE r.SuggestionId = s.Id AND r.HandledDate IS NULL)
                              + (SELECT COUNT(*) FROM dbo.SuggestionCommentReport cr JOIN dbo.SuggestionComment cc ON cc.Id = cr.CommentId WHERE cc.SuggestionId = s.Id AND cr.HandledDate IS NULL)
                   ELSE 0 END AS OpenReports,
              (SELECT COUNT(*) FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id AND (s.AuthorMemberId IS NULL OR v.MemberId <> s.AuthorMemberId))
              + (SELECT COUNT(*) FROM dbo.SuggestionComment c WHERE c.SuggestionId = s.Id AND c.DeletedDate IS NULL AND (s.AuthorMemberId IS NULL OR c.AuthorMemberId IS NULL OR c.AuthorMemberId <> s.AuthorMemberId)) AS OthersEngaged";

        /// <summary>Ett förslag. Ett dolt förslag ges bara till administratören; ett sammanslaget ges med <see cref="SuggestionRow.MergedIntoId"/> satt så att sidan kan hänvisa vidare.</summary>
        public static SuggestionRow? Get(IDatabase db, int id, int viewerMemberId, bool admin)
        {
            var row = db.FirstOrDefault<SuggestionRow>($"SELECT {RowColumns} FROM dbo.Suggestion s WHERE s.Id = @2", viewerMemberId, admin ? 1 : 0, id);
            if (row == null) return null;
            if (row.HiddenDate != null && !admin) return null;
            return row;
        }

        /// <summary>
        /// Listan, sidindelad. Medlemmar ser synliga och ej sammanslagna förslag; administratören ser även dolda. Sökningen är ord i rubrik och text (alla ord måste finnas).
        /// Sorteringen räknas vid sidladdning — en egen röst flyttar inte kortet under fokus.
        /// </summary>
        public static (List<SuggestionRow> Rows, int Total) List(IDatabase db, int viewerMemberId, bool admin, string? status, IReadOnlyList<string> tokens, bool sortByVotes, bool onlyMine, int offset, int take)
        {
            take = Math.Clamp(take, 1, 100);
            offset = Math.Max(0, offset);
            var args = new List<object> { viewerMemberId, admin ? 1 : 0 };
            var where = new StringBuilder("s.MergedIntoId IS NULL");
            if (!admin) where.Append(" AND s.HiddenDate IS NULL");
            if (SuggestionRules.IsStatus(status)) { where.Append($" AND s.Status = @{args.Count}"); args.Add(status!); }
            if (onlyMine) { where.Append($" AND s.AuthorMemberId = @0"); }
            foreach (var t in tokens)
            {
                where.Append($" AND (s.Title COLLATE Latin1_General_100_CI_AI LIKE @{args.Count} ESCAPE '\\' OR s.Body COLLATE Latin1_General_100_CI_AI LIKE @{args.Count} ESCAPE '\\')");
                args.Add("%" + SuggestionRules.EscapeLike(t) + "%");
            }
            var total = db.ExecuteScalar<int>($"SELECT COUNT(*) FROM dbo.Suggestion s WHERE {where}", args.ToArray());
            var order = sortByVotes
                ? "(SELECT COUNT(*) FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id) DESC, s.CreatedDate DESC, s.Id DESC"
                : "s.CreatedDate DESC, s.Id DESC";
            args.Add(offset); args.Add(take);
            var rows = db.Fetch<SuggestionRow>(
                $"SELECT {RowColumns} FROM dbo.Suggestion s WHERE {where} ORDER BY {order} OFFSET @{args.Count - 2} ROWS FETCH NEXT @{args.Count - 1} ROWS ONLY", args.ToArray());
            return (rows, total);
        }

        /// <summary>Förslag administratören kan slå ihop det här med: synliga och ej sammanslagna, de senaste först (högst 100).</summary>
        public static List<(int Id, string Title)> MergeCandidates(IDatabase db, int excludeId) =>
            db.Fetch<MergeCandidate>("SELECT TOP 100 Id, Title FROM dbo.Suggestion WHERE MergedIntoId IS NULL AND HiddenDate IS NULL AND Id <> @0 ORDER BY Id DESC", excludeId)
              .Select(c => (c.Id, c.Title)).ToList();

        private sealed class MergeCandidate { public int Id { get; set; } public string Title { get; set; } = ""; }

        /// <summary>Antalet förslag medlemmen ser utan filter (nämnaren i "Visar x av y").</summary>
        public static int CountVisible(IDatabase db, bool admin) =>
            db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.Suggestion s WHERE s.MergedIntoId IS NULL AND (@0 = 1 OR s.HiddenDate IS NULL)", admin ? 1 : 0);

        /// <summary>"Finns det redan?": liknande förslag på rubrik, bäst träff först. Tar med avgjorda förslag (ett nej är värt att veta), aldrig dolda eller sammanslagna.</summary>
        public static List<SuggestionSimilarRow> Similar(IDatabase db, IReadOnlyList<string> tokens, int take)
        {
            if (tokens.Count == 0) return new List<SuggestionSimilarRow>();
            var args = new List<object>();
            var score = new StringBuilder("0");
            foreach (var t in tokens)
            {
                score.Append($" + CASE WHEN s.Title COLLATE Latin1_General_100_CI_AI LIKE @{args.Count} ESCAPE '\\' THEN 2 WHEN s.Body COLLATE Latin1_General_100_CI_AI LIKE @{args.Count} ESCAPE '\\' THEN 1 ELSE 0 END");
                args.Add("%" + SuggestionRules.EscapeLike(t) + "%");
            }
            args.Add(Math.Clamp(take, 1, 20));
            return db.Fetch<SuggestionSimilarRow>(
                $@"SELECT TOP (@{args.Count - 1}) s.Id, s.Title, s.Status, (SELECT COUNT(*) FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id) AS VoteCount
                   FROM dbo.Suggestion s
                   WHERE s.HiddenDate IS NULL AND s.MergedIntoId IS NULL AND ({score}) > 0
                   ORDER BY ({score}) DESC, s.CreatedDate DESC", args.ToArray());
        }

        /// <summary>Författarens ändring: bara eget, högst 15 minuter gammalt, och ingen annan har röstat eller kommenterat. Villkoret sitter i satsen.</summary>
        public static bool EditText(IDatabase db, int id, int memberId, string title, string body, DateTime now) =>
            db.Execute(
                @"UPDATE s SET Title = @2, Body = @3, EditedDate = @4
                  FROM dbo.Suggestion s
                  WHERE s.Id = @0 AND s.AuthorMemberId = @1 AND s.HiddenDate IS NULL AND s.MergedIntoId IS NULL AND s.Status IN ('new','considering')
                    AND s.CreatedDate <= DATEADD(SECOND, @6, @4) AND s.CreatedDate >= DATEADD(MINUTE, -@5, @4)
                    AND NOT EXISTS (SELECT 1 FROM dbo.SuggestionVote v WHERE v.SuggestionId = s.Id AND v.MemberId <> @1)
                    AND NOT EXISTS (SELECT 1 FROM dbo.SuggestionComment c WHERE c.SuggestionId = s.Id AND c.DeletedDate IS NULL AND (c.AuthorMemberId IS NULL OR c.AuthorMemberId <> @1))",
                id, memberId, title, body, now, SuggestionRules.EditMinutes, SiteCommentRules.ClockSkewSeconds) == 1;

        // ── Röster ────────────────────────────────────────────────────────────
        /// <summary>Röstar. Idempotent: en andra gång (dubbelklick, två flikar) ändrar inget. Bara på öppna, synliga förslag — villkoret sitter i INSERT-satsen.</summary>
        public static SuggestionVoteResult Vote(IDatabase db, int memberId, int suggestionId, DateTime now)
        {
            try
            {
                var n = db.Execute(
                    $@"INSERT INTO dbo.SuggestionVote (SuggestionId, MemberId, CreatedDate)
                       SELECT s.Id, @1, @2 FROM dbo.Suggestion s
                       WHERE s.Id = @0 AND s.HiddenDate IS NULL AND s.MergedIntoId IS NULL AND s.Status IN {OpenStatuses}
                         AND NOT EXISTS (SELECT 1 FROM dbo.SuggestionVote v WHERE v.SuggestionId = @0 AND v.MemberId = @1)",
                    suggestionId, memberId, now);
                if (n == 1) return SuggestionVoteResult.Ok;
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { return SuggestionVoteResult.Ok; /* en annan flik hann före: samma resultat */ }
            return HasVoted(db, memberId, suggestionId) ? SuggestionVoteResult.Ok : SuggestionVoteResult.Closed;
        }

        /// <summary>Tar tillbaka den egna rösten (bara den egna raden).</summary>
        public static void Unvote(IDatabase db, int memberId, int suggestionId) =>
            db.Execute("DELETE FROM dbo.SuggestionVote WHERE SuggestionId = @0 AND MemberId = @1", suggestionId, memberId);

        public static bool HasVoted(IDatabase db, int memberId, int suggestionId) =>
            db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionVote WHERE SuggestionId = @0 AND MemberId = @1", suggestionId, memberId) > 0;

        public static int VoteCount(IDatabase db, int suggestionId) =>
            db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionVote WHERE SuggestionId = @0", suggestionId);

        /// <summary>Vilka som röstat — bara för sajtadministratören.</summary>
        public static List<SuggestionVoterRow> Voters(IDatabase db, int suggestionId) =>
            db.Fetch<SuggestionVoterRow>("SELECT MemberId, CreatedDate FROM dbo.SuggestionVote WHERE SuggestionId = @0 ORDER BY CreatedDate, Id", suggestionId);

        // ── Kommentarer ───────────────────────────────────────────────────────
        /// <summary>Lägger in en kommentar. Villkoren (synligt, öppet, taket) sitter i INSERT-satsen. Ger id eller null (förslaget tar inte emot kommentarer).</summary>
        public static int? AddComment(IDatabase db, int suggestionId, int memberId, string authorName, string body, DateTime now) =>
            db.ExecuteScalar<int?>(
                $@"INSERT INTO dbo.SuggestionComment (SuggestionId, AuthorMemberId, AuthorName, IsAuthorOfSuggestion, Body, CreatedDate)
                   OUTPUT INSERTED.Id
                   SELECT s.Id, @1, @2, CASE WHEN s.AuthorMemberId = @1 THEN 1 ELSE 0 END, @3, @4 FROM dbo.Suggestion s
                   WHERE s.Id = @0 AND s.HiddenDate IS NULL AND s.MergedIntoId IS NULL AND s.Status IN {OpenStatuses}
                     AND (SELECT COUNT(*) FROM dbo.SuggestionComment c WHERE c.SuggestionId = @0 AND c.DeletedDate IS NULL) < @5",
                suggestionId, memberId, Clip(authorName, 120), body, now, SuggestionRules.MaxCommentsPerSuggestion);

        /// <summary>Kommentatorns ändring: bara egen, ej raderad, högst 15 minuter gammal, och kommentaren hör till förslaget i anropet.</summary>
        public static bool EditComment(IDatabase db, int commentId, int suggestionId, int memberId, string body, DateTime now) =>
            db.Execute(
                @"UPDATE dbo.SuggestionComment SET Body = @3, EditedDate = @4
                  WHERE Id = @0 AND SuggestionId = @1 AND AuthorMemberId = @2 AND DeletedDate IS NULL
                    AND CreatedDate <= DATEADD(SECOND, @6, @4) AND CreatedDate >= DATEADD(MINUTE, -@5, @4)",
                commentId, suggestionId, memberId, body, now, SiteCommentRules.EditMinutes, SiteCommentRules.ClockSkewSeconds) == 1;

        /// <summary>Raderar mjukt (texten sparas 30 dagar). <paramref name="onlyAuthorId"/> satt = bara kommentarens egen skribent; null = sajtadministratören.</summary>
        public static bool SoftDelete(IDatabase db, int commentId, int suggestionId, int byMemberId, int? onlyAuthorId, DateTime now) =>
            db.Execute(
                @"UPDATE dbo.SuggestionComment SET DeletedDate = @3, DeletedByMemberId = @2
                  WHERE Id = @0 AND SuggestionId = @1 AND DeletedDate IS NULL AND (@4 IS NULL OR AuthorMemberId = @4)",
                commentId, suggestionId, byMemberId, now, onlyAuthorId) == 1;

        public static bool RestoreComment(IDatabase db, int commentId, int suggestionId, DateTime now) =>
            db.Execute(
                @"UPDATE dbo.SuggestionComment SET DeletedDate = NULL, DeletedByMemberId = NULL
                  WHERE Id = @0 AND SuggestionId = @1 AND DeletedDate IS NOT NULL AND DeletedDate >= DATEADD(DAY, -@3, @2)",
                commentId, suggestionId, now, SiteCommentRules.RestoreDays) == 1;

        /// <summary>
        /// Kommentarerna, äldst först. Administratören ser allt (även raderade, med text och antal anmälningar); andra ser publicerade — en raderad kommentar visas som en markering utan text och namn.
        /// </summary>
        public static (List<SuggestionCommentRow> Rows, int Total) ListComments(IDatabase db, int suggestionId, bool admin, int offset, int take)
        {
            take = Math.Clamp(take, 1, SuggestionRules.CommentPageSize);
            offset = Math.Max(0, offset);
            var total = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionComment c WHERE c.SuggestionId = @0", suggestionId);
            var rows = db.Fetch<SuggestionCommentRow>(
                @"SELECT c.Id,
                         CASE WHEN c.DeletedDate IS NOT NULL AND @1 = 0 THEN NULL ELSE c.AuthorMemberId END AS AuthorMemberId,
                         CASE WHEN c.DeletedDate IS NOT NULL AND @1 = 0 THEN N'' ELSE c.AuthorName END AS AuthorName,
                         c.IsAuthorOfSuggestion,
                         CASE WHEN c.DeletedDate IS NOT NULL AND @1 = 0 THEN N'' ELSE c.Body END AS Body,
                         c.CreatedDate, c.EditedDate, c.DeletedDate,
                         CASE WHEN @1 = 1 THEN (SELECT COUNT(*) FROM dbo.SuggestionCommentReport r WHERE r.CommentId = c.Id AND r.HandledDate IS NULL) ELSE 0 END AS OpenReports
                  FROM dbo.SuggestionComment c WHERE c.SuggestionId = @0 ORDER BY c.Id OFFSET @2 ROWS FETCH NEXT @3 ROWS ONLY",
                suggestionId, admin ? 1 : 0, offset, take);
            return (rows, total);
        }

        /// <summary>Anmäler en kommentar som inte är ens egen. Samma person anmäler samma kommentar en gång (unikt index).</summary>
        public static bool ReportComment(IDatabase db, int commentId, int suggestionId, int reporterId, string? reason, DateTime now)
        {
            try
            {
                return db.Execute(
                    @"INSERT INTO dbo.SuggestionCommentReport (CommentId, ReporterMemberId, Reason, CreatedDate)
                      SELECT c.Id, @2, @3, @4 FROM dbo.SuggestionComment c
                      WHERE c.Id = @0 AND c.SuggestionId = @1 AND c.DeletedDate IS NULL AND (c.AuthorMemberId IS NULL OR c.AuthorMemberId <> @2)",
                    commentId, suggestionId, reporterId, Blank(reason, 300), now) == 1;
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { return false; }
        }

        public static int HandleCommentReports(IDatabase db, int commentId, int suggestionId, int byMemberId, DateTime now) =>
            db.Execute(
                @"UPDATE r SET HandledDate = @3, HandledByMemberId = @2 FROM dbo.SuggestionCommentReport r
                  JOIN dbo.SuggestionComment c ON c.Id = r.CommentId
                  WHERE r.CommentId = @0 AND c.SuggestionId = @1 AND r.HandledDate IS NULL", commentId, suggestionId, byMemberId, now);

        /// <summary>Anmäler själva förslaget (inte sitt eget, inte ett dolt).</summary>
        public static bool ReportSuggestion(IDatabase db, int suggestionId, int reporterId, string? reason, DateTime now)
        {
            try
            {
                return db.Execute(
                    @"INSERT INTO dbo.SuggestionReport (SuggestionId, ReporterMemberId, Reason, CreatedDate)
                      SELECT s.Id, @1, @2, @3 FROM dbo.Suggestion s
                      WHERE s.Id = @0 AND s.HiddenDate IS NULL AND (s.AuthorMemberId IS NULL OR s.AuthorMemberId <> @1)",
                    suggestionId, reporterId, Blank(reason, 300), now) == 1;
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { return false; }
        }

        public static int HandleSuggestionReports(IDatabase db, int suggestionId, int byMemberId, DateTime now) =>
            db.Execute("UPDATE dbo.SuggestionReport SET HandledDate = @2, HandledByMemberId = @1 WHERE SuggestionId = @0 AND HandledDate IS NULL", suggestionId, byMemberId, now);

        // ── Administratören: status, sammanslagning, dölj ─────────────────────
        /// <summary>
        /// Byter status med ett villkorat UPDATE (förväntad status + radantal), så att två flikar hos administratören ger en vinnare. Händelseraden och notiserna skrivs i SAMMA transaktion som statusbytet:
        /// ingen statusändring utan köade notiser. Författaren får en notis vid varje byte; de som röstat bara när förslaget blir Byggt eller Inte aktuellt (<see cref="SuggestionRules.PlanNotices"/>).
        /// </summary>
        public static SuggestionChangeResult SetStatus(IDatabase db, int id, string expectedStatus, string newStatus, string? note, int byMemberId, DateTime now)
        {
            var author = db.ExecuteScalar<int?>("SELECT AuthorMemberId FROM dbo.Suggestion WHERE Id = @0", id);
            var exists = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.Suggestion WHERE Id = @0", id) == 1;
            if (!exists) return SuggestionChangeResult.NotFound;
            var n = db.Execute(
                "UPDATE dbo.Suggestion SET Status = @2, StatusDate = @3 WHERE Id = @0 AND Status = @1 AND HiddenDate IS NULL AND MergedIntoId IS NULL",
                id, expectedStatus, newStatus, now);
            if (n != 1) return SuggestionChangeResult.Conflict;
            var eventId = AddEvent(db, id, "status", expectedStatus, newStatus, note, true, null, null, byMemberId, now);
            var plan = SuggestionRules.PlanNotices(newStatus, author, byMemberId);
            if (plan.AuthorMemberId is int a) AddNotice(db, eventId, id, a, "author", 1, now);
            if (plan.IncludeVoters)
                db.Execute(
                    @"INSERT INTO dbo.SuggestionNotice (EventId, SuggestionId, MemberId, Reason, CreatedDate, MailState)
                      SELECT @0, @1, v.MemberId, 'voter', @2, 1 FROM dbo.SuggestionVote v
                      WHERE v.SuggestionId = @1 AND v.MemberId <> @3 AND v.MemberId <> @4",
                    eventId, id, now, byMemberId, plan.AuthorMemberId ?? 0);
            // Äldre oskickade mejl om samma förslag ersätts av det nyaste: en medlem ska inte få tre mejl om ett förslag som hann ändras tre gånger.
            db.Execute(
                @"UPDATE dbo.SuggestionNotice SET MailState = 3 WHERE SuggestionId = @0 AND EventId <> @1 AND MailState = 1", id, eventId);
            return SuggestionChangeResult.Ok;
        }

        /// <summary>
        /// Slår ihop <paramref name="sourceId"/> i <paramref name="targetId"/>: röster och kommentarer flyttas (den som röstat på båda räknas en gång), källan blir en hänvisning.
        /// Båda förslagen låses i id-ordning (ingen låsning åt två håll), kedjor plattas ut, och <c>MovedFromSuggestionId</c> bevarar ursprunget så att det går att ångra.
        /// </summary>
        public static (SuggestionChangeResult Result, string? Error, int MovedVotes) Merge(IDatabase db, int sourceId, int targetId, string? note, int byMemberId, DateTime now)
        {
            var locked = db.Fetch<MergeFacts>(
                "SELECT Id, AuthorMemberId, HiddenDate, MergedIntoId FROM dbo.Suggestion WITH (UPDLOCK, HOLDLOCK) WHERE Id IN (@0, @1) ORDER BY Id", sourceId, targetId);
            var src = locked.FirstOrDefault(r => r.Id == sourceId);
            var tgt = locked.FirstOrDefault(r => r.Id == targetId);
            if (src == null || tgt == null) return (SuggestionChangeResult.NotFound, "Förslaget finns inte.", 0);
            var error = SuggestionRules.CheckMerge(sourceId, targetId, src.MergedIntoId != null, tgt.MergedIntoId != null, src.HiddenDate != null, tgt.HiddenDate != null);
            if (error != null) return (SuggestionChangeResult.Refused, error, 0);

            db.Execute(
                @"DELETE v FROM dbo.SuggestionVote v WHERE v.SuggestionId = @0 AND EXISTS (SELECT 1 FROM dbo.SuggestionVote t WHERE t.SuggestionId = @1 AND t.MemberId = v.MemberId)", sourceId, targetId);
            var moved = db.Execute("UPDATE dbo.SuggestionVote SET SuggestionId = @1, MovedFromSuggestionId = @0 WHERE SuggestionId = @0", sourceId, targetId);
            db.Execute("UPDATE dbo.SuggestionComment SET SuggestionId = @1, MovedFromSuggestionId = @0 WHERE SuggestionId = @0", sourceId, targetId);
            db.Execute("UPDATE dbo.Suggestion SET MergedIntoId = @1, MergedDate = @2, MergedByMemberId = @3 WHERE Id = @0", sourceId, targetId, now, byMemberId);
            db.Execute("UPDATE dbo.Suggestion SET MergedIntoId = @1 WHERE MergedIntoId = @0", sourceId, targetId);
            var srcEvent = AddEvent(db, sourceId, "merged", null, null, Blank(note, 1000), true, targetId, moved, byMemberId, now);
            AddEvent(db, targetId, "merged", null, null, null, true, sourceId, moved, byMemberId, now);
            if (src.AuthorMemberId is int a && a != byMemberId && a != tgt.AuthorMemberId) AddNotice(db, srcEvent, sourceId, a, "author", 1, now);
            return (SuggestionChangeResult.Ok, null, moved);
        }

        private sealed class MergeFacts
        {
            public int Id { get; set; }
            public int? AuthorMemberId { get; set; }
            public DateTime? HiddenDate { get; set; }
            public int? MergedIntoId { get; set; }
        }

        public static bool Hide(IDatabase db, int id, string? reason, int byMemberId, DateTime now)
        {
            var ok = db.Execute("UPDATE dbo.Suggestion SET HiddenDate = @1, HiddenByMemberId = @2, HiddenReason = @3 WHERE Id = @0 AND HiddenDate IS NULL", id, now, byMemberId, Blank(reason, 300)) == 1;
            if (ok) AddEvent(db, id, "hidden", null, null, Blank(reason, 300), false, null, null, byMemberId, now);
            return ok;
        }

        public static bool Unhide(IDatabase db, int id, int byMemberId, DateTime now)
        {
            var ok = db.Execute("UPDATE dbo.Suggestion SET HiddenDate = NULL, HiddenByMemberId = NULL, HiddenReason = NULL WHERE Id = @0 AND HiddenDate IS NOT NULL", id) == 1;
            if (ok) AddEvent(db, id, "unhidden", null, null, null, false, null, null, byMemberId, now);
            return ok;
        }

        // ── Ta bort ───────────────────────────────────────────────────────────
        private sealed class DeleteFacts
        {
            public int Id { get; set; }
            public int? AuthorMemberId { get; set; }
            public int? MergedIntoId { get; set; }
            public DateTime? HiddenDate { get; set; }
        }

        /// <summary>
        /// Författarens "Ta bort mitt förslag". <b>Ingen annan har röstat, kommenterat eller slagits ihop in i det</b> → raderas helt (röst, tidslinje och notiser följer med). <b>Annars</b> dras det tillbaka: det döljs
        /// (administratören kan visa det igen eller radera det helt), eftersom andras röster och ord hänger på det. Bara den egna raden (AuthorMemberId i SQL-satsen); ett sammanslaget förslag har inget att ta bort.
        /// </summary>
        public static SuggestionDeleteResult DeleteOwn(IDatabase db, int id, int memberId, DateTime now)
        {
            var f = db.FirstOrDefault<DeleteFacts>("SELECT Id, AuthorMemberId, MergedIntoId, HiddenDate FROM dbo.Suggestion WITH (UPDLOCK, HOLDLOCK) WHERE Id = @0", id);
            if (f == null || f.AuthorMemberId != memberId || f.MergedIntoId != null) return SuggestionDeleteResult.NotFound;
            var others = db.ExecuteScalar<int>(
                @"SELECT (SELECT COUNT(*) FROM dbo.SuggestionVote WHERE SuggestionId = @0 AND MemberId <> @1)
                       + (SELECT COUNT(*) FROM dbo.SuggestionComment WHERE SuggestionId = @0 AND (AuthorMemberId IS NULL OR AuthorMemberId <> @1))
                       + (SELECT COUNT(*) FROM dbo.Suggestion WHERE MergedIntoId = @0)", id, memberId);
            if (others == 0)
            {
                db.Execute("DELETE FROM dbo.Suggestion WHERE Id = @0 AND AuthorMemberId = @1", id, memberId);
                return SuggestionDeleteResult.Deleted;
            }
            if (f.HiddenDate == null) Hide(db, id, "Tillbakadraget av författaren", memberId, now);
            return SuggestionDeleteResult.Withdrawn;
        }

        /// <summary>
        /// Administratörens "Ta bort förslaget helt": vilket förslag som helst, oavsett vem som skrivit det (Stefan 2026-12-08). Förslaget, rösterna, kommentarerna, anmälningarna, tidslinjen och notiserna raderas för gott
        /// (till skillnad från Dölj, som går att ångra). <b>Förslag som slagits ihop i det raderas också</b>: de är bara hänvisningar (rösterna och kommentarerna ligger redan i det här förslaget) och skulle annars peka på ingenting.
        /// </summary>
        public static SuggestionDeleteResult DeleteHard(IDatabase db, int id)
        {
            var exists = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.Suggestion WITH (UPDLOCK, HOLDLOCK) WHERE Id = @0", id) == 1;
            if (!exists) return SuggestionDeleteResult.NotFound;
            db.Execute("DELETE FROM dbo.Suggestion WHERE MergedIntoId = @0", id);   // kedjor plattas ut vid sammanslagning, så de pekar direkt hit
            db.Execute("DELETE FROM dbo.Suggestion WHERE Id = @0", id);
            return SuggestionDeleteResult.Deleted;
        }

        // ── Tidslinje och notiser ─────────────────────────────────────────────
        public static int AddEvent(IDatabase db, int suggestionId, string kind, string? from, string? to, string? note, bool isPublic, int? related, int? movedVotes, int? byMemberId, DateTime now) =>
            db.ExecuteScalar<int>(
                @"INSERT INTO dbo.SuggestionEvent (SuggestionId, Kind, FromStatus, ToStatus, Note, IsPublic, RelatedSuggestionId, MovedVotes, ByMemberId, CreatedDate)
                  OUTPUT INSERTED.Id VALUES (@0, @1, @2, @3, @4, @5, @6, @7, @8, @9)",
                suggestionId, kind, from, to, note, isPublic, related, movedVotes, byMemberId, now);

        private static void AddNotice(IDatabase db, int eventId, int suggestionId, int memberId, string reason, byte mailState, DateTime now)
        {
            try
            {
                db.Execute(
                    "INSERT INTO dbo.SuggestionNotice (EventId, SuggestionId, MemberId, Reason, CreatedDate, MailState) VALUES (@0, @1, @2, @3, @5, @4)",
                    eventId, suggestionId, memberId, reason, mailState, now);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { /* samma händelse och mottagare: en rad räcker */ }
        }

        /// <summary>Tidslinjen. Medlemmar ser de publika raderna utan vem som gjorde det; administratören ser alla.</summary>
        public static List<SuggestionEventRow> Events(IDatabase db, int suggestionId, bool admin) =>
            db.Fetch<SuggestionEventRow>(
                @"SELECT Id, Kind, FromStatus, ToStatus, Note, IsPublic, RelatedSuggestionId, MovedVotes, CreatedDate
                  FROM dbo.SuggestionEvent WHERE SuggestionId = @0 AND (IsPublic = 1 OR @1 = 1) ORDER BY Id DESC", suggestionId, admin ? 1 : 0);

        /// <summary>Antalet förslag som rör medlemmen och som hen inte sett svaret på (pricken i menyn). Drivs av en sedd-logg (ReadDate), aldrig av en omräkning mot "senaste".</summary>
        public static int UnreadCount(IDatabase db, int memberId) =>
            db.ExecuteScalar<int>("SELECT COUNT(DISTINCT SuggestionId) FROM dbo.SuggestionNotice WHERE MemberId = @0 AND ReadDate IS NULL", memberId);

        public static void MarkRead(IDatabase db, int memberId, int suggestionId, DateTime now) =>
            db.Execute("UPDATE dbo.SuggestionNotice SET ReadDate = @2 WHERE MemberId = @0 AND SuggestionId = @1 AND ReadDate IS NULL", memberId, suggestionId, now);

        // ── Gallring ──────────────────────────────────────────────────────────
        /// <summary>Raderade kommentarer är slutligt borta 30 dagar efter radering. Hanterade anmälningars fria text nollas efter 90 dagar, lästa notiser efter 90 dagar. Körs bara när tabellerna finns.</summary>
        public static int PurgeOld(IDatabase db, DateTime now)
        {
            if (db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.SuggestionComment', N'U') IS NULL OR OBJECT_ID(N'dbo.SuggestionCommentReport', N'U') IS NULL OR OBJECT_ID(N'dbo.SuggestionReport', N'U') IS NULL OR OBJECT_ID(N'dbo.SuggestionNotice', N'U') IS NULL THEN 0 ELSE 1 END") == 0) return 0;
            db.Execute("UPDATE dbo.SuggestionCommentReport SET Reason = NULL WHERE Reason IS NOT NULL AND HandledDate IS NOT NULL AND HandledDate < @0", now.AddDays(-90));
            db.Execute("UPDATE dbo.SuggestionReport SET Reason = NULL WHERE Reason IS NOT NULL AND HandledDate IS NOT NULL AND HandledDate < @0", now.AddDays(-90));
            db.Execute("DELETE FROM dbo.SuggestionNotice WHERE ReadDate IS NOT NULL AND ReadDate < @0 AND MailState <> 1", now.AddDays(-90));
            return db.Execute("DELETE FROM dbo.SuggestionComment WHERE DeletedDate IS NOT NULL AND DeletedDate < @0", now.AddDays(-SiteCommentRules.RestoreDays));
        }

        private static string Clip(string? s, int max)
        {
            var t = (s ?? "").Trim();
            return t.Length <= max ? t : t[..max];
        }

        private static string? Blank(string? s, int max)
        {
            var t = Clip(s, max);
            return t.Length == 0 ? null : t;
        }
    }
}
