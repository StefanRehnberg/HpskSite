using System.Diagnostics;
using NPoco;

namespace HpskSite.Services.Chat
{
    [TableName("ClubChatRetentionRun")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class ChatRetentionRunRow
    {
        public int Id { get; set; }
        public DateTime StartedDate { get; set; }
        public DateTime? FinishedDate { get; set; }
        public int ChannelsScanned { get; set; }
        public int MessagesRetired { get; set; }
        public int MessagesPurged { get; set; }
        public int ImagesDeleted { get; set; }
        public long BytesFreed { get; set; }
        public int ReportsCleared { get; set; }
        public int Rounds { get; set; }
        public string StoppedBy { get; set; } = "Running";
        public string? Error { get; set; }
    }

    public sealed record ChatRetentionRunResult(int ChannelsScanned, int MessagesRetired, int MessagesPurged, int ImagesDeleted, long BytesFreed, int ReportsCleared,
        int Rounds, string StoppedBy, string? Error);

    public sealed record ChatRetentionPending(int Months, DateTime FromDate);

    /// <summary>
    /// Gallringen (klubbens chatt 1b-2). Raderar på riktigt och kan inte ångras. Reglerna ligger i <see cref="ChatRetentionRules"/> och går in som parametrar, så
    /// siffrorna står på ETT ställe. Körordning: väntande ändringar → rapporter (innehållet släpps, gamla rader tas bort) → per kanal: mjukradera det som passerat
    /// fönstret (en UPDATE, så FK:erna spelar ingen roll) → hårdradera skalen 30 dagar senare, men bara när ingen rapport eller bild pekar på dem.
    /// Ingen lång transaktion: varje sats är ett eget anrop (autocommit) på högst 500 rader med <c>SET LOCK_TIMEOUT 5000; SET DEADLOCK_PRIORITY LOW</c> och
    /// en paus mellan fulla omgångar, och en tidsbudget i stället för ett varvtak. Ett fel avbryter körningen och loggas; det kastas aldrig vidare.
    /// </summary>
    public partial class ChatStore
    {
        private const int RetentionBatch = 500;
        private const string RetentionSession = "SET LOCK_TIMEOUT 5000; SET DEADLOCK_PRIORITY LOW; ";

        private static int Ex(NPoco.IDatabase db, string sql, params object[] args) => db.Execute(RetentionSession + sql, args);

        // ── Klubbens val med karens ──

        public ChatRetentionPending? GetPending(int clubId)
        {
            using var db = _open();
            var r = db.FirstOrDefault<PendingRow>("SELECT PendingRetentionMonths AS Months, PendingFromDate AS FromDate FROM ClubChatSetting WHERE ClubId = @0 AND PendingRetentionMonths IS NOT NULL", clubId);
            return r == null ? null : new ChatRetentionPending(r.Months, r.FromDate);
        }

        private sealed class PendingRow { public int Months { get; set; } public DateTime FromDate { get; set; } }

        /// <summary>Lägger en väntande ändring (ersätter en tidigare). Klubben har inte alltid en inställningsrad än: då skapas den med förvalen.</summary>
        public bool SchedulePendingRetention(int clubId, int months, DateTime fromDate)
        {
            if (!ChatRetentionRules.IsValidMonths(months)) return false;
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatSetting WITH (UPDLOCK, HOLDLOCK) WHERE ClubId = @0)
    UPDATE ClubChatSetting SET PendingRetentionMonths = @1, PendingFromDate = @2, UpdatedDate = SYSDATETIME() WHERE ClubId = @0;
ELSE
    INSERT INTO ClubChatSetting (ClubId, PendingRetentionMonths, PendingFromDate) VALUES (@0, @1, @2);
COMMIT TRANSACTION;", clubId, months, fromDate);
            return true;
        }

        /// <summary>Klubben ångrar en väntande förkortning. False när det inte fanns någon.</summary>
        public bool CancelPendingRetention(int clubId)
        {
            using var db = _open();
            return db.Execute("UPDATE ClubChatSetting SET PendingRetentionMonths = NULL, PendingFromDate = NULL, UpdatedDate = SYSDATETIME() WHERE ClubId = @0 AND PendingRetentionMonths IS NOT NULL", clubId) > 0;
        }

        /// <summary>Sätter värdet direkt (en förlängning, där inget försvinner) och rensar en eventuell väntande förkortning.</summary>
        public void SetRetentionNow(int clubId, int months)
        {
            if (!ChatRetentionRules.IsValidMonths(months)) return;
            using var db = _open();
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM ClubChatSetting WITH (UPDLOCK, HOLDLOCK) WHERE ClubId = @0)
    UPDATE ClubChatSetting SET RetentionMonths = @1, PendingRetentionMonths = NULL, PendingFromDate = NULL, UpdatedDate = SYSDATETIME() WHERE ClubId = @0;
ELSE
    INSERT INTO ClubChatSetting (ClubId, RetentionMonths) VALUES (@0, @1);
COMMIT TRANSACTION;", clubId, months);
        }

