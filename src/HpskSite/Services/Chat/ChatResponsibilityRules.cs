namespace HpskSite.Services.Chat
{
    /// <summary>
    /// Vad som behövs för att avgöra om en kanal har en GILTIG ansvarig just nu: ansvarsraden finns (<c>ClubChannelResponsibility</c> med <c>EndedDate IS NULL</c>),
    /// och om ansvaret är en enskild person: den personen är fortfarande aktiv medlem i kanalen och passerar <see cref="ChatAccess"/> (godkänd, ej låst, aktivt
    /// klubbmedlemskap, vuxen).
    /// </summary>
    public readonly record struct ChatResponsibilityFacts(bool RowExists, bool IsBoardKind, bool ResponsibleIsActiveChannelMember, bool ResponsibleHasChatAccess);

    /// <summary>
    /// "Ansvarig finns" HÄRLEDS vid läsning, den lagras aldrig. Annars står raden kvar när den ansvarige lämnat klubben, blivit låst eller raderats ur
    /// GDPR-kartan, och kanalen förblir skrivbar utan någon som kan moderera. Styrelsen som roll följer rollerna och är giltig så länge raden finns
    /// (klubbadmin är reserv när ingen styrelse är inlagd, det prövar <see cref="ChatChannelRules"/>).
    /// </summary>
    public static class ChatResponsibilityRules
    {
        public static bool IsValid(ChatResponsibilityFacts f)
            => f.RowExists && (f.IsBoardKind || (f.ResponsibleIsActiveChannelMember && f.ResponsibleHasChatAccess));
    }
}
