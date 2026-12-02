namespace HpskSite.Services.Chat
{
    public enum ChatAccessDecision
    {
        Allowed,
        /// <summary>Kontot är inte godkänt.</summary>
        NotApproved,
        /// <summary>Kontot är låst.</summary>
        Locked,
        /// <summary>Ingen aktiv klubbmedlemskap (<c>ClubMembership</c> annat än Utträdd/Avliden) i klubben.</summary>
        NotMember,
        /// <summary>Personnummer saknas — sidan visar ett meddelande med länk till profilen.</summary>
        AgeUnknown,
        /// <summary>Personnumret är inte giltigt — samma meddelande, "kontrollera personnumret".</summary>
        AgeInvalid,
        /// <summary>Under 18 (juniorspåret är en senare etapp, 1c).</summary>
        Minor
    }

    /// <summary>Det åtkomstregeln behöver veta om en medlem. Bärs av anroparen (en färsk läsning per anrop).</summary>
    public readonly record struct ChatMemberFacts(bool IsApproved, bool IsLockedOut, bool HasActiveMembershipInClub, ChatAgeResult Age);

    /// <summary>
    /// EN åtkomstregel för klubbchatten (steg 0). Ren funktion, prövas PER ANROP (aldrig cachad i en hubbgrupp eller en
    /// sessionsflagga): <c>IsApproved</c>, ej låst, aktivt <c>ClubMembership</c> i klubben, vuxen enligt <see cref="ChatAge"/>.
    /// Ordningen är medveten: det som inte är åldern prövas först, så att en utträdd medlem aldrig får veta något om sin ålder.
    /// Alla klubbens kanaler och alla vägar (poll, hubb, bild, push) går genom den här.
    /// </summary>
    public static class ChatAccess
    {
        public static ChatAccessDecision Decide(ChatMemberFacts m)
        {
            if (!m.IsApproved) return ChatAccessDecision.NotApproved;
            if (m.IsLockedOut) return ChatAccessDecision.Locked;
            if (!m.HasActiveMembershipInClub) return ChatAccessDecision.NotMember;
            return m.Age.Status switch
            {
                ChatAgeStatus.Adult => ChatAccessDecision.Allowed,
                ChatAgeStatus.Minor => ChatAccessDecision.Minor,
                ChatAgeStatus.Missing => ChatAccessDecision.AgeUnknown,
                _ => ChatAccessDecision.AgeInvalid, // även ett okänt framtida värde faller stängt
            };
        }

        public static bool CanAccess(ChatMemberFacts m) => Decide(m) == ChatAccessDecision.Allowed;
    }
}
