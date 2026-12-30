using System.Globalization;
using System.Text.Json;
using Haven.Core;
using Haven.Application;

namespace HavenOS.Apps.Spaces.Chat;

public static class ChatSpaceProjection
{
    public static ChatSpaceConversation Project(ChatSpaceConversationData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var snapshot = data.PresentationSnapshot;
        var sourceAttachments = snapshot?.VisibleAttachments() ?? data.Attachments;
        var attachments = sourceAttachments
            .Where(item => item.MessageId is not null)
            .GroupBy(item => item.MessageId!.Value)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<MessageAttachment>)group.ToArray());

        // The actual persisted branch has an authoritative sequence. Do not undo
        // edited/forked ordering with a timestamp sort. Legacy injected projection
        // data without an exact receipt retains its documented stable chronology.
        var ordered = snapshot is { CanonicalBranchSequence: true }
            ? snapshot.Messages : data.Messages.OrderBy(message => message.CreatedAt).ToArray();
        var messages = ordered
            .Select(message => new ChatSpaceMessage(
                message.Id,
                message.Role,
                message.Content,
                SpeakerFor(message),
                message.CreatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
                message.ModelName,
                attachments.GetValueOrDefault(message.Id, []),
                ReadCitations(message),
                snapshot?.RecoveredTools.For(message) ?? ReadToolActivities(message),
                message.Role == MessageRole.Assistant && !IsTeamReply(message),
                null,
                false,
                ReadResponseProgressLabel(message),
                message.Role == MessageRole.User)
            {
                InlineChips = ChatInlineInput.Read(message),
                Progress = message.Role == MessageRole.Assistant ? ChatResponseProgress.For(message) : default
            }).ToArray();
        var branches = data.Branches
            .OrderBy(item => item.CreatedAt)
            .Select(item => new ChatSpaceBranch(item.Id, item.Name, item.Reason, item.IsCurrent))
            .ToArray();
        return new(
            data.Conversation.Id,
            string.IsNullOrWhiteSpace(data.Conversation.Title) ? "Untitled chat" : data.Conversation.Title,
            messages,
            branches,
            branches.FirstOrDefault(item => item.IsCurrent)?.Id);
    }

    // Compatibility signature; one actual transcript metadata owner is shared with
    // the ordinary native Chat presentation.
    public static IReadOnlyList<ToolActivity> ReadToolActivities(ChatMessage message) =>
        ChatTranscriptMetadata.ReadToolActivities(message);

    private static bool IsTeamReply(ChatMessage message)
    {
        try { return message.Metadata.ContainsKey("teamId"); }
        catch (JsonException) { return true; }
    }

    private static string? ReadResponseProgressLabel(ChatMessage message)
    {
        if (message.Role != MessageRole.Assistant) return null;
        try
        {
            var metadata = message.Metadata;
            if (!metadata.TryGetValue("responseState", out var state) || state.ValueKind != JsonValueKind.String ||
                !metadata.TryGetValue("isPartial", out var partial) || partial.ValueKind != JsonValueKind.True)
                return null;
            return state.GetString() switch
            {
                "Stopped" => "Stopped · partial response",
                "Interrupted" => "Interrupted · partial response",
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<ChatSpaceCitation> ReadCitations(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!ChatTranscriptMetadata.TryReadArray(message, "citations", out var value))
            return [];

        var result = new List<ChatSpaceCitation>();
        var fallbackNumber = 1;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var number = ReadInt(item, "number") ?? fallbackNumber;
            var title = ReadString(item, "title") ?? ReadString(item, "source") ?? $"Source {number}";
            var source = ReadString(item, "sourceType") ?? ReadString(item, "source") ?? "Conversation context";
            var uri = ReadString(item, "uri") ?? ReadString(item, "url");
            var excerpt = ReadString(item, "excerpt") ?? string.Empty;
            result.Add(new ChatSpaceCitation(number, title, source, uri, excerpt));
            fallbackNumber++;
        }
        return result;
    }

    private static string SpeakerFor(ChatMessage message) => message.Role switch
    {
        MessageRole.User => "You",
        MessageRole.Assistant => string.IsNullOrWhiteSpace(message.AgentName) ? "Haven" : message.AgentName,
        MessageRole.Tool => string.IsNullOrWhiteSpace(message.AgentName) ? "Tool" : message.AgentName,
        _ => "System"
    };

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
}
