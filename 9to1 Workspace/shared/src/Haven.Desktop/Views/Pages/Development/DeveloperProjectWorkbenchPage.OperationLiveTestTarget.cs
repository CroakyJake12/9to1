using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private ContentControl? _operationLiveTestSlot;
    private Control? _operationLiveTestView;
    private string _operationLiveTestStatus = "No Test surface connected";

    private ContentControl? _operationLiveVisualSlot;
    private const string DeveloperLandingSource = "9to1 Workspace/Dev/UI/DeveloperLanding.cui";

    private bool ShowsSavedLandingInVisual() =>
        ShowsCuiVisualEditor && _operationLiveTestView is not null &&
        StringComparer.Ordinal.Equals(_havenSourceDocumentPath, DeveloperLandingSource) &&
        StringComparer.Ordinal.Equals(CurrentSourceTab()?.Path, DeveloperLandingSource);

    private void RegisterOperationLiveTestTarget()
    {
        _controls.RegisterObjectRenderer("DeveloperOperationLiveTestTarget", _ => CreateOperationLiveSlot(false));
        _controls.RegisterObjectRenderer("DeveloperOperationLiveVisualTarget", _ => CreateOperationLiveSlot(true));
    }

    private Control CreateOperationLiveSlot(bool visual)
    {
        var slot = new ContentControl { IsHitTestVisible = !visual };
        if (visual) KeyboardNavigation.SetTabNavigation(slot, KeyboardNavigationMode.None);
        lock (_gate)
        {
            var previous = visual ? _operationLiveVisualSlot : _operationLiveTestSlot;
            if (previous is not null) previous.Content = null;
            if (visual) _operationLiveVisualSlot = slot;
            else _operationLiveTestSlot = slot;
            PlaceOperationLiveTarget();
        }
#if HAVEN_OPERATION_LIVE
        if (visual)
            return WrapCuiSavedVisualForAuthoring(slot, ReadSavedLandingAuthoringScene,
                () => ReadSavedLandingAuthoringScene() is not null);
#endif
        return slot;
    }

#if HAVEN_OPERATION_LIVE
    private Control? ReadSavedLandingAuthoringScene()
    {
        if (!_active || _work.IsRetiring || !ShowsSavedLandingInVisual() || !_manual ||
            _project.Root.EnvironmentId != "local" || CurrentSourceTab() is not { } tab ||
            IsTabDirty(tab) || tab.SavedConflict is not null ||
            _operationLiveTestView is not DeveloperSavedProjectsPage target ||
            !OperationLiveTestTargetScope.Matches(_project.Root.Location,
                Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE")))
            return null;

        return target.ReadOperationLiveAuthoringScene(_manualBeforeSha256);
    }
#endif

    // Relocate the same already-admitted target. Do not start a second target or
    // feed it arbitrary markup/draft bytes. Visual never sends app input; Test does.
    private void PlaceOperationLiveTarget()
    {
        var visual = ShowsSavedLandingInVisual();
        var source = visual ? _operationLiveTestSlot : _operationLiveVisualSlot;
        var destination = visual ? _operationLiveVisualSlot : _operationLiveTestSlot;
        if (source is not null) source.Content = null;
        if (destination is not null && !ReferenceEquals(destination.Content, _operationLiveTestView))
            destination.Content = _operationLiveTestView;
    }

    private bool TryGetOperationLiveTestTargetValue(string path, out object? value)
    {
        value = path switch
        {
            "OperationLiveSavedVisual" => ShowsSavedLandingInVisual(),
            "OperationLiveSavedVisualNotice" => CurrentSourceTab() is { } source && IsTabDirty(source)
                ? "Showing the saved page. Save your draft to update it."
                : "Showing the saved page. Select a component to inspect its source.",
            "OperationLiveStaticVisual" => !ShowsSavedLandingInVisual(),
            "OperationLiveTestConnected" => _operationLiveTestView is not null,
            "OperationLiveTestUnavailable" => _operationLiveTestView is null,
            "OperationLiveTestStatus" => _operationLiveTestStatus,
            "OperationLiveTestExcludesDraft" => _operationLiveTestView is not null &&
                CurrentSourceTab() is { } tab &&
                StringComparer.Ordinal.Equals(tab.Path, DeveloperLandingSource) && IsTabDirty(tab),
            _ => null
        };
        return value is not null;
    }

    internal void BindOperationLiveTestTarget(Control? genuineTarget, string status)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            _operationLiveTestView = genuineTarget;
            _operationLiveTestStatus = status;
            PlaceOperationLiveTarget();
        }
        RefreshReloadPresentation();
    }
}
