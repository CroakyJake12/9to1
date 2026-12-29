using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    // The visible Home page's existing original picker seam calls this actual
    // platform owner on the UI thread. No file content, bookmark or grant is
    // opened: only the selected local path can reach the existing reference CAS.
    private async Task<string> PickOwnedSpaceSourceAsync(string title, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        var page = _spacesPage;
        if (page is null) return string.Empty;
        var observed = page.Controller.State;
        var epoch = _routeEpoch;
        var owner = TopLevel.GetTopLevel(page);

        bool IsCurrent() =>
            IsPublicationCurrent && ReferenceEquals(_spacesPage, page) &&
            ReferenceEquals(_root.Content, page) && _routeEpoch == epoch &&
            ReferenceEquals(TopLevel.GetTopLevel(page), owner) &&
            ReferenceEquals(page.Controller.State, observed);

        string Refuse(string message)
        {
            if (IsCurrent()) page.Controller.ReportWorkspaceActionRefusal(message);
            return string.Empty;
        }

        if (!IsCurrent() || observed.IsLoading ||
            observed.Selection is not { CanEdit: true, HasSavedDraft: false })
            return string.Empty;

        HistoryHomeAuthority authority;
        try { authority = await ReadHistoryHomeAuthorityAsync(token); }
        catch (SpacesHistoryAuthorityRefusal)
        {
            return Refuse("The authenticated Space owner is unavailable. Nothing was added.");
        }

        Dispatcher.UIThread.VerifyAccess();
        if (!IsCurrent()) return string.Empty;
        token.ThrowIfCancellationRequested();
        if (owner?.StorageProvider is not { CanOpen: true } storage)
            return Refuse("The platform file picker is unavailable. Nothing was added.");

        // Await the real platform selection even if the route is replaced or a
        // close is requested. The originating Home operation owns this entire
        // callback; cancellation never substitutes an early synthetic result.
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        string? path;
        try
        {
            Dispatcher.UIThread.VerifyAccess();
            token.ThrowIfCancellationRequested();
            if (!IsCurrent() || files.Count == 0) return string.Empty;
            if (files.Count != 1)
                return Refuse("Choose one local file. Nothing was added.");
            path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return Refuse("The selected item is not a local file reference. Nothing was added.");
        }
        finally
        {
            // Even a refused selection owns the actual returned platform items.
            List<Exception> disposalFailures = [];
            foreach (var file in files)
            {
                try { file.Dispose(); }
                catch (Exception cause) { disposalFailures.Add(cause); }
            }
            if (disposalFailures.Count != 0)
                throw new AggregateException("The actual Space source picker items did not settle.", disposalFailures);
        }

        if (!IsCurrent()) return string.Empty;
        HistoryHomeAuthority current;
        try { current = await ReadHistoryHomeAuthorityAsync(token); }
        catch (SpacesHistoryAuthorityRefusal)
        {
            return Refuse("The authenticated Space owner changed. Nothing was added.");
        }

        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (!IsCurrent()) return string.Empty;
        if (current != authority)
            return Refuse("The authenticated Space context changed while choosing a file. Nothing was added.");

        // Some native location-entry/autocomplete paths can report a local
        // storage item for a nonexistent filename. A picker promising to choose
        // a file must not persist that unexpected result. Observe only metadata
        // for this exact user-selected path, after the final owner checks.
        // This is not a durable access grant or a guarantee of later existence:
        // the requested read-only permission is still checked when used.
        if (!System.IO.Path.IsPathFullyQualified(path) || !System.IO.File.Exists(path))
            return Refuse("The selected local file does not exist or could not be accessed. Nothing was added.");

        // SpacesHomeController rechecks the exact catalogue/selection request,
        // and SpaceRegistry atomically checks active and saved-draft revisions.
        return path;
    }
}
