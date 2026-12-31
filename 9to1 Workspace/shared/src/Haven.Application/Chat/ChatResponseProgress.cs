using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One independently expandable public progress step. Never holds raw hidden
/// reasoning, prompts, command arguments, file paths or tool payloads.</summary>
public sealed record ChatProgressStep(
    string OccurrenceKey,
    ChatExecutionStage Stage,
    string Icon,
    string Title,
    string? Detail,
    bool IsActive,
    bool Succeeded,
    long Milliseconds);

/// <summary>Only public stage names and elapsed time cross into a view.</summary>
public sealed class ChatProgressClock
{
    private sealed record Reading(Guid OperationId, ChatExecutionStage Stage, DateTimeOffset At, ChatStageDuration[] Times);
    private Reading? _current;
    internal ChatGenerationRate? Generation { get; set; }
    public ChatContextUsage? Usage => Generation?.Context;

    internal void Observe(ChatExecutionSnapshot snapshot)
    {
        var at = DateTimeOffset.UtcNow;
        Volatile.Write(ref _current, new(snapshot.OperationId, snapshot.Stage, at, ChatStageDuration.Capture(snapshot, at)));
    }

    public ChatResponseProgress Read(string content) => Read(Guid.Empty, content);

    public ChatResponseProgress Read(Guid messageId, string content)
    {
        if (Volatile.Read(ref _current) is not { } current) return default;
        var elapsed = Math.Max(0, (long)(DateTimeOffset.UtcNow - current.At).TotalMilliseconds);
        var scopePrefix = messageId != Guid.Empty ? $"msg:{messageId:N}" : $"op:{current.OperationId:N}";
        return ChatResponseProgress.Format(current.Times, current.Stage, content, elapsed, scopePrefix)
            with { LiveOperation = current.OperationId, Usage = Usage };
    }
}

