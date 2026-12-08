using System.Text.RegularExpressions;
using HpskSite.Services.Chat;
using HpskSite.Services.SitePages;

namespace HpskSite.Services.Suggestions
{
    /// <summary>
    /// Reglerna för Förslagslistan (/forslag) — rena funktioner, testade utan databas. Förslagslistan är en sajtfunktion: ingen klubb ansvarar, pistol.nu modererar och sajtadministratören
    /// är ensam om status, sammanslagning och att dölja (Stefan 2026-12-08). <b>Bara inloggade medlemmar som fyllt 18 ser sidan, länken och allt innehåll</b>; utloggade och minderåriga får
    /// samma svar som för en sida som inte finns. Röster är bara en siffra (admin ser vilka). Anonymiteten gäller förslagsställaren: utan kryss visas förslaget utan namn för andra, men
    /// sajtadministratören ser alltid vem det är — det är pseudonymisering, inte anonymitet, och texterna säger det.
    /// Textreglerna (rensning, längd, 15 minuters ändring, 30 dagars återställning) hämtas från <see cref="SiteCommentRules"/> — en enda regelkälla. Id:n i en tabell här heter <c>SuggestionId</c> och
    /// pekar alltid på ett förslag (id-lagen).
    /// </summary>
    public static class SuggestionRules
    {
        // ── Statusar: ASCII-nycklar lagras, aldrig de svenska orden (byt aldrig en lagrad sträng) ──
        public const string New = "new", Considering = "considering", Planned = "planned", Built = "built", Rejected = "rejected";

        /// <summary>Alla lagrade statusar i den ordning de visas.</summary>
        public static readonly IReadOnlyList<string> Statuses = new[] { New, Considering, Planned, Built, Rejected };

        public static bool IsStatus(string? key) => key != null && Statuses.Contains(key);

        /// <summary>Statusens ord för medlemmen. "Planerat" är inget löfte om tid (förklaringen står på sidan).</summary>
        public static string Label(string? key) => key switch
        {
            New => "Nytt",
            Considering => "Vi tittar på det",
            Planned => "Planerat",
            Built => "Byggt",
            Rejected => "Inte aktuellt",
            _ => "Okänd",
        };

        // ── Takvärden (alla räknare går via RateCounterService, per medlem) ──
        public const int TitleMin = 3;
        public const int TitleMax = 80;
        public const int BodyMax = SiteCommentRules.MaxLength;
        public const int NoteMax = 1000;
        public const int NewPerDay = 3;
        public const int OpenPerMember = 10;
        public const int VotesPerMinute = 30;
        public const int VotesPerDay = 300;
        public const int CommentsPerMinute = SiteCommentRules.PerMinute;
        public const int CommentsPerDay = SiteCommentRules.PerDay;
        public const int ReportsPerDay = SiteCommentRules.ReportsPerDay;
        public const int SearchPerMinute = 20;
        public const int MaxCommentsPerSuggestion = SiteCommentRules.MaxPerPost;
        public const int PageSize = 20;
        public const int CommentPageSize = SiteCommentRules.PageSize;
        public const int MinSearchLength = 3;
        public const int MaxSimilar = 5;
        public const int EditMinutes = SiteCommentRules.EditMinutes;

        // ── Åldern: bara 18 år och äldre (Stefan 2026-12-08) ──
        public enum Access { Allowed, Minor, UnknownAge }

        /// <summary>Faller stängt: allt utom ett bekräftat "vuxen" ger aldrig åtkomst. Samma åldersfunktion som klubbchatten (<see cref="ChatAge"/>).</summary>
        public static Access AccessFor(ChatAgeStatus age) => age switch
        {
            ChatAgeStatus.Adult => Access.Allowed,
            ChatAgeStatus.Minor => Access.Minor,
            _ => Access.UnknownAge,
        };

        /// <summary>Sidan och länken finns för den som är inloggad och minst 18. Allt annat är "finns inte".</summary>
        public static bool CanUse(bool loggedIn, Access access) => loggedIn && access == Access.Allowed;

        // ── Vad som får göras med ett förslag i ett visst läge ──
        /// <summary>Man röstar bara på förslag som är öppna (Nytt, Vi tittar på det, Planerat) och inte dolda eller sammanslagna. Byggt och Inte aktuellt är avgjorda.</summary>
        public static bool IsOpen(string? status) => status is New or Considering or Planned;

        public static bool CanVote(string? status, bool hidden, bool merged) => IsOpen(status) && !hidden && !merged;

