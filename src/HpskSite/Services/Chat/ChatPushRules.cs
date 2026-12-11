namespace HpskSite.Services.Chat
{
    public enum ChatPushDecision { Send, NothingNew, Muted, TopicOff, NoSubscription, Throttled, Present }

    /// <summary>
    /// Pushreglerna för klubbchatten (1a), rena funktioner. Notisen är SAMLAD per kanal ("3 nya i Hela klubben", aldrig ett push per meddelande)
    /// och bär aldrig meddelandetexten. Ledande kant: första nya efter en tyst period går direkt. Släpande kant: kom fler inom
    /// <see cref="MinGap"/> väntar de och går som ETT samlat push när spärren släppt (<see cref="ChatPushNudge"/> väcker utskicket igen när spärren gått ut,
    /// så de väntar sekunder, inte till nästa minutvarv). Stefan 2026-12-10: så nära Signal/WhatsApp som möjligt, därför tre sekunder; notisen ersätter den förra (samma tag).
    /// </summary>
    public static class ChatPushRules
    {
        public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(3);
        /// <summary>Högst så många mottagare per varv (alla kanaler). Utskicket går parallellt, så taket är ett skydd mot ett skenande varv, inte en gräns som en stor klubb ska stöta i.</summary>
        public const int MaxPerRound = 1000;

        /// <summary>
        /// Närvarande = medlemmen tittar på kanalen just nu (<see cref="ChatPresence"/>) och ser meddelandet i chatten: ingen notis. Det är inte en spärr: kanalen kan
        /// ändå markeras som avklarad, och meddelandet är kvar som oläst i läsmarkören om hen lämnar innan det hunnit markeras som läst.
        /// </summary>
        public static ChatPushDecision Decide(bool muted, bool topicOn, bool hasSubscription, int newCount, DateTime? lastPushAt, DateTime now, bool present = false)
        {
            if (newCount <= 0) return ChatPushDecision.NothingNew;
            if (present) return ChatPushDecision.Present;
            if (muted) return ChatPushDecision.Muted;
            if (!topicOn) return ChatPushDecision.TopicOff;
            if (!hasSubscription) return ChatPushDecision.NoSubscription;
            if (lastPushAt.HasValue && now - lastPushAt.Value < MinGap) return ChatPushDecision.Throttled;
            return ChatPushDecision.Send;
        }

        /// <summary>
        /// "1 nytt i Hela klubben" / "3 nya i Hela klubben" (99+ över taket). Aldrig meddelandets text. <paramref name="channelName"/> = null för en egen kanal:
        /// då står inget kanalnamn ("Nytt i en av dina kanaler"), eftersom namnet på en privat kanal inte hör hemma på en låsskärm.
        /// </summary>
        public static string Text(string? channelName, int count)
        {
            if (channelName == null)
                return count <= 1 ? "Nytt i en av dina kanaler" : count > ChatMessageRules.UnreadCap ? "99+ nya i dina kanaler" : $"{count} nya i dina kanaler";
            return count <= 1 ? $"1 nytt i {channelName}" : count > ChatMessageRules.UnreadCap ? $"99+ nya i {channelName}" : $"{count} nya i {channelName}";
        }

        /// <summary>
        /// Tystad = tystad tills vidare (<c>Muted</c>) ELLER tystad på tid och tiden inte gått ut (<c>MutedUntil</c>). En enda funktion så att pushen, listan och flödet
        /// aldrig kan vara oense om vad som är tyst.
        /// </summary>
        public static bool IsMuted(bool muted, DateTime? mutedUntil, DateTime now) => muted || (mutedUntil.HasValue && mutedUntil.Value > now);

        /// <summary>Längsta tysta tid på tid, i timmar (en vecka). Längre = tills vidare.</summary>
        public const int MaxMuteHours = 24 * 7;

        /// <summary>
        /// Notistext med avsändare, ingen meddelandetext (Stefans val 2026-12-11; medlemmen kan välja bort namnet): "Per Holm skrev i Hela klubben",
        /// "3 nya från Per Holm i Hela klubben", "3 nya i Hela klubben, senast från Per Holm". <paramref name="sender"/> = senaste avsändaren (null = okänd: då den vanliga
        /// texten utan namn), <paramref name="singleSender"/> = alla nya är från samma person. Egen kanal (<paramref name="channelName"/> null): namnet står, kanalens namn gör det inte.
        /// </summary>
        public static string TextWithSender(string? channelName, int count, string? sender, bool singleSender)
        {
            sender = string.IsNullOrWhiteSpace(sender) ? null : sender.Trim();
            if (sender == null) return Text(channelName, count);
            var where = channelName ?? "en av dina kanaler";
            if (count <= 1) return $"{sender} skrev i {where}";
            var n = count > ChatMessageRules.UnreadCap ? "99+" : count.ToString();
            return singleSender ? $"{n} nya från {sender} i {where}" : $"{n} nya i {where}, senast från {sender}";
        }

        /// <summary>
        /// Avsändaren för det en mottagare ännu inte sett: senaste författaren bland de nya (andras, inte systemrader) och om alla är från samma person.
        /// Samma urval som <see cref="NewFor"/>, men med namn.
        /// </summary>
        public static (string? Sender, bool Single) SenderFor(int memberId, int lastReadId, int lastNotifiedId, IEnumerable<(int Id, int? AuthorMemberId, string? AuthorName)> recent)
        {
            var floor = Math.Max(lastReadId, lastNotifiedId);
            var fresh = recent.Where(m => m.Id > floor && m.AuthorMemberId.HasValue && m.AuthorMemberId != memberId).OrderByDescending(m => m.Id).ToList();
            if (fresh.Count == 0) return (null, false);
            return (fresh[0].AuthorName, fresh.All(m => m.AuthorMemberId == fresh[0].AuthorMemberId));
        }

        /// <summary>Så många försök får ett meddelande till en medlem (ett varv i minuten): ett tillfälligt fel hos pushtjänsten ska inte tysta en notis, och ett bestående ska inte hamra på den.</summary>
        public const int MaxAttempts = 3;

        public enum SendJudgement { Delivered, Retry, GiveUp }

        /// <summary>
        /// Vad ett utskick betyder. Minst en enhet nådd = klart. Ingen nådd och minst ett misslyckat försök kvar att göra = försök igen nästa varv (meddelandet markeras INTE som aviserat).
        /// Annars (alla enheter borttagna, eller försöken slut) ger vi upp och markerar det som aviserat, som förut: annars skulle samma meddelande försökas för evigt.
        /// </summary>
        public static SendJudgement Judge(int delivered, int failed, int attempt)
        {
            if (delivered > 0) return SendJudgement.Delivered;
            return failed > 0 && attempt < MaxAttempts ? SendJudgement.Retry : SendJudgement.GiveUp;
        }

        /// <summary>En notis per kanal: nästa ersätter den förra (sw-push.js: tag + renotify).</summary>
        public static string Tag(int channelId) => $"chat:{channelId}";

        /// <summary>Antal nya för en medlem: meddelanden av andra efter både läsmarkören och senast aviserade.</summary>
        public static int NewFor(int memberId, int lastReadId, int lastNotifiedId, IEnumerable<(int Id, int? AuthorMemberId)> recent)
        {
            var floor = Math.Max(lastReadId, lastNotifiedId);
            return recent.Count(m => m.Id > floor && m.AuthorMemberId != memberId);
        }

        /// <summary>Kanalen kan markeras som helt aviserad först när ingen mottagare väntar på spärren.</summary>
        public static bool CanAdvancePushedUpTo(IEnumerable<ChatPushDecision> decisions) => decisions.All(d => d != ChatPushDecision.Throttled);
    }
}
