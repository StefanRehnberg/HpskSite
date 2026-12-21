using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>SQL för skyttens rikstävlingsanmälan (<c>NationalEntry</c>) och uppslag i <c>NationalStart</c>. Rena satser, prövbara mot SQL.</summary>
    public static class NationalEntryRows
    {
        /// <summary>Klubben skytten tävlar för i rikstävlingen, eller 0 när skytten inte har någon anmälan.</summary>
        public static int GetRepresentedClub(IDatabase db, int nationalId, int memberId) =>
            db.ExecuteScalar<int?>("SELECT RepresentedClubId FROM dbo.NationalEntry WHERE NationalId = @0 AND MemberId = @1", nationalId, memberId) ?? 0;

        /// <summary>Skapar anmälan om den saknas (idempotent, unikt index på rikstävling + medlem). Klubben på en befintlig rad ändras aldrig här.</summary>
        public static void EnsureEntry(IDatabase db, int nationalId, int memberId, int clubId) => db.Execute(@"
IF NOT EXISTS (SELECT 1 FROM dbo.NationalEntry WITH (UPDLOCK, HOLDLOCK) WHERE NationalId = @0 AND MemberId = @1)
    INSERT INTO dbo.NationalEntry (NationalId, MemberId, RepresentedClubId) VALUES (@0, @1, @2);", nationalId, memberId, clubId);

        public sealed class StartRow
        {
            public string WeaponGroup { get; set; } = "";
            /// <summary>Startplatsen: Precision = vapengruppen, Magnum = klassen (M1..M9). Äldre rader utan värde bär vapengruppen.</summary>
            public string StartSlot { get; set; } = "";
            public string ClassKey { get; set; } = "";
            public int HostCompetitionId { get; set; }
            public int HostClubId { get; set; }
        }

        /// <summary>Skyttens starter i rikstävlingen med värdklubben (via <c>NationalClubHost</c>).</summary>
        public static IReadOnlyList<StartRow> StartsFor(IDatabase db, int nationalId, int memberId) => db.Fetch<StartRow>(@"
SELECT s.WeaponGroup, COALESCE(NULLIF(s.StartSlot, ''), s.WeaponGroup) AS StartSlot, s.ClassKey, s.HostCompetitionId, ISNULL(h.ClubId, 0) AS HostClubId
FROM dbo.NationalStart s
LEFT JOIN dbo.NationalClubHost h ON h.NationalId = s.NationalId AND h.DefaultCompetitionId = s.HostCompetitionId
WHERE s.NationalId = @0 AND s.MemberId = @1
ORDER BY s.WeaponGroup, COALESCE(NULLIF(s.StartSlot, ''), s.WeaponGroup)", nationalId, memberId);

        /// <summary>Klassen skytten har på startplatsen (<paramref name="weaponGroup"/> = Precisions vapengrupp eller Magnums M-klass), eller null.</summary>
        public static string? ClassForGroup(IDatabase db, int nationalId, int memberId, string weaponGroup) =>
            db.ExecuteScalar<string?>("SELECT ClassKey FROM dbo.NationalStart WHERE NationalId = @0 AND MemberId = @1 AND COALESCE(NULLIF(StartSlot, ''), WeaponGroup) = @2",
                nationalId, memberId, weaponGroup);

        /// <summary>
        /// Finns något inmatat resultat för skytten i värdtävlingen? ⚠️ Medvetet grövre än "per klass": hur resultatraden namnger en
        /// rikstävlingsklass fastställs först i steg 4 (inmatningen), och ett falskt lås är ofarligt medan ett falskt upplåst lås
        /// förlorar en serie. Skärps i steg 4 när klassnamnet i resultatraden är känt.
        /// </summary>
        public static bool SeriesEntered(IDatabase db, int hostCompetitionId, int memberId) =>
            db.ExecuteScalar<int>("SELECT COUNT(*) FROM " + NationalResultTables.AllEntries + " r WHERE CompetitionId = @0 AND MemberId = @1", hostCompetitionId, memberId) > 0;

        /// <summary>
        /// Är skyttens start i EN klass låst (finns inmatade serier för just den klassen)? Skärpningen av <see cref="SeriesEntered(IDatabase,int,int)"/>
        /// (steg 4, skiva 5): en serie i klass C Klass 1 låser inte skyttens start i klass B. Ett klassnamn som inte går att känna igen som en
        /// rikstävlingsklass låser grovt (som förut) — ett falskt upplåst lås förlorar en serie, ett falskt lås är ofarligt.
        /// </summary>
        public static bool SeriesEntered(IDatabase db, int hostCompetitionId, int memberId, string classKey) =>
            LockedFor(classKey, db.Fetch<string>("SELECT DISTINCT ShootingClass FROM " + NationalResultTables.AllEntries + " r WHERE CompetitionId = @0 AND MemberId = @1", hostCompetitionId, memberId));

        /// <summary>Rena regler för <see cref="SeriesEntered(IDatabase,int,int,string)"/>: klassnamnen skytten har inmatade rader i.</summary>
        public static bool LockedFor(string classKey, IEnumerable<string?> enteredClasses)
        {
            var want = NationalCardRows.Norm(classKey);
            foreach (var c in enteredClasses)
            {
                if (NationalCardRows.Norm(c ?? "") == want) return true;          // just den här klassen
                if (NationalResultTables.ClassIdOf((c ?? "").Trim()) == null) return true;   // okänt klassnamn: lås grovt
            }
            return false;
        }

        /// <summary>Värdtävlingen skytten redan skjuter vapengruppen hos, eller 0.</summary>
        public static int HostForGroup(IDatabase db, int nationalId, int memberId, string weaponGroup) =>
            db.ExecuteScalar<int?>("SELECT HostCompetitionId FROM dbo.NationalStart WHERE NationalId = @0 AND MemberId = @1 AND COALESCE(NULLIF(StartSlot, ''), WeaponGroup) = @2",
                nationalId, memberId, weaponGroup) ?? 0;
    }
}
