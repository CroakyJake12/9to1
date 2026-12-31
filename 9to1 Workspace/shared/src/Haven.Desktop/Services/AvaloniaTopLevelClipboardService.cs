using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;

namespace Haven.Desktop.Services;

/// <summary>Bridges <see cref="IPlatformShellService"/> clipboard operations to this control's
/// live Avalonia <see cref="TopLevel.Clipboard"/> instead of the no-op infrastructure stub,
/// throwing truthfully when no native clipboard exists so callers never announce fake success.</summary>
internal sealed class AvaloniaTopLevelClipboardService(Control owner, IPlatformShellService? fallback) : IPlatformShellService
{
    public Task OpenExternalAsync(string url, CancellationToken cancellationToken) =>
        fallback is not null
            ? fallback.OpenExternalAsync(url, cancellationToken)
            : throw new NotSupportedException("Opening external links is unavailable in this host.");

    public Task<string> GetClipboardTextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Dispatcher.UIThread.InvokeAsync<Task<string>>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard
                ?? throw new NotSupportedException("Clipboard access is unavailable in this host.");
            return await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard)
                ?? string.Empty;
        }).GetTask().Unwrap();
    }

    public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard
                ?? throw new NotSupportedException("Clipboard access is unavailable in this host.");
            await clipboard.SetTextAsync(text ?? string.Empty);
        }).GetTask().Unwrap();
    }
}
