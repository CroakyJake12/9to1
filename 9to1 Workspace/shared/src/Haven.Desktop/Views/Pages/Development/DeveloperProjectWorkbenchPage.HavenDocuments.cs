using Avalonia.Threading;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private Func<DeveloperProjectReference, string, Task, bool>? _queueHavenSourceDocument;
    private string? _havenSourceDocumentPath;

    internal void BindHavenSourceDocuments(string? relativePath,
        Func<DeveloperProjectReference, string, Task, bool> queue,
        Func<string, CancellationToken, Task>? presentRead)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_active || _queueHavenSourceDocument is not null)
            throw new InvalidOperationException("Bind the Haven source route once before the workbench activates.");
        _queueHavenSourceDocument = queue ?? throw new ArgumentNullException(nameof(queue));
        _havenSourceDocumentPath = relativePath;
        _presentOriginalProjectRead = presentRead;
    }

    private ValueTask DispatchHavenSourceDocumentAsync(string path, long generation, CancellationToken token)
    {
        Task? settlement = null;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            try
            {
                original.DemandPublication(); token.ThrowIfCancellationRequested();
                var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                await PublishAsync(original, () =>
                {
                    token.ThrowIfCancellationRequested();
                    if (_project.Reference != project.Reference || settlement is not { } actual ||
                        _queueHavenSourceDocument is not { } queue)
                        throw new InvalidOperationException("Haven could not bind the selected source tab to this workbench.");
                    // A false return is an admission refusal: the host did not acquire a
                    // new tab or source read. Report it here without retaining it as a
                    // shutdown failure. A throwing callback or an admitted failure keeps
                    // its original custody and is not covered by this branch.
                    if (!queue(project.Reference, path, actual))
                        _status = $"Could not open {path} in a new Build tab. No file was changed. Try again from the active Build tab.";
                    else if (_sourcePath == path && CurrentSourceTab() is { } tab)
                        _sourcePath = tab.Path;
                }).ConfigureAwait(false);
            }
            catch (Exception error) { original.Retain(error); }
            finally
            {
                lock (_gate) _pending = false;
                try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                catch (Exception error) { original.Retain(error); }
                original.ThrowRetained();
            }
        }, actual => settlement = actual));
    }
}
