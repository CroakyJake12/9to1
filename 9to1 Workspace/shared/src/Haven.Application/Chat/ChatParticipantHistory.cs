using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Index the admitted branch once, before choosing a window or
/// preparing a compaction. An instance can read its own outputs and the
/// inputs actually delivered to that ID. Names, provider and model are
/// deliberately never used to reconstruct recipients.</summary>
internal sealed class ChatParticipantHistory
{
    private readonly Dictionary<string, List<ChatMessage>> _individual = new(StringComparer.Ordinal);
    private readonly List<ChatMessage> _shared = [];

    internal ChatParticipantHistory(AssistantTeam roster, IEnumerable<ChatMessage> prior)
    {
        foreach (var instance in roster.ModelInstances)
            _individual.Add(instance.ParticipantId, []);
        foreach (var row in prior)
        {
            if (row.IsCompacted || row.ConversationId != roster.ConversationId) continue;
            if (string.IsNullOrEmpty(row.MetadataJson))
            {
                AddShared(row);
                continue;
            }
            try
            {
                using var metadata = JsonDocument.Parse(row.MetadataJson);
                var root = metadata.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("teamId", out var team))
                {
                    AddShared(row);
                    continue;
                }
                if (!team.TryGetGuid(out var id) || id != roster.TeamId) continue;
                var author = String(root, "authorParticipantId");
                if (row.Role == MessageRole.User && root.TryGetProperty("chatRecipients", out var delivered))
                {
                    var ids = Ids(delivered);
                    foreach (var target in ids)
                        if (_individual.TryGetValue(target, out var lane)) lane.Add(row);
                    if (ids.Any(target => !ChatModelInstance.IsInstance(target))) _shared.Add(row);
                }
                else if (row.Role == MessageRole.Tool && String(root, "kind") == nameof(CollaborativeMessageKind.Assignment) &&
                    root.TryGetProperty("directedParticipantIds", out var workers))
                {
                    foreach (var worker in Ids(workers))
                        if (_individual.TryGetValue(worker, out var lane))
                            lane.Add(row with { Role = MessageRole.Assistant, Content = "Earlier assignment received: " + row.Content });
                }
                else if (author is not null && ChatModelInstance.IsInstance(author))
                {
                    if (_individual.TryGetValue(author, out var lane) &&
                        (row.Role == MessageRole.Assistant || row.Role == MessageRole.Tool &&
                         String(root, "kind") == nameof(CollaborativeMessageKind.TaskResult)))
                        lane.Add(row with { Role = MessageRole.Assistant });
                }
                else AddShared(row);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // An unverified audience cannot grant access to any participant.
            }
        }
    }

    private static string? String(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<string> Ids(JsonElement data) => data.ValueKind != JsonValueKind.Array ? [] :
        data.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)
            .Distinct(StringComparer.Ordinal);

    private void AddShared(ChatMessage row)
    {
        if (row.Role is MessageRole.User or MessageRole.Assistant) _shared.Add(row);
    }

    internal sealed record Window(IReadOnlyList<ChatMessage> Included, IReadOnlyList<ChatMessage> Omitted);

    internal Window For(ChatParticipantProfile participant, int tokens)
    {
        var source = participant.Instance is null ? _shared : _individual[participant.ParticipantId];
        var included = ChatContextWindow.Build(source, (int)Math.Clamp(4L * tokens, 1L, 4_194_304L));
        var retained = included.Select(item => item.Id).ToHashSet();
        return new(included, source.Where(item => !retained.Contains(item.Id)).ToArray());
    }

    internal static bool DeliveredTo(CollaborativeMessage message, ChatParticipantProfile? participant) =>
        participant?.Instance is null || message.AuthorParticipantId == participant.ParticipantId ||
        message.DirectedToAllAgents || message.DirectedParticipantIds.Contains(participant.ParticipantId, StringComparer.Ordinal);
}
