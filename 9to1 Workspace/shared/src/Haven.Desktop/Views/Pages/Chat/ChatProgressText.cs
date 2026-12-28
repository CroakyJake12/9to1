using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal static class ChatProgressText
{
    internal static ChatResponseProgress ForMessage(ChatMessage message, ChatExecutionSnapshot? live, bool streaming, long? elapsed)
    {
        var progress = ChatResponseProgress.For(message, live, streaming, elapsed);
        var rows = new List<string>();
        var steps = progress.Steps is { Count: > 0 } existing ? new List<ChatProgressStep>(existing) : [];
        if (progress.History is { Length: > 0 } history) rows.Add(history);
        if (live is null && message.Metadata.TryGetValue("chatMemory", out var memory) && memory.ValueKind == JsonValueKind.Object)
        {
            string? note = null;
            string? key = null;
            if (memory.TryGetProperty("Unavailable", out var unavailable) && unavailable.ValueKind == JsonValueKind.True)
            { note = "Couldn’t save memory · Check Personalisation"; key = "unavailable"; }
            else if (memory.TryGetProperty("Saved", out var saved) && saved.ValueKind == JsonValueKind.Object)
            { note = "Memory updated · Settings → Personalisation"; key = "saved"; }
            else if (memory.TryGetProperty("Context", out var used) && used.ValueKind == JsonValueKind.Array && used.GetArrayLength() > 0)
            { note = "Used Chat memory"; key = "used"; }
            if (note is not null && key is not null)
            {
                rows.Add(note);
                steps.Add(new ChatProgressStep($"msg:{message.Id:N}:memory:{key}", ChatExecutionStage.LoadingContext,
                    string.Empty, note, null, false, key != "unavailable", 0));
            }
        }
        return progress with
        {
            History = string.Join("\n", rows),
            Steps = steps.Count > 0 ? steps : progress.Steps
        };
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
