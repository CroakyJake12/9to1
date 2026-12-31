using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using System.Collections.Frozen;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace HavenOS.Apps.Canvas;

/// <summary>Shared low-level native input/rendering adapter. CUI owns tools and layout; the app's
/// callback owns insertion, permission, CAS, undo and save. No Canvas document or store is opened.</summary>
public sealed class CanvasSharedInkInput : Control, IDisposable
{
    private readonly HomeProductivityEngine _engine;
    private readonly Func<CanvasSharedInkOwnerSnapshot?> _captureOwner;
    private readonly Func<CanvasSharedInkStrokeRequest, CancellationToken, ValueTask<CanvasSharedInkCommitResult>> _commitOwner;
    private readonly CancellationTokenSource _lifetime;
    private readonly List<RnotePointerSample> _samples = [];
    private const string NativeLibraryUnavailableStatus =
        "Drawing is unavailable: the native drawing library could not be loaded.";
    private HomeProductivityCuiObjectSession? _rendered;
    private CanvasSharedInkScene? _scene;
    /// <summary>Retained for existing page hosts. All shared drawing layers now render transparently.</summary>
    public bool TransparentPage { get; init; } = true;
    private CanvasSharedInkOwnerSnapshot? _shown, _captured;
    private IPointer? _pointer;
    private CanvasRnoteInkStyle _style = CanvasRnoteInkStyle.Default;
    private CanvasRnoteInkStyle? _capturedStyle;
    private bool _documentCoordinates, _eraseMode, _eraserEnabled, _capturedErase;
    private double _eraserWidth = 12;
    private sealed record ViewStamp(bool DocumentCoordinates, Size Bounds, Point? Origin, Point? BasisX, Point? BasisY, double Scale, Size? Viewport, IReadOnlyList<ClipStamp> Clips);
    private sealed record ClipStamp(Size Bounds, Point? Origin, Point? BasisX, Point? BasisY, bool ClipsBounds, Rect? GeometryBounds);
    private sealed record CompletedGesture(CanvasSharedInkStrokeRequest Request, IReadOnlyList<JsonElement> Proposed, ViewStamp View);
    private sealed record ReleaseCompletion(CompletedGesture? Gesture, string? Notice, Exception? Failure);
    private ViewStamp? _capturedView;
    /// <summary>Explicit page transform: one saved document unit is one local DIP.
    /// Bounds/scroll/DPI changes cancel capture, never rescale canonical coordinates.</summary>
    public bool DocumentCoordinates
    {
        get => _documentCoordinates;
        set { Dispatcher.UIThread.VerifyAccess(); if (_documentCoordinates == value) return; CancelCapture(); _documentCoordinates = value; InvalidateVisual(); }
    }
    public bool EraserEnabled
    {
        get => _eraserEnabled;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_eraserEnabled == value) return;
            _eraserEnabled = value;
            if (!value && _capturedErase) CancelCapture();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Returning to Text can hide this overlay without replacing its owner or
        // changing Pen mode. Withdraw an unfinished gesture immediately, even if
        // the drawing tool is re-enabled before the native pointer is released.
        if (_pointer is not null && change.Property == IsHitTestVisibleProperty && !IsHitTestVisible)
            CancelCapture();
    }
    public bool EraseMode
    {
        get => _eraseMode;
        set { Dispatcher.UIThread.VerifyAccess(); if (_eraseMode == value) return; CancelCapture(); _eraseMode = value; }
    }
    public double EraserWidth
    {
        get => _eraserWidth;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!double.IsFinite(value) || value is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(value));
            if (_eraserWidth == value) return; CancelCapture(); _eraserWidth = value;
        }
    }
    private ViewStamp CurrentView()
    {
        var root = TopLevel.GetTopLevel(this);
        var clips = new List<ClipStamp>();
        foreach (var control in this.GetVisualAncestors().OfType<Control>().Prepend(this))
        {
            if (DocumentCoordinates && control.Clip is not null && control.Clip is not RectangleGeometry)
                throw new NotSupportedException("Page ink capture requires a supported rectangular clip; original ink is retained.");
            if (control.ClipToBounds || control.Clip is not null)
                clips.Add(new(control.Bounds.Size, root is null ? null : control.TranslatePoint(default, root),
                    root is null ? null : control.TranslatePoint(new(1, 0), root), root is null ? null : control.TranslatePoint(new(0, 1), root),
                    control.ClipToBounds, control.Clip?.Bounds));
        }
        return new(DocumentCoordinates, Bounds.Size, root is null ? null : this.TranslatePoint(default, root),
            root is null ? null : this.TranslatePoint(new(1, 0), root), root is null ? null : this.TranslatePoint(new(0, 1), root),
            root?.RenderScaling ?? 1, root?.ClientSize, clips);
    }
    private static bool SameView(ViewStamp left, ViewStamp right) => left.DocumentCoordinates == right.DocumentCoordinates &&
        left.Bounds == right.Bounds && left.Origin == right.Origin &&
        left.BasisX == right.BasisX && left.BasisY == right.BasisY && left.Scale == right.Scale && left.Viewport == right.Viewport && left.Clips.SequenceEqual(right.Clips);

    private Task? _submission, _close;
    private readonly CanvasSharedInkSubmissionLedger _originalSubmissions = new();
    private bool _paintPreparedScene = true;
    private CanvasSharedInkOwnerSnapshot? _failedOwner;
    private bool _disposed, _releasing, _submitting, _retiring;
    public event EventHandler? Changed;
    public bool CanDraw { get; private set; }
    public string Status { get; private set; } = "The shared drawing renderer has not started.";
    public Exception? LastError { get; private set; }
    public Task? PendingSubmission => _submission;
    /// <summary>Control-owned submissions. Their returned owner observations are also retained
    /// by the same ledger and independently joined, without changing this command inventory.</summary>
    public IReadOnlyList<Task> OriginalSubmissions => _originalSubmissions.Originals;
    /// <summary>False when the owning ordered scene already paints this exact canonical ink below the input overlay.</summary>
    public bool PaintPreparedScene
    {
        get => _paintPreparedScene;
        set { Dispatcher.UIThread.VerifyAccess(); _paintPreparedScene = value; InvalidateVisual(); }
    }
    public IReadOnlyList<string> RetainedUnsupportedProperties => _scene?.Rendered.RetainedUnsupportedProperties ?? [];
    public CanvasRnoteInkStyle Style
    {
        get => _style;
        set { Dispatcher.UIThread.VerifyAccess(); _style = value ?? throw new ArgumentNullException(nameof(value)); CancelCapture(); Changed?.Invoke(this, EventArgs.Empty); }
    }

    public CanvasSharedInkInput(HomeProductivityEngine engine, Func<CanvasSharedInkOwnerSnapshot?> captureOwner,
        Func<CanvasSharedInkStrokeRequest, CancellationToken, ValueTask<CanvasSharedInkCommitResult>> commitOwner,
        CancellationToken lifetime = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _captureOwner = captureOwner ?? throw new ArgumentNullException(nameof(captureOwner));
        _commitOwner = commitOwner ?? throw new ArgumentNullException(nameof(commitOwner));
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Focusable = true; ClipToBounds = true;
        PointerPressed += Pressed; PointerMoved += Moved; PointerReleased += Released;
        PointerCaptureLost += CaptureLost; DetachedFromVisualTree += Detached;
        _lifetime.Token.Register(() => Dispatcher.UIThread.Post(() => { if (!_disposed) { CancelCapture(); CanDraw = false; } }));
    }

    /// <summary>Observe only an actual failed render of this exact current native
    /// owner, not general drawing readiness or a stale failure from another page.
    /// The original loader exception stays retained and an explicit Refresh can retry.</summary>
    public bool TryGetCurrentMissingNativeLibraryFailure(out string status)
    {
        Dispatcher.UIThread.VerifyAccess();
        status = string.Empty;
        if (_disposed || _retiring || _lifetime.IsCancellationRequested || CanDraw ||
            _failedOwner is not { } failed || LastError is not DllNotFoundException error)
            return false;
        // The same original owner observation used for pointer admission includes
        // the actual logical dimensions, revision, layer and retained bundles.
        // Its callback can synchronously retire or change this input.
        if (!Current(failed, null) || CanDraw ||
            !ReferenceEquals(_failedOwner, failed) || !ReferenceEquals(LastError, error))
            return false;
        status = NativeLibraryUnavailableStatus;
        return true;
    }

    public bool Refresh() => Refresh(retryFailedRender: false);
    public bool Refresh(bool retryFailedRender)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _retiring || _lifetime.IsCancellationRequested) return false;
        HomeProductivityCuiObjectSession? next = null;
        CanvasSharedInkOwnerSnapshot? rendering = null;
        try
        {
            var owner = _captureOwner();
            if (owner is null) { Clear("Open a current drawing to use the pen."); return false; }
            var captured = CanvasSharedInkStrokeFactory.Snapshot(_engine, owner);
            if (!retryFailedRender && _failedOwner is not null && CanvasSharedInkStrokeFactory.SameOwner(_failedOwner, captured)) return false;
            rendering = captured;
            if (_shown is not null && _rendered is not null && CanvasSharedInkStrokeFactory.SameOwner(_shown, captured))
            { CanDraw = !_submitting; return CanDraw; }
            CancelCapture();
            var scene = CanvasSharedInkStrokeFactory.RenderScene(_engine, captured.Context, captured.LayerId, captured.Bundles);
            next = new HomeProductivityCuiObjectSession(scene.Rendered, captured.LayerId);
            if (!Current(captured)) { Clear("The drawing changed while its renderer was preparing. Refresh it."); return false; }
            var old = _rendered; _rendered = next; next = null; _scene = scene; _shown = captured;
            CanDraw = !_submitting; LastError = null; _failedOwner = null;
            Status = "Draw with pen, mouse or touch. Release to add a stroke; Undo restores the previous drawing." +
                (scene.Rendered.RetainedUnsupportedProperties.Count == 0 ? "" : " Some drawing properties are retained but cannot be displayed here.");
            old?.Dispose(); InvalidateVisual(); Changed?.Invoke(this, EventArgs.Empty); return CanDraw;
        }
        catch (Exception error)
        {
            LastError = error; _failedOwner = rendering;
            // Keep the original loader exception for diagnostics, not the list
            // of native library search paths in the user-facing drawing status.
            Clear(error is DllNotFoundException
                ? NativeLibraryUnavailableStatus
                : "Drawing is unavailable: " + error.Message);
            return false;
        }
        finally { next?.Dispose(); }
    }

    /// <summary>The same cached donor raster and native bounds; borrowed until the next refresh/dispose.</summary>
    public bool TryBorrowScene(out IImage? image, out Rect logicalBounds)
    {
        Dispatcher.UIThread.VerifyAccess(); image = null; logicalBounds = default;
        if (_disposed || _rendered is null || _scene is not { IsEmpty: false } scene || _shown is null || !Current(_shown)) return false;
        image = _rendered.BorrowRasterImage(); logicalBounds = new(scene.X, scene.Y, scene.Width, scene.Height); return true;
    }

    /// <summary>Use the native Canvas feedback path between pointer events. The draft
    /// has no document identity and is never used as the committed scene.</summary>
    public bool LivePreview { get; init; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // Avalonia draw-list hit testing needs a full-bounds drawing even before the first stroke.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        // Only already prepared native output is painted. No parsing, loading or engine work occurs here.
        if (PaintPreparedScene && _rendered != null && _shown != null && _scene is { IsEmpty: false } scene)
        {
            var image = _rendered.BorrowRasterImage();
            var destination = DocumentCoordinates ? new Rect(scene.X, scene.Y, scene.Width, scene.Height) :
                new Rect(scene.X / _shown.LogicalWidth * Bounds.Width, scene.Y / _shown.LogicalHeight * Bounds.Height,
                    scene.Width / _shown.LogicalWidth * Bounds.Width, scene.Height / _shown.LogicalHeight * Bounds.Height);
            context.DrawImage(image, new Rect(image.Size), destination);
        }
        if (!LivePreview || _samples.Count == 0 || _captured is not { } frame ||
            _capturedStyle is not { } style || _disposed || _retiring) return;
        using var transform = context.PushTransform(DocumentCoordinates ? Matrix.Identity :
            Matrix.CreateScale(Bounds.Width / frame.LogicalWidth, Bounds.Height / frame.LogicalHeight));
        if (_capturedErase)
        {
            var tip = _samples[^1];
            var centre = new Point(tip.X, tip.Y);
            context.DrawEllipse(null, new Pen(Brushes.White, 3), centre, EraserWidth / 2, EraserWidth / 2);
            context.DrawEllipse(null, new Pen(Brushes.Black, 1), centre, EraserWidth / 2, EraserWidth / 2);
        }
        else if (CanvasNativeViewport.CanvasInkDraft.CreatePreview(_samples, style) is { } path)
            CanvasNativeViewport.CanvasInkDraft.Paint(context, path);
    }

    protected override Size MeasureOverride(Size availableSize) => DocumentCoordinates ? default : new(
        double.IsFinite(availableSize.Width) ? availableSize.Width : CanvasSharedInkStrokeFactory.LogicalWidth,
        double.IsFinite(availableSize.Height) ? availableSize.Height : CanvasSharedInkStrokeFactory.LogicalHeight);

    private bool Current(CanvasSharedInkOwnerSnapshot expected) => Current(expected, _capturedView);
    private bool Current(CanvasSharedInkOwnerSnapshot expected, ViewStamp? view)
    {
        if (_disposed || _retiring || _lifetime.IsCancellationRequested || view is not null && !SameView(view, CurrentView())) return false;
        var current = _captureOwner();
        // The real owner observer can synchronously retire this input or change its view.
        return !_disposed && !_retiring && !_lifetime.IsCancellationRequested &&
            (view is null || SameView(view, CurrentView())) && current is not null &&
            CanvasSharedInkStrokeFactory.SameOwner(expected, current);
    }

    private bool Add(Point position, PointerPointProperties properties, PointerType type)
    {
        if (_samples.Count >= CanvasSharedInkStrokeFactory.MaximumSamples || Bounds.Width <= 0 || Bounds.Height <= 0 ||
            position.X < 0 || position.Y < 0 || position.X > Bounds.Width || position.Y > Bounds.Height || Clip?.FillContains(position) == false)
        { CancelCapture(); Status = "The stroke exceeded the drawing bounds; no partial stroke was added."; return false; }
        var pen = type == PointerType.Pen;
        var logicalWidth = _captured?.LogicalWidth ?? _shown?.LogicalWidth ?? CanvasSharedInkStrokeFactory.LogicalWidth;
        var logicalHeight = _captured?.LogicalHeight ?? _shown?.LogicalHeight ?? CanvasSharedInkStrokeFactory.LogicalHeight;
        foreach (var ancestor in this.GetVisualAncestors().OfType<Control>().Where(control => control.ClipToBounds || control.Clip is not null))
        {
            if (this.TranslatePoint(position, ancestor) is not { } local ||
                ancestor.ClipToBounds && (local.X < 0 || local.Y < 0 || local.X > ancestor.Bounds.Width || local.Y > ancestor.Bounds.Height) ||
                ancestor.Clip?.FillContains(local) == false)
            { CancelCapture(); Status = "The gesture left the visible page; no partial operation was submitted."; return false; }
        }
        var x = DocumentCoordinates ? position.X : position.X / Bounds.Width * logicalWidth;
        var y = DocumentCoordinates ? position.Y : position.Y / Bounds.Height * logicalHeight;
        if (x > logicalWidth || y > logicalHeight) { CancelCapture(); Status = "The gesture left the saved page extent."; return false; }
        var sample = new RnotePointerSample(x, y,
            pen ? properties.Pressure : .5, pen ? properties.XTilt : 0, pen ? properties.YTilt : 0);
        if (!sample.IsValid) { CancelCapture(); Status = "The input device returned invalid pen data."; return false; }
        _samples.Add(sample);
        if (LivePreview) InvalidateVisual();
        return true;
    }

    private bool _selectOnPress;
    private Point? _selectionOrigin;

    /// <summary>The owner can select an embedded drawing on a mouse click.
    /// Moving the same pointer beyond the click threshold still draws.</summary>
    public void SelectOnThisPress() => _selectOnPress = true;

    private void Pressed(object? sender, PointerPressedEventArgs args)
    {
        var select = _selectOnPress;
        _selectOnPress = false;
        if (!CanDraw || _disposed || _retiring || _submitting || _pointer is not null || _shown is null || !IsEffectivelyEnabled || !IsHitTestVisible) return;
        try
        {
            if (!Current(_shown)) { Refresh(); return; }
            if (!IsEffectivelyEnabled || !IsHitTestVisible) return;
            var point = args.GetCurrentPoint(this);
            if ((!point.Properties.IsLeftButtonPressed && !point.Properties.IsEraser) || point.Properties.IsEraser && !EraserEnabled) return;
            _captured = _shown; _capturedStyle = _style; _capturedErase = EraserEnabled && (EraseMode || point.Properties.IsEraser);
            _capturedView = CurrentView(); _pointer = args.Pointer; _samples.Clear();
            _selectionOrigin = select ? point.Position : null;
            if (!Add(point.Position, point.Properties, args.Pointer.Type)) return;
            Focus(); args.Pointer.Capture(this); args.PreventGestureRecognition(); args.Handled = true;
        }
        catch (Exception error) { LastError = error; CancelCapture(); Clear("Drawing input is unavailable: " + error.Message); }
    }

    private void Moved(object? sender, PointerEventArgs args)
    {
        if (_pointer != args.Pointer) return;
        try
        {
            if (_captured is null || !Current(_captured) || _pointer != args.Pointer || !IsEffectivelyEnabled || !IsHitTestVisible) { CancelCapture(); return; }
            foreach (var point in args.GetIntermediatePoints(this))
            {
                if (_selectionOrigin is { } start && ((Vector)(point.Position - start)).Length > 3)
                    _selectionOrigin = null;
                if (!Add(point.Position, point.Properties, args.Pointer.Type)) return;
            }
            args.Handled = true;
        }
        catch (Exception error) { LastError = error; CancelCapture(); Clear("Drawing input is unavailable: " + error.Message); }
    }

    private void Released(object? sender, PointerReleasedEventArgs args)
    {
        if (_pointer != args.Pointer || _disposed || _retiring || _submitting) return;
        if (_selectionOrigin is { } start && ((Vector)(args.GetPosition(this) - start)).Length <= 3)
        {
            args.Handled = true;
            CancelCapture();
            return;
        }
        var completed = new TaskCompletionSource<ReleaseCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = _submission = SubmitAfterPublicationAsync(completed.Task);
        // Publish this same control-owned callback before synchronous owner/native preparation
        // can reenter close. The completion signal is input data, never an owner save receipt.
        _originalSubmissions.Observe(original); _submitting = true; CanDraw = false;
        ReleaseCompletion release;
        try { release = CaptureCompletedGesture(args); }
        catch (Exception error) { release = new(null, null, error); }
        try { CancelCapture(); }
        catch (Exception error)
        {
            release = release with { Failure = release.Failure is null ? error :
                _originalSubmissions.CombineOwnedFailures("Shared input preparation and capture cleanup failed.", [release.Failure, error]) };
        }
        args.Handled = true;
        completed.SetResult(release);
        _ = ObserveSubmissionAsync(original);
    }

    private ReleaseCompletion CaptureCompletedGesture(PointerReleasedEventArgs args)
    {
        var expected = _captured; var style = _capturedStyle; var view = _capturedView;
        var erase = _capturedErase; var width = EraserWidth;
        if (expected is null || style is null || view is null || !Current(expected, view) ||
            _pointer != args.Pointer || !IsEffectivelyEnabled || !IsHitTestVisible) return new(null, null, null);
        var point = args.GetCurrentPoint(this);
        if (!Add(point.Position, point.Properties, args.Pointer.Type)) return new(null, null, null);
        // The shown JSON already has independent ownership. Freeze its collection surfaces too;
        // neither the later native capture loss nor a caller-owned list can retarget this value.
        expected = expected with
        {
            Context = expected.Context with
            {
                SelectedObjectIds = Array.AsReadOnly(expected.Context.SelectedObjectIds.ToArray()),
                SupportedObjectTypes = expected.Context.SupportedObjectTypes.ToFrozenSet(StringComparer.Ordinal)
            },
            Bundles = Array.AsReadOnly(expected.Bundles.ToArray())
        };
        CanvasSharedInkStrokeRequest request;
        IReadOnlyList<JsonElement> proposed;
        if (erase)
        {
            request = CanvasSharedInkStrokeFactory.CaptureWholeErase(_engine, expected, _samples, width);
            // The existing eraser factory owns its JSON and sample snapshots. Keep its fresh
            // expected collections read-only when passing the completed request to the owner.
            request = request with { Expected = expected };
            proposed = request.ReplacementBundles!;
            if (proposed.Count == expected.Bundles.Count && proposed.Zip(expected.Bundles).All(pair => JsonElement.DeepEquals(pair.First, pair.Second)))
                return new(null, "No stroke intersects this eraser gesture.", null);
        }
        else
        {
            var bundle = CanvasSharedInkStrokeFactory.Capture(_engine, expected.Context, expected.LayerId, _samples, style, expected.LogicalWidth, expected.LogicalHeight);
            request = new(expected, bundle);
            proposed = Array.AsReadOnly(expected.Bundles.Append(bundle).ToArray());
        }
        return new(new(request, proposed, view), null, null);
    }

    private async Task SubmitAfterPublicationAsync(Task<ReleaseCompletion> completed)
    {
        var failures = new List<Exception>();
        Exception? submissionFailure = null;
        Task<CanvasSharedInkCommitResult>? originalOwner = null;
        string? submissionNotice = null;
        var ownerInvoked = false;
        try
        {
            var release = await completed;
            if (release.Failure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
            submissionNotice = release.Notice;
            if (release.Gesture is not { } gesture) return;
            var request = gesture.Request; var expected = request.Expected;
            if (!Current(expected, gesture.View) || !IsEffectivelyEnabled) return;
            // Actual donor render/raster validation precedes owner insertion. Failure leaves canonical state intact.
            _ = CanvasSharedInkStrokeFactory.RenderScene(_engine, expected.Context, expected.LayerId, gesture.Proposed);
            if (!Current(expected, gesture.View)) { submissionNotice = "The owning drawing changed; this stroke was not added."; return; }
            Changed?.Invoke(this, EventArgs.Empty);
            if (!Current(expected, gesture.View) || !IsEffectivelyEnabled) return;
            _lifetime.Token.ThrowIfCancellationRequested();
            ownerInvoked = true;
            // Consume the returned ValueTask once. For a Task-backed callback this is the
            // exact original Task; otherwise it is its one observation adapter, not a save
            // receipt. Retain it independently before awaiting it or publishing its result.
            originalOwner = _commitOwner(request, _lifetime.Token).AsTask();
            _originalSubmissions.ObserveCallback(originalOwner);
            var result = await originalOwner;
            // An owner result is not reclassified as rollback if disposal follows the actual mutation.
            submissionNotice = result.Message;
            if (!result.Succeeded) submissionFailure = new InvalidOperationException(result.Code + ": " + result.Message);
        }
        catch (Exception error)
        {
            // await exposes only one cause of a multi-fault Task. Its actual Exception holds
            // every direct cause; preserve foreign aggregate objects rather than flattening them.
            submissionFailure = originalOwner?.Exception is { } group
                ? group.InnerExceptions.Count == 1 ? group.InnerExceptions[0]
                    : _originalSubmissions.CombineOwnedFailures("The original shared ink owner returned multiple failures.", group.InnerExceptions)
                : error;
            failures.Add(submissionFailure);
            submissionNotice = (ownerInvoked
                ? "The owner did not finish reporting this drawing operation. Inspect saved state before retrying. "
                : "The drawing operation was not submitted. ") + submissionFailure.Message;
        }
        finally
        {
            try { CancelCapture(); } catch (Exception error) { failures.Add(error); }
            _submitting = false;
            if (!_disposed && !_retiring && !_lifetime.IsCancellationRequested)
            {
                try { Refresh(); } catch (Exception error) { failures.Add(error); }
                if (submissionFailure is not null) LastError = submissionFailure;
                if (submissionNotice is not null) Status = submissionNotice;
                try { Changed?.Invoke(this, EventArgs.Empty); } catch (Exception error) { failures.Add(error); }
            }
            ThrowFailures("Shared ink submission and its final publication failed.", failures);
        }
    }

    private static async Task ObserveSubmissionAsync(Task task) { try { await task; } catch { /* Retained by PendingSubmission and LastError. */ } }
    private void ReleasePointer()
    {
        var pointer = _pointer; _pointer = null; _releasing = true;
        try { pointer?.Capture(null); } finally { _releasing = false; }
    }
    private void CancelCapture()
    {
        try { ReleasePointer(); }
        finally
        {
            if (LivePreview && _samples.Count != 0) InvalidateVisual();
            _selectionOrigin = null;
            _samples.Clear(); _captured = null; _capturedStyle = null; _capturedView = null; _capturedErase = false;
        }
    }
    private void CaptureLost(object? sender, PointerCaptureLostEventArgs args) { if (!_releasing) CancelCapture(); }
    private void Detached(object? sender, VisualTreeAttachmentEventArgs args) { CancelCapture(); }
    private void Clear(string status)
    {
        CancelCapture(); CanDraw = false; Status = status; _shown = null; _scene = null;
        var old = _rendered; _rendered = null; old?.Dispose(); InvalidateVisual(); Changed?.Invoke(this, EventArgs.Empty);
    }
    /// <summary>Retire ingress, join the exact original callback, then release only this view's resources.</summary>
    public Task CloseAndDrainAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_close is not null) return _close;
        _retiring = true; CanDraw = false;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _close = CloseAfterPublicationAsync(start.Task); start.SetResult(); return _close;
    }
    private async Task CloseAfterPublicationAsync(Task start)
    {
        await start;
        var failures = new List<Exception>();
        try { CancelCapture(); } catch (Exception error) { failures.Add(error); }
        try { await _originalSubmissions.DrainAsync(); } catch (Exception error) { failures.Add(error); }
        try { Dispose(); } catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException("Shared ink retirement retained original submission and cleanup failures.", failures);
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        if (_originalSubmissions.HasPending) throw new InvalidOperationException("The original shared ink submission must settle before disposal.");
        _disposed = true; CanDraw = false;
        var failures = new List<Exception>();
        Attempt(_lifetime.Cancel); Attempt(CancelCapture);
        Status = "Drawing closed."; _shown = null; _scene = null;
        var rendered = _rendered; _rendered = null;
        Attempt(() => rendered?.Dispose()); Attempt(InvalidateVisual);
        Attempt(() => Changed?.Invoke(this, EventArgs.Empty));
        Attempt(() => PointerPressed -= Pressed); Attempt(() => PointerMoved -= Moved); Attempt(() => PointerReleased -= Released);
        Attempt(() => PointerCaptureLost -= CaptureLost); Attempt(() => DetachedFromVisualTree -= Detached);
        Attempt(_lifetime.Dispose); Changed = null;
        ThrowFailures("Shared ink input resources did not all retire successfully.", failures);

        void Attempt(Action cleanup)
        { try { cleanup(); } catch (Exception error) { failures.Add(error); } }
    }
    private void ThrowFailures(string message, IEnumerable<Exception> failures)
    {
        var distinct = failures.Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
        if (distinct.Length == 1) ExceptionDispatchInfo.Capture(distinct[0]).Throw();
        if (distinct.Length != 0) throw _originalSubmissions.CombineOwnedFailures(message, distinct);
    }
}

