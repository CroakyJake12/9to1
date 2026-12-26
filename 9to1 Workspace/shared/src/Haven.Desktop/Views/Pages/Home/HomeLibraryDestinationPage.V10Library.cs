using Avalonia.Input;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeLibraryDestinationPage
{
    internal Func<Task, bool>? QueueFilesSetup { get; set; }
    private bool _wideLibrary;

    private bool CanSetUpLibraryFiles => !IsSelectionMode && !_dashboardPresentation && QueueFilesSetup is not null &&
        _source is NativeCompositeHomeLibrarySource { RequiresFilesSetup: true } &&
        (_ownerFilter.SelectedItem as AppChoice)?.Id is null or "files";

    private void RefreshResultPresentation(bool available)
    {
        _bindings.Set("LibraryNeedsFiles", CanSetUpLibraryFiles && available);
        _bindings.Set("LibraryShowHeaders", _wideLibrary && _rows.Length > 0);
        _bindings.Set("LibraryHasPages", _query.Offset > 0 || _page?.HasMore == true);
    }

    private void OnLibrarySearchKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
            IsActionAvailable("SearchLibrary") != true) return;
        args.Handled = true;
        _ = DispatchAsync("SearchLibrary", null);
    }
}