        /// <summary>Kommentarer stängs när förslaget är avgjort, dolt eller sammanslaget (diskussionen följer med det kvarvarande förslaget).</summary>
        public static bool CanComment(string? status, bool hidden, bool merged) => IsOpen(status) && !hidden && !merged;

        /// <summary>
        /// Författaren får ändra rubrik och text i 15 minuter, men aldrig efter att någon annan röstat eller kommenterat (annars kan ett förslag bytas ut efter att det samlat röster).
        /// Sajtadministratören ändrar via status och dölj, aldrig i texten.
        /// </summary>
        public static bool CanEdit(bool isAuthor, DateTime createdDate, DateTime now, bool othersEngaged) =>
            isAuthor && !othersEngaged && SiteCommentRules.CanEdit(true, createdDate, now);

        // ── Text ──
        /// <summary>Rubriken: en rad, kontroll- och riktningstecken bort, 3–80 tecken. Ger (rubrik, null) eller (null, felet på svenska).</summary>
        public static (string? Title, string? Error) ValidateTitle(string? raw)
        {
            var (text, _) = SiteCommentRules.Validate(raw);
            if (text == null) return (null, "Skriv en rubrik.");
            text = Regex.Replace(text, @"\s+", " ").Trim();
            if (text.Length < TitleMin) return (null, $"Rubriken är för kort (minst {TitleMin} tecken).");
            if (text.Length > TitleMax) return (null, $"Rubriken är för lång (högst {TitleMax} tecken).");
            return (text, null);
        }

        /// <summary>Beskrivningen: ren text med radbrytningar, högst 2000 tecken.</summary>
        public static (string? Body, string? Error) ValidateBody(string? raw)
        {
            var (text, error) = SiteCommentRules.Validate(raw);
            if (text != null) return (text, null);
            return (null, error != null && error.Contains("för lång") ? $"Beskrivningen är för lång (högst {BodyMax} tecken)." : "Skriv en beskrivning.");
        }

        /// <summary>Statusanteckningen (motiveringen): en rad eller flera, högst 1000 tecken. Tom ger (null, null) — och <see cref="CheckStatusChange"/> avgör om den får saknas.</summary>
        public static (string? Note, string? Error) ValidateNote(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return (null, null);
            var (text, error) = SiteCommentRules.Validate(raw);
            if (text == null) return (null, error);
            return text.Length > NoteMax ? (null, $"Motiveringen är för lång (högst {NoteMax} tecken).") : (text, null);
        }

        // ── Status ──
        /// <summary>
        /// Prövar ett statusbyte. Vilken status som helst till vilken som helst (fem lägen och en administratör), men inte till samma, och <b>Inte aktuellt kräver en motivering</b>
        /// (samma regel sitter som CHECK i databasen). Ger felet på svenska eller null.
        /// </summary>
        public static string? CheckStatusChange(string? from, string? to, string? note)
        {
            if (!IsStatus(to)) return "Okänd status.";
            if (from == to) return "Förslaget har redan den statusen.";
            if (to == Rejected && string.IsNullOrWhiteSpace(note)) return "Skriv en motivering när ett förslag inte är aktuellt.";
            return null;
        }

        /// <summary>Den som kan ändra status, slå ihop och dölja: bara sajtadministratören. Klubbens administratörer och styrelser har ingen del i det (SiteCommentRules.CanModerate släpper in dem — använd den aldrig här).</summary>
        public static bool CanSetStatus(bool isSiteAdmin) => isSiteAdmin;

        // ── Sammanslagning ──
        /// <summary>Ett förslag slås in i ett annat. Inte i sig självt, inte ett som redan är sammanslaget eller dolt, och målet får inte själv vara sammanslaget.</summary>
        public static string? CheckMerge(int sourceId, int targetId, bool sourceMerged, bool targetMerged, bool sourceHidden, bool targetHidden)
        {
            if (sourceId == targetId) return "Ett förslag kan inte slås ihop med sig självt.";
            if (sourceMerged) return "Förslaget är redan sammanslaget med ett annat.";
            if (targetMerged) return "Det förslaget är redan sammanslaget med ett annat. Välj det som är kvar.";
            if (sourceHidden || targetHidden) return "Ett dolt förslag kan inte slås ihop. Visa det först.";
            return null;
        }

        // ── Namn ──
        public const string FormerMember = "Tidigare medlem";
        public const string NoName = "Utan namn";
        public const string AuthorLabel = "Förslagsställaren";

