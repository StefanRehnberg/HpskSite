namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Vilken sort ägare en chatt har. Lagrade strängar (<c>ClubChannel.OwnerType</c>) byts aldrig.
    /// <c>Unknown</c> = en sort koden inte känner: faller STÄNGT (som <see cref="ChatChannelKind.Unknown"/>).
    /// </summary>
    public enum ChatOwnerType { Club, Region, Unknown }

    /// <summary>
    /// Ägaren av en chatt: sort OCH id tillsammans (id-lagen). Klubbens och kretsens nod-id kommer ur samma Umbraco-räknare,
    /// så ett id utan sort får aldrig bäras runt. Ingen kod ska ta en <c>int clubId</c> och låta den betyda en krets.
    /// </summary>
    public readonly record struct ChatOwner(ChatOwnerType Type, int Id)
    {
        public static ChatOwner Club(int clubId) => new(ChatOwnerType.Club, clubId);
        public static ChatOwner Region(int regionNodeId) => new(ChatOwnerType.Region, regionNodeId);

        /// <summary>Läser den lagrade strängen. Okänd sträng eller id ≤ 0 ger <c>Unknown</c> (fail closed).</summary>
        public static ChatOwner Parse(string? ownerType, int ownerId)
        {
            if (ownerId <= 0) return new(ChatOwnerType.Unknown, ownerId);
            return ownerType switch
            {
                "Club" => new(ChatOwnerType.Club, ownerId),
                "Region" => new(ChatOwnerType.Region, ownerId),
                _ => new(ChatOwnerType.Unknown, ownerId),
            };
        }

        public bool IsKnown => Type != ChatOwnerType.Unknown && Id > 0;

        /// <summary>Strängen som lagras i databasen. <c>Unknown</c> kan aldrig skrivas.</summary>
        public string DbType => Type switch
        {
            ChatOwnerType.Club => "Club",
            ChatOwnerType.Region => "Region",
            _ => throw new InvalidOperationException("En okänd ägarsort kan inte lagras."),
        };
    }
}
