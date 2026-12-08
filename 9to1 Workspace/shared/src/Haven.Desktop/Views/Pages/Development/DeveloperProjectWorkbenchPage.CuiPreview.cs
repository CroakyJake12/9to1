using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private const int MaximumPreviewScenes = 128;
    private sealed record CanvasPress(IPointer Pointer, Point Position, Guid TabId, long Revision, Control Scene);
    private CanvasPress? _canvasPress;
    private ContentControl? _cuiPreviewSlot;
    private CuiSceneHost? _cuiPreviewHost;
    private readonly List<CuiSceneHost> _cuiPreviewScenes = [];
    private DeveloperCuiDraftPreview? _cuiPreviewLastValid;
    private DeveloperCuiDraftPreview? _cuiPreviewAttempt;
    private Guid _cuiPreviewAttemptTab;
    private long _cuiPreviewAttemptRevision;
    private string? _cuiPreviewAttemptText;
    private Guid _cuiPreviewTab;
    private long _cuiPreviewDraftRevision;
    private string? _cuiPreviewText;
    private string _cuiPreviewRuntimeStatus = "Preview this draft to see it here.";

    // A trusted native boundary, registered only by this workbench. The authored draft
    // can never request Object renderers; only the compiled workbench owns this slot.
    private Control CreateCuiPreviewSlot()
    {
        lock (_gate)
        {
            var slot = new ContentControl { IsHitTestVisible = false, Focusable = false };
            _cuiPreviewSlot = slot;
            // Keep the admitted draft scene inert. Only our overlay receives pointer
            // input and can select or reorder supported authored components, never invoke actions.
            var overlay = new Border { Background = Brushes.Transparent, Focusable = false };
            ToolTip.SetTip(overlay, "Click a component to select it");
            overlay.PointerPressed += BeginCuiCanvasGesture;
            overlay.PointerReleased += CompleteCuiCanvasGesture;
            overlay.PointerCaptureLost += (_, args) =>
            {
                if (ReferenceEquals(_canvasPress?.Pointer, args.Pointer)) _canvasPress = null;
            };
            var canvas = new Grid { ClipToBounds = true };
            canvas.Children.Add(slot);
            canvas.Children.Add(overlay);
            return canvas;
        }
    }

    private void BeginCuiCanvasGesture(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Border overlay ||
            !args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed ||
            !ShowsCuiVisualEditor || _pending || !IsCurrentCuiPreviewMounted() ||
            _cuiPreviewHost is not { Content: Control scene } || CurrentSourceTab() is not { } tab)
            return;
        _canvasPress = new(args.Pointer, args.GetPosition(overlay), tab.Id, CurrentDraftRevision(), scene);
        args.Pointer.Capture(overlay);
        args.Handled = true;
    }

    private async void CompleteCuiCanvasGesture(object? sender, PointerReleasedEventArgs args)
    {
        if (sender is not Border overlay || args.InitialPressMouseButton != MouseButton.Left ||
            _canvasPress is not { } press || !ReferenceEquals(press.Pointer, args.Pointer))
            return;
        _canvasPress = null;
        args.Pointer.Capture(null);
        args.Handled = true;
        if (!IsCurrentGesture()) return;
        var end = args.GetPosition(overlay);
        var drag = args.Pointer.Type == PointerType.Mouse &&
            (Math.Abs(end.X - press.Position.X) >= 6 || Math.Abs(end.Y - press.Position.Y) >= 6);
        var token = _businessToken;
        try
        {
            await PopulateVisibleCuiOutlineAsync(token);
            if (!IsCurrentGesture() || CurrentCuiAnalysis() is not { } outline) return;
            var ids = outline.Outline.Select((item, index) => (item.AuthoredId, Index: index))
                .Where(item => !string.IsNullOrEmpty(item.AuthoredId))
                .GroupBy(item => item.AuthoredId!, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.Ordinal);
            // Resolve both points before revealing the rail, which can reflow the canvas.
            var picked = Pick(press.Position);
            var direct = drag ? CanvasItem(picked) : null;
            var id = (direct?.Item ?? picked)?.Name;
            var onto = drag && direct is null ? Pick(end)?.Name : null;
            if (id is null || !ids.ContainsKey(id) || (drag && direct is null && (onto is null || onto == id))) return;
            Point? positionDelta = null;
            if (direct is { } canvas && canvas.Panel.Bounds.Width > 0 && canvas.Panel.Bounds.Height > 0 &&
                overlay.TranslatePoint(press.Position, canvas.Panel) is { } start &&
                overlay.TranslatePoint(end, canvas.Panel) is { } stop && new Rect(canvas.Panel.Bounds.Size).Contains(stop))
                positionDelta = new Point((stop.X - start.X) * 100 / canvas.Panel.Bounds.Width,
                    (stop.Y - start.Y) * 100 / canvas.Panel.Bounds.Height);
            if (direct is not null && positionDelta is null) return;
            // Selection and move remain real in compact split. Only the explicitly
            // labelled Components action may change the user's editor layout.
            if (!ShowsCuiComponentsRail && !NeedsFullVisualForComponents)
                await DispatchWorkbenchLayout("dev.preview.components", token);
            if (CurrentSourceTab()?.Id != press.TabId || CurrentDraftRevision() != press.Revision ||
                !ReferenceEquals(CurrentCuiAnalysis(), outline) || IsActionAvailable("dev.go-to-cui-element") != true)
                return;
            await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", Key(outline, "e", ids[id]), token);
            if (!drag || CurrentSourceTab()?.Id != press.TabId || CurrentDraftRevision() != press.Revision ||
                CurrentCuiPropertyInspection() is not { } selected || selected.AuthoredId != id) return;
            if (positionDelta is { } delta)
            {
                if (selected.CanDragCanvasChild)
                    await DispatchVisualDraftMutationAsync("dev.change-cui-property", token, delta);
                return;
            }
            // Only a drop on the exact adjacent movable Text qualifies. The existing
            // move command still validates the entire draft and keeps undo/source sync.
            var move = onto == selected.PreviousMovableTextId ? "dev.move-cui-text-up" :
                onto == selected.NextMovableTextId ? "dev.move-cui-text-down" : null;
            if (move is not null && IsActionAvailable(move) == true)
                await DispatchAsync(move, null, token);

            (Control Item, CuiRelativeCanvasPanel Panel)? CanvasItem(Control? hit)
            {
                for (var item = hit; item is not null; item = item.GetVisualAncestors().OfType<Control>().FirstOrDefault())
                    if (item.GetVisualParent() is Border cell && cell.GetVisualParent() is CuiRelativeCanvasPanel panel)
                        return (item, panel);
                return null;
            }

            Control? Pick(Point point) => press.Scene.GetVisualDescendants().OfType<Control>().Prepend(press.Scene).Reverse()
                .FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Name is { } name && ids.ContainsKey(name) &&
                    ContainsCanvasPoint(overlay, candidate, point) &&
                    candidate.GetVisualAncestors().TakeWhile(ancestor => ancestor != overlay.GetVisualParent())
                        .Where(ancestor => ancestor.ClipToBounds).All(ancestor => ContainsCanvasPoint(overlay, ancestor, point)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("CUI canvas gesture failed: {0}", error); }

        bool IsCurrentGesture() => ShowsCuiVisualEditor && !_pending &&
            CurrentSourceTab()?.Id == press.TabId && CurrentDraftRevision() == press.Revision &&
            IsCurrentCuiPreviewMounted() && ReferenceEquals(_cuiPreviewHost?.Content, press.Scene);
    }

    private static bool ContainsCanvasPoint(Visual from, Visual target, Point point) =>
        from.TranslatePoint(point, target) is { } local && new Rect(target.Bounds.Size).Contains(local);

    private bool TryGetCuiPreviewValue(string path, out object? value)
    {
        var hasSource = HasCuiDesignerSource();
        var designerWidth = CuiDesignerViewportWidth;
        var wide = designerWidth >= CuiDesignerWideWidth;
        var showRail = hasSource && ShowsCuiComponentsRail;
        var retainedForSource = HasMountedCuiPreviewForCurrentSource();
        var attemptForSource = HasCuiPreviewAttemptForCurrentSource();
        var showAdd = _draftPreviewShowTextTools && CanConfigureCuiTextChild();
        var hasInspection = CurrentCuiPropertyInspection() is not null;
        var compactProperties = !wide && hasInspection && _draftPreviewInspectorProperties;
        var railWidth = Math.Clamp(designerWidth * .30, 320, 480);
        value = path switch
        {
            "CuiDraftPreviewHasSource" => hasSource,
            "CuiDraftPreviewShowInlineComponents" => hasSource && !NeedsFullVisualForComponents,
            "CuiDraftPreviewShowFullComponents" => hasSource && NeedsFullVisualForComponents,
            "CuiDraftPreviewPickHint" => NeedsFullVisualForComponents
                ? "Select on the canvas. Open components in Visual to inspect and add."
                : "Select on the canvas or in Components.",
            "CuiDraftPreviewNeedsOutline" => hasSource && CurrentCuiAnalysis() is null,
            "CuiDraftPreviewHasDiagnostics" => attemptForSource && _cuiPreviewAttempt is { Diagnostics.Count: > 0 },
            "CuiDraftPreviewShowScene" => !ShowsSavedLandingInVisual() && retainedForSource,
            "CuiDraftPreviewShowHint" => !IsCurrentCuiPreviewMounted(),
            "CuiDraftPreviewCanDragSelectedText" => !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted() &&
                CurrentCuiPropertyInspection() is { } pickedText &&
                (pickedText.PreviousMovableTextId is not null || pickedText.NextMovableTextId is not null),
            "CuiDraftPreviewCanDragCanvasItem" => !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted() &&
                CurrentCuiPropertyInspection()?.CanDragCanvasChild == true,
            "CuiDraftPreviewCanPick" => !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted(),
            "CuiDraftPreviewHint" => !hasSource ? "Open a supported CUI file from Code."
                : _cuiLiveReloadMode == DeveloperLiveReloadMode.Paused ? "Preview refresh is paused. Change the mode under Details."
                : retainedForSource ? "Showing the last valid preview. Refresh to show the current draft."
                : attemptForSource && _cuiPreviewAttempt is { Diagnostics.Count: > 0 } ? "This draft could not be rendered. See Problems."
                : "Refresh preview to render the current draft.",
            "CuiDraftPreviewColumns" => wide && showRail ? $"1fr {railWidth:0}" : "1fr",
            "CuiDraftPreviewRows" => wide || !showRail ? "1fr" : "3fr 2fr",
            "CuiDraftPreviewRailColumn" => wide && showRail ? 1 : 0,
            "CuiDraftPreviewRailRow" => wide || !showRail ? 0 : 1,
            "CuiDraftPreviewInspectorRows" => !wide || showAdd || !hasInspection ? "Auto 1fr Auto" : "Auto 4fr 5fr",
            "CuiDraftPreviewInspectorPropertiesRow" => wide ? 2 : 1,
            "CuiDraftPreviewShowAdd" => showAdd,
            "CuiDraftPreviewShowOutline" => !showAdd && !compactProperties,
            "CuiDraftPreviewShowProperties" => !showAdd && hasInspection && (wide || compactProperties),
            "CuiDraftPreviewShowInspectorSwitch" => !wide && hasInspection && !showAdd,
            "CuiDraftPreviewInspectorSwitchLabel" => compactProperties ? "Tree" : "Properties",
            "CuiDraftPreviewInspectorHeading" => compactProperties && !showAdd ? "Properties" : "Component tree",
            "CuiDraftPreviewAddLabel" => showAdd ? "Cancel" : "+ Add Text",
            "CanPreviewCuiDraft" => IsActionAvailable("dev.preview-cui-draft"),
            "CuiDraftPreviewSubset" => DeveloperCuiDraftPreviewCompiler.SupportedSubset,
            "CuiDraftPreviewStatus" => CuiPreviewStatus(),
            "CuiDraftPreviewBadge" => !retainedForSource ? "Not previewed" : IsCurrentCuiPreviewMounted() ? "Current" : "Last valid",
            "CuiDraftPreviewDiagnostics" => CuiPreviewDiagnostics(),
            _ => null
        };
        return value is not null;
    }

    // Last-valid rendering belongs to the source document that produced it. Keep
    // the one retained host for settlement/reuse, but never show another tab its scene.
    private bool HasMountedCuiPreviewForCurrentSource() => _cuiPreviewLastValid is { } valid &&
        CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewTab && StringComparer.Ordinal.Equals(tab.Path, valid.RelativePath) &&
        _cuiPreviewSlot is { } slot && ReferenceEquals(slot.Content, _cuiPreviewHost);

    private bool HasCuiPreviewAttemptForCurrentSource() => _cuiPreviewAttempt is { } attempt &&
        CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab && StringComparer.Ordinal.Equals(tab.Path, attempt.RelativePath);

    private bool IsCurrentCuiPreviewMounted() => HasMountedCuiPreviewForCurrentSource() &&
        ReferenceEquals(_cuiPreviewLastValid, _cuiPreviewAttempt) && CurrentDraftRevision() == _cuiPreviewDraftRevision &&
        StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewText);

    private string CuiPreviewDiagnostics()
    {
        if (!HasCuiPreviewAttemptForCurrentSource() || _cuiPreviewAttempt is not { Diagnostics.Count: > 0 } attempt) return "";
        var current = CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab && tab.Path == attempt.RelativePath &&
            CurrentDraftRevision() == _cuiPreviewAttemptRevision && StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewAttemptText);
        return (current ? "Current draft" : "Earlier preview attempt") + $" · {attempt.RelativePath} · draft revision {_cuiPreviewAttemptRevision}" +
            Environment.NewLine + string.Join(Environment.NewLine, attempt.Diagnostics.Take(100));
    }

    private void RevealCuiPreviewProblems()
    {
        _workbenchOutputVisible = true;
        _workbenchOutput = "problems";
    }

    private string CuiPreviewStatus()
    {
        var mounted = HasMountedCuiPreviewForCurrentSource();
        var attemptForSource = HasCuiPreviewAttemptForCurrentSource();
        return DeveloperPreviewEvidence.Describe(
            attemptForSource ? _cuiPreviewRuntimeStatus : "Preview this draft to see it here.",
            mounted ? _cuiPreviewLastValid?.RelativePath : null,
            mounted ? _cuiPreviewDraftRevision : 0, mounted, IsCurrentCuiPreviewMounted());
    }

    private bool IsCuiPreviewCaptureCurrent(Guid tab, long revision, string path, string text, ContentControl slot) =>
        CurrentSourceTab() is { } current && current.Id == tab && CurrentDraftRevision() == revision &&
        _cuiLiveReloadMode != DeveloperLiveReloadMode.Paused && StringComparer.Ordinal.Equals(current.Path, path) && StringComparer.Ordinal.Equals(CurrentEditorText(), text) &&
        ReferenceEquals(_cuiPreviewSlot, slot);

    private ValueTask DispatchCuiPreviewAsync(CancellationToken token)
    {
        long generation, revision; Guid tabId; string path, text; ContentControl slot;
        DeveloperLiveReloadIntent intent;
        lock (_gate)
        {
            if (IsActionAvailable("dev.preview-cui-draft") != true || CurrentSourceTab() is not { } tab || _cuiPreviewSlot is null)
                throw new InvalidOperationException("Open a CUI file before previewing it.");
            CaptureCuiLiveReloadDraftLocked();
            intent = _cuiLiveReload!.BuildNow();
            if (intent.Decision != DeveloperLiveReloadDecision.BuildNow) return ValueTask.CompletedTask;
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; path = tab.Path; text = CurrentEditorText();
            slot = _cuiPreviewSlot; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                CuiSceneHost? candidate = null, replaced = null; var mounted = false;
                try
                {
                    // The same already-authorised in-memory draft is compiled on a retained
                    // finite CPU task. Only installed compiler identity is read; no project IO.
                    var compilation = await original.AwaitAsync(Task.Run(() =>
                        DeveloperCuiDraftPreviewCompiler.Compile(path, text, token), token)).ConfigureAwait(false);
                    Task<CuiSceneAvailability>? show = null;
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                        { _status = "The draft changed. Preview it again."; return; }
                        _cuiPreviewAttempt = compilation;
                        _cuiPreviewAttemptTab = tabId; _cuiPreviewAttemptRevision = revision; _cuiPreviewAttemptText = text;
                        if (!compilation.Succeeded || compilation.Document is null)
                        { _status = _cuiPreviewRuntimeStatus = "This draft could not be previewed. Check Problems for the reported error."; RevealCuiPreviewProblems(); return; }
                        if (_cuiPreviewScenes.Count >= MaximumPreviewScenes)
                            throw new InvalidOperationException("Some previews are still closing. Wait before previewing again.");
                        var acquired = new CuiSceneHost { IsHitTestVisible = false, Focusable = false };
                        candidate = acquired;
                        _cuiPreviewScenes.Add(acquired); // Retain before readiness/native callbacks.
                        show = InvokeOriginalSource(() => acquired.ShowAsync(new("dev.project-workbench", "Static draft preview", "Dev draft preview",
                            compilation.Document, EmptyPreviewPorts.Instance, EmptyPreviewPorts.Instance, _readiness)
                        { IsPublicationCurrent = () => IsCurrent(generation) }, token));
                    }).ConfigureAwait(false);
                    if (show is not null && candidate is not null)
                    {
                        var admitted = candidate;
                        var availability = await original.AwaitAsync(show).ConfigureAwait(false);
                        await PublishAsync(original, () =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            { _status = "The draft changed. The previous preview is unchanged."; return; }
                            if (availability.State != CuiSceneAvailabilityState.Ready || admitted.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
                            {
                                _status = _cuiPreviewRuntimeStatus = "Preview is unavailable. The previous preview is unchanged.";
                                var diagnostics = compilation.Diagnostics.Concat(admitted.Diagnostics).ToList();
                                if (availability.State != CuiSceneAvailabilityState.Ready)
                                    diagnostics.Add(new("DEVCP006", CuiDiagnosticSeverity.Error, availability.Code + ": " + availability.Message, CuiSourceSpan.At(path, 1, 1)));
                                _cuiPreviewAttempt = compilation with { Document = null, Diagnostics = diagnostics.ToArray() };
                                RevealCuiPreviewProblems();
                                return;
                            }
                            // The candidate is genuinely compiled/admitted and has finished its
                            // actual readiness/native load before replacing the retained scene.
                            var previousContent = slot.Content;
                            try { slot.Content = admitted; }
                            catch (Exception publication)
                            {
                                try { slot.Content = previousContent; }
                                catch (Exception restoration) { throw new AggregateException("Preview publication and prior-scene restoration failed.", publication, restoration); }
                                throw;
                            }
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            {
                                slot.Content = previousContent;
                                _status = "The draft changed. The previous preview is unchanged."; return;
                            }
                            replaced = _cuiPreviewHost;
                            _cuiPreviewHost = admitted; _cuiPreviewLastValid = compilation;
                            _cuiPreviewTab = tabId; _cuiPreviewDraftRevision = revision; _cuiPreviewText = text;
                            _cuiPreviewRuntimeStatus = "Preview updated.";
                            mounted = true; _status = "Preview updated.";
                        }).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    try { await PublishAsync(original, () => _status = _cuiPreviewRuntimeStatus = "Preview failed: " + error.Message).ConfigureAwait(false); }
                    catch (Exception publication) { original.Retain(publication); }
                }
                finally
                {
                    foreach (var host in new[] { mounted ? null : candidate, replaced }.OfType<CuiSceneHost>())
                    {
                        try
                        {
                            var close = InvokeOriginalSource(host.CloseOriginalAsync);
                            await original.AwaitAsync(close).ConfigureAwait(false);
                            lock (_gate) _cuiPreviewScenes.Remove(host);
                        }
                        catch (Exception error) { original.Retain(error); }
                    }
                    lock (_gate)
                    {
                        _cuiLiveReload!.ApplyBuildResult(intent.AttemptId!.Value, new(intent.BuildRevision!.Value, mounted, []));
                        _pending = false;
                    }
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch
        {
            lock (_gate) { _cuiLiveReload!.CancelBuild(intent.AttemptId!.Value); _pending = false; }
            throw;
        }
    }

    private async Task CloseCuiPreviewScenesAsync()
    {
        CuiSceneHost[] scenes; lock (_gate) scenes = _cuiPreviewScenes.ToArray();
        var errors = new List<Exception>();
        foreach (var host in scenes)
        {
            Task? close = null;
            try { close = InvokeOriginalSource(host.CloseOriginalAsync); }
            catch (Exception error) { errors.Add(error); }
            if (close is null) continue;
            try { await close.ConfigureAwait(false); lock (_gate) _cuiPreviewScenes.Remove(host); }
            catch (Exception error) { errors.Add(close.Exception ?? error); }
        }
        if (errors.Count != 0) throw new AggregateException("Compiled preview scenes did not drain cleanly.", errors);
    }

    private sealed class EmptyPreviewPorts : ICuiBindingContext, ICuiActionDispatcher
    {
        public static EmptyPreviewPorts Instance { get; } = new();
        public bool TryGetValue(string path, out object? value) { value = null; return false; }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new NotSupportedException("Static draft preview never dispatches application actions."));
    }
}
