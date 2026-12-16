using HpskSite.Services.SitePages;
using Microsoft.Data.SqlClient;

namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Reaktionerna på ett chattmeddelande: de fem som nyheterna och Träningsmatcherna har (<see cref="SitePostReactionKinds"/>, hjärtat är "gilla") och, i chatten, vilken emoji som helst
    /// (<see cref="ChatReactionRules"/>; kolumnen <c>Kind</c> har binär sortering så att olika emojis aldrig räknas som samma). Samma regler som nyheternas:
    /// EN reaktion per medlem och meddelande (det unika indexet är domaren, inte koden), explicita skrivningar ("sätt" och "ta bort", aldrig en växling) och bara antal till andra, aldrig namn.
    /// </summary>
    public sealed class ChatReactionSummary
    {
        public Dictionary<string, int> ByKind { get; } = new();
        public string? Mine { get; set; }
        public int Total => ByKind.Values.Sum();
    }

    public partial class ChatStore
    {
        /// <summary>
        /// Sätter medlemmens reaktion (byter om hen redan har en). Villkoret sitter i SAMMA sats som skrivningen: meddelandet hör till kanalen, är en vanlig användartext (inte en systemrad),
        /// inte borttaget eller dolt, inte medlemmens eget, och inte äldre än medlemmens historikgolv. False = det går inte att reagera på meddelandet.
        /// </summary>
        public bool SetReaction(int channelId, int messageId, int memberId, string kind, DateTime floor)
        {
            // Samma regel som controllern (en av de fem nycklarna, eller EN emoji): lagret litar aldrig på att anroparen redan prövat.
            if (!ChatReactionRules.TryNormalize(kind, out kind) || memberId <= 0) return false;
            using var db = _open();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var updated = db.Execute(
                    @"UPDATE r SET Kind = @3 FROM ClubChatReaction r JOIN ClubChatMessage m ON m.Id = r.MessageId AND m.ChannelId = r.ChannelId
                      WHERE r.ChannelId = @0 AND r.MessageId = @1 AND r.MemberId = @2 AND m.DeletedDate IS NULL AND m.HiddenDate IS NULL AND m.Kind <> N'System'
                        AND m.CreatedDate >= @4 AND (m.AuthorMemberId IS NULL OR m.AuthorMemberId <> @2)",
                    channelId, messageId, memberId, kind, floor);
                if (updated == 1) return true;
                try
                {
                    var inserted = db.Execute(
                        @"INSERT INTO ClubChatReaction (ChannelId, MessageId, MemberId, Kind)
                          SELECT m.ChannelId, m.Id, @2, @3 FROM ClubChatMessage m
                           WHERE m.Id = @1 AND m.ChannelId = @0 AND m.DeletedDate IS NULL AND m.HiddenDate IS NULL AND m.Kind <> N'System'
                             AND m.CreatedDate >= @4 AND (m.AuthorMemberId IS NULL OR m.AuthorMemberId <> @2)",
                        channelId, messageId, memberId, kind, floor);
                    return inserted == 1;
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    // En samtidig skrivning hann före: raden finns nu. Ett varv till och uppdatera den.
                }
            }
            return true;
        }

        /// <summary>Tar bort medlemmens reaktion. Idempotent: ingen reaktion = inget händer.</summary>
        public void ClearReaction(int channelId, int messageId, int memberId)
        {
            using var db = _open();
            db.Execute("DELETE FROM ClubChatReaction WHERE ChannelId = @0 AND MessageId = @1 AND MemberId = @2", channelId, messageId, memberId);
        }

        private sealed class ReactionCountRow { public int MessageId { get; set; } public string Kind { get; set; } = ""; public int N { get; set; } }
        private sealed class ReactionMineRow { public int MessageId { get; set; } public string Kind { get; set; } = ""; }

        /// <summary>Antalen per sort och viewerns egen reaktion för en sida meddelanden, i två frågor. Meddelanden utan reaktioner saknas i svaret.</summary>
        public Dictionary<int, ChatReactionSummary> ReactionsFor(int channelId, IReadOnlyCollection<int> messageIds, int viewerMemberId)
        {
            var result = new Dictionary<int, ChatReactionSummary>();
            if (messageIds.Count == 0) return result;
            using var db = _open();
            foreach (var chunk in messageIds.Chunk(1000))
            {
                foreach (var r in db.Fetch<ReactionCountRow>(
                    "SELECT MessageId, Kind, COUNT(*) AS N FROM ClubChatReaction WHERE ChannelId = @0 AND MessageId IN (@1) GROUP BY MessageId, Kind", channelId, chunk))
                {
                    if (!result.TryGetValue(r.MessageId, out var s)) result[r.MessageId] = s = new ChatReactionSummary();
                    s.ByKind[r.Kind] = r.N;
                }
                foreach (var r in db.Fetch<ReactionMineRow>(
                    "SELECT MessageId, Kind FROM ClubChatReaction WHERE ChannelId = @0 AND MemberId = @2 AND MessageId IN (@1)", channelId, chunk, viewerMemberId))
                {
                    if (!result.TryGetValue(r.MessageId, out var s)) result[r.MessageId] = s = new ChatReactionSummary();
                    s.Mine = r.Kind;
                }
            }
            return result;
        }
    }
}
