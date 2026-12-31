using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Additional receipts from the branch journal. Only the exact rows
/// admitted by this snapshot can display them. The original chat input, message
/// version and assistant prompt remain byte-for-byte unchanged.</summary>
public sealed class RecoveredToolActivities
{
    private readonly Dictionary<ChatMessage, IReadOnlyList<ToolActivity>> _rows = new(ReferenceEqualityComparer.Instance);
    public static RecoveredToolActivities Empty { get; } = new([]);

    public RecoveredToolActivities(IEnumerable<(ChatMessage Row, ToolActivity Receipt)> entries)
    {
        foreach (var group in entries.GroupBy(item => item.Row, (IEqualityComparer<ChatMessage>)ReferenceEqualityComparer.Instance))
        {
            var stored = ChatTranscriptMetadata.ReadToolActivities(group.Key);
            var known = stored.Select(item => item.Id).ToHashSet();
            var missing = group.Select(item => item.Receipt).Where(item => !item.IsRunning && known.Add(item.Id))
                .Select(item => item with { Detail = "Recorded before the reply finished. " + item.Detail }).ToArray();
            if (missing.Length > 0) _rows.Add(group.Key, Array.AsReadOnly(stored.Concat(missing).ToArray()));
        }
    }

    // A provider can fail after tools completed but before producing any
    // response text. The retry marker replaces the in-memory user row. Move
    // its display receipts without writing tool data into user metadata.
    public RecoveredToolActivities WithFailedReply(ChatMessage original, ChatMessage updated, IEnumerable<ToolActivity> receipts)
    {
        if (original.Role != MessageRole.User || updated != (original with { MetadataJson = updated.MetadataJson }))
            throw new InvalidOperationException("The failed reply no longer belongs to this input.");
        var result = new RecoveredToolActivities([]);
        foreach (var pair in _rows)
            if (!ReferenceEquals(pair.Key, original)) result._rows.Add(pair.Key, pair.Value);
        var activities = For(original);
        foreach (var item in receipts) activities = ChatTranscriptMetadata.MergeToolActivity(activities, item);
        if (activities.Count != 0) result._rows[updated] = activities;
        return result;
    }

    public IReadOnlyList<ToolActivity> For(ChatMessage message) =>
        _rows.TryGetValue(message, out var rows) ? rows : ChatTranscriptMetadata.ReadToolActivities(message);
}

/// <summary>One lossless interpretation of the canonical stored/live tool-activity
/// receipt metadata used by both Chat presentations. It never executes a tool
/// or invents an activity; an absent/malformed activity list is simply not shown.</summary>
public static class ChatTranscriptMetadata
{
    // Changing the active mode does not change the audience or tool
    // permissions of an earlier Team or Swarm turn.
    public static bool AllowsSingleModelRetry(ChatMessage message)
    {
        try { return !message.Metadata.ContainsKey("teamId"); }
        catch (JsonException) { return false; }
    }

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
        // A new output chunk must never reorder concurrent actions or reopen a finished one.
        for (var i = 0; i < previous.Count; i++)
        {
            if (previous[i].Id != actual.Id) continue;
            if (actual.IsRunning && !previous[i].IsRunning) return previous;
            var revised = previous.ToArray();
            revised[i] = actual;
            return revised;
        }
        return [.. previous, actual];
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

/// <summary>Inert public notes on one admitted assistant reply. No prompts,
/// tool arguments, hidden reasoning or executable actions enter this object.</summary>
public sealed class ChatAssistantUpdates
{
    public const string Instruction =
        "\nWhen a task involves several steps, you may give the user a short, useful update alongside a tool call. " +
        "Use only the public assistant text for that call. Start with 'Update: ' followed by one plain sentence " +
        "of at most 280 characters about a finding or your next step. Skip routine narration. Never include private reasoning, " +
        "credentials, paths, commands or raw tool data. Keep the final answer separate and omit the prefix there.";

    private const string Prefix = "Update: ";
    private const int MaximumLines = 4;
    private const int MaximumLength = 280;
    private const string MetadataKey = "assistantUpdates";
    private sealed record Entry(Guid Chat, Guid Branch, Guid Input, Guid Reply, Guid Operation,
        string? Participant, string[] Lines);
    private readonly Entry _entry;
    private ChatAssistantUpdates(Entry entry) => _entry = entry;

    public Guid MessageId => _entry.Reply;
    public Guid OperationId => _entry.Operation;
    public Guid UserMessageId => _entry.Input;
    public string? ParticipantId => _entry.Participant;

    internal static ChatAssistantUpdates? Start(ChatMessage user, Guid branch, Guid reply, Guid operation,
        string? participant = null)
    {
        if (user.Role != MessageRole.User || user.Id == Guid.Empty || user.ConversationId == Guid.Empty ||
            branch == Guid.Empty || reply == Guid.Empty || reply == user.Id || operation == Guid.Empty) return null;
        return new(new Entry(user.ConversationId, branch, user.Id, reply, operation, participant, []));
    }

    public bool Matches(Guid conversation, Guid? branch, Guid message) =>
        conversation == _entry.Chat && branch == _entry.Branch && message == _entry.Reply;

