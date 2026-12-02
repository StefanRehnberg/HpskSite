namespace HpskSite.Services.Chat
{
    /// <summary>Var en aktiv medlem hamnar i räckviddskortet (klubbadmins/styrelsens vy). Ordningen i <see cref="ChatReachRules.Classify"/> är avsiktlig.</summary>
    public enum ChatReachBucket
    {
        /// <summary>Vuxen, ämnet på och en push-prenumeration: får notis.</summary>
        Reachable,
        /// <summary>Kan använda chatten men har ingen push-prenumeration (iPhone utan hemskärm räknas hit; servern kan inte skilja dem åt).</summary>
        NoSubscription,
        /// <summary>Kan använda chatten men har stängt av klubbchattsnotiser.</summary>
        TopicOff,
        /// <summary>Personnummer saknas — kommer inte in förrän det lagts in.</summary>
        MissingPersonNumber,
        /// <summary>Personnumret är inte giltigt — kommer inte in.</summary>
        InvalidPersonNumber,
        /// <summary>Under 18 — kommer inte in i 1a.</summary>
        Minor,
        /// <summary>Kontot är inte godkänt eller är låst — räknas inte som en medlem som kan nås.</summary>
        NoAccount,
    }

    public readonly record struct ChatReachSummary(int Total, int Reachable, int NoSubscription, int TopicOff,
        int MissingPersonNumber, int InvalidPersonNumber, int Minor, int NoAccount)
    {
        /// <summary>Medlemmar som kan använda chatten alls (vuxna, godkända, ej låsta).</summary>
        public int CanUse => Reachable + NoSubscription + TopicOff;
    }

    /// <summary>Ren funktion: ur fakta om varje aktiv medlem till räckviddskortets siffror. Inga namn, bara antal.</summary>
    public static class ChatReachRules
    {
        public static ChatReachBucket Classify(bool approved, bool locked, ChatAgeStatus age, bool topicOn, bool hasSubscription)
        {
            if (!approved || locked) return ChatReachBucket.NoAccount;
            switch (age)
            {
                case ChatAgeStatus.Adult: break;
                case ChatAgeStatus.Minor: return ChatReachBucket.Minor;
                case ChatAgeStatus.Missing: return ChatReachBucket.MissingPersonNumber;
                default: return ChatReachBucket.InvalidPersonNumber; // okänt framtida värde faller stängt
            }
            if (!topicOn) return ChatReachBucket.TopicOff;
            return hasSubscription ? ChatReachBucket.Reachable : ChatReachBucket.NoSubscription;
        }

        public static ChatReachSummary Summarize(IEnumerable<ChatReachBucket> buckets)
        {
            int[] n = new int[Enum.GetValues<ChatReachBucket>().Length];
            int total = 0;
            foreach (var b in buckets) { n[(int)b]++; total++; }
            return new ChatReachSummary(total, n[(int)ChatReachBucket.Reachable], n[(int)ChatReachBucket.NoSubscription], n[(int)ChatReachBucket.TopicOff],
                n[(int)ChatReachBucket.MissingPersonNumber], n[(int)ChatReachBucket.InvalidPersonNumber], n[(int)ChatReachBucket.Minor], n[(int)ChatReachBucket.NoAccount]);
        }
    }
}
