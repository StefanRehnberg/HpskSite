using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>Ett av skyttens egna Hemortens-kort som ännu inte räknas: väntar, ändrat efter godkännandet, eller avvisat.</summary>
    public sealed record NationalCardNotice(int CompetitionId, string CardClass, string State, string Text);

    /// <summary>
    /// Skyttens egen statusrad (Deploy 0, beslut 6): ett Hemortens-kort som inte är godkänt syns varken i Märken eller Mina resultat, och skytten ska få veta varför.
    /// Godkända kort listas inte (de syns i resultaten). Rena texter och en SQL-läsare; kontrollanten och förbundet nämns aldrig som den som "inte kontrollerat" (beslut 2026-12-17).
    /// </summary>
    public static class NationalCardStatusRows
    {
        public const string Pending = "pending", Changed = "changed", Rejected = "rejected";

        /// <summary>Rena regler: kortets läge → (läge, text), eller null när kortet är godkänt (inget att säga).</summary>
        public static (string State, string Text)? Describe(NationalCardRows.Card card)
        {
            switch (card.State)
            {
                case NationalCardState.Approved: return null;
                case NationalCardState.Rejected:
                    return (Rejected, string.IsNullOrWhiteSpace(card.Reason) ? "Kortet behöver rättas av skjutledaren." : "Kortet behöver rättas: " + card.Reason!.Trim());
                default:
                    return card.DecidedAt != null
                        ? (Changed, "Kortet har ändrats sedan det godkändes och kontrolleras igen.")
                        : (Pending, "Kortet väntar på kontrollant.");
            }
        }

        /// <summary>Skyttens kort på Hemortens-värdtävlingar som inte är godkända och oförändrade.</summary>
        public static List<NationalCardNotice> ForMember(IDatabase db, int memberId)
        {
            var hosts = db.Fetch<int>(@"
SELECT DISTINCT e.CompetitionId FROM " + NationalResultTables.AllEntries + @" e
JOIN dbo.Competition c ON c.Id = e.CompetitionId AND c.NationalSeasonId > 0
WHERE e.MemberId = @0", memberId);
            var list = new List<NationalCardNotice>();
            foreach (var host in hosts)
                foreach (var card in NationalCardRows.Cards(db, host).Where(c => c.MemberId == memberId))
                    if (Describe(card) is { } d) list.Add(new NationalCardNotice(host, card.CardClass, d.State, d.Text));
            return list;
        }
    }
}