    // The point of use must also validate the current presentation and branch.
    public string? Display(Guid conversation, Guid? branch, Guid message, string answer)
    {
        if (!Matches(conversation, branch, message)) return null;
        return string.Join("\n", _entry.Lines.Where(line => !answer.Contains(line, StringComparison.OrdinalIgnoreCase)));
    }

    // Called only after the original typed batch and effective route are validated.
    // True consumes an explicitly declared update. Only a different 'next'
    // publishes a new note. A rejected note must never become final Markdown.
    internal bool TryAppend(OllamaToolResponse response, out ChatAssistantUpdates next)
    {
        next = this;
        if (!response.HasPublicAssistantText || response.ExecutionContext is not null ||
            response.EffectiveModel is null || response.ToolCalls.Count == 0 ||
            response.Content is not { } text || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        if (text.Length > Prefix.Length + MaximumLength) return true;
        var line = text[Prefix.Length..];
        if (!SafeLine(line)) return true;
        if (_entry.Lines.Length < MaximumLines && !_entry.Lines.Contains(line, StringComparer.OrdinalIgnoreCase))
            next = new(_entry with { Lines = [.. _entry.Lines, line] });
        return true;
    }

    private static bool SafeLine(string? line)
    {
        if (line is not { Length: > 0 and <= MaximumLength } || line.Trim() != line ||
            !line.Any(char.IsLetterOrDigit) ||
            line.Any(c => char.IsControl(c) || c is '<' or '>' or '{' or '}' or '[' or ']' or '\u0060' or '\\' or '/' ||
                char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
                    or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))
            return false;
        return SensitiveTextRedactor.Redact(line) == line &&
            !System.Text.RegularExpressions.Regex.IsMatch(line,
                @"(?:^|\s)(?:sk[-_]|hf_|gh[pousr]_|github_pat_|xox[baprs]-|akia|aiza|eyj|bearer\s|authorization:|(?:analysis|reasoning|thinking|tool_calls?):)|[a-z0-9_-]{32,}",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    internal void AppendTo(System.Text.Json.Nodes.JsonObject metadata)
    {
        if (_entry.Lines.Length > 0) metadata[MetadataKey] = JsonSerializer.SerializeToNode(_entry);
    }

    internal ChatMessage AttachTo(ChatMessage reply)
    {
        if (_entry.Lines.Length == 0 || reply.Role != MessageRole.Assistant ||
            reply.ConversationId != _entry.Chat || reply.Id != MessageId || ParticipantId is not null) return reply;
        if (reply.MetadataJson is null ||
            System.Text.Json.Nodes.JsonNode.Parse(reply.MetadataJson) is not System.Text.Json.Nodes.JsonObject metadata)
            return reply;
        AppendTo(metadata);
        return reply with { MetadataJson = metadata.ToJsonString() };
    }

    internal static ChatAssistantUpdates? Read(ChatMessage reply, IReadOnlyDictionary<string, JsonElement> fields)
    {
        if (reply.Role != MessageRole.Assistant || reply.Id == Guid.Empty || reply.ConversationId == Guid.Empty ||
            reply.IsCompacted) return null;
        try
        {
            if (!fields.TryGetValue(MetadataKey, out var raw) || raw.ValueKind != JsonValueKind.Object ||
                !raw.TryGetProperty(nameof(Entry.Lines), out var lines) || lines.ValueKind != JsonValueKind.Array ||
                lines.GetArrayLength() is < 1 or > MaximumLines ||
                raw.Deserialize<Entry>() is not { } entry || entry.Reply != reply.Id || entry.Chat != reply.ConversationId ||
                entry.Branch == Guid.Empty || entry.Input == Guid.Empty || entry.Input == entry.Reply || entry.Operation == Guid.Empty ||
                entry.Lines is not { Length: > 0 and <= MaximumLines } || entry.Lines.Any(line => !SafeLine(line)) ||
                entry.Lines.Distinct(StringComparer.OrdinalIgnoreCase).Count() != entry.Lines.Length) return null;

            if (fields.ContainsKey("teamId") || entry.Participant is not null)
            {
                bool Same(string field, string expected) => fields.TryGetValue(field, out var value) &&
                    value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);
                if (string.IsNullOrWhiteSpace(entry.Participant) ||
                    !fields.TryGetValue("teamId", out var team) || team.ValueKind != JsonValueKind.String ||
                    !team.TryGetGuid(out var teamId) || teamId == Guid.Empty ||
                    !fields.TryGetValue("teamRevision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                    !revision.TryGetInt64(out var version) || version <= 0 ||
                    !Same("authorParticipantId", entry.Participant) || !Same("branchId", entry.Branch.ToString("D")) ||
                    !Same("userMessageId", entry.Input.ToString("D")) ||
                    !Same("teamExecutionOperationId", entry.Operation.ToString("D")) ||
                    !Same("kind", nameof(CollaborativeMessageKind.AssistantToUser))) return null;
            }
            return new(entry);
        }
        catch (JsonException) { return null; }
    }
}
