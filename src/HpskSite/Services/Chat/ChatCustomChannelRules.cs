using System.Globalization;
using System.Text;

namespace HpskSite.Services.Chat
{
    /// <summary>Vem får skapa egna kanaler i klubben (<c>ClubChatSetting.WhoCanCreate</c>). Förval: bara styrelsen och klubbadmin.</summary>
    public enum ChatWhoCanCreate { Board, Members }

    public enum ChatCreateRefusal { None, NotAllowed, TooManyToday, ClubFull }

    /// <summary>Medlemsradens tillstånd i en egen kanal (<c>ClubChannelMember.State</c>); None = ingen rad.</summary>
    public enum ChatChannelMemberState { None, Invited, Active, Declined, Removed }

    public enum ChatInviteDecision { Invite, ReInvite, AlreadyInvited, AlreadyMember, TooSoonAfterDecline, ChannelFull, ChannelClosed }

    public enum ChatNameCheck { Ok, TooShort, TooLong, Reserved }

    /// <summary>
    /// Reglerna för egna kanaler (klubbchatten 1b-1), som rena funktioner. Läs/skriv/moderera ligger i <see cref="ChatChannelRules"/>; här ligger det som
    /// bara gäller egna kanaler: vem som får skapa, bjuda in, ta bort, lämna och stänga, namnet och taken. Taken är Stefans beslut 2026-12-02:
    /// 25 öppna per klubb, 500 medlemmar per kanal, och 3 nya per dygn för en vanlig medlem (aldrig för styrelse eller klubbadmin).
    /// </summary>
    public static class ChatCustomChannelRules
    {
        public const int MaxOpenChannelsPerClub = 25;
        public const int MaxMembersPerChannel = 500;
        public const int MaxNewChannelsPerMemberPerDay = 3;
        public const int DeclineCooldownDays = 30;
        public const int MinNameLength = 3;
        public const int MaxNameLength = 60;
        public const int MaxDescriptionLength = 300;

        public static readonly string[] ReservedNames = { "Hela klubben", "Styrelsen", "Hela kretsen", "Kretsstyrelsen" };

        public static ChatWhoCanCreate ParseWho(string? s) => s == "Members" ? ChatWhoCanCreate.Members : ChatWhoCanCreate.Board;

        /// <summary>
        /// Får betraktaren skapa en egen kanal nu? <paramref name="createdByMeLast24h"/> = kanaler hen skapat i klubben de senaste 24 timmarna,
        /// <paramref name="openChannelsInClub"/> = klubbens öppna egna kanaler. Klubbtaket gäller alla; dygnstaket bara vanliga medlemmar.
        /// </summary>
        public static ChatCreateRefusal CanCreate(ChatViewerFacts v, ChatWhoCanCreate who, int createdByMeLast24h, int openChannelsInClub)
        {
            if (v.Access != ChatAccessDecision.Allowed) return ChatCreateRefusal.NotAllowed;
            bool privileged = v.IsBoardMember || v.IsClubAdmin;
            if (who == ChatWhoCanCreate.Board && !privileged) return ChatCreateRefusal.NotAllowed;
            if (openChannelsInClub >= MaxOpenChannelsPerClub) return ChatCreateRefusal.ClubFull;
            if (!privileged && createdByMeLast24h >= MaxNewChannelsPerMemberPerDay) return ChatCreateRefusal.TooManyToday;
            return ChatCreateRefusal.None;
        }

        /// <summary>
        /// Rensar och prövar ett kanalnamn: kontroll- och riktningstecken bort (ett namn får inte vända på texten omkring det), blanksteg hopdragna,
        /// 3–60 tecken, och inte ett av de reserverade namnen (Hela klubben, Styrelsen) oavsett skiftläge.
        /// </summary>
        public static ChatNameCheck CheckName(string? raw, out string clean)
        {
            clean = Clean(raw, singleLine: true);
            if (clean.Length < MinNameLength) return ChatNameCheck.TooShort;
            if (clean.Length > MaxNameLength) return ChatNameCheck.TooLong;
            foreach (var r in ReservedNames)
                if (string.Equals(clean, r, StringComparison.CurrentCultureIgnoreCase)) return ChatNameCheck.Reserved;
            return ChatNameCheck.Ok;
        }

        /// <summary>Beskrivningen: samma rensning, flera rader tillåtna, högst 300 tecken (längre klipps). Tom = ingen.</summary>
        public static string? CleanDescription(string? raw)
        {
            var s = Clean(raw, singleLine: false);
            if (s.Length == 0) return null;
            return s.Length > MaxDescriptionLength ? s[..MaxDescriptionLength].TrimEnd() : s;
        }

