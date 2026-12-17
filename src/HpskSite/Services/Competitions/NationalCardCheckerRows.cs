using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Rikstävlingens kontrollant (steg 4, skiva 2): EN medlem per värdtävling som får kontrollera skjutkorten. Stefans beslut 2026-12-17:
    /// kontrollanten är inte skjutledaren/tävlingsledaren (på de analoga korten skriver båda under). Att skytten inte kontrollerar sitt
    /// eget kort prövas per kort i <see cref="NationalCardRows.Decide"/>. Rena regler + SQL, prövbara utan webben.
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

        /// <summary>Medlemmen som är vald till kontrollant, 0 = ingen vald.</summary>
        public static int Get(IDatabase db, int hostCompetitionId) =>
            db.ExecuteScalar<int?>("SELECT MemberId FROM dbo.NationalCardChecker WHERE HostCompetitionId = @0", hostCompetitionId) ?? 0;

        /// <summary>Väljer kontrollant (ersätter en tidigare). En sats, ingen läs-ändra-skriv.</summary>
        public static void Set(IDatabase db, int hostCompetitionId, int memberId) => db.Execute(@"
IF EXISTS (SELECT 1 FROM dbo.NationalCardChecker WITH (UPDLOCK, HOLDLOCK) WHERE HostCompetitionId = @0)
    UPDATE dbo.NationalCardChecker SET MemberId = @1, SetAt = SYSDATETIME() WHERE HostCompetitionId = @0
ELSE
    INSERT INTO dbo.NationalCardChecker (HostCompetitionId, MemberId) VALUES (@0, @1);", hostCompetitionId, memberId);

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
