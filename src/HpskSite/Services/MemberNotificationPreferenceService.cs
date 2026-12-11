using NPoco;
using Umbraco.Cms.Infrastructure.Persistence;

namespace HpskSite.Services
{
    /// <summary>Ämnen för push. Lagrade strängar byts aldrig. Nytt ämne = en konstant här + ett förval i <see cref="NotificationTopics.DefaultEnabled"/>.</summary>
    public static class NotificationTopics
    {
        public const string ClubChat = "ClubChat";
        /// <summary>Visa avsändarens namn i chattnotisen (Stefan 2026-12-11: namn men aldrig meddelandetext). Medlemmen kan välja bort namnet.</summary>
        public const string ClubChatSender = "ClubChatSender";

        public static readonly IReadOnlyList<string> All = new[] { ClubChat, ClubChatSender };

        /// <summary>Förvalet när medlemmen inte ändrat något (Stefan 2026-12-02: klubbchattens push är PÅ som förval).</summary>
        public static bool DefaultEnabled(string topic) => topic switch
        {
            ClubChat => true,
            ClubChatSender => true,
            _ => false,
        };

        public static bool IsKnown(string topic) => All.Contains(topic);
    }

    [TableName("MemberNotificationPreference")]
    [PrimaryKey("Id", AutoIncrement = true)]
    public class MemberNotificationPreferenceRow
    {
        public int Id { get; set; }
        public int MemberId { get; set; }
        public string Topic { get; set; } = "";
        public bool Enabled { get; set; }
        public DateTime UpdatedDate { get; set; }
    }

    /// <summary>
    /// Medlemmens ämnesinställningar för push (klubbchatten steg 0). Bara avvikelser från förvalet lagras: sätts ett ämne
    /// tillbaka till förvalet tas raden bort. Okända ämnen vägras (ingen tyst tabell över påhittade nycklar).
    /// Själva utskicket (<c>WebPushService</c>) frågar <see cref="IsEnabled"/>/<see cref="EnabledFor"/> — filtret kopplas in
    /// när första ämnet (klubbchatten) skickar.
    /// </summary>
    public class MemberNotificationPreferenceService
    {
        private readonly IUmbracoDatabaseFactory _databaseFactory;

        public MemberNotificationPreferenceService(IUmbracoDatabaseFactory databaseFactory) => _databaseFactory = databaseFactory;

        /// <summary>Alla ämnen med medlemmens värde (förval där inget lagrats).</summary>
        public Dictionary<string, bool> GetAll(int memberId)
        {
            using var db = _databaseFactory.CreateDatabase();
            var stored = db.Fetch<MemberNotificationPreferenceRow>(
                "SELECT Id, MemberId, Topic, Enabled, UpdatedDate FROM MemberNotificationPreference WHERE MemberId = @0", memberId);
            return Resolve(stored);
        }

        public bool IsEnabled(int memberId, string topic)
        {
            if (!NotificationTopics.IsKnown(topic)) return false;
            using var db = _databaseFactory.CreateDatabase();
            var v = db.FirstOrDefault<bool?>("SELECT Enabled FROM MemberNotificationPreference WHERE MemberId = @0 AND Topic = @1", memberId, topic);
            return v ?? NotificationTopics.DefaultEnabled(topic);
        }

        /// <summary>De av <paramref name="memberIds"/> som vill ha ämnet. EN fråga (avvikelserna), bitar om 1 000.</summary>
        public HashSet<int> EnabledFor(IReadOnlyCollection<int> memberIds, string topic)
        {
            var result = new HashSet<int>();
            if (!NotificationTopics.IsKnown(topic) || memberIds.Count == 0) return result;
            var overrides = new Dictionary<int, bool>();
            using var db = _databaseFactory.CreateDatabase();
            foreach (var chunk in memberIds.Chunk(1000))
                foreach (var r in db.Fetch<MemberNotificationPreferenceRow>(
                    "SELECT Id, MemberId, Topic, Enabled, UpdatedDate FROM MemberNotificationPreference WHERE Topic = @0 AND MemberId IN (@1)", topic, chunk))
                    overrides[r.MemberId] = r.Enabled;
            var def = NotificationTopics.DefaultEnabled(topic);
            foreach (var id in memberIds)
                if (overrides.TryGetValue(id, out var v) ? v : def) result.Add(id);
            return result;
        }

        /// <summary>Sätter ämnet. Returnerar false för ett okänt ämne. Värdet lika med förvalet tar bort raden.</summary>
        public bool Set(int memberId, string topic, bool enabled)
        {
            if (!NotificationTopics.IsKnown(topic)) return false;
            using var db = _databaseFactory.CreateDatabase();
            if (enabled == NotificationTopics.DefaultEnabled(topic))
            {
                db.Execute("DELETE FROM MemberNotificationPreference WHERE MemberId = @0 AND Topic = @1", memberId, topic);
                return true;
            }
            // ⚠️ Inget @@ROWCOUNT: NPoco läser det som en parameter. IF EXISTS med låset i stället.
            db.Execute(@"
SET XACT_ABORT ON; BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM MemberNotificationPreference WITH (UPDLOCK, HOLDLOCK) WHERE MemberId = @0 AND Topic = @1)
    UPDATE MemberNotificationPreference SET Enabled = @2, UpdatedDate = SYSDATETIME() WHERE MemberId = @0 AND Topic = @1;
ELSE
    INSERT INTO MemberNotificationPreference (MemberId, Topic, Enabled) VALUES (@0, @1, @2);
COMMIT TRANSACTION;", memberId, topic, enabled);
            return true;
        }

        /// <summary>Ren sammanvägning av lagrade avvikelser mot förvalen (testbar utan databas).</summary>
        public static Dictionary<string, bool> Resolve(IEnumerable<MemberNotificationPreferenceRow> stored)
        {
            var map = NotificationTopics.All.ToDictionary(t => t, NotificationTopics.DefaultEnabled);
            foreach (var r in stored)
                if (map.ContainsKey(r.Topic)) map[r.Topic] = r.Enabled;
            return map;
        }
    }
}
