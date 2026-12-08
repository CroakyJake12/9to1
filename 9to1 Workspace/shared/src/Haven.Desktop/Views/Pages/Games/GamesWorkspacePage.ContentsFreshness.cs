using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly Func<string, long>? _observeListingVersion, _signalListingChange;
    private (string Root, long Version)? _contentsListingVersion;
    private bool _contentsListingRefreshQueued;

    private void PublishRefreshedListing(GodotProjectSnapshot project, long version)
    {
        _project = project;
        _contentsListingVersion = (project.Root, version);
        Label("project", project.Name);
        PresentFiles(); PresentContentsFolders();
    }

    // The native shell keeps each original tab mounted and obtains its view before
    // setting its visibility. Defer the visibility check until that pass has settled.
    internal void ScheduleChangedContentsListing()
    {
        if (_observeListingVersion is null || _project is not { } project || !IsRetainedContents()
            || _contentsListingRefreshQueued || !HasListingChange(project.Root)) return;
        _contentsListingRefreshQueued = true;
        Dispatcher.UIThread.Post(async () =>
        {
            var newerChange = false;
            try
            {
                if (_project is not { } current || !IsRetainedContents() || !this.IsAttachedToVisualTree()
                    || !IsEffectivelyVisible || _busy || _loadingProject || HasDirtySource
                    || !HasListingChange(current.Root)) return;
                var version = _observeListingVersion(current.Root);
                var revision = _sourceRevision;
                var token = _lifetime.Token;
                await _authorize(token);
                token.ThrowIfCancellationRequested();
                var refreshed = await _workspace.OpenAsync(current.Root, token);
                await _authorize(token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_project, current) || revision != _sourceRevision || !IsRetainedContents()
                    || !IsEffectivelyVisible || _busy || _loadingProject || HasDirtySource) return;
                // An accepted save/import raced this scan. Do not paint a listing
                // we know may predate it; coalesce the observed invalidation.
                if (_observeListingVersion(current.Root) != version)
                {
                    newerChange = true;
                    return;
                }
                PublishRefreshedListing(refreshed, version);
                PresentBrowsing();
                PresentAuthoring();
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or OperationCanceledException)
            {
                if (IsRetainedContents() && IsEffectivelyVisible)
                    Label("status", "Contents could not refresh: " + error.Message + " Use Refresh to try again.");
            }
            finally
            {
                _contentsListingRefreshQueued = false;
                if (newerChange) ScheduleChangedContentsListing();
            }
        }, DispatcherPriority.Background);
    }

    private bool IsRetainedContents() => _initialized && !_disposed && !_retiring
        && _levelDocument is null && _codeDocument is null && _pictureDocument is null
        && _activeView == "assets";

    private bool HasListingChange(string root) => (_observeListingVersion?.Invoke(root) ?? 0)
        > (_contentsListingVersion is { } listing && string.Equals(listing.Root, root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? listing.Version : 0);
}
