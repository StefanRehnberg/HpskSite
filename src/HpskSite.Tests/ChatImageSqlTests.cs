using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchatten 1b-3: bilderna i databasen (HPSK_TEST_SQL), med de riktiga <see cref="ChatStore"/>-metoderna och en falsk filradering. Fejkklubb 2147483004, fejkmedlemmar.
    /// Kvoten prövas under lås (30 samtidiga uppladdningar ryms bara så många som kvoten räcker till), bilden kopplas till högst ett meddelande, och gallringen tar filen
    /// FÖRE raden men aldrig en bild en rapport pekar på.
    /// </summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatImageSqlTests
    {
        private const int Club = 2147483004;
        private const int Anna = 2147480031, Bo = 2147480032, Reporter = 2147480033;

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
            Exec(c, @"DELETE FROM ClubChatReport WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatImage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChatMessage WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelResponsibility WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannelMember WHERE ChannelId IN (SELECT Id FROM ClubChannel WHERE OwnerId = @c);
DELETE FROM ClubChannel WHERE OwnerId = @c;
DELETE FROM ClubChatSetting WHERE ClubId = @c;", ("@c", Club));
        }

        private static int Channel(SqlConnection c, string name)
        {
            using var cmd = new SqlCommand("INSERT INTO ClubChannel (OwnerType, OwnerId, Kind, Name) VALUES (N'Club', @c, N'Custom', @n); SELECT CAST(SCOPE_IDENTITY() AS INT);", c);
            cmd.Parameters.AddWithValue("@c", Club); cmd.Parameters.AddWithValue("@n", name);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private static int Img(ChatStore s, int channel, int uploader, long size = 100, long quota = long.MaxValue / 4)
            => s.InsertImage(Club, channel, uploader, quota, ChatImageRules.NewStoredName(), "image/jpeg", size, 800, 600, new byte[32]);

        [SqlFact]
        public void Kvoten_prövas_i_satsen_och_en_for_stor_bild_far_ingen_rad()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Kvot");
                Assert.True(Img(s, ch, Anna, 600, 1000) > 0);
                Assert.Equal(-1, Img(s, ch, Anna, 600, 1000));
                Assert.True(Img(s, ch, Bo, 400, 1000) > 0, "precis upp till gränsen ryms");
                Assert.Equal(-1, Img(s, ch, Bo, 1, 1000));
                Assert.Equal(1000, s.ImageUsageBytes(Club));
                Assert.Equal(2, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE ChannelId = @c", ("@c", ch)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Trettio_samtidiga_uppladdningar_ryms_bara_sa_manga_som_kvoten_racker_till()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Race");
                var results = Enumerable.Range(0, 30).Select(i => Task.Run(() => Img(s, ch, Anna, 100, 1000))).ToArray();
                Task.WaitAll(results);
                Assert.Equal(10, results.Count(r => r.Result > 0));
                Assert.Equal(20, results.Count(r => r.Result == -1));
                Assert.Equal(1000, s.ImageUsageBytes(Club));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Kvoten_bortser_fran_bilder_vars_fil_ar_borta()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Borta");
                var id = Img(s, ch, Anna, 800, 1000);
                Assert.Equal(-1, Img(s, ch, Anna, 800, 1000));
                Exec(c, "UPDATE ClubChatImage SET DeletedDate = SYSDATETIME() WHERE Id = @i", ("@i", id));
                Assert.Equal(0, s.ImageUsageBytes(Club));
                Assert.True(Img(s, ch, Anna, 800, 1000) > 0);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_bild_kopplas_till_hogst_ett_meddelande_och_bara_av_uppladdaren_i_samma_kanal()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Koppla"); var other = Channel(c, "Annan");
                var img = Img(s, ch, Anna);

                Assert.False(s.PostWithImage(ch, Bo, "Bo", "", "n1", img).Linked, "en annans bild kan inte skickas");
                Assert.False(s.PostWithImage(other, Anna, "Anna", "", "n2", img).Linked, "bilden hör till en annan kanal");
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE ChannelId IN (@a, @b)", ("@a", ch), ("@b", other)));

                var first = s.PostWithImage(ch, Anna, "Anna", "Titta", "n3", img);
                Assert.True(first.Linked && !first.Duplicate && first.MessageId > 0);
                Assert.Equal(first.MessageId, Scalar<int>(c, "SELECT MessageId FROM ClubChatImage WHERE Id = @i", ("@i", img)));
                Assert.True(s.GetChannel(ch)!.LastMessageId >= first.MessageId);

                var second = s.PostWithImage(ch, Anna, "Anna", "Igen", "n4", img);
                Assert.False(second.Linked, "samma bild kan inte skickas två gånger");
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE ChannelId = @c", ("@c", ch)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Tva_samtidiga_skick_av_samma_bild_ger_exakt_ett_meddelande()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Dubbel");
                for (int round = 0; round < 15; round++)
                {
                    var img = Img(s, ch, Anna);
                    var a = Task.Run(() => s.PostWithImage(ch, Anna, "Anna", "A", "ra" + round, img));
                    var b = Task.Run(() => s.PostWithImage(ch, Anna, "Anna", "B", "rb" + round, img));
                    Task.WaitAll(a, b);
                    Assert.Equal(1, new[] { a.Result.Linked, b.Result.Linked }.Count(x => x));
                    Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i AND MessageId IS NOT NULL", ("@i", img)));
                }
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Samma_nonce_igen_ger_forsta_meddelandet_och_en_borttagen_bild_kan_inte_skickas()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Nonce");
                var img1 = Img(s, ch, Anna); var img2 = Img(s, ch, Anna);
                var first = s.PostWithImage(ch, Anna, "Anna", "Hej", "samma", img1);
                var dup = s.PostWithImage(ch, Anna, "Anna", "Hej", "samma", img2);
                Assert.True(dup.Duplicate);
                Assert.Equal(first.MessageId, dup.MessageId);
                Assert.Null(Scalar<int?>(c, "SELECT MessageId FROM ClubChatImage WHERE Id = @i", ("@i", img2)));   // den andra bilden är kvar okopplad: anroparen städar den

                var dead = Img(s, ch, Anna);
                Exec(c, "UPDATE ClubChatImage SET DeletedDate = SYSDATETIME() WHERE Id = @i", ("@i", dead));
                Assert.False(s.PostWithImage(ch, Anna, "Anna", "", "ny", dead).Linked);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Serveringsraden_bar_skickat_gallrat_och_dolt()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Vy");
                var unsent = Img(s, ch, Anna);
                var v0 = s.ImageView(unsent)!;
                Assert.Null(v0.MessageId); Assert.Equal(Anna, v0.UploadedByMemberId); Assert.Equal(0, v0.MessageGone);

                var img = Img(s, ch, Anna);
                var post = s.PostWithImage(ch, Anna, "Anna", "", null, img);
                var v1 = s.ImageView(img)!;
                Assert.Equal(post.MessageId, v1.MessageId); Assert.NotNull(v1.MessageCreated); Assert.Equal(0, v1.MessageGone);
                Exec(c, "UPDATE ClubChatMessage SET HiddenDate = SYSDATETIME() WHERE Id = @m", ("@m", post.MessageId));
                Assert.Equal(1, s.ImageView(img)!.MessageGone);
                Exec(c, "UPDATE ClubChatMessage SET HiddenDate = NULL, DeletedDate = SYSDATETIME() WHERE Id = @m", ("@m", post.MessageId));
                Assert.Equal(1, s.ImageView(img)!.MessageGone);
                Exec(c, "UPDATE ClubChatImage SET DeletedDate = SYSDATETIME() WHERE Id = @i", ("@i", img));
                Assert.Null(s.ImageView(img));
                Assert.Null(s.ImageView(int.MaxValue));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Bilder_for_en_sida_meddelanden_hamtas_med_matt_men_utan_filnamn()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Sida");
                var img = Img(s, ch, Anna);
                var withImg = s.PostWithImage(ch, Anna, "Anna", "", null, img).MessageId;
                var plain = s.Post(ch, Anna, "Anna", "Bara text", null).MessageId;
                var map = s.ImagesFor(ch, new[] { withImg, plain });
                Assert.Single(map);
                Assert.Equal(img, map[withImg].ImageId);
                Assert.Equal((800, 600), (map[withImg].Width, map[withImg].Height));
                Assert.Empty(s.ImagesFor(ch, Array.Empty<int>()));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_rapport_far_bilden_som_bevis()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Rapport");
                var img = Img(s, ch, Anna);
                var msg = s.PostWithImage(ch, Anna, "Anna", "Anstotligt", null, img).MessageId;
                Assert.Equal(ChatStore.ReportOutcome.Created, s.Report(ch, msg, Reporter, "Inappropriate", null, DateTime.Now));
                Assert.Equal(img, Scalar<int?>(c, "SELECT ImageId FROM ClubChatReport WHERE MessageId = @m", ("@m", msg)));
            }
            finally { Cleanup(c); }
        }

        // ── Gallringen och bilderna ──

        private sealed class FakeFiles
        {
            public List<string> Deleted { get; } = new();
            public bool Fail { get; set; }
            public ChatImageFileDeleter Deleter => (name, type) => { if (Fail) return Task.FromResult(false); Deleted.Add(name); return Task.FromResult(true); };
        }

        private static int MsgWithImage(SqlConnection c, ChatStore s, int ch, int ageDays, out int imageId)
        {
            imageId = Img(s, ch, Anna);
            var m = s.PostWithImage(ch, Anna, "Anna", "", null, imageId).MessageId;
            Exec(c, "UPDATE ClubChatMessage SET CreatedDate = DATEADD(DAY, -@d, SYSDATETIME()) WHERE Id = @m", ("@d", ageDays), ("@m", m));
            return m;
        }

        [SqlFact]
        public void Gallrad_bild_dor_med_sitt_meddelande_filen_forst_sedan_raden_och_skalet_efter_30_dagar()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Dod");
                var old = MsgWithImage(c, s, ch, 500, out var oldImg);
                var fresh = MsgWithImage(c, s, ch, 5, out var freshImg);
                var oldName = Scalar<string>(c, "SELECT StoredName FROM ClubChatImage WHERE Id = @i", ("@i", oldImg));
                var files = new FakeFiles();
                var run = s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal("Done", run.StoppedBy);
                Assert.Contains(oldName.Trim(), files.Deleted);
                Assert.Equal(1, run.ImagesDeleted);
                Assert.True(run.BytesFreed >= 100);
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", oldImg)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i AND DeletedDate IS NULL", ("@i", freshImg)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @m", ("@m", old)));   // skalet stannar i 30 dagar

                Exec(c, "UPDATE ClubChatMessage SET DeletedDate = DATEADD(DAY, -31, SYSDATETIME()) WHERE Id = @m", ("@m", old));
                s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @m", ("@m", old)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @m", ("@m", fresh)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Ett_borttaget_meddelandes_bild_dor_vid_nasta_korning()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Borttaget");
                var m = MsgWithImage(c, s, ch, 1, out var img);
                Assert.True(s.SoftDelete(ch, m, Anna, "Author"));
                var files = new FakeFiles();
                var run = s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal(1, run.ImagesDeleted);
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", img)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_bild_en_rapport_pekar_pa_gallras_inte_forrän_rapportens_innehall_slappts()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Bevis");
                var m = MsgWithImage(c, s, ch, 500, out var img);
                Assert.Equal(ChatStore.ReportOutcome.Created, s.Report(ch, m, Reporter, "Inappropriate", null, DateTime.Now));
                var files = new FakeFiles();
                var run = s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal("Done", run.StoppedBy);
                Assert.Equal(0, run.ImagesDeleted);
                Assert.Empty(files.Deleted);
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i AND DeletedDate IS NULL", ("@i", img)));

                // Rapporten hanteras och dess innehåll släpps efter 90 dagar: då får bilden dö.
                Exec(c, "UPDATE ClubChatReport SET State = N'Handled', Outcome = N'Removed', HandledByMemberId = @a, HandledDate = DATEADD(DAY, -91, SYSDATETIME()) WHERE MessageId = @m", ("@a", Anna), ("@m", m));
                var run2 = s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal(1, run2.ImagesDeleted);
                Assert.Null(Scalar<int?>(c, "SELECT ImageId FROM ClubChatReport WHERE MessageId = @m", ("@m", m)));
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", img)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void En_bild_som_aldrig_skickades_stadas_efter_en_timme_men_inte_dessforinnan()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Osand");
                var fresh = Img(s, ch, Anna); var stale = Img(s, ch, Anna);
                Exec(c, "UPDATE ClubChatImage SET UploadedDate = DATEADD(MINUTE, -90, SYSDATETIME()) WHERE Id = @i", ("@i", stale));
                var files = new FakeFiles();
                s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal(0, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", stale)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", fresh)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Om_filen_inte_gar_att_radera_star_raden_kvar_och_korningen_snurrar_inte()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Misslyckas");
                var m = MsgWithImage(c, s, ch, 500, out var img);
                var files = new FakeFiles { Fail = true };
                var run = s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter);
                Assert.Equal("Done", run.StoppedBy);
                Assert.Equal(0, run.ImagesDeleted);
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i AND DeletedDate IS NULL", ("@i", img)));
                files.Fail = false;
                Assert.Equal(1, s.RunRetention(TimeSpan.FromMinutes(5), files.Deleter).ImagesDeleted);
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Utan_filradering_rors_inga_bilder()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                var ch = Channel(c, "Utan");
                var m = MsgWithImage(c, s, ch, 500, out var img);
                var run = s.RunRetention(TimeSpan.FromMinutes(5));
                Assert.Equal(0, run.ImagesDeleted);
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatImage WHERE Id = @i", ("@i", img)));
                Assert.Equal(1, Scalar<int>(c, "SELECT COUNT(*) FROM ClubChatMessage WHERE Id = @m", ("@m", m)));
            }
            finally { Cleanup(c); }
        }

        [SqlFact]
        public void Klubbens_bildkvot_har_forval_och_kan_sattas_och_nollas()
        {
            using var c = Open();
            Cleanup(c);
            try
            {
                var s = Store();
                Assert.Null(s.GetImageQuotaOverrideMb(Club));
                s.SetImageQuota(Club, 300);
                Assert.Equal(300, s.GetImageQuotaOverrideMb(Club));
                s.SetImageQuota(Club, 0);
                Assert.Equal(0, s.GetImageQuotaOverrideMb(Club));
                s.SetImageQuota(Club, null);
                Assert.Null(s.GetImageQuotaOverrideMb(Club));
            }
            finally { Cleanup(c); }
        }
    }
}
