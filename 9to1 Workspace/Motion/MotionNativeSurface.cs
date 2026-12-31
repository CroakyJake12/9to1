using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Motion;

/// <summary>The platform supplies its original Home readiness and authorised services. No private runtime is started.</summary>
public static class MotionNativeSurface
{
    public static CuiNativeScene CreateScene(MotionCuiWorkspace workspace, ICuiSceneReadiness readiness)
    {
        var registry = new CuiControlRegistry();
        registry.RegisterObjectRenderer("motion.timeline", _ => new MotionTimelineControl(workspace));
        return new("motion", "Motion", "Imagine", MotionCuiWorkspace.LoadDocument(), workspace, workspace, readiness) { ControlRegistry = registry };
    }
    public static int RunSetupRequired(string[] args)
    {
        // A standalone process has no original authenticated Home attachment. The host's readiness panel explains recovery.
        var bindings = new CuiViewModel();
        var scene = new CuiNativeScene("motion", "Motion", "Imagine", MotionCuiWorkspace.LoadDocument(), bindings, bindings, new RequiredHome());
        return CuiNativeHost.Run(scene, args);
    }
    private sealed class RequiredHome : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Unavailable, "HomeStartupAttachmentUnavailable",
                "Open Motion from Home to connect the shared Files and media services. If Home is not installed, install Home before continuing. Existing Motion projects are preserved."));
        }
    }
}

/// <summary>Specialised CUI Object: graphical projection of canonical frame ranges. Gestures select; typed actions edit.</summary>
public interface IMotionTimelineSource : System.ComponentModel.INotifyPropertyChanged
{
    MotionSequence Sequence { get; }
    Guid? SelectedElementId { get; }
    long Playhead { get; }
    string ClipLabel(MotionElement element) => $"{element.TimelineStart}–{element.TimelineStart + element.Duration}";
    long SnapTimelineFrame(long frame, long toleranceFrames);
    void Select(Guid? elementId, long frame);
}