        /// <summary>Vad som står som författare på ett förslag. Utan kryss ser andra "Utan namn"; författaren själv och sajtadministratören ser namnet. En medlem som inte finns längre är "Tidigare medlem".</summary>
        public static NameView ProposerName(bool isAnonymous, bool viewerIsSiteAdmin, bool viewerIsAuthor, string? memberName)
        {
            var name = string.IsNullOrWhiteSpace(memberName) ? FormerMember : memberName.Trim();
            if (!isAnonymous) return new NameView(name, false);
            return viewerIsSiteAdmin || viewerIsAuthor ? new NameView(name, true) : new NameView(NoName, false);
        }

        /// <summary>
        /// Vad som står på en kommentar. Förslagsställarens egna kommentarer på ett ANONYMT förslag visas som "Förslagsställaren" — annars avslöjar märket "förslagsställare" författaren.
        /// På ett förslag med namn visas namnet. Sajtadministratören ser alltid namnet.
        /// </summary>
        public static NameView CommenterName(bool isSuggestionAuthor, bool suggestionIsAnonymous, bool viewerIsSiteAdmin, bool viewerIsThisAuthor, string? commentAuthorName, bool memberGone)
        {
            var name = memberGone || string.IsNullOrWhiteSpace(commentAuthorName) ? FormerMember : commentAuthorName.Trim();
            if (isSuggestionAuthor && suggestionIsAnonymous)
                return viewerIsSiteAdmin || viewerIsThisAuthor ? new NameView(name, true) : new NameView(AuthorLabel, false);
            return new NameView(name, false);
        }

        /// <summary>Det som visas, och om det är ett namn som andra inte ser (då märks det för den som får se det).</summary>
        public readonly record struct NameView(string Display, bool HiddenFromOthers);

        /// <summary>Två bokstäver till avataren; ett dolt namn blir "?" så att initialerna inte avslöjar något.</summary>
        public static string Initials(string display, bool nameIsReal)
        {
            if (!nameIsReal || string.IsNullOrWhiteSpace(display)) return "?";
            var parts = display.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var s = parts.Length == 1 ? parts[0][..1] : parts[0][..1] + parts[^1][..1];
            return s.ToUpperInvariant();
        }

        // ── Notiser ──
        /// <summary>
        /// Vem som får en notis när status ändras. Författaren vid varje statusbyte; de som röstat bara när förslaget blir Byggt eller Inte aktuellt (de slutgiltiga).
        /// Den som ändrade får aldrig en notis om sin egen ändring.
        /// </summary>
        public static NoticePlan PlanNotices(string newStatus, int? authorMemberId, int actorMemberId)
        {
            var author = authorMemberId is int a && a != actorMemberId ? a : (int?)null;
            return new NoticePlan(author, newStatus is Built or Rejected);
        }

        public readonly record struct NoticePlan(int? AuthorMemberId, bool IncludeVoters);

        // ── "Finns det redan?" ──
        private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
        {
            "och", "att", "det", "som", "för", "med", "men", "att", "ett", "den", "har", "kan", "inte", "jag", "vill", "vore", "ska", "till", "från", "när", "där", "här", "eller", "alla", "sidan", "sajten", "funktion", "funktionen",
        };

        private static readonly string[] Endings = { "arna", "erna", "orna", "ar", "er", "or", "en", "et", "na", "ad", "at", "a", "e" };

        /// <summary>Delar sökningen i ord på minst tre tecken utan småord, och kapar böjningsändelser så att "matcher" hittar "match". Högst fem ord.</summary>
        public static List<string> Tokenize(string? query)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(query)) return result;
            var clean = SiteCommentRules.Validate(query).Body ?? "";
            foreach (var raw in Regex.Split(clean.ToLowerInvariant(), @"[^\p{L}\p{N}]+"))
            {
                if (raw.Length < MinSearchLength || Stopwords.Contains(raw)) continue;
                var w = raw;
                foreach (var e in Endings)
                    if (w.Length - e.Length >= 3 && w.EndsWith(e, StringComparison.Ordinal)) { w = w[..^e.Length]; break; }
                if (w.Length >= MinSearchLength && !result.Contains(w)) result.Add(w);
                if (result.Count == 5) break;
            }
            return result;
        }

        /// <summary>Gör ett ord ofarligt i en LIKE (jokertecknen % _ [ ] ^ får ingen betydelse). Används med ESCAPE '\'.</summary>
        public static string EscapeLike(string token) =>
            token.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[");
    }
}
