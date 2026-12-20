using HpskSite.Models;
using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>Lagresultaten för en rikstävling: en tabell per lagtävling, med lag rangordnade enligt <see cref="NationalTeamResults"/>.</summary>
    public sealed record NationalTeamTables(
        IReadOnlyDictionary<string, IReadOnlyList<NationalTeamResult>> Named,   // "A", "B", "C": föranmälda lag
        IReadOnlyList<NationalTeamResult> Dam,                                  // damlaget (bara föreningar som anmält ett)
        IReadOnlyList<NationalTeamResult> Lower);                                // lägre klasser (alla föreningar med någon skytt i klassen)

    /// <summary>Läser lagen och skyttarnas kort och sätter ihop lagresultaten. Skyttarna kommer ur den nationella listan (bara godkända kort).</summary>
    public static class NationalTeamResultRows
    {
        private sealed class StartRow { public int MemberId { get; set; } public string WeaponGroup { get; set; } = ""; public string ClassKey { get; set; } = ""; public int HostCompetitionId { get; set; } }

        /// <param name="list">Rader i den nationella listan (<see cref="NationalListRows.Load"/>): godkända och kompletta kort.</param>
        public static NationalTeamTables Load(IDatabase db, int nationalId, IReadOnlyList<NationalListRow> list)
        {
            var teams = NationalTeamRows.Teams(db, nationalId);
            var members = NationalTeamRows.Members(db, teams.Select(t => t.Id).ToList()).ToLookup(m => m.TeamId);

            // Skyttarnas starter (för "Väntar på kontroll": kortet finns men är inte godkänt).
            var memberIds = members.SelectMany(g => g).Select(m => m.MemberId).Distinct().ToList();
            var starts = memberIds.Count == 0 ? new List<StartRow>() : db.Fetch<StartRow>(
                "SELECT MemberId, WeaponGroup, ClassKey, HostCompetitionId FROM dbo.NationalStart WHERE NationalId = @0 AND MemberId IN (@memberIds)", nationalId, new { memberIds });
            var cardStates = starts.Select(s => s.HostCompetitionId).Distinct().ToDictionary(h => h, h => NationalTeamRows.CardStates(db, h));

            NationalMemberScore ScoreOf(NationalListRow r) => new(r.MemberId, r.Total, r.Xs, r.SeriesScores);
            string Group(NationalListRow r) => NationalClasses.GetById(r.ClassId)?.Weapon.ToString() ?? "";
            var byMember = list.ToLookup(r => r.MemberId);

            (NationalCardStatus, NationalMemberScore?) CardOf(int memberId, string group)
            {
                var row = byMember[memberId].FirstOrDefault(r => Group(r) == group);
                if (row != null) return (NationalCardStatus.Approved, ScoreOf(row));
                var start = starts.FirstOrDefault(s => s.MemberId == memberId && s.WeaponGroup == group);
                if (start != null && cardStates[start.HostCompetitionId].ContainsKey((memberId, NationalCardRows.Norm(start.ClassKey)))) return (NationalCardStatus.Pending, null);
                return (NationalCardStatus.None, null);
            }

            // Föranmälda lag A, B och C
            var named = new Dictionary<string, IReadOnlyList<NationalTeamResult>>();
            foreach (var kind in NationalTeamRules.Kinds.Where(k => k.Named))
            {
                var results = teams.Where(t => t.TeamKind == kind.Key).Select(t =>
                    NationalTeamResults.CountNamed(t.Id, t.ClubId, kind.CoreMembers,
                        members[t.Id].OrderBy(m => m.SortOrder).Select(m => (m.MemberId, m.IsSpare)).ToList(), id => CardOf(id, kind.WeaponGroup)));
                named[kind.Key] = NationalTeamResults.Rank(results);
            }

            // Damlaget: bara föreningar som anmält ett. En dam som ingår i föreningens föranmälda Lag C ingår inte.
            var lagC = teams.Where(t => t.TeamKind == NationalTeamRules.KeyC).SelectMany(t => members[t.Id]).Select(m => m.MemberId).ToHashSet();
            var damClubs = teams.Where(t => t.TeamKind == NationalTeamRules.KeyDam).Select(t => t.ClubId).Distinct().ToList();
            var damRows = list.Where(r => NationalClasses.GetById(r.ClassId) is { Weapon: WeaponClass.C, Category: NationalCategory.Dam }).ToList();
            var dam = NationalTeamResults.Rank(damClubs.Select(club =>
                NationalTeamResults.Dam(club, damRows.Where(r => r.RepresentedClubId == club).Select(ScoreOf).ToList(), lagC)!));

            // Lägre klasser: automatiskt för varje förening med skyttar i klass 1B/1U (öppen klass, vapengrupp C).
            bool IsLower(NationalListRow r, NationalClassKind kind) =>
                r.RepresentedClubId > 0 && NationalClasses.GetById(r.ClassId) is { Weapon: WeaponClass.C, Category: NationalCategory.Open } c && c.Kind == kind;
            var bronze = list.Where(r => IsLower(r, NationalClassKind.Class1Bronze)).ToList();
            var noBadge = list.Where(r => IsLower(r, NationalClassKind.Class1NoBadge)).ToList();
            var lowerClubs = bronze.Select(r => r.RepresentedClubId).Concat(noBadge.Select(r => r.RepresentedClubId)).Distinct().ToList();
            var lower = NationalTeamResults.Rank(lowerClubs.Select(club => NationalTeamResults.Lower(club,
                bronze.Where(r => r.RepresentedClubId == club).Select(ScoreOf),
                noBadge.Where(r => r.RepresentedClubId == club).Select(ScoreOf))).Where(t => t != null).Select(t => t!));

            return new NationalTeamTables(named, dam, lower);
        }
    }
}
