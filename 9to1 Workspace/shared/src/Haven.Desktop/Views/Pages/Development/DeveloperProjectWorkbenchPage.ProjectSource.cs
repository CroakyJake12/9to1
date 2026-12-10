using Avalonia.Interactivity;
using Avalonia.Threading;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record ProjectSourceObservation(DeveloperResolvedProject Project,
        DeveloperProjectViewSourceObservation Source, IReadOnlyList<DeveloperProjectTreeEntry> Entries);
    private ProjectSourceObservation? _projectSource;
    private Func<string, CancellationToken, Task>? _presentOriginalProjectRead;
    private bool _originalExplorerStarted;
    private bool _restoredExplorer;
    private string? _automaticExplorerStatus;

    // Only the actual Build session may arm this, after publishing its canonical workbench.
    // Wait for the genuine scene to mount so the exact Home prompt can be presented.
    internal void ArmOriginalExplorerAfterPublication(Func<string, CancellationToken, Task> presenter, bool restoredExplorer)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_manual || _presentOriginalProjectRead is not null) return;
        _presentOriginalProjectRead = presenter;
        _restoredExplorer = restoredExplorer;
        Loaded += OnOriginalExplorerLoaded;
        if (IsLoaded) Dispatcher.UIThread.Post(TryStartOriginalExplorer, DispatcherPriority.Loaded);
    }

    private void OnOriginalExplorerLoaded(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(TryStartOriginalExplorer, DispatcherPriority.Loaded);

    private void TryStartOriginalExplorer()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsLoaded || _originalExplorerStarted || _presentOriginalProjectRead is not { } presenter) return;
        Loaded -= OnOriginalExplorerLoaded;
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || CurrentProjectSourceObservation() is not null || CurrentDirectoryExplorer() is not null) return;
            _originalExplorerStarted = true;
            generation = _generation;
        }
        // The original work lifetime, not this UI event, owns and drains the child.
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, _businessToken);
            try
            {
                await PublishAsync(original, () => _automaticExplorerStatus = "Opening project files…").ConfigureAwait(false);
                var project = await ResolveProjectAsync(original, scope.Token).ConfigureAwait(false);
                if (await original.AwaitAsync(InvokeOriginalSource(() =>
                    _manualReader!.SupportsOriginalDirectoryExplorerAsync(project, scope.Token))).ConfigureAwait(false))
                {
                    await OpenOriginalPagedExplorerAsync(original, project, _restoredExplorer, presenter, scope.Token).ConfigureAwait(false);
                    return;
                }
                DeveloperProjectViewRead? read = _restoredExplorer
                    ? await InvokeOriginalSource(() => _manualReader!.TryCaptureRestoredExplorerAsync(project, scope.Token, presenter)).ConfigureAwait(false)
                    : await InvokeOriginalSource(() => _manualReader!.CaptureProjectViewsAsync(
                        project, Array.Empty<string>(), scope.Token, presenter)).ConfigureAwait(false);
                await PublishAsync(original, () =>
                {
                    if (_project.Reference != project.Reference) return;
                    if (read is not null) PublishProjectSource(project, read);
                    else _automaticExplorerStatus = "Project files weren’t opened. Use Tools → Refresh Explorer to retry.";
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (scope.IsCancellationRequested)
            { /* Closing this view never grants or replays a source request. */ }
            catch (UnauthorizedAccessException)
            {
                await PublishAsync(original, () =>
                    _automaticExplorerStatus = "Project files weren’t opened. Use Tools → Refresh Explorer to retry.").ConfigureAwait(false);
            }
            catch (Exception error)
            {
                original.Retain(error);
                await PublishAsync(original, () =>
                    _automaticExplorerStatus = "Project files couldn’t be loaded. Use Tools → Refresh Explorer to retry.").ConfigureAwait(false);
            }
        });
    }

    // The shared source observation is retained with the exact tree that was published.
    // Its content fingerprint describes that saved capture, not a continuing permission
    // or a claim that external source and unsaved editor drafts cannot have changed.
    private DeveloperProjectViewSourceObservation? CurrentProjectSourceObservation() =>
        _projectSource is { } observed && ReferenceEquals(observed.Entries, _projectEntries) &&
        observed.Project.Reference == _project.Reference && observed.Project.Root == _project.Root &&
        observed.Project.Repository == _project.Repository ? observed.Source : null;

    internal DeveloperProjectViewSourceObservation? OriginalProjectViewSourceObservation
    {
        get { lock (_gate) return _active && !_work.IsRetiring ? CurrentProjectSourceObservation() : null; }
    }

    private bool TryGetProjectSourceValue(string path, out object? value)
    {
        var source = CurrentProjectSourceObservation();
        value = path switch
        {
            "ProjectExplorerStatus" when _automaticExplorerStatus is { } status => status,
            "ProjectSourceRevision" => source?.ContentRevisionSha256 ?? "",
            "ProjectSourceSummary" => source is null
                ? "Refresh project files to capture the saved source revision. Unsaved editor drafts are separate."
                : $"Last captured saved source: {source.Files.Length} files, {source.FolderPaths.Length} folders.\n" +
                  $"SHA-256: {source.ContentRevisionSha256}\n" +
                  "Refresh project files to check for external changes. Unsaved editor drafts are separate.",
            _ => null
        };
        return value is not null && path is ("ProjectExplorerStatus" or "ProjectSourceRevision" or "ProjectSourceSummary");
    }

    private void PublishProjectSource(DeveloperResolvedProject project, DeveloperProjectViewRead read)
    {
        if (read.Source.Project != project.Reference)
            throw new InvalidOperationException("The captured source belongs to another project revision. Refresh project files.");
        _project = project;
        _automaticExplorerStatus = null;
        PublishProjectTree(read.Entries);
        _projectSource = new(project, read.Source, read.Entries);
    }
}
