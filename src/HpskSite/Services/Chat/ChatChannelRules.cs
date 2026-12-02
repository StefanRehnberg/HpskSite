namespace HpskSite.Services.Chat
{
    public enum ChatChannelKind { Club, Board, Custom }
    public enum ChatWriteMode { All, AdminOnly }

    /// <summary>Kanalens egna uppgifter. <c>HasResponsibility</c> = det finns en gällande, godkänd ansvarsrad.</summary>
    public readonly record struct ChatChannelFacts(ChatChannelKind Kind, ChatWriteMode WriteMode, bool HasResponsibility, bool IsClosed);

    /// <summary>
    /// Betraktaren. <c>Access</c> kommer ur <see cref="ChatAccess.Decide"/> (godkänd, ej låst, aktivt medlemskap, vuxen) och prövas först.
    /// <c>ClubHasBoard</c> = klubben har minst en registrerad styrelseledamot (annars är klubbadmin reserv).
    /// </summary>
    public readonly record struct ChatViewerFacts(
        ChatAccessDecision Access,
        bool IsBoardMember,
        bool IsClubAdmin,
        bool IsActiveChannelMember,
        bool IsResponsibleMember,
        bool ClubHasBoard);

    /// <summary>
    /// EN regel för vem som läser, skriver och modererar en kanal (klubbchatten 1a). Ren funktion, prövas per anrop.
    /// Hela klubben följer medlemskapet, Styrelsen följer styrelseroller, en egen kanal följer sin medlemslista.
    /// En kanal utan godkänd ansvarig är skrivskyddad (aldrig dold). Reserven: finns ingen styrelse inlagd är klubbadmin ansvarig.
    /// </summary>
    public static class ChatChannelRules
    {
        /// <summary>Den som ansvarar och modererar: styrelsen, klubbadmin som reserv när ingen styrelse finns, och den egna kanalens ansvariga.</summary>
        public static bool IsModerator(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (v.Access != ChatAccessDecision.Allowed) return false;
            if (v.IsBoardMember) return true; // styrelsen ansvarar för klubbkanalen och är reserv i egna kanaler
            if (v.IsClubAdmin && !v.ClubHasBoard) return c.Kind != ChatChannelKind.Board;
            if (c.Kind == ChatChannelKind.Custom && v.IsResponsibleMember && v.IsActiveChannelMember) return true;
            return false;
        }

        public static bool CanRead(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (v.Access != ChatAccessDecision.Allowed) return false;
            return c.Kind switch
            {
                ChatChannelKind.Club => true,
                ChatChannelKind.Board => v.IsBoardMember,
                ChatChannelKind.Custom => v.IsActiveChannelMember || v.IsBoardMember,
                _ => false,
            };
        }

        public static bool CanWrite(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (!CanRead(c, v)) return false;
            if (c.IsClosed || !c.HasResponsibility) return false;
            // Styrelsen läser en egen kanal som reserv men skriver inte i den utan att vara med.
            if (c.Kind == ChatChannelKind.Custom && !v.IsActiveChannelMember) return false;
            return c.WriteMode == ChatWriteMode.All || IsModerator(c, v);
        }

        public static bool CanModerate(ChatChannelFacts c, ChatViewerFacts v) => CanRead(c, v) && IsModerator(c, v);

        /// <summary>Alla får rapportera det de kan läsa, men aldrig sitt eget (prövas av anroparen mot författaren).</summary>
        public static bool CanReport(ChatChannelFacts c, ChatViewerFacts v) => CanRead(c, v);

        /// <summary>Varför kanalen är skrivskyddad för den som kan läsa den (null = inte skrivskyddad).</summary>
        public static string? ReadOnlyReason(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (!CanRead(c, v)) return null;
            if (c.IsClosed) return "closed";
            if (!c.HasResponsibility) return "no-responsible";
            if (c.Kind == ChatChannelKind.Custom && !v.IsActiveChannelMember) return "not-a-member";
            if (c.WriteMode == ChatWriteMode.AdminOnly && !IsModerator(c, v)) return "admin-only";
            return null;
        }

        /// <summary>
        /// Från vilken tid ser medlemmen meddelanden? "Historik från inträdet" (Stefan 2026-12-02): det SENASTE av medlemskapets
        /// MemberSince och radens CreatedDate (en person som lades in i dag ser inte gårdagens samtal även om hen varit medlem sedan 2015).
        /// För en egen kanal: den dag hen gick med. Saknas allt faller det stängt (MaxValue = inget syns).
        /// </summary>
        public static DateTime HistoryFloor(ChatChannelKind kind, DateTime? memberSince, DateTime? membershipRowCreated,
            DateTime? channelJoined, DateTime? boardRoleAssigned = null)
        {
            if (kind == ChatChannelKind.Custom) return channelJoined ?? DateTime.MaxValue;
            var club = Latest(memberSince, membershipRowCreated);
            if (club is null) return DateTime.MaxValue;
            if (kind == ChatChannelKind.Board)
            {
                var b = Latest(club, boardRoleAssigned);
                return b ?? DateTime.MaxValue;
            }
            return club.Value;
        }

        private static DateTime? Latest(DateTime? a, DateTime? b)
            => a is null ? b : b is null ? a : (a > b ? a : b);
    }
}
