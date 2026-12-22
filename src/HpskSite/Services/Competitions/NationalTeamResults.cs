using HpskSite.Models;

namespace HpskSite.Services.Competitions
{
    /// <summary>Skyttens kort i vapengruppen: godkänt (räknas), väntar på kontroll (inmatat men inte godkänt) eller inget inmatat.</summary>
    public enum NationalCardStatus { Approved, Pending, None }

    /// <summary>Ett godkänt kort: poäng, innertior och serierna i ordning.</summary>
    public sealed record NationalMemberScore(int MemberId, int Total, int Xs, IReadOnlyList<int> Series);

    /// <summary>En skytt i ett lag med läget för hens kort och, när kortet är godkänt, poängen. <c>Counted</c> = skyttens poäng ingår i lagets resultat.</summary>
    public sealed record NationalTeamMemberResult(int MemberId, bool IsSpare, bool Counted, NationalCardStatus Status, int? Total, int? Xs);

    /// <summary>
    /// Ett lags resultat. <c>Complete</c> = alla pladser fyllda av godkända kort (annars visas laget grått utan placering). <c>Place</c> är 0 för ett ofullständigt lag.
    /// <c>TeamId</c> är 0 för lag som tas ut automatiskt (damlaget och lägre klasser har ingen lagrad uppställning).
    /// </summary>
    public sealed record NationalTeamResult(int TeamId, int ClubId, IReadOnlyList<NationalTeamMemberResult> Members, int Total, int Xs,
        IReadOnlyList<int> Combined, int MaxIndividual, bool Complete, int Place);

    /// <summary>
    /// Hemortens lagresultat (steg 5, tavla 11). Rena regler, ingen databas. Vi rapporterar, vi bedömer ingenting (förbundet gör det): listan är inofficiell.
    /// <para>Lagets resultat = summan av skyttarnas poäng och innertior. Rangordning: poäng, innertior, högsta sammanlagda resultat i sista serien och
    /// bakåt (SHB F.6.11.2.2 punkt 2), högsta individuella resultat (punkt 4); lika på allt detta delar placering. ⚠️ Punkt 3 (X, tior, nior i sista serien)
    /// är inte byggd: skotten finns inte i listans rader, och lika resultat ända hit är så ovanligt att det delar placering tills förbundet svarat.</para>
    /// <para>Antaganden 2026 (gäller tills inbjudan 2027 finns; frågorna ligger hos förbundet): en reserv ersätter en ordinarie utan godkänt resultat, i anmäld
    /// ordning; damlaget är de tre bästa skyttarna i en Dam-klass i vapengrupp C (utan dam i ett föranmält Lag C); lägre klasser är en skytt i klass 1B och två
    /// i klass 1U i den öppna klassen i vapengrupp C.</para>
    /// </summary>
    public static class NationalTeamResults
    {
        /// <summary>Lägre klasser: en skytt i klass 1B (bronsmärke) och två i klass 1U (utan märke).</summary>
        public const int LowerBronze = 1, LowerNoBadge = 2;

        /// <summary>Det första (och högsta) av poäng, innertior, sista serien bakåt: positivt = <paramref name="a"/> är bättre. Lika = 0.</summary>
        private static int Better(int aTotal, int aXs, IReadOnlyList<int> aSeries, int bTotal, int bXs, IReadOnlyList<int> bSeries, int block)
        {
            if (aTotal != bTotal) return aTotal.CompareTo(bTotal);
            if (aXs != bXs) return aXs.CompareTo(bXs);
            return NationalListRows.CountBack(aSeries, bSeries, block);
        }

        /// <summary>
        /// Räknar ett föranmält lag (A, B eller C). Ordinarie räknas när deras kort är godkänt; en ordinarie utan godkänt kort ersätts av nästa reserv
        /// (anmäld ordning) med godkänt kort. Laget är komplett när <paramref name="core"/> skyttar räknas. <paramref name="card"/> svarar skyttens läge och poäng.
        /// </summary>
        public static NationalTeamResult CountNamed(int teamId, int clubId, int core, IReadOnlyList<(int MemberId, bool IsSpare)> roster,
            Func<int, (NationalCardStatus Status, NationalMemberScore? Score)> card)
        {
            var ordinary = roster.Where(r => !r.IsSpare).ToList();
            var spares = new Queue<(int MemberId, bool IsSpare)>(roster.Where(r => r.IsSpare));
            var counted = new HashSet<int>();
            var scores = new List<NationalMemberScore>();

            foreach (var o in ordinary.Take(core))
            {
                var (status, score) = card(o.MemberId);
                if (status == NationalCardStatus.Approved && score != null) { counted.Add(o.MemberId); scores.Add(score); }
            }
            var missing = Math.Min(core, ordinary.Count) - scores.Count;
            // Reserverna i anmäld ordning: den första som har ett godkänt kort ersätter den första saknade.
            var pool = spares.ToList();
            foreach (var s in pool)
            {
                if (missing <= 0) break;
                var (status, score) = card(s.MemberId);
                if (status != NationalCardStatus.Approved || score == null) continue;
                counted.Add(s.MemberId); scores.Add(score); missing--;
            }

            var members = roster.Select(r =>
            {
                var (status, score) = card(r.MemberId);
                var isCounted = counted.Contains(r.MemberId);
                return new NationalTeamMemberResult(r.MemberId, r.IsSpare, isCounted, status, status == NationalCardStatus.Approved ? score?.Total : null,
                    status == NationalCardStatus.Approved ? score?.Xs : null);
            }).ToList();
            return Summarise(teamId, clubId, members, scores, complete: scores.Count >= core && ordinary.Count >= core);
        }

