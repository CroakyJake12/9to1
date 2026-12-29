using Avalonia.Input;
using System.Runtime.ExceptionServices;
namespace HavenOS.Apps.Canvas;

/// <summary>Real native pointer collection and accessible exact-key targeting. No document mutation or grants.</summary>
public sealed class CanvasNativeEraserInput : ICanvasEraserInput, IDisposable
{
    private readonly CanvasNativeViewport _viewport;
    private readonly CanvasRnoteDocument _document;
    private readonly CanvasToolState _tools;
    private readonly CanvasNativeEraserContext _context;
    private readonly CancellationTokenSource _lifetime=new();
    private readonly CanvasOriginalWorkOwner _originalWork = new();
    private readonly List<RnotePointerSample> _samples=[];
    private readonly List<Exception> _releaseErrors=[];
    private IPointer? _pointer;
    private CanvasEraserOptions? _capturedOptions;
    private (Guid ArtifactId,Guid RevisionId)? _captured;
    private Avalonia.Point _press;
    private CanvasStrokeSelectionSnapshot? _targets;
    private CanvasStrokeSelectionEntry? _target;
    private bool _retiring;
    private bool _disposed,_submitting,_submitted,_releasing;
    public event EventHandler? Changed;
    public string Status {get;private set;}="Choose Natural or Quick erasing, then review each change in Home.";
    public bool HasSubmittedOperation=>_submitted;
    // Selection and Quick Eraser keep separate transient chosen targets, but
    // both describe the same revision-bound native donor entries. A stale or
    // retired target can never re-enable the action.
    public bool HasTarget => !_retiring && !_disposed && _target is not null && _targets is { } snapshot &&
        _context.Identity == (snapshot.ArtifactId, snapshot.RevisionId) &&
        _document.Identity == (snapshot.ArtifactId, snapshot.RevisionId);
    public bool CanDeleteChosenTarget => HasTarget && _target!.CanDelete;
    public string TargetSummary => HasTarget ? _target!.Summary : "No stroke chosen";
    public bool CanCapture=>!_retiring&&!_disposed&&!_submitting&&!_submitted&&_tools.Selected==CanvasPrimaryTool.Eraser&&_tools.Capability(CanvasPrimaryTool.Eraser).Available&&_context.Capability(_document,_tools.EraserOptions).Available;
    public CanvasNativeEraserInput(CanvasNativeViewport viewport,CanvasRnoteDocument document,CanvasToolState tools,CanvasNativeEraserContext context)
    {
        if(document.Identity!=context.Identity) throw new InvalidDataException("Eraser context differs from displayed revision.");
        _viewport=viewport;_document=document;_tools=tools;_context=context;
        viewport.PointerPressed+=Pressed;viewport.PointerMoved+=Moved;viewport.PointerReleased+=Released;
        viewport.PointerCaptureLost+=CaptureLost;viewport.DetachedFromVisualTree+=Detached;
        viewport.ViewChanged+=ViewChanged;tools.Changed+=ToolChanged;
    }
    public void ChooseTarget(int direction)
    {
        if (!CanCapture || _tools.EraserOptions.Mode != CanvasEraserMode.Quick)
            throw new NotSupportedException("Choose Quick erasing on a writable mapped document.");
        // Preserve the stronger Quick capability gate above (all donor
        // identities, order, visibility and support). Only then borrow the
        // existing read-only selection projection of the exact revision.
        var identity = _context.Identity;
        if (_targets is not { } snapshot || (snapshot.ArtifactId, snapshot.RevisionId) != identity)
        {
            _target = null;
            snapshot = _document.CaptureStrokeSelection(identity.RevisionId);
            if ((snapshot.ArtifactId, snapshot.RevisionId) != identity)
                throw new InvalidOperationException("The Canvas revision changed before stroke targeting.");
            _targets = snapshot;
        }
        if (_document.Identity != identity || !CanCapture || _tools.EraserOptions.Mode != CanvasEraserMode.Quick)
            throw new NotSupportedException("The Quick eraser context changed; reopen the current revision.");
        _target = snapshot.Cycle(_target?.StrokeId, direction);
        Status = _target is null ? "There are no strokes to choose." : _target.Summary;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task RequestChosenTargetAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCapture || _tools.EraserOptions.Mode != CanvasEraserMode.Quick ||
            !HasTarget || _target is not { } target)
            throw new NotSupportedException("Choose an exact stroke first.");
        if (!target.CanDelete)
            throw new InvalidOperationException("The chosen item is locked or unavailable for deletion.");
        // Preserve the independently admitted original Home/Files edit
        // authority. The typed target observation alone grants no mutation.
        var intent = _context.CaptureTarget(target.StrokeId);
        await SubmitAsync(token => _context.RequestTarget(intent, token), cancellationToken);
    }
    private void Pressed(object? sender,PointerPressedEventArgs args)
    {
        if(!CanCapture || _pointer is not null)return;
        var point=args.GetCurrentPoint(_viewport);
        if(!point.Properties.IsLeftButtonPressed || _viewport.ToDocumentPoint(point.Position) is not {} position)return;
        _captured=_document.Identity;_capturedOptions=_tools.EraserOptions;_press=point.Position;
        _pointer=args.Pointer;_samples.Clear();
        if(!Add(position.X,position.Y,point.Properties,args.Pointer.Type))return;
        args.Pointer.Capture(_viewport);args.PreventGestureRecognition();args.Handled=true;
        Status="Eraser gesture captured locally. Release to review the change.";Changed?.Invoke(this,EventArgs.Empty);
    }
    private void Moved(object? sender,PointerEventArgs args)
    {
        if(_pointer!=args.Pointer)return;
        if(!StillCaptured()){Cancel("Eraser settings or document access changed; no request was submitted.");return;}
        foreach(var point in args.GetIntermediatePoints(_viewport))
        {
            if(_capturedOptions!.Mode==CanvasEraserMode.Quick && ((point.Position.X-_press.X)*(point.Position.X-_press.X)+(point.Position.Y-_press.Y)*(point.Position.Y-_press.Y))>64)
            {Cancel("Quick erasing requires a tap; no request was submitted.");return;}
            if(_viewport.ToDocumentPoint(point.Position) is not {} position){Cancel("The gesture left the displayed document; no request was submitted.");return;}
            if(!Add(position.X,position.Y,point.Properties,args.Pointer.Type))return;
        }
        args.Handled=true;
    }
    private void Released(object? sender, PointerReleasedEventArgs args)
    {
        if (_disposed || _retiring || _pointer != args.Pointer) return;
        var queued = false;
        try
        {
            if (!StillCaptured()) { Cancel("The eraser context changed; reopen the current revision."); return; }
            var options = _capturedOptions!;
            var identity = _captured!.Value;
            var point = args.GetCurrentPoint(_viewport);
            if (options.Mode == CanvasEraserMode.Quick &&
                ((point.Position.X-_press.X)*(point.Position.X-_press.X)+(point.Position.Y-_press.Y)*(point.Position.Y-_press.Y)) > 64)
            { Cancel("Quick erasing requires a tap; no request was submitted."); return; }
            if (_viewport.ToDocumentPoint(point.Position) is not { } position ||
                !Add(position.X, position.Y, point.Properties, args.Pointer.Type))
            { Cancel("The gesture ended outside the document; no request was submitted."); return; }
            Func<CancellationToken,Task> request;
            if (options.Mode == CanvasEraserMode.Quick)
            {
                var first = _samples[0]; var intent = _context.CaptureQuick(first.X, first.Y);
                request = token => _context.RequestQuick(intent, token);
            }
            else if (options.NaturalStyle == CanvasNaturalEraserStyle.PartialStroke)
            {
                var intent = _context.CapturePartial(_samples.ToArray(), options.Width);
                request = token => _context.RequestPartial(intent, token);
            }
            else
            {
                var intent = _context.CaptureWhole(_samples.ToArray(), options.Width);
                request = token => _context.RequestWhole(intent, token);
            }

            // Native MouseUp can clear pointer capture before a queued callback runs.
            // Freeze the exact owner request now, never queue mutable native event args.
            _submitting = true; _submitted = true;
            Release(); ClearCapturedInput();
            if (_disposed || _retiring || _lifetime.IsCancellationRequested) return;
            Status = "Review this exact eraser change in Home.";
            var actual = _originalWork.RunOriginalAsync(
                token => SubmitCapturedOriginalAsync(request, options, identity, token), _lifetime.Token);
            queued = true;
            _ = ObserveReleasedAsync(actual);
        }
        catch (Exception error)
        {
            RetainReleaseFailure(error);
            Status = "Canvas input could not finish this eraser gesture. " + error.Message;
        }
        finally
        {
            try { Release(); } catch (Exception error) { RetainReleaseFailure(error); }
            ClearCapturedInput();
            if (!queued) _submitting = false;
            args.Handled = true;
            NotifyReleased();
        }
    }
    private async Task ObserveReleasedAsync(Task actual)
    { try { await actual; } catch { /* The SAME failed source remains retained and joined. */ } }

    private async Task SubmitCapturedOriginalAsync(Func<CancellationToken,Task> request, CanvasEraserOptions options,
        (Guid ArtifactId, Guid RevisionId) identity, CancellationToken token)
    {
        var requestStarted = false;
        try
        {
            if (_disposed || _retiring || token.IsCancellationRequested || _lifetime.IsCancellationRequested) return;
            // The submission latch disables the UI tool's capability. Revalidate the original
            // owner and captured options directly, not that self-denying presentation state.
            if (_tools.Selected != CanvasPrimaryTool.Eraser || _document.Identity != identity ||
                !_context.Capability(_document, options).Available)
            { Status = "Eraser input is no longer available; no request was submitted."; return; }
            if (_disposed || _retiring || token.IsCancellationRequested || _lifetime.IsCancellationRequested) return;
            if (_tools.Selected != CanvasPrimaryTool.Eraser || _document.Identity != identity)
            { Status = "The eraser context changed; no request was submitted."; return; }
            requestStarted = true;
            var actual = request(token) ?? throw new InvalidOperationException("The Canvas eraser request supplied no original Task.");
            await _originalWork.ObserveOriginalAsync(actual);
            if (!_disposed && !_retiring)
                Status = "The eraser request was submitted. Home determines its committed revision.";
        }
        catch (Exception error)
        {
            Status = requestStarted ? "Check Home for this eraser request before trying again. " + error.Message
                : "The captured eraser gesture could not be submitted. " + error.Message;
            throw;
        }
        finally { _submitting = false; NotifyReleased(); }
    }
    private void ClearCapturedInput() { _samples.Clear(); _captured = null; _capturedOptions = null; }
    private void RetainReleaseFailure(Exception error)
    { if (!_releaseErrors.Any(existing => ReferenceEquals(existing, error))) _releaseErrors.Add(error); }
    private void NotifyReleased()
    { try { Changed?.Invoke(this, EventArgs.Empty); } catch (Exception error) { RetainReleaseFailure(error); } }
    public bool CanHistory(CanvasHistoryKind kind)=>!_retiring&&!_disposed&&!_submitting&&!_submitted&&_context.CanHistory(_document,kind);
    public Task RequestHistoryAsync(CanvasHistoryKind kind,CancellationToken token)
    {
        if(!CanHistory(kind))throw new NotSupportedException("This history operation is unavailable in the displayed revision.");
        var intent=_context.CaptureHistory(kind);
        return SubmitAsync(cancel=>_context.RequestHistory!(intent,cancel),token,requireEraser:false);
    }
    private Task SubmitAsync(Func<CancellationToken,Task> request,CancellationToken token,bool requireEraser=true)
        => _originalWork.RunOriginalAsync(actual => SubmitOriginalAsync(request, actual, requireEraser), token);
    private async Task SubmitOriginalAsync(Func<CancellationToken,Task> request,CancellationToken token,bool requireEraser)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,_lifetime.Token);
        if(requireEraser ? !CanCapture : _disposed||_submitting||_submitted||!_context.IsAvailable()||_document.Identity!=_context.Identity)throw new UnauthorizedAccessException("Eraser input is no longer writable.");
        _submitting=true;_submitted=true;Status="Review this exact eraser change in Home.";Changed?.Invoke(this,EventArgs.Empty);
        try {await _originalWork.ObserveOriginalAsync(request(linked.Token));Status="The eraser request was submitted. Home determines its committed revision.";}
        finally {_submitting=false;Changed?.Invoke(this,EventArgs.Empty);}
    }
    private bool StillCaptured()=>CanCapture&&_captured==_document.Identity&&_capturedOptions==_tools.EraserOptions;
    private bool Add(double x,double y,PointerPointProperties properties,PointerType type)
    {
        if(_samples.Count==RnoteCanvasEngine.MaximumStrokeSamples){Cancel("The gesture exceeds its sample limit; no partial request was submitted.");return false;}
        var sample=new RnotePointerSample(x,y,type==PointerType.Pen ? properties.Pressure : .5,type==PointerType.Pen ? properties.XTilt : 0,type==PointerType.Pen ? properties.YTilt : 0);
        if(!sample.IsValid){Cancel("The device returned invalid input; no request was submitted.");return false;}
        _samples.Add(sample);return true;
    }
    private void Release(){var pointer=_pointer;_pointer=null;_releasing=true;try{pointer?.Capture(null);}finally{_releasing=false;}}
    private void Cancel(string reason){Release();_samples.Clear();_captured=null;_capturedOptions=null;Status=reason;Changed?.Invoke(this,EventArgs.Empty);}
    private void CaptureLost(object? sender,PointerCaptureLostEventArgs args){if(!_releasing&&_pointer is not null)Cancel("Pointer capture ended; no request was submitted.");}
    private void ToolChanged(object? sender,EventArgs args){if(_pointer is not null&&!StillCaptured())Cancel("The eraser tool changed; no request was submitted.");}
    private void ViewChanged(object? sender,EventArgs args){if(_pointer is not null)Cancel("The view changed; no request was submitted.");}
    private void Detached(object? sender,Avalonia.VisualTreeAttachmentEventArgs args){if(_pointer is not null)Cancel("The surface closed; no request was submitted.");}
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
        Attempt(_lifetime.Cancel); Attempt(Release); ClearCapturedInput();
        _submitting = false; Status = "Eraser input closed.";
        Attempt(() => _viewport.PointerPressed -= Pressed);
        Attempt(() => _viewport.PointerMoved -= Moved);
        Attempt(() => _viewport.PointerReleased -= Released);
        Attempt(() => _viewport.PointerCaptureLost -= CaptureLost);
        Attempt(() => _viewport.DetachedFromVisualTree -= Detached);
        Attempt(() => _viewport.ViewChanged -= ViewChanged);
        Attempt(() => _tools.Changed -= ToolChanged);
        Attempt(() => Changed?.Invoke(this, EventArgs.Empty));
        Attempt(_lifetime.Dispose);
        foreach (var error in _releaseErrors) AddError(error);
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count != 0) throw new AggregateException("Canvas native eraser input and cleanup did not drain successfully.", errors);

        void Attempt(Action cleanup) { try { cleanup(); } catch (Exception error) { AddError(error); } }
        void AddError(Exception error)
        { if (!errors.Any(existing => ReferenceEquals(existing, error))) errors.Add(error); }
    }
}
