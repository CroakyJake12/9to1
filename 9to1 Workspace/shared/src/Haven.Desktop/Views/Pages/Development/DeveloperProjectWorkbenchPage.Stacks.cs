using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private Func<DeveloperProjectReference, CancellationToken, Task<string>>? _stacksNavigator;
    private bool _stacksUnavailable;

    internal Task ReportStacksUnavailableAsync()
    {
        var generation = _generation;
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            await PublishAsync(original, () => _stacksUnavailable = true).ConfigureAwait(false);
        });
    }

    internal void BindStacksNavigator(Func<DeveloperProjectReference, CancellationToken, Task<string>> navigator)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_active || _stacksNavigator is not null)
                throw new InvalidOperationException("Bind the canonical Stacks opener once before workbench activation.");
            _stacksNavigator = navigator;
        }
    }

    private bool TryGetStacksValue(string path, out object? value)
    {
        if (path != "CanOpenStacks") { value = null; return false; }
        value = IsActionAvailable("dev.open-stacks");
        return true;
    }

    // Canonical Build-to-Stacks navigation uses the registered Files folder and the same
    // owning Stacks binding as Files. Hosts without that binding fall back to the honest
    // Files guidance rather than fabricating a route or reading source.
    private ValueTask OpenFilesForStacksAsync(CancellationToken caller)
    {
        long generation; DeveloperProjectReference reference; Func<DeveloperProjectReference, CancellationToken, Task<string>>? navigator;
        lock (_gate)
        {
            generation = _generation;
            reference = _project.Reference;
            navigator = _stacksNavigator;
        }
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _businessToken);
            try
            {
                original.DemandPublication();
                if (navigator is not null)
                {
                    var message = await original.AwaitAsync(InvokeOriginalSource(() =>
                        navigator(reference, linked.Token))).ConfigureAwait(false);
                    await PublishAsync(original, () => _status = message).ConfigureAwait(false);
                    return;
                }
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
                await PublishAsync(original, () => _status = "Stacks couldn’t be opened from here. Try again, or open Files and select the registered project folder. Your drafts remain in this tab.").ConfigureAwait(false);
            }
        }));
    }
}
