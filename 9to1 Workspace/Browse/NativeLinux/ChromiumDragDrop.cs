using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace HavenOS.Apps.Browse;

/// <summary>Bounded drag payload handed from the Avalonia host drop surface to the
/// Chromium CDP input channel. Only files explicitly selected by the user are
/// included; text is capped so a hostile source cannot grow the CDP frame.</summary>
internal sealed record ChromiumHostDragPayload(IReadOnlyList<string> Files, string? Text, int DragOperationsMask);

internal static class ChromiumDragDrop
{
    internal const int MaxFiles = 32;
    internal const int MaxTextCharacters = 500_000;
    // CDP DragOperation.copy
    internal const int CopyOperationMask = 1;

    internal static ChromiumHostDragPayload? TryRead(IDataTransfer? transfer)
    {
        if (transfer is null) return null;
        try
        {
            var items = transfer.TryGetFiles();
            if (items is { Length: > 0 })
            {
                var files = new List<string>();
                try
                {
                    foreach (var item in items)
                    {
                        if (files.Count >= MaxFiles) break;
                        string? local = null;
                        try { local = item?.TryGetLocalPath(); } catch { }
                        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local)) continue;
                        string full;
                        try { full = Path.GetFullPath(local); } catch { continue; }
                        // Chromium receives the dropped path verbatim; verify it still names
                        // a real local entry so page drop handlers never receive an invented path.
                        if (!File.Exists(full) && !Directory.Exists(full)) continue;
                        files.Add(full);
                    }
                }
                finally
                {
                    foreach (var item in items)
                    {
                        try { item?.Dispose(); } catch { }
                    }
                }
                if (files.Count > 0) return new(files, null, CopyOperationMask);
            }
            var text = transfer.TryGetText();
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length > MaxTextCharacters) text = text[..MaxTextCharacters];
            return new([], text, CopyOperationMask);
        }
        catch (Exception)
        {
            // Malformed platform drag data is rejected rather than surfacing as a failed drop.
            return null;
        }
    }

    internal static Dictionary<string, object?> BuildDragData(ChromiumHostDragPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var items = payload.Text is { Length: > 0 } text
            ? new object[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["mimeType"] = "text/plain",
                    ["data"] = text
                }
            }
            : Array.Empty<object>();
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["items"] = items,
            ["files"] = payload.Files.ToArray(),
            ["dragOperationsMask"] = payload.DragOperationsMask
        };
    }
}
