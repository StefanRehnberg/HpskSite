using NPoco;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// SQL för Hemortens lag (<c>NationalTeam</c>, <c>NationalTeamMember</c>). Rena satser mot en <see cref="IDatabase"/> så att de kan prövas mot
    /// riktig SQL i en transaktion. Reglerna (vem som får ingå, hur många) ligger i <see cref="NationalTeamRules"/>.
    /// </summary>
    public static class NationalTeamRows
    {
        public sealed class TeamRow
        {
            public int Id { get; set; }
            public int NationalId { get; set; }
            public int ClubId { get; set; }
            public string TeamKind { get; set; } = "";
            /// <summary>Lagets eget namn. Null = det härledda namnet (<see cref="NationalTeamRules.TeamName"/>).</summary>
            public string? TeamName { get; set; }
            public DateTime CreatedAt { get; set; }
        }

        public sealed class MemberRow
        {
            public int TeamId { get; set; }
            public int MemberId { get; set; }
            public bool IsSpare { get; set; }
            public int SortOrder { get; set; }
        }

        /// <summary>En skytts start i rikstävlingen: vapengruppen, klassen och värdtävlingen kortet ligger hos.</summary>
        public sealed class ShooterStart
        {
            public int MemberId { get; set; }
            public string WeaponGroup { get; set; } = "";
            /// <summary>Startplatsen: Precision = vapengruppen, Magnum = klassen (M1..M9). Unik per (rikstävling, skytt).</summary>
            public string StartSlot { get; set; } = "";
            public string ClassKey { get; set; } = "";
            public int HostCompetitionId { get; set; }
            public string HostName { get; set; } = "";
            /// <summary>Klubben som är värd för tävlingen kortet ligger hos (0 = okänd).</summary>
            public int HostClubId { get; set; }
        }

        /// <summary>Föreningens lag i rikstävlingen (alla klubbar när <paramref name="clubId"/> är 0), i lagtävlingarnas ordning och sedan klubb.</summary>
        public static IReadOnlyList<TeamRow> Teams(IDatabase db, int nationalId, int clubId = 0) => db.Fetch<TeamRow>(@"
SELECT Id, NationalId, ClubId, TeamKind, TeamName, CreatedAt FROM dbo.NationalTeam
WHERE NationalId = @0 AND (@1 = 0 OR ClubId = @1)
ORDER BY CASE TeamKind WHEN N'A' THEN 1 WHEN N'B' THEN 2 WHEN N'C' THEN 3 ELSE 4 END, ClubId, Id", nationalId, clubId);

        public static TeamRow? Get(IDatabase db, int teamId) =>
            db.FirstOrDefault<TeamRow>("SELECT Id, NationalId, ClubId, TeamKind, TeamName, CreatedAt FROM dbo.NationalTeam WHERE Id = @0", teamId);

        /// <summary>Lagets egna namn (bara de som har ett) i en rikstävling, per lag-id. Används av resultatsidan.</summary>
        public static IReadOnlyDictionary<int, string> CustomNames(IDatabase db, int nationalId) =>
            db.Fetch<TeamRow>("SELECT Id, NationalId, ClubId, TeamKind, TeamName, CreatedAt FROM dbo.NationalTeam WHERE NationalId = @0 AND TeamName IS NOT NULL", nationalId)
              .ToDictionary(t => t.Id, t => t.TeamName!);

        /// <summary>Ändrar lagets namn (null = tillbaka till det härledda). Svarar false när något annat lag i föreningen redan har namnet (unikt index, prövat under lås).</summary>
        public static bool Rename(IDatabase db, int teamId, string? name)
        {
            db.Execute("SELECT 1 FROM dbo.NationalTeam WITH (UPDLOCK, HOLDLOCK) WHERE Id = @0", teamId);
            try { db.Execute("UPDATE dbo.NationalTeam SET TeamName = @1 WHERE Id = @0", teamId, name); return true; }
            catch (Exception ex) when (ex.Message.Contains("UX_NationalTeam_Club_Name", StringComparison.Ordinal)) { return false; }
        }

        public static IReadOnlyList<MemberRow> Members(IDatabase db, IReadOnlyCollection<int> teamIds)
        {
            if (teamIds.Count == 0) return Array.Empty<MemberRow>();
            return db.Fetch<MemberRow>("SELECT TeamId, MemberId, IsSpare, SortOrder FROM dbo.NationalTeamMember WHERE TeamId IN (@teamIds) ORDER BY TeamId, SortOrder, Id", new { teamIds });
        }

        /// <summary>
        /// Skapar föreningens lag i lagtävlingen. Svarar lagets id, eller 0 när föreningen redan har ett lag i den lagtävlingen (unik nyckel, prövad under lås).
        /// Skyttarna läggs in i ordning: ordinarie först, reserverna sist i anmäld ordning.
        /// </summary>
        public static int Create(IDatabase db, int nationalId, int clubId, string kindKey, IReadOnlyList<int> orderedMemberIds, IReadOnlyCollection<int> spareIds, string? teamName = null)
        {
            var exists = db.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM dbo.NationalTeam WITH (UPDLOCK, HOLDLOCK) WHERE NationalId = @0 AND ClubId = @1 AND TeamKind = @2", nationalId, clubId, kindKey);
            if (exists > 0) return 0;
            int id;
            try
            {
                id = db.ExecuteScalar<int>(@"
INSERT INTO dbo.NationalTeam (NationalId, ClubId, TeamKind, TeamName) VALUES (@0, @1, @2, @3);
SELECT CAST(SCOPE_IDENTITY() AS int);", nationalId, clubId, kindKey, teamName);
            }
            catch (Exception ex) when (ex.Message.Contains("UX_NationalTeam_Club_Name", StringComparison.Ordinal)) { return -1; }
            WriteMembers(db, id, orderedMemberIds, spareIds);
            return id;
        }

        /// <summary>Ersätter lagets skyttar (ordinarie först, reserverna i anmäld ordning). Lagets egen rad rörs inte.</summary>
        public static void ReplaceMembers(IDatabase db, int teamId, IReadOnlyList<int> orderedMemberIds, IReadOnlyCollection<int> spareIds)
        {
            db.Execute("SELECT 1 FROM dbo.NationalTeam WITH (UPDLOCK, HOLDLOCK) WHERE Id = @0", teamId);
            db.Execute("DELETE FROM dbo.NationalTeamMember WHERE TeamId = @0", teamId);
            WriteMembers(db, teamId, orderedMemberIds, spareIds);
        }

        private static void WriteMembers(IDatabase db, int teamId, IReadOnlyList<int> orderedMemberIds, IReadOnlyCollection<int> spareIds)
        {
            var ordered = orderedMemberIds.Where(m => !spareIds.Contains(m)).Concat(orderedMemberIds.Where(spareIds.Contains)).ToList();
            for (var i = 0; i < ordered.Count; i++)
                db.Execute("INSERT INTO dbo.NationalTeamMember (TeamId, MemberId, IsSpare, SortOrder) VALUES (@0, @1, @2, @3)",
                    teamId, ordered[i], spareIds.Contains(ordered[i]) ? 1 : 0, i);
        }

        public static void Delete(IDatabase db, int teamId) =>
            db.Execute("DELETE FROM dbo.NationalTeam WHERE Id = @0", teamId);   // NationalTeamMember följer med (ON DELETE CASCADE)

        /// <summary>Föreningens skyttar i rikstävlingen med alla sina starter (en rad per skytt och vapengrupp): anmälda för föreningen via <c>NationalEntry.RepresentedClubId</c>.</summary>
        public static IReadOnlyList<ShooterStart> ClubShooters(IDatabase db, int nationalId, int clubId) => db.Fetch<ShooterStart>(@"
SELECT s.MemberId, s.WeaponGroup, COALESCE(NULLIF(s.StartSlot, ''), s.WeaponGroup) AS StartSlot, s.ClassKey, s.HostCompetitionId, ISNULL(c.Name, N'') AS HostName, ISNULL(c.ClubId, 0) AS HostClubId
FROM dbo.NationalEntry e
JOIN dbo.NationalStart s ON s.NationalId = e.NationalId AND s.MemberId = e.MemberId
LEFT JOIN dbo.Competition c ON c.Id = s.HostCompetitionId   -- competition-sql-ok: värdtävlingar är aldrig utkast
WHERE e.NationalId = @0 AND e.RepresentedClubId = @1
ORDER BY s.MemberId, s.StartSlot", nationalId, clubId);

        /// <summary>Lagen (ordinarie och reserver) som skyttarna redan ingår i: (skytt, lag, lagtävling).</summary>
        public static IReadOnlyList<(int MemberId, int TeamId, string TeamKind)> MemberTeams(IDatabase db, int nationalId, IReadOnlyCollection<int> memberIds)
        {
            if (memberIds.Count == 0) return Array.Empty<(int, int, string)>();
            return db.Fetch<MemberTeamRow>(@"
SELECT m.MemberId, m.TeamId, t.TeamKind FROM dbo.NationalTeamMember m
JOIN dbo.NationalTeam t ON t.Id = m.TeamId
WHERE t.NationalId = @0 AND m.MemberId IN (@memberIds)", nationalId, new { memberIds }).Select(r => (r.MemberId, r.TeamId, r.TeamKind)).ToList();
        }

        private sealed class MemberTeamRow { public int MemberId { get; set; } public int TeamId { get; set; } public string TeamKind { get; set; } = ""; }

        /// <summary>
        /// Skjutkortets läge i en start: <c>approved</c> (godkänt och oförändrat), <c>pending</c> (inmatat men väntar på kontroll, eller avvisat och ska rättas)
        /// eller <c>none</c> (inga serier inmatade än). Samma regler som den nationella listan: ett ändrat kort är "väntar" igen.
        /// </summary>
        public static IReadOnlyDictionary<(int MemberId, string ClassKey), string> CardStates(IDatabase db, int hostCompetitionId)
        {
            var map = new Dictionary<(int, string), string>();
            foreach (var c in NationalCardRows.Cards(db, hostCompetitionId))
                map[(c.MemberId, NationalCardRows.Norm(c.CardClass))] = c.State == NationalCardState.Approved ? "approved" : "pending";
            return map;
        }
    }
}
