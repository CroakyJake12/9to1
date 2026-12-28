using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>A single selection surface behind an authored group of buttons.
/// The buttons remain the original controls for focus, invocation and layout.</summary>
public partial class CuiContainerControl
{
    private SegmentMarker? _segment;

    internal void EnableSegmentedSelection()
    {
        if (_segment is not null) return;
        _segment = new SegmentMarker(this)
        {
            IsHitTestVisible = false, Focusable = false, ZIndex = int.MinValue + 2
        };
        VisualChildren.Add(_segment);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (_segment is { } marker)
        {
            marker.Measure(result);
            marker.Arrange(new Rect(result));
            marker.Align(animate: false);
        }
        return result;
    }

    private sealed class SegmentMarker : Control
    {
        private const string Source = "CUI segmented selection";
        private readonly CuiContainerControl _group;
        private (Button Button, CuiEffectivePropertyStore Store)[] _options = [];
        private Rect _shown, _start, _destination;
        private long _started;
        private double _duration;
        private bool _active, _queued;

        internal SegmentMarker(CuiContainerControl group)
        {
            _group = group;
            group.AttachedToVisualTree += (_, _) => Attach();
            group.DetachedFromVisualTree += (_, _) => Detach();
        }

        private void Attach()
        {
            if (_active) return;
            _active = true;
            _options = _group.AuthoredChildren.OfType<Button>()
                .Select(button => (button, CuiPropertyPresentation.For(button))).ToArray();
            foreach (var (button, store) in _options)
            {
                CuiPropertyPresentation.Set(button, "Background", Brushes.Transparent, CuiPropertyLevel.Overlay, Source, 1);
                store.Changed += SelectionChanged;
            }
            _group.ResourcesChanged += PaletteChanged;
            Align(animate: false);
        }

        internal void Detach()
        {
            if (!_active) return;
            _active = false;
            _group.ResourcesChanged -= PaletteChanged;
            foreach (var (button, store) in _options)
            {
                store.Changed -= SelectionChanged;
                if (CuiPropertyPresentation.TryGetExisting(button, out var existing) && ReferenceEquals(existing, store))
                    CuiPropertyPresentation.Remove(button, "Background", CuiPropertyLevel.Overlay, Source);
            }
            _options = [];
            _shown = _destination = default;
            _duration = 0;
        }

        private void PaletteChanged(object? sender, ResourcesChangedEventArgs args)
        {
            if (ReduceMotion) { _duration = 0; _shown = _destination; }
            InvalidateVisual();
        }

        private bool ReduceMotion => _group.TryFindResource("CuiReduceMotion", out var value) && value is true ||
            _group.TryFindResource("CuiHighContrast", out var contrast) && contrast is true;

        private void SelectionChanged(object? sender, CuiEffectiveProperty property)
        {
            // The new selection can arrive before the previous one clears.
            // Re-evaluate both transitions so the old button cannot win a tie.
            if (property.Name == "Selected") Align(animate: true);
        }

        internal void Align(bool animate)
        {
            if (!_active) return;
            var target = _options.FirstOrDefault(pair => pair.Store.Resolve("Selected").Value is true).Button;
            if (target is null || !target.IsEffectivelyVisible || target.Bounds.Width <= 0 ||
                target.TranslatePoint(default, _group) is not { } start) return;
            var next = new Rect(start, target.Bounds.Size);
            if (next == _destination) return;
            _destination = next;
            _start = _shown;
            _duration = animate && _start.Width > 0 && !ReduceMotion &&
                _group.TryFindResource("CuiButtonMotionDuration", out var timing) && timing is TimeSpan value
                ? value.TotalMilliseconds * 1.25 : 0;
            _started = Stopwatch.GetTimestamp();
            if (_duration <= 0 || TopLevel.GetTopLevel(_group) is null) _shown = next;
            else QueueFrame();
            InvalidateVisual();
        }

        private void QueueFrame()
        {
            if (_queued || !_active || TopLevel.GetTopLevel(_group) is not { } top) return;
            _queued = true;
            top.RequestAnimationFrame(Frame);
        }

        private void Frame(TimeSpan time)
        {
            _queued = false;
            if (!_active || _duration <= 0) return;
            var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
            var t = Math.Clamp(elapsed / _duration, 0, 1);
            var fraction = 1 - Math.Pow(1 - t, 3);
            double Lerp(double from, double to) => from + (to - from) * fraction;
            _shown = new Rect(Lerp(_start.X, _destination.X), Lerp(_start.Y, _destination.Y),
                Lerp(_start.Width, _destination.Width), Lerp(_start.Height, _destination.Height));
            InvalidateVisual();
            if (t < 1) QueueFrame();
            else _duration = 0;
        }

        public override void Render(DrawingContext context)
        {
            if (_shown.Width <= 0 || !_group.TryFindResource("CuiNavigationSelectionBrush", out var paint) || paint is not IBrush brush) return;
            var radius = Math.Min(_shown.Width, _shown.Height) * .5;
            context.DrawRectangle(brush, null, new RoundedRect(_shown, radius));
        }
    }
}