public readonly record struct ChatResponseProgress(string? History, string? Symbol, string? Current, string? Rate = null)
{
    /// <summary>Ordered per-occurrence public progress steps with stable keys.</summary>
    public IReadOnlyList<ChatProgressStep>? Steps { get; init; }

    /// <summary>Typed canonical stage for the currently active live observation, or null when inactive or legacy.</summary>
    public ChatExecutionStage? ActiveStage { get; init; }

    // An assistant note is independent of the machine's stage clock.
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatAssistantUpdates? Updates { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? LiveOperation { get; init; }
    public ChatContextUsage? Usage { get; init; }
    public string? SteeringNote { get; init; }

    public bool Active => !string.IsNullOrEmpty(Current);

    private bool UnusedBlitz { get; init; }

    // The canonical receipt is separate from anything the model writes.
    // A stop, interruption or recovered tool receipt always takes precedence.
    public string? FinalStatus(string? status, bool streaming, int activityCount) =>
        status ?? (UnusedBlitz && !streaming && activityCount == 0
            ? "No Blitz action was recorded for this reply." : null);

    public static ChatResponseProgress For(ChatMessage message, ChatExecutionSnapshot? live = null,
        bool streaming = false, long? elapsed = null)
    {
        if (live != null)
            return Format(ChatStageDuration.Capture(live, DateTimeOffset.UtcNow), live.Stage, message.Content, 0,
                message.Id != Guid.Empty ? $"msg:{message.Id:N}" : $"op:{live.OperationId:N}");

        if (streaming)
        {
            var reading = !string.IsNullOrEmpty(message.Content);
            var title = Label(reading ? "Reading Response" : "Working", Math.Max(0, elapsed ?? 0));
            var stage = reading ? ChatExecutionStage.Generating : ChatExecutionStage.Preparing;
            var icon = reading ? "📖" : "💻";
            return new(null, icon, title)
            {
                Steps = [new ChatProgressStep($"msg:{message.Id:N}:live", stage, icon, title, null, true, true, Math.Max(0, elapsed ?? 0) * 1000)],
                ActiveStage = stage
            };
        }

        var result = default(ChatResponseProgress);
        try
        {
            var data = message.Metadata;
            if (data.TryGetValue("stages", out var value) && value.ValueKind == JsonValueKind.Array &&
                value.GetArrayLength() <= 128)
                result = Format(value.Deserialize<ChatStageDuration[]>() ?? [], null, message.Content, 0,
                    $"msg:{message.Id:N}");
            if (data.TryGetValue("tokensPerSecond", out var rate) && rate.ValueKind == JsonValueKind.Number &&
                rate.TryGetDouble(out var speed) && speed is > 0 and < 1_000_000)
                result = result with { Rate = speed < .05 ? "<0.1 t/s" : $"{speed:0.0} t/s" };
            if (data.TryGetValue("contextUsage", out var context) && context.ValueKind == JsonValueKind.Object &&
                context.Deserialize<ChatContextUsage>() is { Input: >= 0, Output: >= 0, Limit: > 0, Compactions: >= 0 } usage)
                result = result with { Usage = usage };
            if (message.Role == MessageRole.Assistant && data.TryGetValue("steeringInstructions", out var steers) &&
                steers.ValueKind == JsonValueKind.Array && steers.GetArrayLength() is > 0 and <= 8 &&
                steers.EnumerateArray().All(line => line.ValueKind == JsonValueKind.String &&
                    line.GetString() is { Length: > 0 and <= 4096 }))
                result = result with { SteeringNote = string.Join("\n", steers.EnumerateArray().Select(line => line.GetString())) };
            if (message.Role == MessageRole.Assistant && !message.IsCompacted &&
                data.TryGetValue("toolActivities", out var receipts) && receipts.ValueKind == JsonValueKind.Array &&
                receipts.GetArrayLength() == 0 && data.TryGetValue("toolOffer", out var offer) &&
                offer.ValueKind == JsonValueKind.Object && offer.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == 1 &&
                offer.TryGetProperty("shouldUse", out var directed) && directed.ValueKind == JsonValueKind.Array &&
                directed.EnumerateArray().Any(name => name.ValueKind == JsonValueKind.String && name.ValueEquals("blitz_start_session")))
                result = result with { UnusedBlitz = true };
            if (ChatAssistantUpdates.Read(message, data) is { } updates)
                result = result with { Updates = updates };
        }
        catch (JsonException) { /* Older timing metadata is optional. */ }
        return result;
    }

    private static string Duration(long seconds) => seconds switch
    {
        < 60 => $"{seconds}s",
        < 3600 => $"{seconds / 60}m {seconds % 60:00}s",
        _ => $"{seconds / 3600}h {seconds / 60 % 60:00}m"
    };

    private static string Label(string verb, long seconds) => seconds == 0 ? verb : $"{verb} · {Duration(seconds)}";

    internal static ChatResponseProgress Format(IReadOnlyList<ChatStageDuration> stages,
        ChatExecutionStage? current, string content, long elapsed = 0, string scopePrefix = "stages")
    {
        var done = new List<string>();
        var steps = new List<ChatProgressStep>(stages.Count + 1);
        string? symbol = null, title = null;
        ChatExecutionStage? activeStage = null;
        if (stages.Count >= 128)
        {
            const string limitText = "Showing up to the most recent 128 stages.";
            done.Add(limitText);
            steps.Add(new ChatProgressStep($"{scopePrefix}:limit-128", ChatExecutionStage.Preparing, string.Empty,
                limitText, null, false, true, 0));
        }
        for (var index = 0; index < stages.Count; index++)
        {
            var stage = stages[index];
            if (stage.Milliseconds < 0) continue;
            // Only the final matching occurrence is live; earlier repetitions
            // represent completed work, even if their stage name is the same.
            var active = index == stages.Count - 1 && stage.Stage == current;
            var seconds = stage.Milliseconds / 1000 + (active ? elapsed / 1000 : 0);
            // Keep short observed stages too. Omitting sub-second steps makes the
            // timeline incomplete and can make the sequence appear to skip work.
            var (icon, action, past) = stage.Stage switch
            {
                ChatExecutionStage.Thinking => ("🧠", "Thinking", "Thought"),
                ChatExecutionStage.LoadingContext => ("📖", "Reading", "Read"),
                ChatExecutionStage.LoadingModel => ("💻", "Loading model", "Loaded model"),
                ChatExecutionStage.Searching => ("🔎", "Searching", "Searched"),
                ChatExecutionStage.Browsing => ("🌐", "Browsing", "Browsed"),
                ChatExecutionStage.InspectingCode => ("💻", "Reading code", "Read code"),
                ChatExecutionStage.EditingFiles => ("⌨️", "Writing code", "Edited files"),
                ChatExecutionStage.Testing => ("✓", "Checking", "Checked"),
                ChatExecutionStage.Generating when InsideCode(content) => ("⌨️", "Writing code", "Wrote code"),
                ChatExecutionStage.Generating => ("✎", "Writing response", "Wrote response"),
                ChatExecutionStage.WaitingForApproval => ("⏸️", "Waiting for approval", "Waited"),
                ChatExecutionStage.WaitingForAnswer => ("⏸️", "Waiting for answer", "Waited for answer"),
                ChatExecutionStage.Speaking => ("🔊", "Speaking", "Spoke"),
                ChatExecutionStage.Recovering => ("🛠️", "Recovering", "Recovered"),
                ChatExecutionStage.RunningCommand or ChatExecutionStage.RunningTool or
                    ChatExecutionStage.Preparing or ChatExecutionStage.SelectingCapabilities => ("💻", "Working", "Worked"),
                _ => ("", "", "")
            };
            if (icon.Length == 0) continue;
            var stepTitle = active ? Label(action, seconds) : $"{past} · {Duration(seconds)}";
            // Prefer the monotonic per-tracker sequence so bounded 128-entry rollover
            // never shifts disclosure identity onto a sibling occurrence.
            var key = stage.OccurrenceSequence > 0
                ? $"{scopePrefix}:seq:{stage.OccurrenceSequence}"
                : $"{scopePrefix}:s:{(int)stage.Stage}:i:{index}";
            var safeDetail = ChatStageDuration.SanitizePublicDetail(stage.Stage, stage.SafeDetail, stage.SafeDetail);
            steps.Add(new ChatProgressStep(key, stage.Stage, icon, stepTitle, safeDetail, active, stage.Succeeded ?? true,
                stage.Milliseconds + (active ? elapsed : 0)));
            if (active) { symbol = icon; title = stepTitle; activeStage = stage.Stage; }
            else done.Add($"{icon} {past} {Duration(seconds)}");
        }
        return new(string.Join("\n", done), symbol, title) { Steps = steps, ActiveStage = activeStage };
    }

    private static bool InsideCode(string content)
    {
        bool inside = false;
        foreach (var line in content.AsSpan().EnumerateLines())
            if (line.TrimStart().StartsWith("\u0060\u0060\u0060", StringComparison.Ordinal)) inside = !inside;
        return inside;
    }
}
