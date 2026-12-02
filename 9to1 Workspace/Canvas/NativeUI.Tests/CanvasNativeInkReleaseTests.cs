using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Files;
using Xunit;

namespace HavenOS.Apps.Canvas.NativeUI.Tests;

[Collection("Canvas native UI")]
public sealed class CanvasNativeInkReleaseTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly CanvasRnoteInkStyle OriginalStyle = new(CanvasRnoteInkKind.Solid, "#FFFF0000", 6.5, 0.4);

    [Fact]
    public Task Native_mouse_release_requests_one_immutable_stroke_without_editing_the_document() => RunAsync(async rig =>
    {
        rig.Press();
        rig.Tools.SetInkStyle(new(CanvasRnoteInkKind.Solid, "#FF0000FF", 12, 0.8));
        rig.MoveAndRelease();
        rig.Tools.SetInkStyle(new(CanvasRnoteInkKind.Marker, "#FF008000", 20, 0.2));
        var intent = await rig.WaitForRequestAsync();

        Assert.Same(intent, Assert.Single(rig.Requests));
        Assert.Equal(rig.FileId, intent.FileId);
        Assert.Equal(rig.FilesRevision, intent.ExpectedFilesRevision);
        Assert.Equal(rig.StoreId, intent.ExpectedStoreId);
        Assert.Equal(rig.OriginalIdentity.ArtifactId, intent.ArtifactId);
        Assert.Equal(rig.OriginalIdentity.RevisionId, intent.ExpectedArtifactRevision);
        Assert.NotEqual(Guid.Empty, intent.OperationId);
        Assert.Equal(OriginalStyle, intent.Style);
        Assert.True(intent.Samples.Count >= 3, "The native press, move and release must all reach the captured stroke.");
        Assert.All(intent.Samples, sample =>
        {
            Assert.Equal(0.5, sample.Pressure);
            Assert.Equal(0, sample.TiltX);
            Assert.Equal(0, sample.TiltY);
        });
        Assert.Equal(rig.DocumentStart.X, intent.Samples[0].X, 6);
        Assert.Equal(rig.DocumentStart.Y, intent.Samples[0].Y, 6);
        Assert.Equal(rig.DocumentEnd.X, intent.Samples[^1].X, 6);
        Assert.Equal(rig.DocumentEnd.Y, intent.Samples[^1].Y, 6);
        var samples = intent.Samples.ToArray();
        var arguments = intent.Arguments.GetRawText();
        Assert.True(rig.Input.HasSubmittedStroke);
        Assert.False(rig.Input.IsCapturing);
        Assert.False(rig.Tools.Capability(CanvasPrimaryTool.Pen).Available);

        rig.Tools.SetInkStyle(new(CanvasRnoteInkKind.Solid, "#FF000000", 3, 1));
        rig.RepeatNativeGesture();
        await PumpAsync();
        Assert.Same(intent, Assert.Single(rig.Requests));
        Assert.Equal(samples, intent.Samples.ToArray());
        Assert.Equal(arguments, intent.Arguments.GetRawText());
        Assert.Equal(OriginalStyle, intent.Style);
        rig.AssertDocumentUnchanged();
        await rig.CloseInput();
        Assert.True(rig.CloseInput().IsCompletedSuccessfully);
    });

    [Fact]
    public Task Native_capture_loss_before_release_cancels_the_stroke_without_requesting_a_write() => RunAsync(async rig =>
    {
        rig.Press();
        rig.Move();
        rig.PressedPointer!.Capture(null);
        Assert.Null(rig.PressedPointer!.Captured);
        Assert.False(rig.Input.IsCapturing);
        rig.Release();
        await PumpAsync();

        Assert.Empty(rig.Requests);
        Assert.False(rig.Input.HasSubmittedStroke);
        rig.AssertDocumentUnchanged();
        await rig.CloseInput();
        Assert.True(rig.CloseInput().IsCompletedSuccessfully);
    });

    [Fact]
    public Task Native_view_change_during_a_gesture_cancels_its_old_coordinates() => RunAsync(async rig =>
    {
        rig.Press();
        rig.Move();
        Assert.True(rig.Viewport.ZoomAt(1.2, rig.LocalStart));
        Assert.Null(rig.PressedPointer!.Captured);
        Assert.False(rig.Input.IsCapturing);
        rig.Release();
        await PumpAsync();

        Assert.Empty(rig.Requests);
        Assert.False(rig.Input.HasSubmittedStroke);
        rig.AssertDocumentUnchanged();
        await rig.CloseInput();
        Assert.True(rig.CloseInput().IsCompletedSuccessfully);
    });

    [Fact]
    public Task Actual_availability_observer_can_withdraw_the_pen_before_the_queued_request() => RunAsync(async rig =>
    {
        var withdrawn = false;
        rig.ObserveAvailability = () =>
        {
            if (!rig.Input.HasSubmittedStroke || withdrawn) return;
            withdrawn = true;
            rig.Tools.Select(CanvasPrimaryTool.Pan);
        };
        rig.Press();
        rig.MoveAndRelease();
        await PumpAsync();

        Assert.True(withdrawn, "The actual queued availability observer must run before request admission.");
        Assert.Equal(CanvasPrimaryTool.Pan, rig.Tools.Selected);
        Assert.True(rig.Viewport.PanWithPrimaryButton);
        Assert.True(rig.Input.HasSubmittedStroke);
        Assert.Empty(rig.Requests);
        Assert.Empty(rig.RequestTasks);
        var beforePan = rig.Viewport.ViewPan;
        rig.RepeatNativeGesture();
        await PumpAsync();
        Assert.NotEqual(beforePan, rig.Viewport.ViewPan);
        Assert.Empty(rig.Requests);
        rig.AssertDocumentUnchanged();
        await rig.CloseInput();
        Assert.True(rig.CloseInput().IsCompletedSuccessfully);
    });

    [Fact]
    public async Task Close_joins_the_actual_held_request_and_native_input_never_replays_it()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await RunAsync(async rig =>
        {
            rig.Press();
            rig.MoveAndRelease();
            var intent = await rig.WaitForRequestAsync();
            Assert.Same(held.Task, Assert.Single(rig.RequestTasks));
            var close = rig.CloseInput();
            await PumpAsync();
            Assert.Same(close, rig.Input.CloseAndDrainAsync());
            Assert.True(Assert.Single(rig.RequestTokens).IsCancellationRequested);
            Assert.False(held.Task.IsCompleted);
            Assert.False(close.IsCompleted);
            rig.RepeatNativeGesture();
            await PumpAsync();
            Assert.Same(intent, Assert.Single(rig.Requests));

            held.TrySetResult();
            await close;
            Assert.True(close.IsCompletedSuccessfully);
            rig.RepeatNativeGesture();
            await PumpAsync();
            Assert.Same(intent, Assert.Single(rig.Requests));
            rig.AssertDocumentUnchanged();
        }, (_, _) => held.Task, () => held.TrySetResult());
    }

    [Fact]
    public async Task Failed_request_keeps_its_original_cause_in_the_actual_close_receipt()
    {
        var failure = new IOException("The original local stroke request lost its acknowledgement.");
        Task? originalRequest = null;
        await RunAsync(async rig =>
        {
            rig.Press();
            rig.MoveAndRelease();
            var intent = await rig.WaitForRequestAsync();
            Assert.NotNull(originalRequest);
            Assert.Same(originalRequest, Assert.Single(rig.RequestTasks));
            var close = rig.CloseInput();
            Assert.Same(failure, await Record.ExceptionAsync(() => close));
            Assert.True(close.IsFaulted);
            Assert.Same(failure, Assert.Single(close.Exception!.InnerExceptions));
            Assert.Same(close, rig.Input.CloseAndDrainAsync());
            Assert.True(rig.Input.HasSubmittedStroke);
            Assert.False(rig.Input.IsCapturing);
            rig.RepeatNativeGesture();
            await PumpAsync();
            Assert.Same(intent, Assert.Single(rig.Requests));
            rig.AssertDocumentUnchanged();
            rig.AttestInputFailure(close, failure, originalRequest);
        }, (_, _) =>
        {
            var actual = Task.FromException(failure);
            originalRequest = actual;
            return actual;
        });
    }

    [Fact]
    public Task Reentrant_release_close_prevents_submission_and_retains_notification_and_cleanup_faults() => RunAsync(async rig =>
    {
        var notificationFailure = new IOException("The release notification failed after requesting close.");
        var cleanupFailure = new IOException("The closed-input notification failed during independent cleanup.");
        Task? originalClose = null;
        EventHandler changed = (_, _) =>
        {
            if (originalClose is not null && rig.Input.Status == "Canvas input closed.") throw cleanupFailure;
            if (!rig.Input.HasSubmittedStroke || originalClose is not null) return;
            originalClose = rig.CloseInput();
            throw notificationFailure;
        };
        rig.Input.Changed += changed;
        try
        {
            rig.Press();
            rig.MoveAndRelease();
            Assert.NotNull(originalClose);
            var actual = originalClose!;
            var observed = Assert.IsType<AggregateException>(await Record.ExceptionAsync(() => actual));
            Assert.Equal(2, observed.InnerExceptions.Count);
            Assert.Contains(observed.InnerExceptions, error => ReferenceEquals(error, notificationFailure));
            Assert.Contains(observed.InnerExceptions, error => ReferenceEquals(error, cleanupFailure));
            Assert.Same(observed, Assert.Single(actual.Exception!.InnerExceptions));
            Assert.Same(actual, rig.Input.CloseAndDrainAsync());
            Assert.False(rig.Input.IsCapturing);
            Assert.Equal("Canvas input closed.", rig.Input.Status);
            Assert.Empty(rig.Requests);
            rig.RepeatNativeGesture();
            await PumpAsync();
            Assert.Empty(rig.Requests);
            Assert.Empty(rig.RequestTasks);
            rig.AssertDocumentUnchanged();
            rig.AttestInputFailure(actual, observed);
        }
        finally { rig.Input.Changed -= changed; }
    });

    private static async Task RunAsync(Func<Rig, Task> body,
        Func<CanvasStrokeWriteIntent, CancellationToken, Task>? request = null, Action? release = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        try
        {
            await native.Dispatch<bool>(async () =>
            {
                var rig = await Rig.CreateAsync(timeout.Token, request ?? ((_, _) => Task.CompletedTask), release);
                try { await body(rig); }
                catch (Exception original)
                {
                    try { await rig.DisposeAsync(); }
                    catch (Exception cleanup)
                    { throw new AggregateException("The native ink assertion and its actual owner cleanup both failed.", original, cleanup); }
                    throw;
                }
                await rig.DisposeAsync();
                return true;
            }, CancellationToken.None); // Keep the native dispatcher pumping through actual owner cleanup.
        }
        catch (Exception original)
        {
            try { await native.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("The native ink test and its dispatcher cleanup both failed.", original, cleanup); }
            throw;
        }
        await native.DisposeAsync();
    }

    private static async Task PumpAsync()
        => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    // Component-only admission for an in-memory document. No Home grant, Files provider,
    // persistence, native mutation capability or custom pointer event is supplied by this fixture.
    private sealed class ComponentReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready,
                "Local input component", "The disposable document is available for real native rendering."));
        }
    }

    private sealed class Rig(CancellationToken token,
        Func<CanvasStrokeWriteIntent, CancellationToken, Task> request, Action? release) : IAsyncDisposable
    {
        private readonly TaskCompletionSource<CanvasStrokeWriteIntent> _requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private EventHandler<PointerPressedEventArgs>? _observePress;
        private byte[] _originalBytes = [];
        private Task? _inputClose, _attestedClose, _attestedRequest;
        private Exception? _attestedCause;
        private bool _disposed, _shown;
        public CanvasRnoteDocument Document { get; private set; } = null!;
        public CanvasNativeViewport Viewport { get; private set; } = null!;
        public CanvasNativeInkInput Input { get; private set; } = null!;
        public CanvasToolState Tools { get; private set; } = null!;
        public Window Window { get; private set; } = null!;
        public HostedItemId FileId { get; } = new(Guid.NewGuid());
        public FilesRevisionId FilesRevision { get; } = new(Guid.NewGuid());
        public Guid StoreId { get; } = Guid.NewGuid();
        public (Guid ArtifactId, Guid RevisionId) OriginalIdentity { get; private set; }
        public List<CanvasStrokeWriteIntent> Requests { get; } = [];
        public List<Task> RequestTasks { get; } = [];
        public List<CancellationToken> RequestTokens { get; } = [];
        public Action? ObserveAvailability { get; set; }
        public IPointer? PressedPointer { get; private set; }
        public Point LocalStart { get; private set; }
        public Point DocumentStart { get; private set; }
        public Point DocumentEnd { get; private set; }
        private Point Start { get; set; }
        private Point Middle { get; set; }
        private Point End { get; set; }

        public static async Task<Rig> CreateAsync(CancellationToken token,
            Func<CanvasStrokeWriteIntent, CancellationToken, Task> request, Action? release)
        {
            var rig = new Rig(token, request, release);
            try
            {
                rig.Document = CanvasRnoteDocument.Create("Disposable native release document");
                rig.Viewport = new(rig.Document, new ComponentReadiness());
                rig.Window = new() { Width = 900, Height = 700, Content = rig.Viewport };
                rig.Window.Show(); rig._shown = true;
                Assert.True(await rig.Viewport.RefreshAsync(token));
                rig.Window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                using var frame = rig.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                rig.OriginalIdentity = rig.Document.Identity;
                rig._originalBytes = CanvasArtifactCodec.Serialize(rig.Document.Snapshot);
                rig.Tools = new(tool => tool switch
                {
                    CanvasPrimaryTool.Pen when rig.Input?.HasSubmittedStroke != true =>
                        new CanvasToolCapability(true, "The local component accepts a captured stroke request."),
                    CanvasPrimaryTool.Pan => new CanvasToolCapability(true, "The real local viewport supports native panning."),
                    _ => CanvasToolCapability.Unavailable("No further local stroke request is available.")
                }, selection => rig.Viewport.PanWithPrimaryButton = selection.Tool == CanvasPrimaryTool.Pan);
                rig.Input = new(rig.Viewport, rig.Document, rig.Tools, rig.FileId, rig.FilesRevision,
                    rig.IsAvailable, rig.RequestOriginal, rig.StoreId);
                rig.Tools.SetInkStyle(OriginalStyle);
                rig.Tools.Select(CanvasPrimaryTool.Pen);
                rig._observePress = (_, args) => rig.PressedPointer = args.Pointer;
                rig.Viewport.AddHandler(InputElement.PointerPressedEvent, rig._observePress,
                    RoutingStrategies.Bubble, handledEventsToo: true);
                rig.LocalStart = new(rig.Viewport.Bounds.Width / 2, rig.Viewport.Bounds.Height / 2);
                var localMiddle = rig.LocalStart + new Vector(12, 6);
                var localEnd = rig.LocalStart + new Vector(24, 12);
                rig.DocumentStart = Map(rig.Viewport, rig.LocalStart);
                _ = Map(rig.Viewport, localMiddle);
                rig.DocumentEnd = Map(rig.Viewport, localEnd);
                rig.Start = NativePoint(rig.Window, rig.Viewport, rig.LocalStart);
                rig.Middle = NativePoint(rig.Window, rig.Viewport, localMiddle);
                rig.End = NativePoint(rig.Window, rig.Viewport, localEnd);
                return rig;
            }
            catch (Exception original)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("The native ink fixture and its partial owner cleanup both failed.", original, cleanup); }
                throw;
            }
        }

        private static Point Map(CanvasNativeViewport viewport, Point local)
        {
            var mapped = viewport.ToDocumentPoint(local);
            Assert.NotNull(mapped);
            return mapped!.Value;
        }

        private static Point NativePoint(Window window, CanvasNativeViewport viewport, Point local)
        {
            var native = viewport.TranslatePoint(local, window);
            Assert.NotNull(native);
            var point = native!.Value;
            Assert.True(new Rect(window.ClientSize).Contains(point));
            var hit = window.InputHitTest(point) as Visual;
            Assert.True(ReferenceEquals(hit, viewport) || hit?.GetVisualAncestors().Contains(viewport) == true,
                "The actual mouse point must hit the rendered Canvas viewport.");
            return point;
        }

        private Task RequestOriginal(CanvasStrokeWriteIntent intent, CancellationToken cancellationToken)
        {
            Requests.Add(intent);
            RequestTokens.Add(cancellationToken);
            var actual = request(intent, cancellationToken)
                ?? throw new InvalidOperationException("The component test supplied no original request Task.");
            RequestTasks.Add(actual);
            _requested.TrySetResult(intent);
            return actual;
        }

        private bool IsAvailable()
        {
            ObserveAvailability?.Invoke();
            return !_disposed;
        }

        public Task<CanvasStrokeWriteIntent> WaitForRequestAsync() => _requested.Task.WaitAsync(Deadline, token);
        public Task CloseInput() => _inputClose ??= Input.CloseAndDrainAsync();

        public void Press()
        {
            PressedPointer = null;
            Window.MouseMove(Start);
            Window.MouseDown(Start, MouseButton.Left);
            Assert.NotNull(PressedPointer);
            Assert.Same(Viewport, PressedPointer!.Captured);
            Assert.True(Input.IsCapturing);
        }
        public void Move() => Window.MouseMove(Middle, RawInputModifiers.LeftMouseButton);
        public void Release()
        {
            Window.MouseUp(End, MouseButton.Left);
            Assert.Null(PressedPointer!.Captured);
        }
        public void MoveAndRelease() { Move(); Release(); }
        public void RepeatNativeGesture()
        {
            Window.MouseMove(Start);
            Window.MouseDown(Start, MouseButton.Left);
            Window.MouseMove(Middle, RawInputModifiers.LeftMouseButton);
            Window.MouseUp(End, MouseButton.Left);
        }

        public void AssertDocumentUnchanged()
        {
            Assert.Equal(OriginalIdentity, Document.Identity);
            Assert.Equal(_originalBytes, CanvasArtifactCodec.Serialize(Document.Snapshot));
            Assert.Empty(Document.Snapshot.Pages[0].Strokes);
        }

        public void AttestInputFailure(Task actualClose, Exception cause, Task? actualRequest = null)
        {
            Assert.Same(_inputClose, actualClose);
            Assert.True(actualClose.IsFaulted);
            Assert.Same(cause, Assert.Single(actualClose.Exception!.InnerExceptions));
            if (actualRequest is not null)
            {
                Assert.Same(actualRequest, Assert.Single(RequestTasks));
                Assert.True(actualRequest.IsFaulted);
                Assert.Same(cause, Assert.Single(actualRequest.Exception!.InnerExceptions));
            }
            _attestedClose = actualClose; _attestedCause = cause; _attestedRequest = actualRequest;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            var errors = new List<Exception>();
            Attempt(() => release?.Invoke());
            if (Input is not null)
            {
                try { await JoinAsync(CloseInput()); }
                catch (Exception error) { errors.Add(error); }
            }
            // This independent join also makes a regression in input custody visible without
            // allowing the fixture to abandon the actual held/faulted callback task.
            foreach (var actual in RequestTasks.Distinct<Task>(ReferenceEqualityComparer.Instance)) await JoinAsync(actual);
            if (Viewport is not null)
            {
                try { await JoinAsync(Viewport.CloseAndDrainAsync()); }
                catch (Exception error) { errors.Add(error); }
                if (_observePress is not null) Attempt(() => Viewport.RemoveHandler(InputElement.PointerPressedEvent, _observePress));
            }
            if (Tools is not null) Attempt(Tools.Dispose);
            if (Window is not null)
            {
                Attempt(Window.Close);
                try { await PumpAsync(); } catch (Exception error) { errors.Add(error); }
                if (_shown) Attempt(() => Assert.False(Window.IsVisible));
            }
            if (Document is not null) Attempt(Document.Dispose);
            if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors.Count != 0) throw new AggregateException("Native ink component owners did not all drain successfully.", errors);

            void Attempt(Action cleanup)
            { try { cleanup(); } catch (Exception error) { errors.Add(error); } }
            async Task JoinAsync(Task actual)
            {
                try { await actual; }
                catch (Exception error)
                {
                    if ((ReferenceEquals(actual, _attestedClose) || ReferenceEquals(actual, _attestedRequest)) &&
                        ReferenceEquals(error, _attestedCause) && actual.Exception is { InnerExceptions.Count: 1 } group &&
                        ReferenceEquals(group.InnerExceptions[0], _attestedCause)) return;
                    errors.Add((Exception?)actual.Exception ?? error);
                }
            }
        }
    }
}
