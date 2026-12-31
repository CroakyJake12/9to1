using Avalonia.Input;
using HavenOS.Files;
using System.Runtime.ExceptionServices;

namespace HavenOS.Apps.Canvas;

/// <summary>Collects real native input against the displayed canonical viewport. The callback must request
/// the owning Home operation; this controller never mutates the document or grants storage access.</summary>
public sealed class CanvasNativeInkInput : IDisposable
{
    private readonly CanvasNativeViewport _viewport;
    private readonly CanvasRnoteDocument _document;
    private readonly CanvasToolState _tools;
    private readonly HostedItemId _fileId;
    private readonly FilesRevisionId _filesRevision;
    private readonly Guid _expectedStoreId;
    private readonly Func<bool> _isAvailable;
    private readonly Func<CanvasStrokeWriteIntent, CancellationToken, Task> _requestOperation;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CanvasOriginalWorkOwner _originalWork = new();
    private readonly List<RnotePointerSample> _samples = [];
    private readonly List<Exception> _releaseErrors = [];
    private IPointer? _pointer;
    private (Guid ArtifactId, Guid RevisionId)? _captured;
    private CanvasRnoteInkStyle? _style;
    private bool _retiring;
    private bool _disposed, _submitting, _submitted, _releasing;
    public event EventHandler? Changed;
    public string Status { get; private set; } = "Pen input: native pressure and tilt when available; mouse and touch use pressure 0.5.";
    internal bool StageUntilSave { get; init; }
    public bool IsCapturing => _pointer is not null;
    public bool HasSubmittedStroke => _submitted;

    public CanvasNativeInkInput(CanvasNativeViewport viewport, CanvasRnoteDocument document, CanvasToolState tools,
        HostedItemId fileId, FilesRevisionId filesRevision, Func<bool> isAvailable,
        Func<CanvasStrokeWriteIntent, CancellationToken, Task> requestOperation,Guid expectedStoreId=default)
    {
        if (fileId.Value == Guid.Empty || filesRevision.Value == Guid.Empty)
            throw new ArgumentException("Native ink input requires the exact displayed Files revision.");
        _viewport = viewport; _document = document; _tools = tools; _fileId = fileId; _filesRevision = filesRevision;
        _expectedStoreId=expectedStoreId;_isAvailable = isAvailable; _requestOperation = requestOperation;
        viewport.PointerPressed += Pressed;
        viewport.PointerMoved += Moved;
        viewport.PointerReleased += Released;
        viewport.PointerCaptureLost += CaptureLost;
        viewport.DetachedFromVisualTree += Detached;
        tools.Changed += ToolChanged;
        viewport.ViewChanged += ViewChanged;
    }

