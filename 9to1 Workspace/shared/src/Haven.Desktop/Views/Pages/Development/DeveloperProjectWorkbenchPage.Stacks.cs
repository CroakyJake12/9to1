using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Views.Shell;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private bool TryGetStacksValue(string path, out object? value)
    {
        if (path != "CanOpenStacks") { value = null; return false; }
        value = IsActionAvailable("dev.open-stacks");
        return true;
    }

    // Files is the owning route for registered Stacks folders. Reaching it through the
    // existing shell keeps the project's saved registration and grants unchanged; no
    // Stacks source is opened or read until the user chooses Open in Stacks in Files.
    private ValueTask OpenFilesForStacksAsync(CancellationToken caller)
    {
        long generation; lock (_gate) generation = _generation;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _businessToken);
            try
            {
                original.DemandPublication();
                var shell = await Dispatcher.UIThread.InvokeAsync(() => TopLevel.GetTopLevel(this)?.DataContext as MainView).GetTask().ConfigureAwait(false);
                if (shell is null)
                {
                    await PublishAsync(original, () => _status = "Open Files from the sidebar, select this project’s registered folder and choose Open in Stacks.").ConfigureAwait(false);
                    return;
                }
                await original.AwaitAsync(InvokeOriginalSource(() =>
                    Dispatcher.UIThread.InvokeAsync<Task>(() => shell.OpenFilesAsync(false, linked.Token)).GetTask().Unwrap())).ConfigureAwait(false);
                await PublishAsync(original, () => _status = "Files opened. Select this project’s registered folder and choose Open in Stacks. Your drafts remain here.").ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch
            {
                await PublishAsync(original, () => _status = "Files couldn’t be opened from here. Open Files from the sidebar, select the registered project folder and choose Open in Stacks.").ConfigureAwait(false);
            }
        }));
    }
}
