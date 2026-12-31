using Avalonia.Input;
using HavenOS.Home.Core;

namespace HavenOS.Home.NativeUI;

/// <summary>One OS clipboard item. Other applications can still read the text or HTML.
/// Only the platform clipboard holds the selection. Never fall back to a previous copy.</summary>
public static class WorkClipboard
{
    public static readonly DataFormat<byte[]> Format = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsMacOS() ? "com.9to1.work.selection" : WorkTransfer.MediaType);
    public static readonly DataFormat<byte[]> Html = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

    public static DataTransfer Create(string text, byte[]? selection = null, byte[]? html = null,
        Action<DataTransferItem>? attachOriginal = null)
    {
        var item = DataTransferItem.CreateText(text);
        if (selection is { Length: > 0 }) item.Set(Format, selection);
        if (html is { Length: > 0 }) item.Set(Html, html);
        attachOriginal?.Invoke(item);
        var result = new DataTransfer();
        result.Add(item);
        return result;
    }

    public static async Task<byte[]?> ReadAsync(IAsyncDataTransfer data)
    {
        if (!data.Contains(Format)) return null;
        var value = await data.TryGetValueAsync(Format);
        if (value is not { Length: > 0 and <= WorkTransfer.MaxBytes })
            throw new InvalidDataException("The clipboard item is incomplete or too large. Copy a smaller selection.");
        return value;
    }
}
