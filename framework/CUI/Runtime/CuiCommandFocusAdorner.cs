using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// Keyboard-only decoration of an ordinary CUI command button. Avalonia still
/// owns its creation, adornment, keyboard navigation and removal. No state or
/// input property of the adorned button is written here.
/// </summary>
internal sealed class CuiCommandFocusAdorner : Border
{
    // A small margin over the 3:1 focus contrast target accommodates byte
    // colour rounding; the actual rendered indicator is verified separately.
    private const double MinimumContrast = 3.2;
    private readonly Button _owner;
    private readonly Border _inner = new() { IsHitTestVisible = false, Focusable = false };
    private WeakReference<CuiMaterialBorder>? _frame;
    private CuiMaterialBorder? _observedFrame;
    private readonly HashSet<AvaloniaObject> _solidBrushes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Visual> _opacityAncestors = new(ReferenceEqualityComparer.Instance);
    private IBrush? _preferred;
    private double _width = 2;
    private bool _adaptive;
    private bool _observing;
    private bool _retired;

    internal CuiCommandFocusAdorner(Button owner)
    {
        _owner = owner;
        IsHitTestVisible = false;
        Focusable = false;
        Child = _inner;
    }

    internal void Configure(IBrush? preferred, double width, bool adaptive)
    {
        _preferred = preferred;
        _width = double.IsFinite(width) && width > 0 ? width : 2;
        _adaptive = adaptive;
        if (_observing)
        {
            RebindSolidBrushes();
            Refresh();
        }
    }

    internal void BindFrame(CuiMaterialBorder frame)
    {
        if (_retired) return;
        // The canonical Button template supplies this exact renderer, never a
        // descendant search or a guessed theme panel. A detached/retemplated
        // frame is not held alive merely because the keyboard lost focus.
        _frame = new WeakReference<CuiMaterialBorder>(frame);
        if (_observing)
        {
            RebindFrame();
            Refresh();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_retired || _observing) return;
        _observing = true;
        _owner.PropertyChanged += OwnerChanged;
        RebindFrame();
        RebindSolidBrushes();
        RebindOpacityAncestors();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopObserving();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Retire()
    {
        _retired = true;
        StopObserving();
        _frame = null;
    }

    private void StopObserving()
    {
        if (_observing)
        {
            _owner.PropertyChanged -= OwnerChanged;
            _observing = false;
        }
        ObserveFrame(null);
        foreach (var brush in _solidBrushes) brush.PropertyChanged -= SolidBrushChanged;
        _solidBrushes.Clear();
        foreach (var ancestor in _opacityAncestors) ancestor.PropertyChanged -= AncestorOpacityChanged;
        _opacityAncestors.Clear();
    }

    private void RebindFrame() =>
        ObserveFrame(_frame is { } weak && weak.TryGetTarget(out var target) ? target : null);

    private void ObserveFrame(CuiMaterialBorder? frame)
    {
        if (ReferenceEquals(_observedFrame, frame)) return;
        if (_observedFrame is { } previous)
        {
            previous.PropertyChanged -= FrameChanged;
            previous.AttachedToVisualTree -= FrameTreeChanged;
            previous.DetachedFromVisualTree -= FrameTreeChanged;
        }
        _observedFrame = frame;
        if (frame is not null)
        {
            // Background transitions run on this frame rather than the owner's
            // semantic property store. Observe its actual current value.
            frame.PropertyChanged += FrameChanged;
            frame.AttachedToVisualTree += FrameTreeChanged;
            frame.DetachedFromVisualTree += FrameTreeChanged;
        }
        RebindSolidBrushes();
        RebindOpacityAncestors();
    }

    private void RebindSolidBrushes()
    {
        if (!_observing) return;
        // Theme/palette bindings can replace a brush or mutate the same solid
        // instance. Observe those exact paint inputs, not a gradient average.
        var desired = new HashSet<AvaloniaObject>(ReferenceEqualityComparer.Instance);
        foreach (var brush in new[] { _preferred, _owner.Foreground, _observedFrame?.Background })
            if (brush is ISolidColorBrush && brush is AvaloniaObject mutable) desired.Add(mutable);
        foreach (var previous in _solidBrushes.ToArray())
            if (!desired.Contains(previous))
            {
                previous.PropertyChanged -= SolidBrushChanged;
                _solidBrushes.Remove(previous);
            }
        foreach (var brush in desired)
            if (_solidBrushes.Add(brush)) brush.PropertyChanged += SolidBrushChanged;
    }

    private void RebindOpacityAncestors()
    {
        if (!_observing) return;
        var desired = new HashSet<Visual>(ReferenceEqualityComparer.Instance);
        if (_observedFrame is { } frame && OwnsAttachedFrame(frame))
            foreach (var ancestor in frame.GetVisualAncestors())
                if (!ReferenceEquals(ancestor, _owner)) desired.Add(ancestor);
        foreach (var previous in _opacityAncestors.ToArray())
            if (!desired.Contains(previous))
            {
                previous.PropertyChanged -= AncestorOpacityChanged;
                _opacityAncestors.Remove(previous);
            }
        foreach (var ancestor in desired)
            if (_opacityAncestors.Add(ancestor)) ancestor.PropertyChanged += AncestorOpacityChanged;
    }

    private void SolidBrushChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (sender is AvaloniaObject brush && _solidBrushes.Contains(brush) &&
            (change.Property.Name is "Color" or "Opacity"))
            Refresh();
    }

