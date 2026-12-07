#if HAVEN_OPERATION_LIVE
using Avalonia.Threading;
using Haven.Desktop.Views.Pages.Development;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

internal sealed partial class BuildBrowseAppContentSession
{
    private readonly Dictionary<DeveloperProjectWorkbenchPage, DeveloperSavedProjectsPage> _operationLiveTargets = [];

    private async Task BindOperationLiveTestAsync(DeveloperProjectWorkbenchPage page, DeveloperResolvedProject resolved,
        long generation, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (resolved.Root.EnvironmentId != "local" ||
            !OperationLiveTestTargetScope.Matches(resolved.Root.Location, Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE")))
            return;
        await RevalidateProjectOpenAsync(resolved.Reference, generation, token);
        if (_operationLiveTargets.Count >= 16)
        {
            page.BindOperationLiveTestTarget(null, "No Test surface connected · close and reopen this Build tab to retry");
            return;
        }

        DeveloperSavedProjectsPage? retained = null;
        var target = new DeveloperSavedProjectsPage(_catalog, _spaces, Borrowed.BorrowOriginalHomeReadiness(),
            () => Borrowed.DemandOriginalHomeJoin(), _ => RefuseTestNavigation(), (_, _) => RefuseTestNavigation(),
            manualWorkspaces: null, openExistingManual: null, _token, _token,
            actual =>
            {
                if (retained is not null) throw new InvalidOperationException("Cannot acquire two original Test targets.");
                retained = actual;
                _operationLiveTargets.Add(page, actual);
            });
        if (!ReferenceEquals(retained, target)) throw new InvalidOperationException("The original Test target was not retained.");
        target.BindOperationLiveTestRoot(resolved.Root.Location);
        target.BindInterfaceTheme(_interfaceTheme);
        try { await target.ActivateAsync(token); }
        catch (Exception error) when (error is not OperationCanceledException && !token.IsCancellationRequested)
        {
            target.Deactivate();
            await RevalidateProjectOpenAsync(resolved.Reference, generation, token);
            Console.Error.WriteLine("operation-live Test target activation failed: " + error.GetType().Name);
            page.BindOperationLiveTestTarget(null, "No Test surface connected · isolated target could not start");
            return;
        }
        await RevalidateProjectOpenAsync(resolved.Reference, generation, token);

        if (!target.OperationLiveTestReady)
        {
            target.Deactivate();
            page.BindOperationLiveTestTarget(null, "No Test surface connected · the isolated target is not ready");
            return;
        }

        // The real compiled CUI runtime, not a second document renderer or a test screenshot.
        page.BindOperationLiveTestTarget(target, "Test connected · DeveloperLanding (isolated pilot)");
    }

    private static Task RefuseTestNavigation() =>
        Task.FromException(new UnauthorizedAccessException("The isolated Test target cannot open or change another workspace."));
}
#endif
