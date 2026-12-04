namespace HpskSite.Services.Chat
{
    /// <summary>Urval av klubbens medlemmar som en ny egen kanal kan starta med (läggs till direkt, utan inbjudan).</summary>
    public enum ChatAudienceKind { Club, Board, TrainingGroup, MembershipType, NewMembers }

    /// <summary>
    /// Reglerna för urval vid skapandet av en egen kanal (som rena funktioner). Bara styrelsen och klubbadmin lägger till grupper direkt, oavsett klubbens val
    /// "vanliga medlemmar får skapa kanaler" — en vanlig medlem bjuder in enskilda personer som förut. Hela klubben och en träningsgrupp FÖLJER MED: nya medlemmar
    /// i urvalet läggs till av bakgrundsvarvet (bara tillägg, aldrig borttagning). Övriga urval gäller bara vid skapandet.
    /// </summary>
    public static class ChatAudienceRules
    {
        public const int NewMemberMonths = 12;

        public static bool CanAddGroups(ChatViewerFacts v)
            => v.Access == ChatAccessDecision.Allowed && (v.IsBoardMember || v.IsClubAdmin);

        public static bool Follows(ChatAudienceKind kind) => kind is ChatAudienceKind.Club or ChatAudienceKind.TrainingGroup;

        public static string StoredKind(ChatAudienceKind kind) => kind == ChatAudienceKind.Club ? "Club" : "TrainingGroup";

        /// <summary>"club", "board", "new", "tg:12", "type:Senior" → urvalet; allt annat är ogiltigt (null).</summary>
        public static (ChatAudienceKind Kind, int RefId, string? RefText)? Parse(string? token)
        {
            var t = (token ?? "").Trim();
            if (t == "club") return (ChatAudienceKind.Club, 0, null);
            if (t == "board") return (ChatAudienceKind.Board, 0, null);
            if (t == "new") return (ChatAudienceKind.NewMembers, 0, null);
            if (t.StartsWith("tg:", StringComparison.Ordinal) && int.TryParse(t.AsSpan(3), out var id) && id > 0) return (ChatAudienceKind.TrainingGroup, id, null);
            if (t.StartsWith("type:", StringComparison.Ordinal) && t.Length > 5 && t.Length <= 45) return (ChatAudienceKind.MembershipType, 0, t[5..]);
            return null;
        }

        public static List<(ChatAudienceKind Kind, int RefId, string? RefText)> ParseMany(string? csv)
            => (csv ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Parse).Where(p => p.HasValue).Select(p => p!.Value).Distinct().Take(20).ToList();

        /// <summary>
        /// Av de som valts (sammanslaget urval) får högst <paramref name="room"/> plats: resten stannar utanför och räknas. Skaparen räknas redan i kanalen.
        /// Ordningen är stabil (lägst id först) så att samma urval ger samma resultat.
        /// </summary>
        public static (List<int> Take, int Left) Fit(IEnumerable<int> eligible, int room)
        {
            var all = eligible.Distinct().OrderBy(i => i).ToList();
            room = Math.Max(0, room);
            return (all.Take(room).ToList(), Math.Max(0, all.Count - room));
        }
    }
}
