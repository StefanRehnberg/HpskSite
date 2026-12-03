namespace HpskSite.Services.Chat
{
    public enum ChatEditResult { Edited, NotFound, NotAllowed, TooOld, Reported }

    public partial class ChatStore
    {
        /// <summary>
        /// Författaren ändrar texten i sitt eget meddelande. EN villkorad UPDATE avgör allt (radantal): rätt kanal, ett riktigt användarmeddelande, författaren själv, inte borttaget,
        /// inom redigeringsfönstret och utan rapport (en rapporterad text ligger fast, så att en rapport inte kan undvikas genom att skriva om). Misslyckas den läses raden
        /// för att säga varför. Ingen historik sparas: den gamla texten finns kvar bara i en rapports ögonblicksbild.
        /// </summary>
        public ChatEditResult EditMessage(int channelId, int messageId, int memberId, string newBody)
        {
            using var db = _open();
            var rows = db.Execute(@"
UPDATE ClubChatMessage SET Body = @2, EditedDate = SYSDATETIME()
 WHERE Id = @0 AND ChannelId = @1 AND Kind = N'User' AND AuthorMemberId = @3 AND DeletedDate IS NULL
   AND CreatedDate >= DATEADD(SECOND, -@4, SYSDATETIME())
   AND NOT EXISTS (SELECT 1 FROM ClubChatReport r WHERE r.MessageId = ClubChatMessage.Id)",
                messageId, channelId, newBody, memberId, (int)ChatMessageRules.EditWindow.TotalSeconds);
            if (rows > 0) return ChatEditResult.Edited;

            var m = db.FirstOrDefault<ChatMessageRow>("SELECT * FROM ClubChatMessage WHERE Id = @0", messageId);
            if (m == null || m.ChannelId != channelId || m.DeletedDate != null) return ChatEditResult.NotFound;
            if (m.Kind != "User" || m.AuthorMemberId != memberId) return ChatEditResult.NotAllowed;
            if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM ClubChatReport WHERE MessageId = @0", messageId) > 0) return ChatEditResult.Reported;
            return ChatEditResult.TooOld;
        }

        /// <summary>Vilka av meddelandena som har en rapport (en enda fråga), så att en lista kan säga vilka som inte längre går att redigera.</summary>
        public HashSet<int> ReportedMessageIds(IEnumerable<int> messageIds)
        {
            var ids = messageIds.Distinct().ToList();
            if (ids.Count == 0) return new HashSet<int>();
            using var db = _open();
            return new HashSet<int>(db.Fetch<int>("SELECT DISTINCT MessageId FROM ClubChatReport WHERE MessageId IN (@ids)", new { ids }));
        }
    }
}
