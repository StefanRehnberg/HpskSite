namespace HpskSite.Services.Chat
{
    public partial class ChatStore
    {
        /// <summary>
        /// De av <paramref name="memberIds"/> som intygat att de är minst 18 (tabellen <c>ClubChatAgeAttestation</c>), på en given anslutning (<see cref="ChatActors"/> har sin egen).
        /// Intyget är ett alternativ till personnumret och gäller bara när personnumret saknas eller inte går att läsa — se <see cref="ChatAge.Evaluate(string?, DateOnly, bool)"/>.
        /// </summary>
        public static HashSet<int> AttestedIn(NPoco.IDatabase db, IReadOnlyCollection<int> memberIds)
        {
            var result = new HashSet<int>();
            foreach (var chunk in memberIds.Chunk(1000))
                foreach (var id in db.Fetch<int>("SELECT MemberId FROM ClubChatAgeAttestation WHERE MemberId IN (@0)", chunk)) result.Add(id);
            return result;
        }

        /// <summary>Registrerar medlemmens intyg (en rad per medlem, idempotent: ett andra intyg ändrar inget).</summary>
        public void Attest(int memberId)
        {
            using var db = _open();
            db.Execute("IF NOT EXISTS (SELECT 1 FROM ClubChatAgeAttestation WITH (UPDLOCK, HOLDLOCK) WHERE MemberId = @0) INSERT INTO ClubChatAgeAttestation (MemberId) VALUES (@0)", memberId);
        }
    }
}
