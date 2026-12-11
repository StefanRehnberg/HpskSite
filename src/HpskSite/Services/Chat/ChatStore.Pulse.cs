namespace HpskSite.Services.Chat
{
    public partial class ChatStore
    {
        /// <summary>
        /// Kanalens löpnummer (<c>ClubChannel.ChangeSeq</c>), som triggrarna på meddelanden, reaktioner och bilder ökar vid varje ändring av det som syns i flödet.
        /// En billig fråga på primärnyckeln. Returnerar <c>-1</c> när kolumnen saknas (migreringen är inte körd): klienten faller då tillbaka på att hämta flödet som förut,
        /// så en deploy före migreringen gör chatten långsammare men aldrig trasig.
        /// </summary>
        public long ChannelSeq(int channelId)
        {
            using var db = _open();
            try
            {
                return db.ExecuteScalar<long?>("SELECT ChangeSeq FROM ClubChannel WHERE Id = @0", channelId) ?? -1;
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207)
            {
                return -1;
            }
        }
    }
}
