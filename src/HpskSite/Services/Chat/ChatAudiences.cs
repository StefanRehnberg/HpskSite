namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Urval för egna kanaler: räknar vilka som går att lägga till (aktiva i klubben, godkända, ej låsta, 18 år — samma krav som <see cref="ChatActors.EligibleAdults"/>),
    /// lägger till dem direkt och synkar de urval som följer med. Reglerna är rena funktioner i <see cref="ChatAudienceRules"/>.
    /// </summary>
    public class ChatAudiences
    {
        private readonly ChatStore _store;
        private readonly ChatActors _actors;

        public ChatAudiences(ChatStore store, ChatActors actors)
        {
            _store = store;
            _actors = actors;
        }

        public sealed record Option(string Key, string Label, string Group, int Count, bool Follows);

        /// <summary>
        /// Urvalslistan med antal per urval (bara de som går att lägga till) och hur många i klubben som inte går än. Ett urval utan någon som går att lägga till visas inte.
        /// </summary>
        public (List<Option> Options, int CannotAdd) Options(int clubId)
        {
            var all = _store.ActiveClubMemberIds(clubId).Distinct().ToList();
            var ok = _actors.EligibleAdults(all);
            int Count(IEnumerable<int> ids) => ids.Count(ok.Contains);
            var list = new List<Option> { new("club", "Hela klubben", "Alla", ok.Count, true) };
            var board = _store.ResolveAudience(clubId, ChatAudienceKind.Board, 0, null);
            if (Count(board) > 0) list.Add(new("board", "Styrelsen", "Roller", Count(board), false));
            foreach (var g in _store.TrainingGroupsOf(clubId))
                if (Count(g.MemberIds) > 0) list.Add(new("tg:" + g.Id, g.Name, "Träningsgrupper", Count(g.MemberIds), true));
            foreach (var kv in _store.MembershipTypesOf(clubId).OrderBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase))
                if (Count(kv.Value) > 0) list.Add(new("type:" + kv.Key, kv.Key, "Medlemstyp", Count(kv.Value), false));
            var fresh = _store.ResolveAudience(clubId, ChatAudienceKind.NewMembers, 0, null);
            if (Count(fresh) > 0) list.Add(new("new", "Nya medlemmar (senaste " + ChatAudienceRules.NewMemberMonths + " månaderna)", "Nya", Count(fresh), false));
            return (list, all.Count - ok.Count);
        }

        /// <summary>Medlemmarna i de valda urvalen, sammanslagna, som går att lägga till. Skaparen (redan med) ingår aldrig.</summary>
        public List<int> Members(int clubId, IEnumerable<(ChatAudienceKind Kind, int RefId, string? RefText)> specs, int exceptMemberId)
        {
            var ids = new HashSet<int>();
            foreach (var s in specs) foreach (var id in _store.ResolveAudience(clubId, s.Kind, s.RefId, s.RefText)) ids.Add(id);
            ids.Remove(exceptMemberId);
            return _actors.EligibleAdults(ids.ToList()).ToList();
        }

        /// <summary>
        /// Bakgrundsvarvet: för varje öppen kanal med urval som följer med läggs de som kommit till i urvalet sedan sist till (bara tillägg). Returnerar kanal och de nya,
        /// så att anroparen kan skicka en notis. Den som lämnat kanalen själv eller tagits bort läggs aldrig till igen.
        /// </summary>
        public List<(int ChannelId, int ClubId, List<int> Added)> SyncFollowed()
        {
            var result = new List<(int, int, List<int>)>();
            foreach (var byChannel in _store.FollowedAudiences().GroupBy(a => a.ChannelId))
            {
                var first = byChannel.First();
                var specs = byChannel.Select(a => a.Kind == "Club" ? (ChatAudienceKind.Club, 0, (string?)null) : (ChatAudienceKind.TrainingGroup, a.RefId, (string?)null)).ToList();
                var added = _store.AddMembersDirect(first.ChannelId, Members(first.ClubId, specs, 0), first.AddedByMemberId ?? 0, "Medlem", "added-follow");
                if (added.Count > 0) result.Add((first.ChannelId, first.ClubId, added));
            }
            return result;
        }
    }
}