public sealed class MotionTimelineControl : Control
{
    private readonly IMotionTimelineSource _workspace;
    private IPointer? _scrubbing;
    private const double LabelWidth = 100, RowHeight = 36, RulerHeight = 24;
    public MotionTimelineControl(IMotionTimelineSource workspace)
    {
        _workspace = workspace; Focusable = true;
        AttachedToVisualTree += (_, _) => _workspace.PropertyChanged += Changed;
        DetachedFromVisualTree += (_, _) => _workspace.PropertyChanged -= Changed;
    }
    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => InvalidateVisual();
    private long Duration => Math.Max(1, _workspace.Sequence.VideoTracks.SelectMany(t => t.Elements).Select(e => e.TimelineStart + e.Duration)
        .Concat((_workspace.Sequence.Markers ?? []).Select(marker => marker.Frame + 1)).DefaultIfEmpty(300).Max());
    private IBrush Brush(string key) => this.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : ForegroundFallback;
    private IBrush ForegroundFallback => this.TryFindResource("CuiTextBrush", out var resource) && resource is IBrush brush ? brush : Brushes.Transparent;
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var foreground = Brush("CuiTextBrush"); var accent = Brush("CuiAccentBrush"); var surface = Brush("CuiPanelBrush");
        var width = Math.Max(1, Bounds.Width - LabelWidth); var duration = Duration;
        // The space between ticks must also accept a pointer press.
        if (Bounds.Width > LabelWidth)
            context.DrawRectangle(Brushes.Transparent, null, new Rect(LabelWidth, 0, width, RulerHeight));
        var typeface = new Typeface(GetValue(TextBlock.FontFamilyProperty), FontStyle.Normal, FontWeight.Medium);
        var onAccent = Brush("CuiAccentForegroundBrush");
        void Text(string text, double x, double y, IBrush? ink = null) => context.DrawText(new FormattedText(
            text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, ink ?? foreground), new(x, y));
        var divisions = (int)Math.Min(duration, Math.Max(1, (int)(width / 94)));
        for (var tick = 0; tick < divisions; tick++)
        {
            var frame = (long)((double)duration * tick / divisions);
            var x = LabelWidth + frame / (double)duration * width;
            var seconds = (double)frame * _workspace.Sequence.FrameRateDenominator / _workspace.Sequence.FrameRateNumerator;
            context.DrawLine(new Pen(foreground, 1), new(x, RulerHeight - 6), new(x, RulerHeight));
            Text($"{seconds:0.00}s", x + 5, 2);
        }
        for (var index = 0; index < _workspace.Sequence.VideoTracks.Count; index++)
        {
            var track = _workspace.Sequence.VideoTracks[index]; var top = RulerHeight + index * RowHeight;
            using (context.PushClip(new Rect(0, top, LabelWidth - 5, RowHeight)))
                Text(track.Name + (track.Locked ? " [locked]" : ""), 0, top + 8);
            context.DrawRectangle(surface, new Pen(foreground, .5), new Rect(LabelWidth, top + 2, width, RowHeight - 4));
            foreach (var element in track.Elements)
            {
                var x = LabelWidth + (double)element.TimelineStart / duration * width;
                var clipWidth = Math.Max(2, (double)element.Duration / duration * width);
                context.DrawRectangle(accent, new Pen(foreground, element.ElementId == _workspace.SelectedElementId ? 3 : 1), new Rect(x, top + 5, clipWidth, RowHeight - 10));
                if (clipWidth > 60)
                {
                    using var bounds = context.PushClip(new Rect(x + 2, top + 5, clipWidth - 4, RowHeight - 10));
                    Text(_workspace.ClipLabel(element), x + 6, top + 10, onAccent);
                }
            }
        }
        foreach (var marker in _workspace.Sequence.Markers ?? [])
        {
            var x = LabelWidth + (double)marker.Frame / duration * width;
            context.DrawLine(new Pen(accent, 2), new(x, 0), new(x, Bounds.Height));
            context.DrawRectangle(accent, null, new Rect(x - 3, 0, 6, RulerHeight));
            if (x + 60 < Bounds.Width) Text(marker.Name, x + 5, 3);
        }
        var playheadX = LabelWidth + (double)_workspace.Playhead / duration * width;
        context.DrawLine(new Pen(foreground, 2), new(playheadX, 0), new(playheadX, Bounds.Height));
    }
    private long At(double x)
    {
        var width = Math.Max(1, Bounds.Width - LabelWidth);
        var duration = Duration;
        return _workspace.SnapTimelineFrame(MotionMarkers.FrameAtPosition(x - LabelWidth, width, duration),
            MotionMarkers.SnapTolerance(8, width, duration));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var position = e.GetPosition(this);
        if (position.X < LabelWidth || _scrubbing is not null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var frame = At(position.X);
        var selected = _workspace.SelectedElementId;
        if (position.Y >= RulerHeight)
        {
            var track = _workspace.Sequence.VideoTracks.ElementAtOrDefault((int)((position.Y - RulerHeight) / RowHeight));
            selected = track?.Elements.LastOrDefault(item => item.TimelineStart <= frame && frame < item.TimelineStart + item.Duration)?.ElementId;
        }
        _workspace.Select(selected, frame);
        Focus();
        _scrubbing = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void Scrub(PointerEventArgs e)
    {
        var frame = At(e.GetPosition(this).X);
        if (frame != _workspace.Playhead) _workspace.Select(_workspace.SelectedElementId, frame);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer == _scrubbing) Scrub(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _scrubbing) return;
        Scrub(e);
        _scrubbing = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _scrubbing = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Left or Key.Right)
        {
            _workspace.Select(_workspace.SelectedElementId, Math.Max(0, _workspace.Playhead + (e.Key == Key.Left ? -1 : 1))); e.Handled = true;
        }
    }
}