    private void AncestorOpacityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (sender is Visual ancestor && _opacityAncestors.Contains(ancestor) &&
            (change.Property.Name is "Opacity" or "OpacityMask"))
            Refresh();
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property.Name is "Background" or "Foreground" or "CornerRadius" or "Bounds" or
            "IsPointerOver" or "IsPressed" or "IsEffectivelyEnabled" or "IsEnabled" or "Opacity" or "OpacityMask")
        {
            if (change.Property.Name == "Foreground") RebindSolidBrushes();
            Refresh();
        }
    }

    private void FrameChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (ReferenceEquals(sender, _observedFrame) &&
            (change.Property.Name is "Background" or "CornerRadius" or "BorderThickness" or "Bounds" or
                "Opacity" or "OpacityMask" or "RenderTransform"))
        {
            if (change.Property.Name == "Background") RebindSolidBrushes();
            if (change.Property.Name == "Bounds") RebindOpacityAncestors();
            Refresh();
        }
    }

    private void FrameTreeChanged(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!ReferenceEquals(sender, _observedFrame)) return;
        RebindOpacityAncestors();
        Refresh();
    }

    private bool OwnsAttachedFrame(CuiMaterialBorder frame) =>
        frame.IsAttachedToVisualTree() && ReferenceEquals(frame.GetVisualParent(), _owner);

    private Color? KnownFill()
    {
        // Treat moving/overpainted, translucent, gradient/material or thick
        // border surfaces as unknown. A representative gradient average or
        // palette panel is not the actual visible paint under a focus ring.
        if (_observedFrame is not { } frame || !OwnsAttachedFrame(frame) ||
            frame.Bounds.Position != default || frame.Bounds.Size != _owner.Bounds.Size ||
            _owner.IsPointerOver || _owner.IsPressed ||
            frame.HoverTint is not null || frame.HoverOutline is not null ||
            (frame.RenderTransform is { } transform && !transform.Value.IsIdentity))
            return null;

        // A known inner band needs to lie beyond the existing border
        // without shrinking below its intended width on very small commands.
        var side = Math.Min(_owner.Bounds.Width, _owner.Bounds.Height);
        var border = frame.BorderThickness;
        if (!double.IsFinite(side) || side < 4 * (_width + 1) ||
            Math.Max(Math.Max(border.Left, border.Right), Math.Max(border.Top, border.Bottom)) > 1)
            return null;

        if (frame.Opacity != 1 || frame.OpacityMask is not null ||
            frame.GetVisualAncestors().Any(ancestor => ancestor.Opacity != 1 || ancestor.OpacityMask is not null))
            return null;

        return Opaque(frame.Background);
    }

    private void Refresh()
    {
        if (_retired || !_observing) return;
        var radius = _observedFrame is { } frame && OwnsAttachedFrame(frame)
            ? frame.CornerRadius : _owner.CornerRadius;
        CornerRadius = radius;
        if (!_adaptive || !_owner.IsEffectivelyEnabled)
        {
            // The original treatment remains for an unavailable/internal
            // owner. Do not change disabled or template-part focus semantics.
            BorderBrush = _preferred;
            BorderThickness = new Thickness(_width);
            _inner.IsVisible = false;
            return;
        }

        var preferred = Opaque(_preferred);
        var fill = KnownFill();
        Color inner;
        Color outer;
        double innerWidth = _width;
        double outerWidth;
        if (fill is { } actual)
        {
            // Keep the theme focus ink where it actually contrasts. Otherwise
            // prefer the button's own contrast-checked foreground, and finally
            // whichever opaque black/white has stronger contrast to the fill.
            inner = preferred is { } focus && Contrasts(focus, actual) ? focus :
                Opaque(_owner.Foreground) is { } foreground && Contrasts(foreground, actual) ? foreground :
                ContrastInk(actual);

            // The adjoining exterior cannot generally be inferred from the
            // visual tree (materials, overlap and clips). Keep a narrow
            // opposing strip with measured contrast against the dominant
            // inner band, using theme focus ink where it remains distinguishable.
            outer = preferred is { } accent && Contrasts(accent, inner) ? accent : ContrastInk(inner);
            outerWidth = 1;
        }
        else
        {
            // No fabricated background. The two adjacent opaque bands retain
            // mutual 21:1 contrast even on unknown material/gradient paint.
            inner = Colors.White;
            outer = Colors.Black;
            outerWidth = Math.Min(_width, 2);
        }

        // Both bands lie inside the same adorned bounds. Retain a minimum
        // interior content region on small commands; never enlarge hit targets
        // or escape the backend adorner layer's native clipping.
        var side = Math.Min(_owner.Bounds.Width, _owner.Bounds.Height);
        if (double.IsFinite(side) && side > 0)
        {
            var scale = Math.Min(1, side / (4 * (outerWidth + innerWidth)));
            outerWidth *= scale;
            innerWidth *= scale;
        }
        BorderThickness = new Thickness(outerWidth);
        _inner.BorderThickness = new Thickness(innerWidth);
        _inner.CornerRadius = new CornerRadius(
            Math.Max(0, radius.TopLeft - outerWidth),
            Math.Max(0, radius.TopRight - outerWidth),
            Math.Max(0, radius.BottomRight - outerWidth),
            Math.Max(0, radius.BottomLeft - outerWidth));
        SetOpaqueBrush(this, outer);
        SetOpaqueBrush(_inner, inner);
        _inner.IsVisible = true;
    }

    private static Color? Opaque(IBrush? brush) =>
        brush is ISolidColorBrush solid && solid.Color.A == 255 && solid.Opacity == 1 ? solid.Color : null;

    private static bool Contrasts(Color ink, Color background) =>
        CuiContrast.Ratio(ink, background) >= MinimumContrast;

    private static Color ContrastInk(Color background) =>
        CuiContrast.Ratio(Colors.White, background) >= CuiContrast.Ratio(Colors.Black, background)
            ? Colors.White : Colors.Black;

    private static void SetOpaqueBrush(Border band, Color colour)
    {
        if (Opaque(band.BorderBrush) != colour)
            band.BorderBrush = new SolidColorBrush(colour);
    }
}
