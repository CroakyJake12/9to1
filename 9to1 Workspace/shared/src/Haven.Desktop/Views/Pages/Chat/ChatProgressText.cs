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
        if (progress.History is { Length: > 0 } history) rows.Add(history);
        if (live is null && message.Metadata.TryGetValue("chatMemory", out var memory) && memory.ValueKind == JsonValueKind.Object)
        {
            if (memory.TryGetProperty("Unavailable", out var unavailable) && unavailable.ValueKind == JsonValueKind.True)
                rows.Add("Couldn’t save memory · Check Personalisation");
            else if (memory.TryGetProperty("Saved", out var saved) && saved.ValueKind == JsonValueKind.Object)
                rows.Add("Memory updated · Settings → Personalisation");
            else if (memory.TryGetProperty("Context", out var used) && used.ValueKind == JsonValueKind.Array && used.GetArrayLength() > 0)
                rows.Add("Used Chat memory");
        }
        return progress with { History = string.Join("\n", rows) };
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
