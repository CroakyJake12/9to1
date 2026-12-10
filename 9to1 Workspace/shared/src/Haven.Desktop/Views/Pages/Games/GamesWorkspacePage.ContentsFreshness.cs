using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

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
        && _codeDocument is null && _pictureDocument is null
        && (_levelDocument is null ? _activeView == "assets"
            : IsSceneSource && (_activeView == "assets" || IsAuthoring && _showAssetDrawer));

    private GodotProjectSnapshot? _hudContentsProofProject;
    private readonly HashSet<string> _verifiedHudContentsArtifacts = new(StringComparer.Ordinal);
    private long _hudContentsProofVersion;
    private bool _hudContentsPublished;

    // Only the owning, successfully initialized Games session can activate
    // this read-only view. Initial page construction intentionally cannot
    // cache a refusal from a route which Home has not published yet.
    internal void ActivatePublishedHudContents()
    {
        _hudContentsPublished = true;
        if (_project is { } project) ScheduleHudGeneratedContents(project);
    }

    private bool IsGeneratedContentsFile(GodotProjectFile file) => IsGeneratedProjectFile(file)
        || _project is { } project && ReferenceEquals(_hudContentsProofProject, project)
            && (_observeListingVersion?.Invoke(project.Root) ?? 0) == _hudContentsProofVersion
            && _verifiedHudContentsArtifacts.Contains(file.RelativePath);

    private void ScheduleHudGeneratedContents(GodotProjectSnapshot project)
    {
        if (!_hudContentsPublished || _disposed || _retiring) return;
        var version = _observeListingVersion?.Invoke(project.Root) ?? 0;
        if (ReferenceEquals(project, _hudContentsProofProject) && _hudContentsProofVersion == version) return;
        _hudContentsProofProject = project;
        _hudContentsProofVersion = version;
        _verifiedHudContentsArtifacts.Clear();
        var qualify = _qualifyCompletedHud;
        if (qualify is null || project.Truncated || _disposed || _retiring ||
            !project.Files.Any(file => file.RelativePath == GamesHudGeneratedContents.RuntimeManifest))
            return;

        var parents = project.Files.Where(file => GamesHudGeneratedContents.IsPotentialScenePreimage(file.RelativePath))
            .Select(file => Parent(file.RelativePath)).ToHashSet(StringComparer.Ordinal);
        // Classification is optional; unusually large ambiguous candidate sets
        // stay visible. Never scan an arbitrary project or change its listing.
        var scenes = project.Files.Where(file => file.Kind == GodotFileKind.Scene && file.CanEdit
            && file.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
            && parents.Contains(Parent(file.RelativePath))).Take(17).ToArray();
        if (scenes.Length is 0 or > 16) return;
        var token = _lifetime.Token;
        Dispatcher.UIThread.Post(async () =>
        {
            var verified = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (!OwnsSnapshot()) return;
                await _authorize(token);
                foreach (var file in scenes)
                {
                    if (!OwnsSnapshot()) return;
                    try
                    {
                        var saved = await _workspace.ReadAsync(project.Root, file.RelativePath, token);
                        if (!GamesSavedHudPlayDeclaration.HasCanonicalOptIn(saved.Text)
                            || GodotSceneDocument.Parse(project.Root, saved.RelativePath, saved.Text)
                                .ReadCanonicalSavedHud().SetupOperationId is not { } operation)
                            continue;
                        var prefix = Parent(saved.RelativePath);
                        var scenePreimage = prefix + $".9to1-games-hud-{operation:N}-3";
                        if (!project.Files.Any(item => item.RelativePath == scenePreimage)) continue;
                        var completed = await qualify(project.Root, saved, operation, token);
                        verified.UnionWith(await GamesHudGeneratedContents.ObserveAsync(project.Root, completed, token));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException
                        or InvalidDataException or InvalidOperationException or NotSupportedException
                        or System.ComponentModel.Win32Exception) { }
                }
                if (verified.Count == 0 || !OwnsSnapshot()) return;
                await _authorize(token);
                if (!OwnsSnapshot()) return;
                _verifiedHudContentsArtifacts.UnionWith(verified);
                // Both lists and the Scene thumbnail drawer read this same
                // authenticated classification. Refreshing just the list
                // leaves an already-mounted drawer displaying its old items.
                PresentContentsBrowser();
                PresentAuthoring();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or InvalidOperationException or InvalidDataException) { }

            bool OwnsSnapshot() => !_disposed && !_retiring && !token.IsCancellationRequested
                && ReferenceEquals(project, _project) && ReferenceEquals(project, _hudContentsProofProject)
                && _hudContentsProofVersion == version && (_observeListingVersion?.Invoke(project.Root) ?? 0) == version;
        }, DispatcherPriority.Background);

        static string Parent(string path) => path[..(path.LastIndexOf('/') + 1)];
    }

    private bool HasListingChange(string root) => (_observeListingVersion?.Invoke(root) ?? 0)
        > (_contentsListingVersion is { } listing && string.Equals(listing.Root, root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? listing.Version : 0);
}
