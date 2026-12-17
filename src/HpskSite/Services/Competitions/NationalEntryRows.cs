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

        /// <summary>Värdtävlingen skytten redan skjuter vapengruppen hos, eller 0.</summary>
        public static int HostForGroup(IDatabase db, int nationalId, int memberId, string weaponGroup) =>
            db.ExecuteScalar<int?>("SELECT HostCompetitionId FROM dbo.NationalStart WHERE NationalId = @0 AND MemberId = @1 AND WeaponGroup = @2",
                nationalId, memberId, weaponGroup) ?? 0;
    }
}
