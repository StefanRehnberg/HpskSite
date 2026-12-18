using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>Ett år i sajtadmins flik, med vad som hänger på det.</summary>
    public sealed class NationalSeasonSummary
    {
        public NationalCompetitionInfo Info { get; set; } = new();
        public int Entries { get; set; }
        public int HostsClaimed { get; set; }
        public int HostsWithCompetition { get; set; }
        /// <summary>Antal olika klubbar som skyttar tävlar för (summan som visas på grenens sida, inga namn).</summary>
        public int Clubs { get; set; }
    }

    /// <summary>
    /// SQL för sajtadmins årsinställningar (<c>NationalCompetition</c>). Rena satser mot en <see cref="IDatabase"/>, prövade mot riktig SQL i en transaktion.
    /// Aldrig DELETE (tabellens regel: arkivera). Läget byts bara med ett villkorat UPDATE, så två samtidiga byten kan inte båda lyckas.
    /// </summary>
    public static class NationalSeasonRows
    {
        private const string Cols = "Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived, FeePerStart, FeeText";

        public static IReadOnlyList<int> Years(IDatabase db, string discipline) =>
            db.Fetch<int>("SELECT SeasonYear FROM dbo.NationalCompetition WHERE Discipline = @0 AND IsArchived = 0 ORDER BY SeasonYear DESC", discipline);

        public static NationalSeasonSummary? Summary(IDatabase db, string discipline, int year)
        {
            var info = db.FirstOrDefault<NationalCompetitionInfo>($"SELECT {Cols} FROM dbo.NationalCompetition WHERE Discipline = @0 AND SeasonYear = @1", discipline, year);
            if (info == null) return null;
            return new NationalSeasonSummary
            {
                Info = info,
                Entries = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalEntry WHERE NationalId = @0", info.Id),
                HostsClaimed = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalClubHost WHERE NationalId = @0", info.Id),
                HostsWithCompetition = db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.NationalClubHost WHERE NationalId = @0 AND DefaultCompetitionId > 0", info.Id),
                Clubs = db.ExecuteScalar<int>("SELECT COUNT(DISTINCT RepresentedClubId) FROM dbo.NationalEntry WHERE NationalId = @0 AND RepresentedClubId > 0", info.Id),
            };
        }

        /// <summary>Skapar året som utkast. Svarar nya id:t, 0 = året fanns redan (idempotent, unikt index på gren + år).</summary>
        public static int Create(IDatabase db, string discipline, int year, string name, NationalSeasonInput i)
        {
            return db.ExecuteScalar<int>(@"
IF EXISTS (SELECT 1 FROM dbo.NationalCompetition WITH (UPDLOCK, HOLDLOCK) WHERE Discipline = @0 AND SeasonYear = @1)
    SELECT 0;
ELSE
BEGIN
    INSERT INTO dbo.NationalCompetition (Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, FeePerStart, FeeText)
    VALUES (@0, @1, @1, @2, N'Draft', @3, @4, @5, @6, @7, @8, @9);
    SELECT CAST(SCOPE_IDENTITY() AS int);
END",
                discipline, year, name, i.PeriodStart?.Date, i.PeriodEnd?.Date,
                i.RegistrationClosesOn is DateTime r ? NationalSeasonRules.EndOfDay(r) : (DateTime?)null,
                i.LastEntryOn is DateTime l ? NationalSeasonRules.EndOfDay(l) : (DateTime?)null,
                i.PublishOn?.Date, i.FeePerStart, CleanText(i.FeeText));
        }

        /// <summary>Skriver alla fem inställningarna (ett tomt fält töms) och namnet. Svarar om raden fanns.</summary>
        public static bool Update(IDatabase db, int id, string name, NationalSeasonInput i) =>
            db.Execute(@"
UPDATE dbo.NationalCompetition
SET Name = @1, PeriodStart = @2, PeriodEnd = @3, RegistrationClosesAt = @4, LastEntryAt = @5, PublishAt = @6, FeePerStart = @7, FeeText = @8
WHERE Id = @0 AND IsArchived = 0",
                id, name, i.PeriodStart?.Date, i.PeriodEnd?.Date,
                i.RegistrationClosesOn is DateTime r ? NationalSeasonRules.EndOfDay(r) : (DateTime?)null,
                i.LastEntryOn is DateTime l ? NationalSeasonRules.EndOfDay(l) : (DateTime?)null,
                i.PublishOn?.Date, i.FeePerStart, CleanText(i.FeeText)) == 1;

        /// <summary>Tom text lagras som NULL (en rad utan text och en med tomt är samma sak).</summary>
        private static string? CleanText(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>Byter läge bara om raden fortfarande har läget <paramref name="from"/>. Svarar om bytet gick igenom.</summary>
        public static bool SetStatus(IDatabase db, int id, string from, string to) =>
            db.Execute(@"
UPDATE dbo.NationalCompetition
SET Status = @2, PublishedAt = CASE WHEN @2 = N'Published' THEN SYSDATETIME() ELSE NULL END
WHERE Id = @0 AND Status = @1 AND IsArchived = 0", id, from, to) == 1;
    }
}
