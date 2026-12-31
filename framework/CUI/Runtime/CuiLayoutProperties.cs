using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;

namespace CakeOS.Cui.Runtime;

/// <summary>Canonical layout projection through the SAME per-element CUI effective-property store.</summary>
public static class CuiLayoutProperties
{
    private static readonly ConditionalWeakTable<Control, Projection> Projections = new();
    /// <summary>Place generated document content in an absolute panel's own
    /// coordinate space. The position follows that surface when it scrolls or
    /// changes size. Authored UI retains its inherited coordinate conventions.</summary>
    public static void SetDocumentCenter(Control control, Point center) =>
        CuiAbsoluteLayout.SetDocumentCenter(control, center);

    public static bool SetLiteral(Control control, string property, string value,
        CuiPropertyLevel level = CuiPropertyLevel.Instance, string source = "CUI runtime assignment", long order = 0) =>
        Projections.GetValue(control, target => new(target)).Set(property, value, level, source, order);
    public static void Detach(Control control)
    { if (Projections.TryGetValue(control, out var value)) { value.Dispose(); Projections.Remove(control); } }

    private sealed class Projection : IDisposable
    {
        private readonly Control _control;
        private readonly CuiEffectivePropertyStore _store;
        private readonly HashSet<string> _owned = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, CuiPropertyLevel, string), string> _lastLiterals = [];
        private bool _bringIntoView, _revealPending, _disposed;
        private ScrollContentPresenter? _observedViewport;
        public Projection(Control control)
        { _control = control; _store = CuiPropertyPresentation.For(control); }
        private Grid RequireGrid() => (_control as CuiContainerControl)?.Layout as Grid ?? _control as Grid
            ?? throw new InvalidOperationException("This property requires Container Type Grid.");