    private bool Inserting => StageUntilSave && _tools.Selected == CanvasPrimaryTool.Insert;
    private bool CanCapture => !_retiring && !_disposed && !_submitting && !_submitted &&
        (_tools.Selected == CanvasPrimaryTool.Pen || Inserting) && _tools.Capability(_tools.Selected).Available &&
        (_style is null || _style.Kind == (Inserting ? _tools.ShapeKind : _tools.InkStyle.Kind)) && _isAvailable();
    private void Pressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.Handled || !CanCapture || _pointer is not null) return;
        var point = args.GetCurrentPoint(_viewport);
        if (!point.Properties.IsLeftButtonPressed || point.Properties.IsEraser || _viewport.ToDocumentPoint(point.Position) is not { } position) return;
        _captured = _document.Identity;
        _style = Inserting ? _tools.InkStyle with { Kind = _tools.ShapeKind } : _tools.InkStyle;
        if (_style.TextureSeed.HasValue)
            _style = _style with { TextureSeed = (uint)Random.Shared.NextInt64(1L << 32) };
        _pointer = args.Pointer;
        _samples.Clear();
        _viewport.Aids.BeginPen(position);
        if (!Add(position.X, position.Y, point.Properties, args.Pointer.Type)) return;
        args.Pointer.Capture(_viewport);
        args.PreventGestureRecognition();
        _viewport.InkDraft.Preview(_samples, _style);
        Status = "Drawing…";
        Changed?.Invoke(this, EventArgs.Empty); args.Handled = true;
    }
    private void Moved(object? sender, PointerEventArgs args)
    {
        if (_pointer != args.Pointer) return;
        if (!CanCapture) { CancelCapture("Pen input is no longer available."); return; }
        foreach (var point in args.GetIntermediatePoints(_viewport))
        {
            if (_viewport.ToDocumentPoint(point.Position) is not { } position)
            { CancelCapture("The stroke left the displayed document bounds; no change was submitted."); return; }
            if (!Add(position.X, position.Y, point.Properties, args.Pointer.Type)) return;
        }
        if (_style is not null) _viewport.InkDraft.Preview(_samples, _style);
        args.Handled = true;
    }
    private void Released(object? sender, PointerReleasedEventArgs args)
    {
        if (_disposed || _retiring || _pointer != args.Pointer) return;
        var queued = false;
        try
        {
            if (!CanCapture || _captured is null || _style is null) { CancelCapture("Pen input is no longer available."); return; }
            var point = args.GetCurrentPoint(_viewport);
            if (_viewport.ToDocumentPoint(point.Position) is not { } position || !Add(position.X, position.Y, point.Properties, args.Pointer.Type))
            { CancelCapture("The stroke ended outside the displayed document; no change was submitted."); return; }
            var current = _document.Identity;
            if (current.ArtifactId != _captured.Value.ArtifactId || current.RevisionId != _captured.Value.RevisionId)
            { CancelCapture("The Canvas revision changed during input. Reopen its current revision."); return; }
            if (Inserting && (_samples.Count != 2 || !CanvasShapeOutline.HasExtent(_style.Kind, _samples[0], _samples[1])))
            { CancelCapture("Drag to give the shape a size."); return; }
            var intent = _expectedStoreId==Guid.Empty
                ? CanvasStrokeWriteIntent.Capture(_fileId,_filesRevision,_captured.Value.ArtifactId,_captured.Value.RevisionId,Guid.NewGuid(),_samples,_style)
                : CanvasStrokeWriteIntent.Capture(_fileId,_filesRevision,_captured.Value.ArtifactId,_captured.Value.RevisionId,Guid.NewGuid(),_expectedStoreId,_samples,_style);
            if (StageUntilSave)
            {
                _viewport.InkDraft.Preview(_samples, _style);
                _viewport.InkDraft.Stage(intent);
                Status = "Unsaved changes";
                return;
            }
            // Native MouseUp clears capture immediately after this event. Finish the exact
            // immutable intent now; no native event args or mutable samples cross the queue.
            _submitting = true; _submitted = true;
            ReleaseCapture(); ClearCapturedInput();
            if (_disposed || _retiring || _lifetime.IsCancellationRequested) return;
            Status = "Review this captured stroke in Home.";
            var actual = _originalWork.RunOriginalAsync(token => SubmitCapturedOriginalAsync(intent, token), _lifetime.Token);
            queued = true;
            _ = ObserveReleasedAsync(actual);
        }
        catch (Exception error)
        {
            // These synchronous input/cleanup failures have no acquired source Task. Retain
            // their exact identities for independent cleanup instead of fabricating a task.
            RetainReleaseFailure(error);
            Status = "Canvas input could not finish this stroke. " + error.Message;
        }
        finally
        {
            try { ReleaseCapture(); } catch (Exception error) { RetainReleaseFailure(error); }
            ClearCapturedInput();
            if (!queued) _submitting = false;
            args.Handled = true;
            NotifyReleased();
        }
    }
    private async Task ObserveReleasedAsync(Task actual)
    { try { await actual; } catch { /* The SAME failed source remains retained and joined. */ } }
    private async Task SubmitCapturedOriginalAsync(CanvasStrokeWriteIntent intent, CancellationToken originalToken)
    {
        var requestStarted = false;
        try
        {
            if (_disposed || _retiring || originalToken.IsCancellationRequested || _lifetime.IsCancellationRequested) return;
            // HasSubmittedStroke deliberately closes the surface's Pen capability. Check the
            // underlying source and captured revision here, not that self-denying capability.
            if (_tools.Selected != CanvasPrimaryTool.Pen || !_isAvailable())
            { Status = "Pen input is no longer available; no stroke request was issued."; return; }
            if (_document.Identity != (intent.ArtifactId, intent.ExpectedArtifactRevision))
            { Status = "The Canvas revision changed before submission. Reopen its current revision."; return; }
            // Availability observers may synchronously retire the owner or change tools.
            // Recheck those local predicates without invoking the external observer again.
            if (_disposed || _retiring || originalToken.IsCancellationRequested || _lifetime.IsCancellationRequested) return;
            if (_tools.Selected != CanvasPrimaryTool.Pen)
            { Status = "Pen input is no longer available; no stroke request was issued."; return; }
            requestStarted = true;
            var actual = _requestOperation(intent, originalToken)
                ?? throw new InvalidOperationException("The Canvas stroke request supplied no original Task.");
            await _originalWork.ObserveOriginalAsync(actual);
            if (!_disposed && !_retiring)
                Status = "The stroke request was submitted. The owning transaction determines its committed revision.";
        }
        catch (Exception error)
        {
            // A callback may already have created durable Home state. Keep the one-shot
            // latch, and never replace its acquired Task or automatically submit again.
            Status = requestStarted
                ? "Check Home for this stroke request before trying again. " + error.Message
                : "The captured stroke could not be submitted. " + error.Message;
            throw;
        }
        finally { _submitting = false; NotifyReleased(); }
    }
    private void ClearCapturedInput()
    { _viewport.Aids.EndPen(); _viewport.InkDraft.ClearPreview(); _samples.Clear(); _captured = null; _style = null; }
    private void RetainReleaseFailure(Exception error)
    { if (!_releaseErrors.Any(existing => ReferenceEquals(existing, error))) _releaseErrors.Add(error); }
    private void NotifyReleased()
    { try { Changed?.Invoke(this, EventArgs.Empty); } catch (Exception error) { RetainReleaseFailure(error); } }
    private bool Add(double x, double y, PointerPointProperties properties, PointerType type)
    {
        if (StageUntilSave && !_viewport.InkDraft.Fits(Inserting ? 2 : _samples.Count + 1))
        {
            CancelCapture("Save your current strokes before drawing more.");
            return false;
        }
        if (_samples.Count >= RnoteCanvasEngine.MaximumStrokeSamples)
        { CancelCapture("This stroke exceeds the supported sample count; no partial stroke was submitted."); return false; }
        var pen = type == PointerType.Pen;
        var constrained = _viewport.Aids.Constrain(new(x, y));
        var sample = new RnotePointerSample(constrained.X, constrained.Y, pen ? properties.Pressure : 0.5,
            pen ? properties.XTilt : 0, pen ? properties.YTilt : 0);
        if (!sample.IsValid) { CancelCapture("The device returned invalid pen data; no change was submitted."); return false; }
        if (Inserting && _samples.Count == 2) _samples[1] = sample;
        else _samples.Add(sample);
        return true;
    }
    private void ReleaseCapture()
    {
        var pointer = _pointer; _pointer = null;
        _releasing = true;
        try { pointer?.Capture(null); }
        finally { _releasing = false; }
    }
    private void CancelCapture(string reason)
    { ReleaseCapture(); ClearCapturedInput(); Status = reason; Changed?.Invoke(this, EventArgs.Empty); }
    private void CaptureLost(object? sender, PointerCaptureLostEventArgs args)
    { if (!_releasing && _pointer is not null) CancelCapture("Native pointer capture ended; no change was submitted."); }
    private void ToolChanged(object? sender, EventArgs args)
    { if (_pointer is not null && !CanCapture) CancelCapture("The selected tool changed; no stroke was submitted."); }
    private void ViewChanged(object? sender, EventArgs args)
    { if (_pointer is not null) CancelCapture("The Canvas view changed; no stroke was submitted."); }
    private void Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
    { if (_pointer is not null) CancelCapture("The Canvas surface was closed; no stroke was submitted."); }
    public Task CloseAndDrainAsync()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            return Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(CloseAndDrainAsync);
        _retiring = true;
        return _originalWork.CloseAndDrainAsync(() => { DisposeOriginal(); return Task.CompletedTask; });
    }
    public void Dispose() { _ = CloseAndDrainAsync(); }
    private void DisposeOriginal()
    {
        if (_disposed) return; _disposed = true;
        var errors = new List<Exception>();
        Attempt(_lifetime.Cancel);
        Attempt(ReleaseCapture); ClearCapturedInput(); _submitting = false; Status = "Canvas input closed.";
        Attempt(() => _viewport.PointerPressed -= Pressed);
        Attempt(() => _viewport.PointerMoved -= Moved);
        Attempt(() => _viewport.PointerReleased -= Released);
        Attempt(() => _viewport.PointerCaptureLost -= CaptureLost);
        Attempt(() => _viewport.DetachedFromVisualTree -= Detached);
        Attempt(() => _tools.Changed -= ToolChanged);
        Attempt(() => _viewport.ViewChanged -= ViewChanged);
        Attempt(() => Changed?.Invoke(this, EventArgs.Empty));
        Attempt(_lifetime.Dispose);
        foreach (var error in _releaseErrors) Add(error);
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count != 0) throw new AggregateException("Canvas native input and cleanup did not drain successfully.", errors);

        void Attempt(Action cleanup)
        { try { cleanup(); } catch (Exception error) { Add(error); } }
        void Add(Exception error)
        { if (!errors.Any(existing => ReferenceEquals(existing, error))) errors.Add(error); }
    }
}
