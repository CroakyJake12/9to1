using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One lossless interpretation of the canonical stored/live tool-activity
/// receipt metadata used by both Chat presentations. It never executes a tool
/// or invents an activity; an absent/malformed activity list is simply not shown.</summary>
public static class ChatTranscriptMetadata
{
    public static IReadOnlyList<ToolActivity> ReadToolActivities(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!TryReadArray(message, "toolActivities", out var value)) return [];
        try
        {
            return (value.Deserialize<ToolActivity[]>() ?? []).Where(item => item is not null).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A corrupt optional metadata document cannot hide the original
    /// persisted message body. Consumers retain their own typed field projections.</summary>
    public static bool TryReadArray(ChatMessage message, string key, out JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        try
        {
            return message.Metadata.TryGetValue(key, out value) && value.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException)
        {
            value = default;
            return false;
        }
    }

    /// <summary>One real updated activity replaces its identical recorded identity
    /// in the displayed ordering, preserving all other admitted activities.</summary>
    public static IReadOnlyList<ToolActivity> MergeToolActivity(IReadOnlyList<ToolActivity> previous, ToolActivity actual)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(actual);
        return previous.Where(item => item.Id != actual.Id).Append(actual).ToArray();
    }

    public static ChatMessage AppendToolActivity(ChatMessage message, ToolActivity actual)
    {
        ArgumentNullException.ThrowIfNull(message);
        var activities = MergeToolActivity(ReadToolActivities(message), actual);
        // Keep all other canonical metadata exactly represented. A malformed entire
        // metadata document fails the original update rather than erasing unknown data.
        var metadata = message.Metadata.Where(pair => !string.Equals(pair.Key, "toolActivities", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
        metadata["toolActivities"] = activities;
        return message with { MetadataJson = JsonSerializer.Serialize(metadata) };
    }
}
