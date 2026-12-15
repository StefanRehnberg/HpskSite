namespace HpskSite.Services.Chat
{
    /// <summary>
    /// <c>Unknown</c> = en sort koden inte känner (till exempel en framtida Direct-kanal): faller STÄNGT, ingen läser, skriver eller modererar den.
    /// Förut föll den okända sorten till Club, och en kanal av en ny sort hade blivit läsbar för hela klubben.
    /// </summary>
    public enum ChatChannelKind { Club, Board, Custom, Unknown, Region, RegionBoard }

    public static class ChatChannelKinds
    {
        public static ChatChannelKind Parse(string? kind) => kind switch
        {
            "Club" => ChatChannelKind.Club,
            "Board" => ChatChannelKind.Board,
            "Custom" => ChatChannelKind.Custom,
            "Region" => ChatChannelKind.Region,           // Hela kretsen (K2, ej byggd i v1)
            "RegionBoard" => ChatChannelKind.RegionBoard, // Kretsstyrelsen
            _ => ChatChannelKind.Unknown,
        };

        /// <summary>Styrelsekanal (klubbens eller kretsens): bara styrelsen läser, administratören är aldrig med.</summary>
        public static bool IsBoardKind(ChatChannelKind k) => k == ChatChannelKind.Board || k == ChatChannelKind.RegionBoard;
    }
    /// <summary>
    /// Vilka som får vara med i en kanal (kolumnen <c>ClubChannel.MemberScope</c>): <c>Club</c> = ägarens klubb (dagens beteende), <c>Region</c> = aktiva klubbmedlemmar i kretsen,
    /// <c>Any</c> = reserverad (ingen kanal får den förrän en egen beslutad yta finns). Ett okänt eller tomt värde faller på det SNÄVASTE, <c>Club</c> — aldrig på ett bredare.
    /// </summary>
    public enum ChatMemberScope { Club, Region, Any }

    public static class ChatMemberScopes
    {
        public static ChatMemberScope Parse(string? scope) => scope switch
        {
            "Region" => ChatMemberScope.Region,
            "Any" => ChatMemberScope.Any,
            _ => ChatMemberScope.Club,
        };

        public static string ToStored(ChatMemberScope s) => s switch { ChatMemberScope.Region => "Region", ChatMemberScope.Any => "Any", _ => "Club" };

        /// <summary>Förval per kanalsort: kretsens kanaler bär kretsens medlemmar, allt annat klubbens.</summary>
        public static ChatMemberScope DefaultFor(ChatChannelKind k) => k is ChatChannelKind.Region or ChatChannelKind.RegionBoard ? ChatMemberScope.Region : ChatMemberScope.Club;

        /// <summary>
        /// Får en person med de här uppgifterna bjudas in till en kanal med omfånget? Den som står utanför omfånget är aldrig inbjuden OCH svaret skiljer sig inte från "inte behörig"
        /// (inbjudningen får aldrig avslöja om ett medlemsnummer finns, är vuxet eller redan är med). <c>Any</c> släpper aldrig igenom något ännu.
        /// </summary>
        public static bool InScope(ChatMemberScope scope, bool inOwnerClub, bool inOwnerRegion) => scope switch
        {
            ChatMemberScope.Club => inOwnerClub,
            ChatMemberScope.Region => inOwnerRegion,
            _ => false,
        };
    }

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
        /// <summary>
        /// Den som ansvarar och modererar: styrelsen i klubbkanalen och styrelsekanalen, klubbadmin som reserv när ingen styrelse finns, och en egen kanals ansvariga.
        /// <b>Egna kanaler:</b> bara den som är ansvarig OCH medlem. Styrelsen och klubbadmin läser inte egna kanaler (Stefan 2026-12-02); de tar över ansvaret
        /// (<see cref="CanTakeOver"/>) och blir då en synlig, ansvarig medlem.
        /// </summary>
        public static bool IsModerator(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (v.Access != ChatAccessDecision.Allowed) return false;
            if (c.Kind == ChatChannelKind.Unknown) return false;
            if (c.Kind == ChatChannelKind.Custom) return v.IsResponsibleMember && v.IsActiveChannelMember;
            if (v.IsBoardMember) return true; // styrelsen ansvarar för klubbkanalen
            // Klubbadmin kan öppna och moderera klubbkanalen även när klubben har en styrelse (Stefan 2026-12-03), men aldrig styrelsekanalen.
            if (v.IsClubAdmin) return !ChatChannelKinds.IsBoardKind(c.Kind);
            return false;
        }

        public static bool CanRead(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (v.Access != ChatAccessDecision.Allowed) return false;
            return c.Kind switch
            {
                ChatChannelKind.Club => true,
                ChatChannelKind.Region => true,                    // Access kräver redan konto, klubbmedlemskap och 18+
                ChatChannelKind.Board => v.IsBoardMember,
                ChatChannelKind.RegionBoard => v.IsBoardMember,
                ChatChannelKind.Custom => v.IsActiveChannelMember,   // aldrig styrelsen, aldrig klubbadmin, aldrig sajtadmin utan stödläge
                _ => false,
            };
        }

        /// <summary>
        /// Styrelsen (eller klubbadmin när ingen styrelse finns) kan ta över ansvaret för en egen, öppen kanal. Det är en synlig handling: ledamoten blir medlem och
        /// ansvarig, ser bara det som skrivs därefter, och alla i kanalen ser en systemrad. Kräver ett tillåtet konto.
        /// </summary>
        public static bool CanTakeOver(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (c.Kind != ChatChannelKind.Custom || c.IsClosed || v.Access != ChatAccessDecision.Allowed) return false;
            if (v.IsResponsibleMember && v.IsActiveChannelMember) return false;
            return v.IsBoardMember || v.IsClubAdmin;   // styrelsen och klubbadmin (Stefan 2026-12-03)
        }

        /// <summary>
        /// Får betraktaren se att en egen kanal finns (namn, antal medlemmar, ansvarig, om den har ansvarig) utan att kunna läsa den? Styrelsen, eller klubbadmin när ingen
        /// styrelse finns. Det är underlaget för "Ta över ansvaret" och "Stäng kanalen"; innehållet ser den aldrig.
        /// </summary>
        public static bool CanSeeExistence(ChatChannelFacts c, ChatViewerFacts v)
        {
            if (c.Kind != ChatChannelKind.Custom || v.Access != ChatAccessDecision.Allowed) return false;
            return v.IsBoardMember || v.IsClubAdmin;   // styrelsen och klubbadmin (Stefan 2026-12-03)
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
            if (kind == ChatChannelKind.Unknown) return DateTime.MaxValue;
            if (kind == ChatChannelKind.Custom) return channelJoined ?? DateTime.MaxValue;
            var club = Latest(memberSince, membershipRowCreated);
            if (club is null) return DateTime.MaxValue;
            if (ChatChannelKinds.IsBoardKind(kind))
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
