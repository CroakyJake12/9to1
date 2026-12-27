using System.Text.Json;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal static class ChatProgressText
{
    internal static string ForMessage(ChatMessage message, ChatExecutionSnapshot? live, bool streaming, long? elapsed)
    {
        var stages = live is null ? Read(message) : ChatStageDuration.Capture(live, DateTimeOffset.UtcNow);
        var rows = new List<string>();
        string? current = null;
        foreach (var step in stages)
        {
            var active = live?.Stage == step.Stage;
            var action = step.Stage switch
            {
                ChatExecutionStage.LoadingModel => active ? "Loading model" : "Loaded model",
                ChatExecutionStage.LoadingContext => active ? "Reading" : "Read",
                ChatExecutionStage.Thinking => active ? "Thinking" : "Thought",
                ChatExecutionStage.InspectingCode => active ? "Inspecting code" : "Inspected code",
                ChatExecutionStage.Searching => active ? "Searching" : "Searched",
                ChatExecutionStage.Browsing => active ? "Browsing" : "Browsed",
                ChatExecutionStage.Testing => active ? "Checking" : "Checked",
                ChatExecutionStage.Generating => active ? "Writing" : "Wrote",
                ChatExecutionStage.WaitingForApproval when active => "Waiting for approval",
                _ => null
            };
            if (action is null || step.Milliseconds < 0) continue;
            var seconds = step.Milliseconds / 1000;
            if (!active && seconds < 1) continue;
            var time = seconds == 1 ? "1 second" : $"{seconds} seconds";
            var text = seconds == 0 ? action + "…" : $"{action} for {time}";
            if (active) current = text;
            else rows.Add(text);
        }
        if (current is not null) rows.Add(current);
        if (live is null && message.Metadata.TryGetValue("chatMemory", out var memory) && memory.ValueKind == JsonValueKind.Object)
        {
            if (memory.TryGetProperty("Unavailable", out var unavailable) && unavailable.ValueKind == JsonValueKind.True)
                rows.Add("Couldn’t save memory · Check Personalisation");
            else if (memory.TryGetProperty("Saved", out var saved) && saved.ValueKind == JsonValueKind.Object)
                rows.Add("Memory updated · Settings → Personalisation");
            else if (memory.TryGetProperty("Context", out var used) && used.ValueKind == JsonValueKind.Array && used.GetArrayLength() > 0)
                rows.Add("Used Chat memory");
        }
        if (rows.Count > 0) return string.Join("\n", rows.TakeLast(5));
        return elapsed is { } age && (streaming || age > 0) ? Format(streaming, age) : "";
    }

    private static ChatStageDuration[] Read(ChatMessage message)
    {
        if (!message.Metadata.TryGetValue("stages", out var value) || value.ValueKind != JsonValueKind.Array ||
            value.GetArrayLength() > Enum.GetValues<ChatExecutionStage>().Length) return [];
        try { return value.Deserialize<ChatStageDuration[]>() ?? []; }
        catch (JsonException) { return []; }
    }

    // Provider reasoning remains owned by the response stream. Public progress is
    // an observed elapsed label; actual tool receipts have their own disclosure.
    public static string Format(bool isStreaming, long elapsedSeconds, string? detail = null)
    {
        var elapsed = Math.Max(0, elapsedSeconds);
        var duration = elapsed == 1 ? "1 second" : $"{elapsed} seconds";
        var label = isStreaming
            ? elapsed == 0 ? "Working…" : $"Working for {duration}"
            : $"Worked for {duration}";
        return label;
    }
}
