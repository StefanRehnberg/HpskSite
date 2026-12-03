namespace HpskSite.Services.Chat
{
    public enum ChatDelegationState { Unknown, Pending, Accepted, Declined, Cancelled, Expired }

    public enum ChatDelegationTarget { Ok, NotActiveMember, CannotUseChat, Self, AlreadyResponsible }

    public enum ChatDelegationAccept { Ok, SenderNoLongerResponsible, RecipientNotMember, RecipientCannotUseChat, ChannelClosed, Expired, Conflict }

    /// <summary>
    /// Överlämning av ansvar (klubbchatten 1b-4) som rena funktioner. Den som är ansvarig föreslår en annan aktiv medlem; <b>ansvaret ligger kvar hos hen tills mottagaren själv
    /// godkänt</b>, så en kanal blir aldrig skrivskyddad av en obesvarad överlämning. En obesvarad överlämning förfaller efter 14 dagar, och den som lämnade över får veta.
    /// Godkännandet är en transaktion som prövar allt på nytt (<see cref="CheckAccept"/> plus villkoren i själva SQL-satsen).
    /// </summary>
    public static class ChatDelegationRules
    {
        public const int ExpiryDays = 14;
        public const string SystemKey = "delegated";

        public static DateTime ExpiresAt(DateTime proposed) => proposed.AddDays(ExpiryDays);

        /// <summary>Bara kanalens ansvariga medlem (inte styrelsen, som tar över i stället) lämnar över, och bara i en öppen egen kanal.</summary>
        public static bool CanPropose(ChatChannelFacts c, ChatViewerFacts v)
            => c.Kind == ChatChannelKind.Custom && !c.IsClosed && ChatChannelRules.IsModerator(c, v);

        public static ChatDelegationTarget CheckTarget(bool isActiveChannelMember, bool hasChatAccess, bool isSelf, bool isAlreadyResponsible)
        {
            if (isSelf) return ChatDelegationTarget.Self;
            if (isAlreadyResponsible) return ChatDelegationTarget.AlreadyResponsible;
            if (!isActiveChannelMember) return ChatDelegationTarget.NotActiveMember;
            if (!hasChatAccess) return ChatDelegationTarget.CannotUseChat;
            return ChatDelegationTarget.Ok;
        }

        public static ChatDelegationState Parse(string? stored) => stored switch
        {
            "Pending" => ChatDelegationState.Pending,
            "Accepted" => ChatDelegationState.Accepted,
            "Declined" => ChatDelegationState.Declined,
            "Cancelled" => ChatDelegationState.Cancelled,
            "Expired" => ChatDelegationState.Expired,
            _ => ChatDelegationState.Unknown,
        };

        /// <summary>Det lagrade tillståndet, men en obesvarad överlämning vars frist gått ut är Expired även innan nattens städning hunnit markera den.</summary>
        public static ChatDelegationState EffectiveState(string? stored, bool pastExpiry)
        {
            var s = Parse(stored);
            return s == ChatDelegationState.Pending && pastExpiry ? ChatDelegationState.Expired : s;
        }

        public static bool CanRespond(ChatDelegationState state, bool viewerIsRecipient, ChatViewerFacts v)
            => state == ChatDelegationState.Pending && viewerIsRecipient && v.Access == ChatAccessDecision.Allowed && v.IsActiveChannelMember;

        public static bool CanCancel(ChatDelegationState state, bool viewerIsProposer) => state == ChatDelegationState.Pending && viewerIsProposer;

        /// <summary>Allt som måste gälla i godkännandets ögonblick (i den ordningen svaret ska förklaras).</summary>
        public static ChatDelegationAccept CheckAccept(bool senderStillResponsible, bool recipientIsActiveMember, bool recipientCanUseChat, bool channelOpen, bool notExpired)
        {
            if (!channelOpen) return ChatDelegationAccept.ChannelClosed;
            if (!notExpired) return ChatDelegationAccept.Expired;
            if (!senderStillResponsible) return ChatDelegationAccept.SenderNoLongerResponsible;
            if (!recipientIsActiveMember) return ChatDelegationAccept.RecipientNotMember;
            if (!recipientCanUseChat) return ChatDelegationAccept.RecipientCannotUseChat;
            return ChatDelegationAccept.Ok;
        }
    }
}
