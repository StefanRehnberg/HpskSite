using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>Den nationella tävlingens post (en per gren och säsong). Datum är årsinställningar, aldrig kod.</summary>
    public sealed class NationalCompetitionInfo
    {
        public int Id { get; set; }
        public string Discipline { get; set; } = "Precision";
        public int SeasonYear { get; set; }
        public int RulesYear { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "Draft";
        public DateTime? PeriodStart { get; set; }
        public DateTime? PeriodEnd { get; set; }
        public DateTime? RegistrationClosesAt { get; set; }
        public DateTime? LastEntryAt { get; set; }
        public DateTime? PublishAt { get; set; }
        public DateTime? PublishedAt { get; set; }
        public bool IsArchived { get; set; }
    }

    /// <summary>
    /// SQL för rikstävlingens värdposter (<c>NationalCompetition</c>, <c>NationalClubHost</c>). Rena SQL-satser mot en <see cref="IDatabase"/>
    /// så att de kan prövas mot riktig SQL i en transaktion. Anroparen (<see cref="NationalHostService"/>) håller låset.
    /// </summary>
    public static class NationalHostRows
    {
        public static NationalCompetitionInfo? GetCompetition(IDatabase db, int id) => db.FirstOrDefault<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived
FROM dbo.NationalCompetition WHERE Id = @0", id);

        /// <summary>Årets nationella tävling i en gren (adressen <c>/hemortens/{år}/</c>).</summary>
        public static NationalCompetitionInfo? FindBySeason(IDatabase db, string discipline, int seasonYear) => db.FirstOrDefault<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived
FROM dbo.NationalCompetition WHERE Discipline = @0 AND SeasonYear = @1", discipline, seasonYear);

        /// <summary>Rikstävlingar som besökaren får se (inte utkast, inte arkiverade) och vars period möter [from, to].</summary>
        public static IReadOnlyList<NationalCompetitionInfo> ForCalendar(IDatabase db, DateTime from, DateTime to) => db.Fetch<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived
FROM dbo.NationalCompetition
WHERE Status <> 'Draft' AND IsArchived = 0 AND PeriodStart IS NOT NULL AND PeriodEnd IS NOT NULL
  AND PeriodStart < @1 AND PeriodEnd >= @0
ORDER BY PeriodStart, Id", from, to.AddDays(1));

        /// <summary>Klubbar vars värdtävling är skapad: (klubb, tävling), i klubb-id-ordning.</summary>
        public static IReadOnlyList<(int ClubId, int CompetitionId)> CreatedHosts(IDatabase db, int nationalId) =>
            db.Fetch<HostRow>("SELECT ClubId, DefaultCompetitionId AS CompetitionId FROM dbo.NationalClubHost WHERE NationalId = @0 AND DefaultCompetitionId > 0 ORDER BY ClubId", nationalId)
                .Select(r => (r.ClubId, r.CompetitionId)).ToList();

        private sealed class HostRow { public int ClubId { get; set; } public int CompetitionId { get; set; } }

        /// <summary>Klubbens anspråk på att vara värd: raden skapas om den saknas (idempotent). Svarar värdtävlingens id, 0 = inte skapad än.</summary>
        public static int ClaimHost(IDatabase db, int nationalId, int clubId)
        {
            db.Execute(@"
IF NOT EXISTS (SELECT 1 FROM dbo.NationalClubHost WITH (UPDLOCK, HOLDLOCK) WHERE NationalId = @0 AND ClubId = @1)
    INSERT INTO dbo.NationalClubHost (NationalId, ClubId) VALUES (@0, @1);", nationalId, clubId);
            return db.ExecuteScalar<int>("SELECT DefaultCompetitionId FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubId = @1", nationalId, clubId);
        }

        public static void MarkCreating(IDatabase db, int nationalId, int clubId) =>
            db.Execute("UPDATE dbo.NationalClubHost SET CreatingAt = SYSDATETIME() WHERE NationalId = @0 AND ClubId = @1", nationalId, clubId);

        /// <summary>Klubbens förstatävling är skapad (eller återfunnen efter en krasch): spara id:t och släpp markeringen.</summary>
        public static void SetDefaultCompetition(IDatabase db, int nationalId, int clubId, int competitionId) =>
            db.Execute("UPDATE dbo.NationalClubHost SET DefaultCompetitionId = @2, CreatingAt = NULL WHERE NationalId = @0 AND ClubId = @1",
                nationalId, clubId, competitionId);

        /// <summary>Klubbar som har ett anspråk men ingen skapad tävling (underhållskortet och driftskontrollen).</summary>
        public static IReadOnlyList<int> HostsWithoutCompetition(IDatabase db, int nationalId) =>
            db.Fetch<int>("SELECT ClubId FROM dbo.NationalClubHost WHERE NationalId = @0 AND DefaultCompetitionId = 0 ORDER BY ClubId", nationalId);
    }
}
