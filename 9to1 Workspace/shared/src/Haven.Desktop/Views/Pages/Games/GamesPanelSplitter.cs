using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Narrow draggable divider for the Games editor panes and the asset drawer.
/// It has a real keyboard contract, a stable hit area and never paints a partial
/// border on a rounded surface: the indicator is an independent one-pixel child.</summary>
internal sealed class GamesPanelSplitter : Border
{
    private readonly Border _line;
    private bool _dragging;
    private double _startPointer, _startValue;
    private IPointer? _pointer;

    public GamesPanelSplitter(Orientation orientation, bool invert)
    {
        Orientation = orientation;
        Invert = invert;
        Background = Brushes.Transparent;
        Focusable = true;
        // A 6px hit area on a 1px line: wide enough to grab with a pointer,
        // still narrow beside the panes it divides (grid columns are 4–6px).
        MinWidth = orientation == Orientation.Horizontal ? 6 : 0;
        MinHeight = orientation == Orientation.Vertical ? 6 : 0;
        Cursor = new Cursor(orientation == Orientation.Horizontal
            ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth);
        _line = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
            HorizontalAlignment = orientation == Orientation.Horizontal ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalAlignment = orientation == Orientation.Vertical ? VerticalAlignment.Center : VerticalAlignment.Stretch,
            Width = orientation == Orientation.Horizontal ? 1 : double.NaN,
            Height = orientation == Orientation.Vertical ? 1 : double.NaN,
            IsHitTestVisible = false
        };
        Child = _line;
        ToolTip.SetTip(this, orientation == Orientation.Horizontal
            ? "Drag to resize the panel" : "Drag to resize the contents browser");
    }

    public Orientation Orientation { get; }
    /// <summary>True when dragging toward the pointer origin should grow the value
    /// (right-side inspector and bottom drawer).</summary>
    public bool Invert { get; }
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 720;
    public double Value
    {
        get => _value;
        set => _value = Math.Clamp(value, Minimum, Math.Max(Minimum, Maximum));
    }
    private double _value;

    public event EventHandler? ValueChanged;

    public void SetValue(double value)
    {
        Value = value;
        _line.Opacity = 1;
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _line.Opacity = 1;
        _line.Background = new SolidColorBrush(Color.FromArgb(84, 255, 255, 255));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_dragging && !IsFocused) _line.Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _line.Background = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255));
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (!_dragging) _line.Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _pointer = e.Pointer;
        _startPointer = Orientation == Orientation.Horizontal
            ? e.GetPosition(TopLevel.GetTopLevel(this)).X : e.GetPosition(TopLevel.GetTopLevel(this)).Y;
        _startValue = Value;
        Focus();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || !ReferenceEquals(_pointer, e.Pointer)) return;
        var current = Orientation == Orientation.Horizontal
            ? e.GetPosition(TopLevel.GetTopLevel(this)).X : e.GetPosition(TopLevel.GetTopLevel(this)).Y;
        var delta = current - _startPointer;
        SetValue(_startValue + (Invert ? -delta : delta));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging || !ReferenceEquals(_pointer, e.Pointer)) return;
        _dragging = false; _pointer = null; e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _dragging = false; _pointer = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 32 : 8;
        var delta = e.Key switch
        {
            Key.Left when Orientation == Orientation.Horizontal => -step,
            Key.Right when Orientation == Orientation.Horizontal => step,
            Key.Up when Orientation == Orientation.Vertical => step,
            Key.Down when Orientation == Orientation.Vertical => -step,
            Key.Home => Minimum - Value,
            Key.End => Maximum - Value,
            _ => 0
        };
        if (delta == 0) return;
        SetValue(Value + (Invert ? -delta : delta));
        e.Handled = true;
    }
}
