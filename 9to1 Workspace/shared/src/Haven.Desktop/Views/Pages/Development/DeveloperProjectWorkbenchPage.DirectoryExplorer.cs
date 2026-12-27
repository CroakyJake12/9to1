using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using DirectoryMode = Haven.Desktop.Services.DeveloperManualSourceReadOwner.OriginalDirectoryExplorer;
using DirectoryPage = Haven.Desktop.Services.DeveloperPagedProjectExplorerProjection.Page;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private DirectoryMode? _directoryExplorer;

    private DirectoryMode? CurrentDirectoryExplorer() =>
        _directoryExplorer is { } explorer && explorer.Project.Reference == _project.Reference
            && explorer.Project.Root == _project.Root && explorer.Project.Repository == _project.Repository
            ? explorer : null;

    private async Task OpenOriginalPagedExplorerAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, bool restored, Func<string, CancellationToken, Task> presenter, CancellationToken token)
    {
        var candidate = await original.AwaitAsync(InvokeOriginalSource(() =>
            _manualReader!.OpenOriginalDirectoryExplorerAsync(project, restored, presenter, token))).ConfigureAwait(false);
        var adopted = false;
        try
        {
            if (candidate is not null)
                await original.AwaitAsync(InvokeOriginalSource(() => candidate.Navigation.RootAsync(token))).ConfigureAwait(false);
            await PublishAsync(original, () =>
            {
                if (_project.Reference != project.Reference || _project.Root != project.Root || _project.Repository != project.Repository)
                    return;
                if (candidate is null)
                {
                    _automaticExplorerStatus = "Project files weren’t opened. Use Tools → Refresh Explorer to retry.";
                    return;
                }
                if (_directoryExplorer is not null) throw new InvalidOperationException("The current project directory is already open.");
                _directoryExplorer = candidate;
                adopted = true;
                _automaticExplorerStatus = null;
            }).ConfigureAwait(false);
        }
        finally
        {
            if (!adopted && candidate is not null)
                await candidate.DisposeAsync().ConfigureAwait(false);
        }
    }

    private bool TryGetPagedDirectoryValue(string path, out object? value)
    {
        value = null;
        if (CurrentDirectoryExplorer() is not { } explorer) return false;
        var observation = explorer.Navigation.Current;
        var page = observation.Page;
        var ready = !_pending && !observation.IsLoading;
        switch (path)
        {
            case "ProjectEntries":
                value = page?.Rows.Select(row => new ProjectEntryItem(row.SelectionKey,
                    (row.Kind == DeveloperProjectDirectoryMetadataKind.Directory ? "▸ " : "") + row.Name,
                    row.CanSelect ? row.Name : row.Name + ", unavailable",
                    ready && row.CanSelect, "0 0 0 0")).ToArray() ?? Array.Empty<ProjectEntryItem>();
                return true;
            case "ProjectFolder": value = page?.Target.Folder is { Length: > 0 } folder ? folder : "Project files"; return true;
            case "ProjectFolderUpLabel": value = "Up"; return true;
            case "ProjectExplorerStatus":
                value = observation.IsLoading ? "Opening folder…" : observation.Refusal is not null
                    ? "Folder unavailable or changed. Use Tools → Refresh Explorer to retry."
                    : page is null || page.Rows.IsEmpty ? "No files here yet. Use + to create a new file." : "";
                return true;
            case "CanProjectFolderUp": value = ready && page?.Target.Folder is { Length: > 0 }; return true;
            case "CanProjectEntriesPrevious": value = false; return true;
            case "CanProjectEntriesNext": value = ready && page?.Next == DeveloperPagedProjectExplorerProjection.Continuation.Available; return true;
            default: return false;
        }
    }

    private ValueTask DispatchPagedDirectoryAsync(DirectoryMode explorer, DirectoryPage? page,
        string command, object? parameter, long generation, CancellationToken token) =>
        new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            try
            {
                original.DemandPublication();
                await original.AwaitAsync(InvokeOriginalSource(() => command switch
                {
                    "dev.tree" => explorer.Navigation.RootAsync(token),
                    "dev.project-folder-up" when page is not null => explorer.Navigation.UpAsync(page, token),
                    "dev.project-entries-next" when page is not null => explorer.Navigation.NextAsync(page, token),
                    "dev.open-project-entry" when page is not null => explorer.Navigation.EnterAsync(page, parameter, token),
                    _ => Task.FromResult(false)
                })).ConfigureAwait(false);
            }
            catch (Exception error) { original.Retain(error); }
            finally
            {
                lock (_gate) _pending = false;
                if (IsCurrent(generation))
                    try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                    catch (Exception error) { original.Retain(error); }
                original.ThrowRetained();
            }
        }));
}
