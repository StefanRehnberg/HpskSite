using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-2: gallringen mot den riktiga databasen (HPSK_TEST_SQL), med de riktiga <see cref="ChatStore"/>-metoderna. Gallringen raderar på riktigt och kan inte
    /// ångras, så varje regel bevisas med rader på båda sidor om gränsen. Allt sker i två påhittade klubbar (2147483002 och 2147483003); testet skapar och tar bara
    /// bort sina egna rader. ⚠️ Gallringen är global i koden (alla klubbars kanaler) men dessa test mäter bara sina egna kanaler.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatRetentionSqlTests
    {
        private const int ClubA = 2147483002, ClubB = 2147483003;
        private const int Author = 2147480021, Reporter = 2147480022, Admin = 2147480023;

        private static string Conn => Environment.GetEnvironmentVariable("HPSK_TEST_SQL")!;
        private static SqlConnection Open() { var c = new SqlConnection(Conn); c.Open(); return c; }
        private static ChatStore Store() => new(() => new NPoco.Database(Conn, NPoco.DatabaseType.SqlServer2012, SqlClientFactory.Instance));

        private static void Exec(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        private static T Scalar<T>(SqlConnection c, string sql, params (string, object?)[] p)
        {
            using var cmd = new SqlCommand(sql, c);
            foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            var o = cmd.ExecuteScalar();
            return o == null || o is DBNull ? default! : (T)Convert.ChangeType(o, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
        }

        private static void Cleanup(SqlConnection c)
        {
            Exec(c, @"DELETE FROM ClubChatReport WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId IN (@a, @b));
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId IN (@a, @b));
DELETE FROM ClubChannelResponsibility WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId IN (@a, @b));
DELETE FROM ClubChannelMember WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId IN (@a, @b));
DELETE FROM ClubChannel WHERE OwnerId IN (@a, @b);
DELETE FROM ClubChatSetting WHERE ClubId IN (@a, @b);", ("@a", ClubA), ("@b", ClubB));
        }

        private static int Channel(SqlConnection c, int club, string name, bool closed = false)
        {
            using var cmd = new SqlCommand("INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name, ClosedDate) VALUES (N'Club', @c, N'Custom', @n, CASE WHEN @x = 1 THEN SYSDATETIME() END); SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
            cmd.Parameters.AddWithValue("@c", club); cmd.Parameters.AddWithValue("@n", name); cmd.Parameters.AddWithValue("@x", closed ? 1 : 0);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        /// <summary>Ett meddelande med ett påhittat skapandedatum (dagar sedan) och valfritt mjukraderingsdatum (dagar sedan).</summary>
        private static int Msg(SqlConnection c, int channel, int daysOld, string body = "Text", int? deletedDaysAgo = null)
        {
            using var cmd = new SqlCommand(@"INSERT INTO ClubChatMessage (ChannelId, AuthorMemberId, AuthorName, Body, CreatedDate, DeletedDate, DeletedReason)
VALUES (@ch, @a, N'Anna', @b, DATEADD(DAY, -@d, SYSDATETIME()), CASE WHEN @del IS NULL THEN NULL ELSE DATEADD(DAY, -@del, SYSDATETIME()) END, CASE WHEN @del IS NULL THEN NULL ELSE N'Author' END);
SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
            cmd.Parameters.AddWithValue("@ch", channel); cmd.Parameters.AddWithValue("@a", Author); cmd.Parameters.AddWithValue("@b", body); cmd.Parameters.AddWithValue("@d", daysOld);
            cmd.Parameters.Add("@del", System.Data.SqlDbType.Int).Value = (object?)deletedDaysAgo ?? DBNull.Value;   // typad: en NULL utan typ blir nvarchar och går inte att minusa
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static int Report(SqlConnection c, int channel, int message, string state, int? handledDaysAgo, string body = "Anmäld text")
        {
            using var cmd = new SqlCommand(@"INSERT INTO ClubChatReport (ChannelId, MessageId, ReporterMemberId, Category, Comment, BodySnapshot, AuthorMemberId, AuthorName, MessageCreatedDate, DueDate, State, Outcome, HandledByMemberId, HandledDate)
VALUES (@ch, @m, @r, N'Spam', N'En kommentar', @b, @a, N'Anna', SYSDATETIME(), DATEADD(DAY, 7, SYSDATETIME()), @s, CASE WHEN @s = N'Handled' THEN N'Kept' END, CASE WHEN @s = N'Handled' THEN @adm END,
        CASE WHEN @h IS NULL THEN NULL ELSE DATEADD(DAY, -@h, SYSDATETIME()) END);
SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
            cmd.Parameters.AddWithValue("@ch", channel); cmd.Parameters.AddWithValue("@m", message); cmd.Parameters.AddWithValue("@r", Reporter); cmd.Parameters.AddWithValue("@b", body);
            cmd.Parameters.AddWithValue("@a", Author); cmd.Parameters.AddWithValue("@s", state); cmd.Parameters.AddWithValue("@adm", Admin);
            cmd.Parameters.Add("@h", System.Data.SqlDbType.Int).Value = (object?)handledDaysAgo ?? DBNull.Value;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static bool Exists(SqlConnection c, int id) => Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @i", ("@i", id)) == 1;
        private static bool Retired(SqlConnection c, int id) => Scalar<string>(c, "SELECT ISNULL(DeletedReason, N'') FROM ClubChatMessage WHERE Id = @i", ("@i", id)) == "Retention";
        private static string Body(SqlConnection c, int id) => Scalar<string>(c, "SELECT Body FROM ClubChatMessage WHERE Id = @i", ("@i", id));
        private static void SetRetention(SqlConnection c, int club, int months) => Exec(c, "INSERT INTO ClubChatSetting (ClubId, RetentionMonths) VALUES (@c, @m)", ("@c", club), ("@m", months));

        [SqlFact]
        public void Utan_inställning_galler_forvalet_12_manader_och_bara_det_som_ar_aldre_gallras()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Kanal");
                var old = Msg(c, ch, 400);      // > 12 månader
                var recent = Msg(c, ch, 300);   // < 12 månader (≈ 9,8)
                var s = Store();
                var run = s.RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, old));
                Assert.Equal("", Body(c, old));
                Assert.NotNull(Scalar<DateTime?>(c, "SELECT DeletedDate FROM ClubChatMessage WHERE Id = @i", ("@i", old)));
                Assert.False(Retired(c, recent));
                Assert.Equal("Text", Body(c, recent));
                Assert.Equal("Done", run.StoppedBy);
                Assert.True(run.MessagesRetired >= 1);
                var again = s.RunRetention(TimeSpan.FromMinutes(5));
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE ChannelId = @c AND DeletedReason = N'Retention' AND Id <> @o", ("@c", ch), ("@o", old)));
                Assert.True(Retired(c, old), "en andra körning ändrar inte det som redan är gallrat");
            }
            finally { Cleanup(c); }
        }

        /// <summary>
        /// Kretsens kanaler gallras efter kretsens EGEN inställning (ClubChatOwnerSetting), aldrig efter klubbens (rollback-fällan K10: kretsens id är inte ett klubbid).
        /// Klubb A har 3 månader; en kretskanal med samma id som klubb A ska ändå följa kretsens rad (6 månader), och utan rad förvalet 12.
        /// </summary>
        [SqlFact]
        public void En_kretskanal_gallras_efter_kretsens_egen_installning_inte_klubbens()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                SetRetention(c, ClubA, 3);
                var club = Channel(c, ClubA, "Klubbkanal");
                var region = Convert.ToInt32(new SqlCommand("INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Region', " + ClubA + ", N'Custom', N'Kretskanal'); SELECT CAST(SCOPE_IDENTITY() AS INT);", c).ExecuteScalar());
                var oldClub = Msg(c, club, 200);       // äldre än klubbens 3 månader
                var mid = Msg(c, region, 200);         // ~6,5 månader: utanför kretsens 6, men klubbens 3 hade tagit den lika
                var young = Msg(c, region, 100);       // ~3,3 månader: klubbens 3 hade gallrat den, kretsens 6 gör det inte
                var ancient = Msg(c, region, 400);     // äldre än förvalet 12
                new SqlCommand("INSERT INTO ClubChatOwnerSetting (OwnerType, OwnerId, RetentionMonths) VALUES (N'Region', " + ClubA + ", 6)", c).ExecuteNonQuery();
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, oldClub), "klubbkanalen gallras efter klubbens 3 månader");
                Assert.False(Retired(c, young), "kretskanalen följer kretsens 6 månader, inte klubbens 3");
                Assert.True(Retired(c, mid), "och gallras efter 6 månader");
                Assert.True(Retired(c, ancient));
                // Utan rad: förvalet 12 månader.
                new SqlCommand("DELETE FROM ClubChatOwnerSetting WHERE OwnerType = N'Region' AND OwnerId = " + ClubA, c).ExecuteNonQuery();
                var d200 = Msg(c, region, 200);
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.False(Retired(c, d200), "utan rad gäller förvalet 12 månader");
            }
            finally
            {
                new SqlCommand("DELETE FROM ClubChatOwnerSetting WHERE OwnerType = N'Region' AND OwnerId = " + ClubA, c).ExecuteNonQuery();
                Cleanup(c);
            }
        }

        [SqlFact]
        public void Klubbens_val_galler_alla_dess_kanaler_och_inte_andra_klubbar()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                SetRetention(c, ClubA, 3);
                var a1 = Channel(c, ClubA, "A1"); var a2 = Channel(c, ClubA, "A2");
                var b1 = Channel(c, ClubB, "B1");                  // klubb B har inget val: 12 månader
                var a1old = Msg(c, a1, 100); var a1new = Msg(c, a1, 60);
                var a2old = Msg(c, a2, 100);
                var b1mid = Msg(c, b1, 100);                       // 100 dagar: gallras hos A (3 mån) men inte hos B (12 mån)
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, a1old)); Assert.True(Retired(c, a2old));
                Assert.False(Retired(c, a1new));
                Assert.False(Retired(c, b1mid));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Stangda_kanaler_gallras_som_vanligt()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Stängd", closed: true);
                var old = Msg(c, ch, 500); var recent = Msg(c, ch, 10);
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, old)); Assert.False(Retired(c, recent));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Skalet_hardraderas_forst_efter_30_dagar_och_aldrig_nar_en_rapport_pekar_pa_det()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Skal");
                var fresh = Msg(c, ch, 5, "", deletedDaysAgo: 10);          // 10 dagar sedan: stannar
                var stale = Msg(c, ch, 100, "", deletedDaysAgo: 31);        // 31 dagar sedan: raderas
                var reported = Msg(c, ch, 100, "", deletedDaysAgo: 100);    // 100 dagar sedan, men en rapport pekar på det: stannar
                Report(c, ch, reported, "Handled", handledDaysAgo: 5);
                var run = Store().RunRetention(TimeSpan.FromMinutes(5));    // får INTE kasta fel 547 på det rapporterade skalet
                Assert.True(Exists(c, fresh));
                Assert.False(Exists(c, stale));
                Assert.True(Exists(c, reported), "FK_ClubChatReport_Message är NO ACTION: skalet får inte raderas medan en rapport pekar på det");
                Assert.Equal("Done", run.StoppedBy);
                Assert.True(run.MessagesPurged >= 1);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Rapportens_innehall_slapps_90_dagar_efter_hanterad_och_raden_efter_12_manader()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Rapporter");
                var m1 = Msg(c, ch, 100, "", deletedDaysAgo: 100); var m2 = Msg(c, ch, 100, "", deletedDaysAgo: 100);
                var m3 = Msg(c, ch, 100, "", deletedDaysAgo: 100); var m4 = Msg(c, ch, 100, "", deletedDaysAgo: 100);
                var young = Report(c, ch, m1, "Handled", handledDaysAgo: 89);       // innehållet kvar
                var due = Report(c, ch, m2, "Handled", handledDaysAgo: 91);         // innehållet släpps
                var ancient = Report(c, ch, m3, "Handled", handledDaysAgo: 400);    // raden tas bort
                var open = Report(c, ch, m4, "Open", handledDaysAgo: null);         // aldrig
                var run = Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.Equal("Anmäld text", Scalar<string>(c, "SELECT BodySnapshot FROM ClubChatReport WHERE Id = @i", ("@i", young)));
                Assert.Equal("", Scalar<string>(c, "SELECT BodySnapshot FROM ClubChatReport WHERE Id = @i", ("@i", due)));
                Assert.Null(Scalar<string?>(c, "SELECT Comment FROM ClubChatReport WHERE Id = @i", ("@i", due)));
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatReport WHERE Id = @i", ("@i", ancient)));
                Assert.Equal("Anmäld text", Scalar<string>(c, "SELECT BodySnapshot FROM ClubChatReport WHERE Id = @i", ("@i", open)));
                Assert.Equal("Open", Scalar<string>(c, "SELECT State FROM ClubChatReport WHERE Id = @i", ("@i", open)));
                Assert.False(Exists(c, m3), "när raden är borta släpps skalet i samma körning");
                Assert.True(Exists(c, m1) && Exists(c, m2) && Exists(c, m4), "så länge en rapportrad finns stannar skalet");
                Assert.True(run.ReportsCleared >= 2);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Ett_anmaldt_meddelande_gallras_i_texten_men_beviset_ligger_kvar_i_rapporten()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Bevis");
                var m = Msg(c, ch, 500, "Det som anmäldes");
                var r = Report(c, ch, m, "Open", handledDaysAgo: null, body: "Det som anmäldes");
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, m));
                Assert.Equal("", Body(c, m));
                Assert.Equal("Det som anmäldes", Scalar<string>(c, "SELECT BodySnapshot FROM ClubChatReport WHERE Id = @i", ("@i", r)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Vantande_forkortning_slar_igenom_forst_nar_karensen_gatt_ut()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                SetRetention(c, ClubA, 12);
                var s = Store();
                Assert.True(s.SchedulePendingRetention(ClubA, 3, DateTime.Now.AddDays(3)));
                var p = s.GetPending(ClubA)!;
                Assert.Equal(3, p.Months);
                Assert.Equal(12, s.GetClubSettings(ClubA).RetentionMonths);
                Assert.Equal(0, s.ApplyDueRetentionChanges());
                Assert.Equal(12, s.GetClubSettings(ClubA).RetentionMonths);

                Exec(c, "UPDATE ClubChatSetting SET PendingFromDate = DATEADD(MINUTE, -1, SYSDATETIME()) WHERE ClubId = @c", ("@c", ClubA));
                Assert.Equal(1, s.ApplyDueRetentionChanges());
                Assert.Equal(3, s.GetClubSettings(ClubA).RetentionMonths);
                Assert.Null(s.GetPending(ClubA));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Gallringen_tillampar_en_forfallen_andring_innan_den_gallrar()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                SetRetention(c, ClubA, 12);
                Exec(c, "UPDATE ClubChatSetting SET PendingRetentionMonths = 3, PendingFromDate = DATEADD(MINUTE, -1, SYSDATETIME()) WHERE ClubId = @c", ("@c", ClubA));
                var ch = Channel(c, ClubA, "Kanal");
                var m = Msg(c, ch, 100);    // 100 dagar: äldre än 3 månader, yngre än 12
                Store().RunRetention(TimeSpan.FromMinutes(5));
                Assert.True(Retired(c, m), "den förfallna förkortningen gäller redan i samma körning");
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_angrad_forkortning_gallrar_ingenting_och_en_forlangning_galler_direkt()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                SetRetention(c, ClubA, 12);
                var s = Store();
                Assert.True(s.SchedulePendingRetention(ClubA, 3, DateTime.Now.AddDays(3)));
                Assert.True(s.CancelPendingRetention(ClubA));
                Assert.False(s.CancelPendingRetention(ClubA), "ingenting att ångra");
                Assert.Null(s.GetPending(ClubA));
                Exec(c, "UPDATE ClubChatSetting SET RetentionMonths = 3 WHERE ClubId = @c", ("@c", ClubA));
                s.SetRetentionNow(ClubA, 12);
                Assert.Equal(12, s.GetClubSettings(ClubA).RetentionMonths);
                s.SetRetentionNow(ClubB, 6);           // en klubb utan rad får en
                Assert.Equal(6, s.GetClubSettings(ClubB).RetentionMonths);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Antalet_som_forsvinner_vid_en_forkortning_raknas_utan_att_nagot_skrivs()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch1 = Channel(c, ClubA, "K1"); var ch2 = Channel(c, ClubA, "K2");
                Msg(c, ch1, 100); Msg(c, ch1, 200); Msg(c, ch2, 130); Msg(c, ch2, 10); Msg(c, ch2, 150, "", deletedDaysAgo: 5);   // sista är redan borttaget
                var s = Store();
                var (messages, images) = s.CountExpired(ClubA, 3);
                Assert.Equal(3, messages);
                Assert.Equal(0, images);
                Assert.Equal(1, s.CountExpired(ClubA, 6).Messages);                  // bara 200 dagar är äldre än 6 månader (≈183)
                Assert.Equal(0, s.CountExpired(ClubA, 12).Messages);
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE DeletedReason = N'Retention' AND ChannelId IN (@a, @b)", ("@a", ch1), ("@b", ch2)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Korningen_loggas_och_en_tom_tidsbudget_stoppar_innan_nagot_raderas()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Kanal");
                var old = Msg(c, ch, 500);
                var s = Store();
                var stopped = s.RunRetention(TimeSpan.Zero);
                Assert.Equal("Budget", stopped.StoppedBy);
                Assert.False(Retired(c, old), "en slut tidsbudget gallrar inget alls");
                var last = s.LastRun()!;
                Assert.Equal("Budget", last.StoppedBy);
                Assert.NotNull(last.FinishedDate);

                var done = s.RunRetention(TimeSpan.FromMinutes(5));
                Assert.Equal("Done", done.StoppedBy);
                var last2 = s.LastRun()!;
                Assert.Equal("Done", last2.StoppedBy);
                Assert.True(last2.Id > last.Id);
                Assert.True(last2.MessagesRetired >= 1 && last2.ChannelsScanned >= 1 && last2.Rounds >= 1);
                Assert.True(Retired(c, old));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Aldsta_obehandlade_rapporten_mats_i_dagar_for_larmet()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var ch = Channel(c, ClubA, "Larm");
                var m = Msg(c, ch, 1);
                var r = Report(c, ch, m, "Open", null);
                Exec(c, "UPDATE ClubChatReport SET CreatedDate = DATEADD(DAY, -95, SYSDATETIME()) WHERE Id = @i", ("@i", r));
                var days = Store().OldestUnhandledReportAgeDays();
                Assert.True(days >= 95, "äldsta obehandlade rapporten: " + days);
                Exec(c, "UPDATE ClubChatReport SET State = N'Handled', Outcome = N'Kept', HandledDate = SYSDATETIME(), HandledByMemberId = @a WHERE Id = @i", ("@i", r), ("@a", Admin));
                Assert.True((Store().OldestUnhandledReportAgeDays() ?? 0) < 95, "en hanterad rapport räknas inte längre");
            }
            finally { Cleanup(c); }
        }
    }
}
