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
        /// <summary>Avgift för en individuell start i hela kronor (årsinställning). Null = ingen avgift angiven. Betalas inte via pistol.nu.</summary>
        public int? FeePerStart { get; set; }
        /// <summary>Avgift för en lagstart (ett föranmält lag) i hela kronor (årsinställning). Null = ingen avgift angiven.</summary>
        public int? FeePerTeam { get; set; }
    }

    /// <summary>
    /// SQL för rikstävlingens värdposter (<c>NationalCompetition</c>, <c>NationalClubHost</c>). Rena SQL-satser mot en <see cref="IDatabase"/>
    /// så att de kan prövas mot riktig SQL i en transaktion. Anroparen (<see cref="NationalHostService"/>) håller låset.
    /// </summary>
    public static class NationalHostRows
    {
        public static NationalCompetitionInfo? GetCompetition(IDatabase db, int id) => db.FirstOrDefault<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived, FeePerStart, FeePerTeam
FROM dbo.NationalCompetition WHERE Id = @0", id);

        /// <summary>Årets nationella tävling i en gren (adressen <c>/hemortens/{år}/</c>).</summary>
        public static NationalCompetitionInfo? FindBySeason(IDatabase db, string discipline, int seasonYear) => db.FirstOrDefault<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived, FeePerStart, FeePerTeam
FROM dbo.NationalCompetition WHERE Discipline = @0 AND SeasonYear = @1", discipline, seasonYear);

        /// <summary>Rikstävlingar som besökaren får se (inte utkast, inte arkiverade) och vars period möter [from, to].</summary>
        public static IReadOnlyList<NationalCompetitionInfo> ForCalendar(IDatabase db, DateTime from, DateTime to) => db.Fetch<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived, FeePerStart, FeePerTeam
FROM dbo.NationalCompetition
WHERE Status <> 'Draft' AND IsArchived = 0 AND PeriodStart IS NOT NULL AND PeriodEnd IS NOT NULL
  AND PeriodStart < @1 AND PeriodEnd >= @0
ORDER BY PeriodStart, Id", from, to.AddDays(1));

        /// <summary>
        /// Rikstävlingar besökaren får se (inte utkast, inte arkiverade) vars period inte slutade före <paramref name="endedAfter"/>. Tävlingshubben
        /// och sökningen i alla år visar dem som EN rad som leder till <c>/hemortens/{år}/</c> (Stefans beslut 2026-12-17). Perioden får saknas.
        /// </summary>
        public static IReadOnlyList<NationalCompetitionInfo> Listed(IDatabase db, DateTime endedAfter) => db.Fetch<NationalCompetitionInfo>(@"
SELECT Id, Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, RegistrationClosesAt, LastEntryAt, PublishAt, PublishedAt, IsArchived, FeePerStart, FeePerTeam
FROM dbo.NationalCompetition
WHERE Status <> 'Draft' AND IsArchived = 0 AND (PeriodEnd IS NULL OR PeriodEnd >= @0)
ORDER BY PeriodStart DESC, Id DESC", endedAfter < SqlMin ? SqlMin : endedAfter);

        private static readonly DateTime SqlMin = new(1753, 1, 1);   // datetime-parametern klarar inget tidigare (DateTime.MinValue gav 500)

        /// <summary>Raden i hubben och sökningen: sidans adress, perioden i klartext och vad skytten kan göra nu. Rena regler.</summary>
        public static (string Url, string Meta) ListingLine(NationalCompetitionInfo n, DateTime today)
        {
            string D(DateTime d) => d.ToString("d MMM", new System.Globalization.CultureInfo("sv-SE")).Replace(".", "");
            var period = n.PeriodStart is DateTime s && n.PeriodEnd is DateTime e ? $"{D(s)} – {D(e)} {e.Year}" : "";
            var now = n.Status == "Open" && (n.RegistrationClosesAt == null || today <= n.RegistrationClosesAt) ? "Anmälan är öppen"
                : n.Status == "Published" ? "Slutresultatet är publicerat" : n.Status == "Open" || n.Status == "Closed" ? "Anmälan är stängd" : "";
            return (NationalDisciplines.PathFor(n), string.Join(" · ", new[] { period, now }.Where(x => x != "")));
        }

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

        /// <summary>Klubbens påslag per start (hela kronor) i den nationella tävlingen. 0 = inget (raden saknas eller är tom).</summary>
        public static int Surcharge(IDatabase db, int nationalId, int clubId) =>
            db.ExecuteScalar<int?>("SELECT ClubSurcharge FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubId = @1", nationalId, clubId) ?? 0;

        /// <summary>Alla klubbars påslag i en nationell tävling (klubb → belopp), bara klubbar med ett påslag.</summary>
        public static IReadOnlyDictionary<int, int> Surcharges(IDatabase db, int nationalId) =>
            db.Fetch<SurchargeRow>("SELECT ClubId, ClubSurcharge AS Amount FROM dbo.NationalClubHost WHERE NationalId = @0 AND ClubSurcharge > 0", nationalId)
                .ToDictionary(r => r.ClubId, r => r.Amount);

        private sealed class SurchargeRow { public int ClubId { get; set; } public int Amount { get; set; } }

        /// <summary>
        /// Klubbens starter i den nationella tävlingen: en per skytt OCH ANMÄLD KLASS (Stefan 2026-12-19: C, C Vet Y, A och AM = 4 starter),
        /// hos klubbens alla värdtävlingar (tillfällen), bara aktiva anmälningar. Samma enhet som avgiftsmotorn (en avgift per anmäld klass).
        /// Det är vad klubben betalar förbundet för (× förbundets avgift). <c>NationalStart</c> räcker inte: den har en rad per vapengrupp.
        /// </summary>
        public static int ClubStarts(IDatabase db, int nationalId, int clubId) => db.ExecuteScalar<int>(@"
SELECT COUNT(*) FROM dbo.CompetitionRegistrationClass k
JOIN dbo.CompetitionRegistration r ON r.Id = k.RegistrationId AND r.IsActive = 1
WHERE r.CompetitionId IN (SELECT c.Id FROM dbo.Competition c WHERE c.NationalSeasonId = @0 AND c.ClubId = @1)   -- competition-sql-ok: värdtävlingar är aldrig utkast
", nationalId, clubId);

        /// <summary>Sätter klubbens påslag (0 = inget). Raden skapas om den saknas. Svarar det tidigare påslaget.</summary>
        public static int SetSurcharge(IDatabase db, int nationalId, int clubId, int amount)
        {
            ClaimHost(db, nationalId, clubId);
            var before = Surcharge(db, nationalId, clubId);
            db.Execute("UPDATE dbo.NationalClubHost SET ClubSurcharge = @2 WHERE NationalId = @0 AND ClubId = @1", nationalId, clubId, amount > 0 ? amount : (int?)null);
            return before;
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