        /// <summary>Laget av de bästa skyttarna (damlaget, lägre klasser): alla räknas, laget är komplett när alla <paramref name="expected"/> platser är fyllda.</summary>
        public static NationalTeamResult CountPicked(int clubId, IReadOnlyList<NationalMemberScore> picked, int expected) =>
            Summarise(0, clubId, picked.Select(p => new NationalTeamMemberResult(p.MemberId, false, true, NationalCardStatus.Approved, p.Total, p.Xs)).ToList(),
                picked.ToList(), picked.Count >= expected);

        private static NationalTeamResult Summarise(int teamId, int clubId, IReadOnlyList<NationalTeamMemberResult> members, IReadOnlyList<NationalMemberScore> scores, bool complete)
        {
            var len = scores.Count == 0 ? 0 : scores.Max(s => s.Series.Count);
            var combined = Enumerable.Range(0, len).Select(i => scores.Sum(s => i < s.Series.Count ? s.Series[i] : 0)).ToList();
            return new NationalTeamResult(teamId, clubId, members, scores.Sum(s => s.Total), scores.Sum(s => s.Xs), combined,
                scores.Count == 0 ? 0 : scores.Max(s => s.Total), complete, 0);
        }

        /// <summary>
        /// Rangordnar lagen: kompletta först (poäng, innertior, sista serien bakåt, bästa individuella resultat; lika på allt delar placering, nästa placering hoppar över),
        /// därefter de ofullständiga utan placering. De ofullständiga ligger efter de kompletta, med mest poäng först.
        /// </summary>
        public static List<NationalTeamResult> Rank(IEnumerable<NationalTeamResult> teams, int countBackSeries = 1)
        {
            var all = teams.ToList();
            int Cmp(NationalTeamResult a, NationalTeamResult b)
            {
                var c = Better(b.Total, b.Xs, b.Combined, a.Total, a.Xs, a.Combined, countBackSeries);   // omvänd: bäst först
                if (c != 0) return c;
                if (countBackSeries == 1 && a.MaxIndividual != b.MaxIndividual) return b.MaxIndividual.CompareTo(a.MaxIndividual);
                return a.ClubId.CompareTo(b.ClubId);
            }
            bool SameRank(NationalTeamResult a, NationalTeamResult b) =>
                a.Total == b.Total && a.Xs == b.Xs && NationalListRows.CountBack(a.Combined, b.Combined, countBackSeries) == 0
                && (countBackSeries != 1 || a.MaxIndividual == b.MaxIndividual);

            var complete = all.Where(t => t.Complete).ToList(); complete.Sort(Cmp);
            var incomplete = all.Where(t => !t.Complete).OrderByDescending(t => t.Total).ThenBy(t => t.ClubId).ToList();
            var result = new List<NationalTeamResult>();
            for (var i = 0; i < complete.Count; i++)
            {
                var place = i > 0 && SameRank(complete[i - 1], complete[i]) ? result[^1].Place : i + 1;
                result.Add(complete[i] with { Place = place });
            }
            result.AddRange(incomplete.Select(t => t with { Place = 0 }));
            return result;
        }

        /// <summary>De <paramref name="take"/> bästa skyttarna (poäng, innertior, sista serien bakåt; lika avgörs på skytt-id så att urvalet är stabilt).</summary>
        public static List<NationalMemberScore> Best(IEnumerable<NationalMemberScore> scores, int take) =>
            scores.OrderByDescending(s => s.Total).ThenByDescending(s => s.Xs)
                .ThenBy(s => s, Comparer<NationalMemberScore>.Create((a, b) => -NationalListRows.CountBack(a.Series, b.Series)))
                .ThenBy(s => s.MemberId).Take(take).ToList();

        /// <summary>
        /// Damlaget: föreningens tre bästa skyttar i en Dam-klass i vapengrupp C. En dam som ingår i föreningens föranmälda Lag C (ordinarie eller reserv) ingår inte.
        /// <paramref name="damScores"/> = godkända kort i Dam-klasserna med skyttens förening; <paramref name="inLagC"/> = skyttar som är med i en förenings föranmälda Lag C.
        /// </summary>
        public static NationalTeamResult? Dam(int clubId, IEnumerable<NationalMemberScore> damScores, IReadOnlySet<int> inLagC)
        {
            var best = Best(damScores.Where(s => !inLagC.Contains(s.MemberId)), 3);
            return CountPicked(clubId, best, 3);
        }

        /// <summary>Lägre klasser: den bästa skytten i klass 1B och de två bästa i klass 1U (vapengrupp C, öppen klass). Komplett när alla tre platser är fyllda.</summary>
        public static NationalTeamResult? Lower(int clubId, IEnumerable<NationalMemberScore> bronze, IEnumerable<NationalMemberScore> noBadge)
        {
            var picked = Best(bronze, LowerBronze).Concat(Best(noBadge, LowerNoBadge)).ToList();
            return picked.Count == 0 ? null : CountPicked(clubId, picked, LowerBronze + LowerNoBadge);
        }
    }
}