        public bool Set(string property, string text, CuiPropertyLevel level, string source, long order)
        {
            if (!CuiControlRegistry.Default.TryGetProperty(property, out var descriptor)) return false;
            var name = descriptor.Name;
            object value;
            object initial;
            Type type;
            switch (name)
            {
                case "RowSizes": RequireGrid(); value = new RowDefinitions(CuiGridSizes.ToNative(text)); initial = new RowDefinitions(); type = typeof(RowDefinitions); break;
                case "ColumnSizes": RequireGrid(); value = new ColumnDefinitions(CuiGridSizes.ToNative(text)); initial = new ColumnDefinitions(); type = typeof(ColumnDefinitions); break;
                case "Rows": case "Columns": RequireGrid(); goto case "Row";
                case "Row": case "Column": case "RowSpan": case "ColumnSpan":
                    value = int.Parse(text, CultureInfo.InvariantCulture); type = typeof(int); initial = name.EndsWith("Span", StringComparison.Ordinal) ? 1 : 0;
                    if ((int)value < 0 || (name.EndsWith("Span", StringComparison.Ordinal) && (int)value < 1)) throw new FormatException($"{name} must be a valid nonnegative index or positive span.");
                    break;
                case "CellGap": value = double.Parse(text, CultureInfo.InvariantCulture); type = typeof(double); initial = 0d; break;
                case "MinMargin": case "MaxMargin": case "MinPadding": case "MaxPadding":
                    var spacing = Thickness.Parse(text);
                    if (new[] { spacing.Left, spacing.Top, spacing.Right, spacing.Bottom }.Any(side => !double.IsFinite(side) || side < 0))
                        throw new FormatException($"{name} requires finite nonnegative spacing.");
                    value = spacing; type = typeof(Thickness?); initial = null!; break;
                case "Position":
                    CuiCollisionLayout.ValidateParent(_control, requiresCanvas: true);
                    if (!CuiCanvasCoordinates.TryParse(text, out var point)) throw new FormatException("Position requires two percentages from 0 to 100, such as 49.3, 18.2.");
                    value = point; type = typeof(Point?); initial = null!; break;
                case "OverlapEvent": case "OverlapEffect":
                    CuiCollisionLayout.ValidateParent(_control, requiresCanvas: false);
                    if (!Enum.TryParse<CuiOverlap>(text, true, out var mode) || !Enum.GetNames<CuiOverlap>().Any(name => name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)))
                        throw new FormatException("Choose Share, Squash, Stretch or Hide.");
                    value = mode; type = typeof(CuiOverlap?); initial = null!; break;
                case "X": case "Y": case "XPercent": case "YPercent": case "XPixel": case "YPixel":
                    value = double.Parse(text, CultureInfo.InvariantCulture); type = typeof(double?); initial = null!;
                    CuiAbsoluteLayout.Validate(_control, name, (double)value);
                    break;
                case "XInherited": case "YInherited":
                    if (_control is not CuiContainerControl) throw new InvalidOperationException("Inherited coordinate axes require a Container.");
                    value = bool.Parse(text); type = typeof(bool); initial = false; break;
                case "CellMargin": value = Thickness.Parse(text); type = typeof(Thickness); initial = default(Thickness); break;
                case "Orientation": value = Enum.Parse<Orientation>(text, true); type = typeof(Orientation); initial = Orientation.Horizontal; break;
                case "ScrollBarThickness":
                    if (_control is not CuiContainerControl) return false;
                    value = double.Parse(text, CultureInfo.InvariantCulture); type = typeof(double); initial = 0d;
                    if (!double.IsFinite((double)value) || (double)value is < 0 or > 64) throw new FormatException("ScrollBarThickness must be from 0 to 64 DIP.");
                    break;
                case "GroupLabel":
                    if (_control is not CuiContainerControl) return false;
                    value = text; type = typeof(string); initial = string.Empty; break;
                case "HorizontalScrolling": case "VerticalScrolling": case "HorizontalOverflowArrows": case "FollowAtEnd": case "BringIntoView":
                    if (_control is not CuiContainerControl) return false;
                    value = bool.Parse(text); type = typeof(bool); initial = false; break;
                default: return false;
            }
            var key = (name, level, source);
            if (_lastLiterals.TryGetValue(key, out var previous) && previous == text) return true;
            if (_owned.Add(name))
                CuiPropertyPresentation.Register(_control, name, type, initial,
                    next => Apply(new CuiEffectiveProperty(name, type, next, CuiPropertyLevel.BuiltIn, "CUI layout projection", 0)));
            CuiPropertyPresentation.Set(_control, name, value, level, source, order); _lastLiterals[key] = text;
            return true;
        }
        private void Apply(CuiEffectiveProperty property)
        {
            switch (property.Name)
            {
                case "MinMargin": case "MaxMargin": case "MinPadding": case "MaxPadding":
                    CuiCollisionLayout.SetSpacing(_control, property.Name, (Thickness?)property.Value); break;
                case "Position": case "OverlapEvent": case "OverlapEffect":
                    CuiCollisionLayout.Apply(_control, property.Name, property.Value); break;
                case "X": case "Y": case "XPercent": case "YPercent": case "XPixel": case "YPixel":
                    CuiAbsoluteLayout.Apply(_control, property.Name, (double?)property.Value); break;
                case "XInherited": case "YInherited":
                    ((CuiContainerControl)_control).SetInheritedAxis(property.Name == "XInherited", (bool)property.Value!); break;
                case "RowSizes": RequireGrid().RowDefinitions = (RowDefinitions)property.Value!; break;
                case "ColumnSizes": RequireGrid().ColumnDefinitions = (ColumnDefinitions)property.Value!; break;
                case "Rows": RequireGrid().RowDefinitions = new RowDefinitions(string.Join(',', Enumerable.Repeat("*", (int)property.Value!))); break;
                case "Columns": RequireGrid().ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("*", (int)property.Value!))); break;
                case "Row": Grid.SetRow(_control, (int)property.Value!); break;
                case "Column": Grid.SetColumn(_control, (int)property.Value!); break;
                case "RowSpan": Grid.SetRowSpan(_control, (int)property.Value!); break;
                case "ColumnSpan": Grid.SetColumnSpan(_control, (int)property.Value!); break;
                case "CellGap":
                    if (_control is CuiContainerControl container) container.SetCellGap((double)property.Value!);
                    else if (_control is Grid grid) { grid.RowSpacing = (double)property.Value!; grid.ColumnSpacing = (double)property.Value!; }
                    else if (_control is StackPanel stack) stack.Spacing = (double)property.Value!;
                    else if (_control is WrapPanel nativeWrapPanel) { nativeWrapPanel.ItemSpacing = (double)property.Value!; nativeWrapPanel.LineSpacing = (double)property.Value!; }
                    else throw new InvalidOperationException("CellGap requires a grid, stack or wrap Container.");
                    break;
                case "GroupLabel":
                    if (_control is CuiContainerControl labelContainer) labelContainer.SetGroupLabel(property.Value as string);
                    else throw new InvalidOperationException("GroupLabel requires a Container.");
                    break;
                case "CellMargin":
                    // Each item has an independent inset; authored child Margin is never overwritten.
                    if (_control is CuiContainerControl marginContainer) marginContainer.SetCellMargin((Thickness)property.Value!);
                    else throw new InvalidOperationException("CellMargin requires a Container.");
                    break;
                case "Orientation":
                    if ((_control as CuiContainerControl)?.Layout is WrapPanel wrap) wrap.Orientation = (Orientation)property.Value!;
                    else if (_control is WrapPanel nativeWrap) nativeWrap.Orientation = (Orientation)property.Value!;
                    else throw new InvalidOperationException("Orientation is declared by stack Type; only Wrap exposes Orientation.");
                    break;
                case "HorizontalScrolling": ((CuiContainerControl)_control).SetScrolling(horizontal: (bool)property.Value!); break;
                case "VerticalScrolling": ((CuiContainerControl)_control).SetScrolling(vertical: (bool)property.Value!); break;
                case "HorizontalOverflowArrows": ((CuiContainerControl)_control).SetHorizontalOverflowArrows((bool)property.Value!); break;
                case "ScrollBarThickness": ((CuiContainerControl)_control).SetScrollBarThickness((double)property.Value!); break;
                case "FollowAtEnd": ((CuiContainerControl)_control).SetFollowAtEnd((bool)property.Value!); break;
                case "BringIntoView": SetBringIntoView((bool)property.Value!); break;
            }
        }
        // Declarative, one-shot viewport reveal. The app supplies the state (for example selection),
        // never a native-control search or focus command. Wait for actual layout after Repeat has
        // inserted/arranged the SAME element; ongoing manual scrolling does not retrigger a true value.
        private void SetBringIntoView(bool enabled)
        {
            if (_disposed || _bringIntoView == enabled) return;
            _bringIntoView = enabled;
            if (enabled)
            {
                _control.AttachedToVisualTree += OnRevealAttached;
                _control.DetachedFromVisualTree += OnRevealDetached;
                _control.SizeChanged += OnRevealSizeChanged;
                RequestReveal();
            }
            else
            {
                _control.AttachedToVisualTree -= OnRevealAttached;
                _control.DetachedFromVisualTree -= OnRevealDetached;
                _control.SizeChanged -= OnRevealSizeChanged;
                ReleaseViewport();
            }
        }
        private void OnRevealAttached(object? sender, VisualTreeAttachmentEventArgs args) => RequestReveal();
        private void OnRevealDetached(object? sender, VisualTreeAttachmentEventArgs args) => ReleaseViewport();

        private void ReleaseViewport()
        {
            CancelReveal();
            if (_observedViewport is not null) _observedViewport.SizeChanged -= OnRevealSizeChanged;
            _observedViewport = null;
        }

        private void OnRevealSizeChanged(object? sender, SizeChangedEventArgs args)
        {
            // Resizing the window or renaming a selected tab can obscure its
            // trailing action even if the selected key never changes. A manual
            // pan changes the offset only and must never pull the reader back.
            if (args.WidthChanged && !_disposed && _control.IsAttachedToVisualTree()) RequestReveal();
        }
        private void RequestReveal()
        {
            if (!_bringIntoView || _revealPending) return;
            _revealPending = true;
            _control.LayoutUpdated += RevealAfterLayout;
            _control.InvalidateArrange(); // A selection-only binding need not otherwise cause layout.
        }
        private void CancelReveal()
        {
            _revealPending = false;
            _control.LayoutUpdated -= RevealAfterLayout;
        }
        private void RevealAfterLayout(object? sender, EventArgs args)
        {
            if (!_bringIntoView || !_revealPending || TopLevel.GetTopLevel(_control) is null || !_control.IsEffectivelyVisible
                || !_control.IsMeasureValid || !_control.IsArrangeValid || _control.Bounds.Width <= 0 || _control.Bounds.Height <= 0) return;
            var viewport = _control.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault();
            if (viewport is not null && (!viewport.IsArrangeValid || viewport.Viewport.Width <= 0 || viewport.Viewport.Height <= 0)) return;
            var overflowOwner = _control.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(owner => owner.OwnsHorizontalOverflow);
            CancelReveal(); // Retire the one-shot request before gutter layout or offset changes.
            if (overflowOwner is not null)
            {
                if (viewport is not null && _observedViewport != viewport)
                {
                    ReleaseViewport();
                    _observedViewport = viewport;
                    viewport.SizeChanged += OnRevealSizeChanged;
                }
                overflowOwner.ReserveOverflowGuttersForReveal();
                // Reserve gutters in the current layout pass, then reveal after the content
                // viewport has measured with its final symmetric width. Updating layout inside
                // LayoutUpdated would recurse; a background dispatcher pass keeps one reveal.
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed || !_bringIntoView || viewport is null || viewport != _observedViewport ||
                        !_control.IsEffectivelyVisible || !viewport.IsVisualAncestorOf(_control)) return;
                    viewport.UpdateLayout();
                    if (!viewport.IsArrangeValid || viewport.Viewport.Width <= 0 || viewport.Viewport.Height <= 0) return;
                    viewport.BringDescendantIntoView(_control, new Rect(_control.Bounds.Size));
                }, DispatcherPriority.Background);
                return;
            }
            viewport?.BringDescendantIntoView(_control, new Rect(_control.Bounds.Size));
        }
        public void Dispose() { SetBringIntoView(false); _disposed = true; }
    }
}