        /// <summary>Tillämpar de förkortningar vars karens gått ut. Returnerar antal klubbar.</summary>
        public int ApplyDueRetentionChanges()
        {
            using var db = _open();
            return Ex(db, @"UPDATE ClubChatSetting SET RetentionMonths = PendingRetentionMonths, PendingRetentionMonths = NULL, PendingFromDate = NULL, UpdatedDate = SYSDATETIME()
 WHERE PendingRetentionMonths IS NOT NULL AND PendingFromDate <= SYSDATETIME()");
        }

        /// <summary>Hur mycket som försvinner om klubben går över till <paramref name="months"/>: meddelanden som ännu inte är borttagna och äldre än så, och deras bilder. Skriver inget.</summary>
        public (int Messages, int Images) CountExpired(int clubId, int months)
        {
            using var db = _open();
            var messages = db.ExecuteScalar<int>(@"
SELECT COUNT(*) FROM ClubChatMessage m JOIN ClubChannel c ON c.Id = m.ChannelId
 WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND m.DeletedDate IS NULL AND m.CreatedDate < DATEADD(MONTH, -@1, SYSDATETIME())", clubId, months);
            var images = db.ExecuteScalar<int>(@"
SELECT COUNT(*) FROM ClubChatImage i JOIN ClubChatMessage m ON m.ChannelId = i.ChannelId AND m.Id = i.MessageId JOIN ClubChannel c ON c.Id = m.ChannelId
 WHERE c.OwnerType = N'Club' AND c.OwnerId = @0 AND i.DeletedDate IS NULL AND m.DeletedDate IS NULL AND m.CreatedDate < DATEADD(MONTH, -@1, SYSDATETIME())", clubId, months);
            return (messages, images);
        }

        // ── Körningen ──

        private sealed class ChannelMonths { public int Id { get; set; } public int Months { get; set; } }

        /// <param name="budget">Tidsbudget: en körning som inte hinner klart avbryts rent (<c>Budget</c>) och fortsätter nästa gång.</param>
        /// <param name="deleteImageFiles">Raderar en bilds filer ur lagringen. Utan den hoppas bildstädningen över (och bildraderna står kvar, vilket håller skalen kvar).</param>
        public ChatRetentionRunResult RunRetention(TimeSpan budget, ChatImageFileDeleter? deleteImageFiles = null)
        {
            using var db = _open();
            var runId = db.ExecuteScalar<int>("INSERT INTO ClubChatRetentionRun (StoppedBy) VALUES (N'Running'); SELECT CAST(SCOPE_IDENTITY() AS INT);");
            var clock = Stopwatch.StartNew();
            int channels = 0, retired = 0, purged = 0, reports = 0, rounds = 0, imagesDeleted = 0;
            long bytesFreed = 0;
            string stopped = "Done"; string? error = null;
            bool Over() => clock.Elapsed >= budget;

            // Kör en sats i omgångar om högst 500 rader tills inget återstår eller tiden är slut. Returnerar antal rader.
            int Loop(string sql, params object[] args)
            {
                int total = 0;
                while (true)
                {
                    if (Over()) { stopped = "Budget"; return total; }
                    var n = Ex(db, sql, args);
                    rounds++;
                    total += n;
                    if (n < RetentionBatch) return total;
                    Thread.Sleep(50);
                }
            }

            try
            {
                if (Over()) stopped = "Budget";
                else
                {
                    ApplyDueRetentionChanges();

                    // Rapporterna först: det är raderna som annars håller skalen kvar.
                    reports += Loop($@"UPDATE TOP ({RetentionBatch}) ClubChatReport SET BodySnapshot = N'', Comment = NULL, ImageId = NULL
 WHERE State = N'Handled' AND HandledDate < DATEADD(DAY, -@0, SYSDATETIME()) AND (BodySnapshot <> N'' OR Comment IS NOT NULL OR ImageId IS NOT NULL)", ChatRetentionRules.ReportContentDays);
                    if (stopped == "Done")
                        reports += Loop($"DELETE TOP ({RetentionBatch}) FROM ClubChatReport WHERE State = N'Handled' AND HandledDate < DATEADD(MONTH, -@0, SYSDATETIME())", ChatRetentionRules.ReportRowMonths);
                    // Avgjorda överlämningar (godkända, avböjda, indragna, förfallna) sparas i 12 månader som historik, sedan tas raden bort. En väntande rörs aldrig.
                    if (stopped == "Done")
                        Loop($"DELETE TOP ({RetentionBatch}) FROM ClubChannelDelegation WHERE State <> N'Pending' AND DecidedDate < DATEADD(MONTH, -@0, SYSDATETIME())", ChatRetentionRules.ReportRowMonths);

                    if (stopped == "Done")
                    {
                        // Klubbens val gäller ALLA dess kanaler (även stängda); en klubb utan rad får förvalet.
                        // ⚠️ Två skilda inställningstabeller, aldrig en join på OwnerId ensam (ett kretsid är aldrig ett klubbid, rollback-fällan K10): klubbens kanaler läser
                        // ClubChatSetting, kretsens läser kretsens egen rad i ClubChatOwnerSetting. Utan rad gäller förvalet för båda.
                        var list = db.Fetch<ChannelMonths>(@"SELECT c.Id, COALESCE(s.RetentionMonths, @0) AS Months FROM ClubChannel c
 LEFT JOIN ClubChatSetting s ON s.ClubId = c.OwnerId WHERE c.OwnerType = N'Club'
UNION ALL
SELECT c.Id, COALESCE(o.RetentionMonths, @0) FROM ClubChannel c
 LEFT JOIN ClubChatOwnerSetting o ON o.OwnerType = N'Region' AND o.OwnerId = c.OwnerId WHERE c.OwnerType = N'Region'
ORDER BY Id", ChatRetentionRules.DefaultMonths);
                        // 1. Mjukradera allt som passerat fönstret (en UPDATE: FK:erna spelar ingen roll).
                        foreach (var ch in list)
                        {
                            if (stopped != "Done") break;
                            channels++;
                            retired += Loop($@"UPDATE TOP ({RetentionBatch}) ClubChatMessage SET DeletedDate = SYSDATETIME(), DeletedReason = N'Retention', Body = N''
 WHERE ChannelId = @0 AND DeletedDate IS NULL AND CreatedDate < DATEADD(MONTH, -@1, SYSDATETIME())", ch.Id, ch.Months);
                        }

                        // 2. Döda bilder: filen FÖRST (DeleteAsync), sedan markeringen, sedan raden. En bild en rapport pekar på rörs inte (beviset).
                        //    Först nu, när meddelandena är mjukraderade, så att deras bilder kommer med i samma körning.
                        if (stopped == "Done" && deleteImageFiles != null)
                        {
                            while (stopped == "Done")
                            {
                                if (Over()) { stopped = "Budget"; break; }
                                var dead = DeadImages(db, 200);
                                if (dead.Count == 0) break;
                                int progressed = 0;
                                foreach (var img in dead)
                                {
                                    if (Over()) { stopped = "Budget"; break; }
                                    bool gone;
                                    try { gone = deleteImageFiles(img.StoredName, img.ContentType).GetAwaiter().GetResult(); }
                                    catch { gone = false; }
                                    if (!gone) continue;     // filen gick inte att radera: raden står kvar och försöks igen nästa körning
                                    if (Ex(db, "UPDATE ClubChatImage SET DeletedDate = SYSDATETIME() WHERE Id = @0 AND DeletedDate IS NULL", img.Id) > 0)
                                    {
                                        imagesDeleted++; bytesFreed += img.Size; progressed++;
                                    }
                                }
                                rounds++;
                                if (progressed == 0) break;  // inget gick att radera: undvik att snurra på samma rader
                                Thread.Sleep(50);
                            }
                            if (stopped == "Done")
                                Loop($@"DELETE TOP ({RetentionBatch}) FROM ClubChatImage WHERE DeletedDate IS NOT NULL AND NOT EXISTS (SELECT 1 FROM ClubChatReport r WHERE r.ImageId = ClubChatImage.Id)");
                        }

                        // 3. Hårdradera skalen 30 dagar senare, men bara när ingen rapport och ingen bildrad pekar på dem.
                        foreach (var ch in list)
                        {
                            if (stopped != "Done") break;
                            // Reaktionerna på de skal som snart hårdraderas går först (FK mot meddelandet); samma villkor som skalets, så en reaktion på ett rapporterat meddelande står kvar.
                            Loop($@"DELETE TOP ({RetentionBatch}) x FROM ClubChatReaction x JOIN ClubChatMessage m ON m.ChannelId = x.ChannelId AND m.Id = x.MessageId
 WHERE m.ChannelId = @0 AND m.DeletedDate IS NOT NULL AND m.DeletedDate < DATEADD(DAY, -@1, SYSDATETIME())
   AND NOT EXISTS (SELECT 1 FROM ClubChatReport r WHERE r.MessageId = m.Id)
   AND NOT EXISTS (SELECT 1 FROM ClubChatImage i WHERE i.ChannelId = m.ChannelId AND i.MessageId = m.Id)", ch.Id, ChatRetentionRules.ShellDays);
                            purged += Loop($@"DELETE TOP ({RetentionBatch}) m FROM ClubChatMessage m
 WHERE m.ChannelId = @0 AND m.DeletedDate IS NOT NULL AND m.DeletedDate < DATEADD(DAY, -@1, SYSDATETIME())
   AND NOT EXISTS (SELECT 1 FROM ClubChatReport r WHERE r.MessageId = m.Id)
   AND NOT EXISTS (SELECT 1 FROM ClubChatReaction x WHERE x.ChannelId = m.ChannelId AND x.MessageId = m.Id)
   AND NOT EXISTS (SELECT 1 FROM ClubChatImage i WHERE i.ChannelId = m.ChannelId AND i.MessageId = m.Id)", ch.Id, ChatRetentionRules.ShellDays);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                stopped = "Error";
                error = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            }

            var result = new ChatRetentionRunResult(channels, retired, purged, imagesDeleted, bytesFreed, reports, rounds, stopped, error);
            try
            {
                db.Execute(@"UPDATE ClubChatRetentionRun SET FinishedDate = SYSDATETIME(), ChannelsScanned = @1, MessagesRetired = @2, MessagesPurged = @3, ReportsCleared = @4,
 Rounds = @5, StoppedBy = @6, Error = @7, ImagesDeleted = @8, BytesFreed = @9 WHERE Id = @0", runId, channels, retired, purged, reports, rounds, stopped, error, imagesDeleted, bytesFreed);
            }
            catch { /* loggen får aldrig fälla körningen; raden står kvar som Running och hälsokontrollen larmar */ }
            return result;
        }

        public ChatRetentionRunRow? LastRun()
        {
            using var db = _open();
            return db.FirstOrDefault<ChatRetentionRunRow>("SELECT TOP (1) * FROM ClubChatRetentionRun ORDER BY Id DESC");
        }

        /// <summary>Äldsta rapport som aldrig hanterats, i dagar (null = ingen). Underlag för larmet: en obehandlad rapport får inte hålla ett meddelande för alltid.</summary>
        public int? OldestUnhandledReportAgeDays()
        {
            using var db = _open();
            return db.ExecuteScalar<int?>("SELECT DATEDIFF(DAY, MIN(CreatedDate), SYSDATETIME()) FROM ClubChatReport WHERE State <> N'Handled'");
        }
    }
}