/// <summary>Original task custody only. This does not emulate input, renderer readiness or artifact success.</summary>
internal sealed class CanvasSharedInkSubmissionLedger
{
    private readonly List<Task> _originals = [];
    private readonly List<Task> _callbacks = [];
    private readonly Dictionary<Exception, Exception[]> _ownedFailures = new(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<Task> Originals => _originals.AsReadOnly();
    public bool HasPending => _originals.Concat(_callbacks).Any(original => !original.IsCompleted);
    public void Observe(Task original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (_originals.Any(item => ReferenceEquals(item, original))) return;
        _originals.Add(original); _ = ObserveFailureAsync(original);
    }
    public void ObserveCallback(Task original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (_callbacks.Any(item => ReferenceEquals(item, original))) return;
        _callbacks.Add(original); _ = ObserveFailureAsync(original);
    }
    public AggregateException CombineOwnedFailures(string message, IEnumerable<Exception> causes)
    {
        var direct = causes.Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
        var group = new AggregateException(message, direct);
        _ownedFailures.Add(group, direct);
        return group;
    }
    private static async Task ObserveFailureAsync(Task original)
    { try { await original; } catch { /* The exact original remains retained for the final independent join. */ } }
    public async Task DrainAsync()
    {
        var failures = new List<Exception>();
        foreach (var original in _originals.ToArray()) await JoinAsync(original);
        // An already-published control callback can acquire its returned owner observation
        // after retirement starts. Join that final inventory after every control has settled.
        foreach (var original in _callbacks.ToArray()) await JoinAsync(original);
        if (failures.Count > 0) throw CombineOwnedFailures("Original shared ink submissions retained their failures.", failures);

        async Task JoinAsync(Task original)
        {
            try { await original; }
            catch (Exception error)
            {
                if (original.Exception is { } group)
                    foreach (var direct in group.InnerExceptions) Add(direct);
                else Add(error);
            }
        }
        void Add(Exception error)
        {
            if (_ownedFailures.TryGetValue(error, out var direct))
            { foreach (var cause in direct) Add(cause); return; }
            if (!failures.Any(value => ReferenceEquals(value, error))) failures.Add(error);
        }
    }
}
