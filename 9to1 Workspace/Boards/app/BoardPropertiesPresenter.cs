using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace CakeOS.Apps.Boards.App;

/// <summary>Only admitted metadata. An external source need not expose its original physical name or path.</summary>
internal readonly record struct BoardPropertiesSnapshot(string Title, string FileName, string Location, long? SizeBytes)
{
    internal static BoardPropertiesSnapshot Local(BoardsViewModel viewModel)
    {
        var (title, fileName, path, size) = viewModel.BoardInfo();
        return new(title, fileName, path, size);
    }
}

/// <summary>The one compiled Board Properties presentation for the standalone and embedded writable hosts.
/// Each presenter owns only its own modal; the containing document owner retains the actual action task.</summary>
internal sealed class BoardPropertiesPresenter
{
    private Window? _dialog;

    private static string Available(string? value) => string.IsNullOrEmpty(value) ? "—" : value;

    internal async Task ShowAsync(Window owner, BoardPropertiesSnapshot snapshot, Func<bool> isCurrent,
        CuiThemePreferenceContext? themeContext = null, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (!isCurrent() || _dialog is not null)
            throw new InvalidOperationException("The original Board properties presentation is unavailable.");
        var dialog = new Window
        {
            Title = "Board properties",
            Width = 440,
            Height = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var properties = new CuiViewModel();
        properties.Set("Title", Available(snapshot.Title));
        properties.Set("File", Available(snapshot.FileName));
        properties.Set("Location", Available(snapshot.Location));
        properties.Set("Size", snapshot.SizeBytes is { } bytes ? BlockRenderer.FormatBytes(bytes) : "—");
        properties.On("CloseProperties", _ => dialog.Close());
        using var loader = themeContext is null ? BoardsCuiDocuments.CreateLoader() : BoardsCuiDocuments.CreateLoader(themeContext);
        loader.SetBindingContext(properties);
        loader.SetActionDispatcher(properties);
        var (content, diagnostics) = loader.TryLoad(BoardsCuiDocuments.Load(BoardsCuiDocuments.BoardPropertiesSourceName));
        if (content is null)
            throw new InvalidOperationException("The canonical board properties view could not load: " + string.Join("; ", diagnostics));
        loader.WireBindings(content);
        dialog.Content = content;
        cancellationToken.ThrowIfCancellationRequested();
        if (!isCurrent()) throw new InvalidOperationException("The original Board changed before properties opened.");
        _dialog = dialog;
        try
        {
            using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_dialog, dialog)) dialog.Close();
            }));
            await dialog.ShowDialog(owner);
            await loader.WhenActionsIdleAsync();
        }
        finally { if (ReferenceEquals(_dialog, dialog)) _dialog = null; }
    }

    internal void Close()
    {
        Dispatcher.UIThread.VerifyAccess();
        _dialog?.Close();
    }
}