        private static string Clean(string? raw, bool singleLine)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (IsBidi(ch)) continue;
                if (ch == '\n' && !singleLine) { sb.Append('\n'); continue; }
                if (char.IsControl(ch) || ch == (char)0x2028 || ch == (char)0x2029) { sb.Append(' '); continue; }
                sb.Append(ch);
            }
            var s = sb.ToString();
            if (singleLine) return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
            // Flera rader: blanksteg hopdragna per rad, högst en tom rad i följd.
            var lines = s.Split('\n').Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            var outLines = new List<string>();
            foreach (var l in lines)
            {
                if (l.Length == 0 && (outLines.Count == 0 || outLines[^1].Length == 0)) continue;
                outLines.Add(l);
            }
            return string.Join('\n', outLines).Trim();
        }

        // U+200E/200F (LRM/RLM), U+061C (ALM), U+202A–202E (inbäddning/åsidosättning), U+2066–2069 (isolering). Numeriskt, så att inga osynliga tecken står i källan.
        private static bool IsBidi(char c) => c == 0x200E || c == 0x200F || c == 0x061C || (c >= 0x202A && c <= 0x202E) || (c >= 0x2066 && c <= 0x2069);

        public static ChatChannelMemberState ParseState(string? s) => s switch
        {
            "Invited" => ChatChannelMemberState.Invited,
            "Active" => ChatChannelMemberState.Active,
            "Declined" => ChatChannelMemberState.Declined,
            "Removed" => ChatChannelMemberState.Removed,
            _ => ChatChannelMemberState.None,
        };

        /// <summary>
        /// Går en inbjudan att skicka? <paramref name="existing"/>/<paramref name="endedDate"/> = mottagarens befintliga rad i kanalen (None = ingen),
        /// <paramref name="activeAndInvited"/> = antal aktiva + inbjudna i kanalen. Den som tackat nej kan inte bjudas in igen på 30 dagar (ingen tjatknapp);
        /// den som lämnat, tagits bort eller följt med ur klubben kan bjudas in på nytt, och då börjar historiken om från den dag hen går med.
        /// </summary>
        public static ChatInviteDecision DecideInvite(ChatChannelMemberState existing, DateTime? endedDate, DateTime now, int activeAndInvited, bool channelClosed)
        {
            if (channelClosed) return ChatInviteDecision.ChannelClosed;
            if (existing == ChatChannelMemberState.Active) return ChatInviteDecision.AlreadyMember;
            if (existing == ChatChannelMemberState.Invited) return ChatInviteDecision.AlreadyInvited;
            if (activeAndInvited >= MaxMembersPerChannel) return ChatInviteDecision.ChannelFull;
            if (existing == ChatChannelMemberState.Declined && endedDate.HasValue && now < endedDate.Value.AddDays(DeclineCooldownDays))
                return ChatInviteDecision.TooSoonAfterDecline;
            return existing == ChatChannelMemberState.None ? ChatInviteDecision.Invite : ChatInviteDecision.ReInvite;
        }

        /// <summary>Kan personen bjudas in? Godkänt konto, ej låst, vuxen enligt personnumret (samma krav som <see cref="ChatAccess"/>; medlemskapet i klubben prövar anroparen).</summary>
        public static bool CanBeInvited(bool approved, bool locked, ChatAgeStatus age) => approved && !locked && age == ChatAgeStatus.Adult;

        /// <summary>Ansvarig (och medlem) bjuder in. Styrelsen bjuder inte in: den läser inte kanalen och är inte med i den.</summary>
        public static bool CanInvite(ChatChannelFacts c, ChatViewerFacts v)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && ChatChannelRules.IsModerator(c, v);

        /// <summary>Ansvarig tar bort en annan medlem. Aldrig sig själv (lämna) och aldrig den som är ansvarig (lämna över först).</summary>
        public static bool CanRemoveMember(ChatChannelFacts c, ChatViewerFacts v, bool targetIsSelf, bool targetIsResponsible)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && ChatChannelRules.IsModerator(c, v) && !targetIsSelf && !targetIsResponsible;

        /// <summary>En aktiv medlem lämnar. Den ansvariga måste först lämna över ansvaret eller stänga kanalen, annars blir kanalen utan någon som kan agera.</summary>
        public static bool CanLeave(ChatChannelFacts c, ChatViewerFacts v)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && v.IsActiveChannelMember && !v.IsResponsibleMember;

        /// <summary>Kanalen stängs av sin ansvariga eller av styrelsen (som ser att den finns). Den kan bara stängas, aldrig raderas.</summary>
        public static bool CanClose(ChatChannelFacts c, ChatViewerFacts v)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && v.Access == ChatAccessDecision.Allowed
               && (ChatChannelRules.IsModerator(c, v) || ChatChannelRules.CanSeeExistence(c, v));

        /// <summary>Den inbjudna svarar (Gå med / Avböj). Kräver ett tillåtet konto och en öppen kanal.</summary>
        public static bool CanRespondToInvite(ChatChannelFacts c, ChatViewerFacts v, ChatChannelMemberState myState)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && v.Access == ChatAccessDecision.Allowed && myState == ChatChannelMemberState.Invited;
    }
}
