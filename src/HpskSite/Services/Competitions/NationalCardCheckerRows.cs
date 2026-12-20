using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingens kontrollanter: en eller flera inloggade medlemmar per värdtävling som får kontrollera skjutkorten (Stefan 2026-12-19: kontrollanterna är
    /// ofta på banan under tävlingen, men kan också räkna speglar senare; vilken som helst av dem kan kontrollera, när som helst). Beslut 2026-12-17:
    /// kontrollanten är inte skjutledaren/tävlingsledaren (på de analoga korten skriver båda under). Att skytten inte kontrollerar sitt
    /// eget kort prövas per kort i <see cref="NationalCardRows.Decide"/>. Ingen länk eller QR: kontrollen kräver inloggning. Rena regler + SQL, prövbara utan webben.
    /// </summary>
    public static class NationalCardCheckerRows
    {
        /// <summary>Rena regler: kan <paramref name="candidateId"/> vara kontrollant när <paramref name="leaderIds"/> leder tävlingen? Svarar (true, null) eller (false, text).</summary>
        public static (bool Ok, string? Error) Validate(int candidateId, IReadOnlySet<int> leaderIds)
        {
            if (candidateId <= 0) return (false, "Välj en medlem.");
            if (leaderIds.Contains(candidateId))
                return (false, "Kontrollanten får inte också vara skjutledare eller tävlingsledare. Välj någon annan.");
            return (true, null);
        }

        /// <summary>Medlemmarna som är kontrollanter på tävlingen, i den ordning de lades till. Tom lista = ingen vald.</summary>
        public static IReadOnlyList<int> List(IDatabase db, int hostCompetitionId) =>
            db.Fetch<int>("SELECT MemberId FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0 ORDER BY SetAt, MemberId", hostCompetitionId);

        /// <summary>Är <paramref name="memberId"/> en av tävlingens kontrollanter? 0/ingen inloggad = aldrig.</summary>
        public static bool IsChecker(IDatabase db, int hostCompetitionId, int memberId) =>
            hostCompetitionId > 0 && memberId > 0
            && db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0 AND MemberId = @1", hostCompetitionId, memberId) > 0;

        /// <summary>Lägger till en kontrollant. Idempotent (en medlem kan bara vara kontrollant en gång per tävling).</summary>
        public static void Add(IDatabase db, int hostCompetitionId, int memberId) => db.Execute(@"
IF NOT EXISTS (SELECT 1 FROM dbo.NationalCardChecker WITH (UPDLOCK, HOLDLOCK) WHERE HostCompetitionId = @0 AND MemberId = @1)
    INSERT INTO dbo.NationalCardChecker (HostCompetitionId, MemberId) VALUES (@0, @1);", hostCompetitionId, memberId);

        /// <summary>Tar bort en kontrollant. Redan fattade beslut står kvar med sin kontrollant; bara rätten att kontrollera fler kort försvinner.</summary>
        public static void Remove(IDatabase db, int hostCompetitionId, int memberId) =>
            db.Execute("DELETE FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0 AND MemberId = @1", hostCompetitionId, memberId);

        public static void Clear(IDatabase db, int hostCompetitionId) =>
            db.Execute("DELETE FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0", hostCompetitionId);

        /// <summary>Är tävlingen en klubbs rikstävlingsvärd? Bara då finns fältet Kontrollant.</summary>
        public static bool IsNationalHost(IDatabase db, int competitionId) =>
            competitionId > 0 && db.ExecuteScalar<int>(
                // Klubbens första tävling (DefaultCompetitionId) ELLER något av dess övriga tillfällen: de är tävlingar med NationalSeasonId men
                // står inte i NationalClubHost. Utan andra grenen slapp tillfälle 2 och uppåt både kontrollanten och resultatgrinden.
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.NationalClubHost WHERE DefaultCompetitionId = @0) " +
                "OR EXISTS (SELECT 1 FROM dbo.Competition WHERE Id = @0 AND NationalSeasonId > 0) THEN 1 ELSE 0 END", competitionId) > 0;

        /// <summary>
        /// Medlemmar som leder värdtävlingen: de namngivna tävlingsledarna (<c>competitionManagers</c>) och rosterrader i rollerna
        /// Tävlingsledning och Skjutledare. Kontrollanten får inte finnas bland dem.
        /// </summary>
        public static HashSet<int> LeaderIds(IDatabase db, int competitionId, IEnumerable<int> namedManagerIds)
        {
            var ids = new HashSet<int>(namedManagerIds.Where(i => i > 0));
            foreach (var id in db.Fetch<int>(
                "SELECT DISTINCT MemberId FROM dbo.StaffAssignment WHERE CompetitionId = @0 AND MemberId > 0 AND RoleKey IN (N'tavlingsledning', N'skjutledare') AND Status <> N'Declined'",
                competitionId))
                ids.Add(id);
            return ids;
        }
    }
}
