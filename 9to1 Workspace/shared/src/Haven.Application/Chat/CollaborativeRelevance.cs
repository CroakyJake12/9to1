namespace Haven.Application;

/// <summary>Deterministic relevance assessment for one participant facing one trigger message:
/// whether the message is classified as relevant enough to dispatch to (or reply from) that
/// participant. Pure and explainable — no model call is spent discovering irrelevance.</summary>
public sealed record CollaborativeRelevanceAssessment(bool Relevant, string Reason, double Score);

/// <summary>Heuristic relevance classifier for collaborative dispatch (decline/relevant gating
/// beyond directed delivery). Ordered rules, strongest signal first:
/// 1. an assignment addressed to the participant (or carrying a task assigned to them);
/// 2. an explicit directed mention of the participant;
/// 3. a textual mention of the participant id or display name;
/// 4. a user broadcast to all agents (the user addressing everyone is always relevant);
/// 5. topical overlap between the trigger content and the participant's role/name/instructions.
/// Anything else is classified irrelevant with a zero score, so agent-to-agent broadcasts
/// only interrupt participants whose domain actually matches the content.</summary>
public static class CollaborativeRelevanceClassifier
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "this", "that", "please", "can", "you", "are", "was", "were",
        "have", "has", "had", "will", "would", "could", "should", "about", "into", "from", "they",
        "them", "then", "than", "what", "when", "where", "which", "who", "how", "all", "any",
        "someone", "anyone", "anybody", "somebody", "hello", "hi", "hey", "just", "like", "get",
        "got", "one", "two", "also", "need", "needs", "want", "wants", "make", "sure",
    };

    public static CollaborativeRelevanceAssessment Classify(
        CollaborativeParticipant participant,
        CollaborativeMessage trigger,
        IReadOnlyList<CollaborativeAssignmentRecord>? assignments = null)
    {
        ArgumentNullException.ThrowIfNull(participant);
        ArgumentNullException.ThrowIfNull(trigger);

        if (trigger.Kind == CollaborativeMessageKind.Assignment &&
            trigger.DirectedParticipantIds.Contains(participant.ParticipantId))
            return new(true, "assignment", 1);
        if (trigger.TaskId is { } taskId && assignments is not null &&
            assignments.Any(record => record.ParticipantId == participant.ParticipantId && record.TaskId == taskId))
            return new(true, "assignment", 1);
        if (trigger.DirectedParticipantIds.Contains(participant.ParticipantId))
            return new(true, "directed", 1);
        if ((participant.DisplayName.Length > 0 &&
                trigger.Content.Contains(participant.DisplayName, StringComparison.OrdinalIgnoreCase)) ||
            trigger.Content.Contains(participant.ParticipantId, StringComparison.OrdinalIgnoreCase))
            return new(true, "mention", 1);
        if (trigger.AuthorParticipantId == CollaborativeConversation.UserAuthorId && trigger.DirectedToAllAgents)
            return new(true, "user-broadcast", 1);

        var triggerTokens = Tokens(trigger.Content);
        if (triggerTokens.Count == 0)
            return new(false, "no-topical-overlap", 0);
        var participantTokens = Tokens(participant.Role);
        participantTokens.UnionWith(Tokens(participant.DisplayName));
        participantTokens.UnionWith(Tokens(participant.Instructions));
        participantTokens.UnionWith(Tokens(participant.Responsibility ?? ""));
        participantTokens.UnionWith(Tokens(participant.ParticipantId));
        var overlap = triggerTokens.Where(participantTokens.Contains).OrderBy(token => token, StringComparer.Ordinal).ToArray();
        return overlap.Length == 0
            ? new(false, "no-topical-overlap", 0)
            : new(true, "topical-overlap:" + string.Join(",", overlap),
                (double)overlap.Length / triggerTokens.Count);
    }

    private static HashSet<string> Tokens(string? text)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return tokens;
        var current = "";
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                current += c;
            }
            else
            {
                if (current.Length >= 3 && !Stopwords.Contains(current)) tokens.Add(current);
                current = "";
            }
        }
        if (current.Length >= 3 && !Stopwords.Contains(current)) tokens.Add(current);
        return tokens;
    }
}
