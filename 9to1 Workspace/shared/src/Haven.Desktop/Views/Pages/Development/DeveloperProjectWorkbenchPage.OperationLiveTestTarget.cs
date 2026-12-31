using Avalonia;
using CakeOS.Cui.Runtime;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private CuiMaterialBorder? _operationLiveTestSlot;
    private Control? _operationLiveTestView;
    private string _operationLiveTestStatus = "No Test surface connected";

    private CuiMaterialBorder? _operationLiveVisualSlot;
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
        var slot = new CuiMaterialBorder { IsHitTestVisible = !visual };
        if (visual) KeyboardNavigation.SetTabNavigation(slot, KeyboardNavigationMode.None);
        lock (_gate)
        {
            var previous = visual ? _operationLiveVisualSlot : _operationLiveTestSlot;
            if (previous is not null) previous.Child = null;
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
    private CanvasGestureOverlay? _savedLandingAuthoringOverlay;
    private Func<Control?>? _savedLandingAuthoringScene;

    private Control WrapCuiSavedVisualForAuthoring(CuiMaterialBorder slot, Func<Control?> authoredScene,
        Func<bool> exactSource)
    {
        var overlay = new CanvasGestureOverlay { Background = Brushes.Transparent, Focusable = false };
        (IPointer Pointer, Point At, Guid Tab, long Revision, Control Scene)? pressed = null;
        AttachSavedLandingAuthoringOverlay(overlay, authoredScene);
        ToolTip.SetTip(overlay, "Select a component to inspect its source. Use Test to interact with the running page.");
        overlay.AttachedToVisualTree += (_, _) => AttachSavedLandingAuthoringOverlay(overlay, authoredScene);
        overlay.DetachedFromVisualTree += (_, _) =>
        {
            pressed = null;
            overlay.ShowSelection(null);
            if (ReferenceEquals(_savedLandingAuthoringOverlay, overlay))
            {
                _savedLandingAuthoringOverlay = null;
                _savedLandingAuthoringScene = null;
            }
        };
        overlay.LayoutUpdated += (_, _) =>
        {
            if (ReferenceEquals(_savedLandingAuthoringOverlay, overlay))
                RefreshSavedLandingAuthoringSelection();
        };
        overlay.PointerCaptureLost += (_, _) => pressed = null;
        overlay.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed) return;
            args.Handled = true;
            if (_pending || !exactSource() || CurrentSourceTab() is not { } tab ||
                authoredScene() is not { } scene) return;
            pressed = (args.Pointer, args.GetPosition(overlay), tab.Id, CurrentDraftRevision(), scene);
            args.Pointer.Capture(overlay);
        };
        overlay.PointerReleased += async (_, args) =>
        {
            if (args.InitialPressMouseButton != MouseButton.Left) return;
            args.Handled = true;
            if (pressed is not { } capture || !ReferenceEquals(capture.Pointer, args.Pointer)) return;
            pressed = null;
            if (ReferenceEquals(args.Pointer.Captured, overlay)) args.Pointer.Capture(null);
            var end = args.GetPosition(overlay);
            if (Math.Abs(end.X - capture.At.X) >= 6 || Math.Abs(end.Y - capture.At.Y) >= 6) return;
            bool Current() => !_pending && ReferenceEquals(_savedLandingAuthoringOverlay, overlay) &&
                CurrentSourceTab()?.Id == capture.Tab && CurrentDraftRevision() == capture.Revision &&
                exactSource() && ReferenceEquals(authoredScene(), capture.Scene);
            if (!Current()) return;
            var token = _businessToken;
            try
            {
                await PopulateVisibleCuiOutlineAsync(token);
                if (!Current() || CurrentCuiAnalysis() is not { } outline) return;
                var authored = outline.Outline.Select((element, idx) => (element.AuthoredId, Index: idx))
                    .Where(item => !string.IsNullOrEmpty(item.AuthoredId))
                    .GroupBy(item => item.AuthoredId!, StringComparer.Ordinal)
                    .Where(group => group.Count() == 1)
                    .ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.Ordinal);
                var hit = PickCuiPreviewComponent(capture.Scene, overlay, capture.At, authored.ContainsKey);
                if (hit?.Name is not { } id || !authored.TryGetValue(id, out var index) ||
                    FindCuiAuthoringSelectionFrame(capture.Scene, overlay, id) is null) return;

                if (!ShowsCuiComponentsRail && !NeedsFullVisualForComponents)
                    await DispatchWorkbenchLayout("dev.preview.components", token);
                if (!Current() || !ReferenceEquals(CurrentCuiAnalysis(), outline) ||
                    IsActionAvailable("dev.go-to-cui-element") != true) return;
                await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", Key(outline, "e", index), token);
                RefreshSavedLandingAuthoringSelection();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("Saved CUI selection could not be completed: {0}", error);
            }
        };
        var canvas = new CuiContainerControl("Overlay") { ClipToBounds = true };
        canvas.AddChild(slot);
        canvas.AddChild(overlay);
        return canvas;
    }

    private void AttachSavedLandingAuthoringOverlay(CanvasGestureOverlay overlay, Func<Control?> scene)
    {
        _savedLandingAuthoringOverlay = overlay;
        _savedLandingAuthoringScene = scene;
        RefreshSavedLandingAuthoringSelection();
    }

    private void RefreshSavedLandingAuthoringSelection()
    {
        if (!Dispatcher.UIThread.CheckAccess() || _savedLandingAuthoringOverlay is not { } overlay) return;
        var current = _savedLandingAuthoringScene?.Invoke();
        var selected = CurrentCuiAuthoringSelectionId();
        overlay.ShowSelection(current is not null && selected is not null
            ? FindCuiAuthoringSelectionFrame(current, overlay, selected) : null);
    }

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
        if (source is not null) source.Child = null;
        if (destination is not null && !ReferenceEquals(destination.Child, _operationLiveTestView))
            destination.Child = _operationLiveTestView;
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
