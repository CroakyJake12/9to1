using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Only public stage names and elapsed time cross into a view.</summary>
public sealed class ChatProgressClock
{
    private sealed record Reading(ChatExecutionStage Stage, DateTimeOffset At, ChatStageDuration[] Times);
    private Reading? _current;

    internal void Observe(ChatExecutionSnapshot snapshot)
    {
        var at = DateTimeOffset.UtcNow;
        Volatile.Write(ref _current, new(snapshot.Stage, at, ChatStageDuration.Capture(snapshot, at)));
    }

    public ChatResponseProgress Read(string content)
    {
        if (Volatile.Read(ref _current) is not { } current) return default;
        var elapsed = Math.Max(0, (long)(DateTimeOffset.UtcNow - current.At).TotalMilliseconds);
        return ChatResponseProgress.Format(current.Times, current.Stage, content, elapsed);
    }
}

public readonly record struct ChatResponseProgress(string? History, string? Symbol, string? Current, string? Rate = null)
{
    public bool Active => !string.IsNullOrEmpty(Current);

    public static ChatResponseProgress For(ChatMessage message, ChatExecutionSnapshot? live = null,
        bool streaming = false, long? elapsed = null)
    {
        if (live != null)
            return Format(ChatStageDuration.Capture(live, DateTimeOffset.UtcNow), live.Stage, message.Content);

        if (streaming)
            return new(null, "💻", Label("Working", Math.Max(0, elapsed ?? 0)));

        var result = default(ChatResponseProgress);
        try
        {
            var data = message.Metadata;
            if (data.TryGetValue("stages", out var value) && value.ValueKind == JsonValueKind.Array &&
                value.GetArrayLength() <= 128)
                result = Format(value.Deserialize<ChatStageDuration[]>() ?? [], null, message.Content);
            if (data.TryGetValue("tokensPerSecond", out var rate) && rate.ValueKind == JsonValueKind.Number &&
                rate.TryGetDouble(out var speed) && speed is > 0 and < 1_000_000)
                result = result with { Rate = speed < .05 ? "<0.1 t/s" : $"{speed:0.0} t/s" };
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
        ChatExecutionStage? current, string content, long elapsed = 0)
    {
        var done = new List<string>();
        string? symbol = null, title = null;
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
                ChatExecutionStage.EditingFiles => ("⌨️", "Writing Code", "Edited files"),
                ChatExecutionStage.Testing => ("🍳", "Cooking up a Response", "Checked"),
                ChatExecutionStage.Generating when InsideCode(content) => ("⌨️", "Writing Code", "Wrote code"),
                ChatExecutionStage.Generating => ("✍️", "Writing", "Wrote"),
                ChatExecutionStage.WaitingForApproval => ("⏸️", "Waiting for approval", "Waited"),
                ChatExecutionStage.Speaking => ("🔊", "Speaking", "Spoke"),
                ChatExecutionStage.Recovering => ("🛠️", "Recovering", "Recovered"),
                ChatExecutionStage.RunningCommand or ChatExecutionStage.RunningTool or
                    ChatExecutionStage.Preparing or ChatExecutionStage.SelectingCapabilities => ("💻", "Working", "Worked"),
                _ => ("", "", "")
            };
            if (icon.Length == 0) continue;
            if (active) { symbol = icon; title = Label(action, seconds); }
            else done.Add($"{icon} {past} {Duration(seconds)}");
        }
        if (stages.Count >= 128)
            done.Insert(0, "Showing up to the most recent 128 stages.");
        return new(string.Join("\n", done), symbol, title);
    }

    private static bool InsideCode(string content)
    {
        bool inside = false;
        foreach (var line in content.AsSpan().EnumerateLines())
            if (line.TrimStart().StartsWith("\u0060\u0060\u0060", StringComparison.Ordinal)) inside = !inside;
        return inside;
    }
}
