namespace HpskSite.Services.Chat
{
    public enum ChatQuoteState
    {
        /// <summary>Citatet visas: författare och utdrag.</summary>
        Visible,
        /// <summary>Det citerade meddelandet är borttaget eller dolt av moderator. Inget innehåll lämnas ut.</summary>
        Removed,
        /// <summary>Det citerade meddelandet är äldre än betraktarens historikgolv. Inget innehåll lämnas ut (Expertgruppen K10).</summary>
        BeforeHistory,
    }

    public readonly record struct ChatQuote(int Id, ChatQuoteState State, string? AuthorName, string? Snippet);

    /// <summary>
    /// Svar på ett meddelande (signalplanen 2a). Ren funktion: ett citat läcker aldrig mer än betraktaren själv får läsa.
    /// Samma regler som flödet: ingenting från före historikgolvet, inget borttaget eller dolt, och en tidigare medlems namn maskas.
    /// </summary>
    public static class ChatReplyRules
    {
        public const int SnippetLength = 140;

        public static ChatQuote Resolve(int id, bool isSystem, DateTime createdDate, bool removedOrHidden, string? authorName, bool authorLeft, string? body, bool hasImage, DateTime floor)
        {
            if (removedOrHidden || isSystem) return new ChatQuote(id, ChatQuoteState.Removed, null, null);
            if (createdDate < floor) return new ChatQuote(id, ChatQuoteState.BeforeHistory, null, null);
            return new ChatQuote(id, ChatQuoteState.Visible, authorLeft ? "Tidigare medlem" : (authorName ?? ""), Snippet(body, hasImage));
        }

        public static string Snippet(string? body, bool hasImage)
        {
            var t = (body ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            if (t.Length == 0) return hasImage ? "Bild" : "";
            return t.Length <= SnippetLength ? t : t[..SnippetLength].TrimEnd() + "…";
        }

        /// <summary>
        /// Får ett nytt meddelande svara på <paramref name="target"/>? Målet måste finnas i SAMMA kanal, vara ett vanligt meddelande, synligt (inte borttaget/dolt)
        /// och inte äldre än skribentens historikgolv. Annars sparas meddelandet utan svarskoppling (aldrig ett fel som stoppar det skrivna).
        /// </summary>
        public static bool CanReplyTo(int channelId, int targetChannelId, bool targetIsSystem, bool targetRemovedOrHidden, DateTime targetCreated, DateTime floor)
            => targetChannelId == channelId && !targetIsSystem && !targetRemovedOrHidden && targetCreated >= floor;
    }
}
