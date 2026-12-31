using Avalonia;
using CakeOS.Cui.Runtime;
using Avalonia.Controls;

namespace HavenOS.Forms;

/// <summary>Ordered native field layout. Requested columns reflow into fewer columns when the
/// available width cannot provide 240 logical pixels per field. This changes presentation only.</summary>
public sealed class FormNativePageColumns : CuiContainerControl
{
    private readonly int _requestedColumns;
    private readonly double _gap;
    public FormNativePageColumns(int requestedColumns, double gap) : base("Wrap")
    {
        if (requestedColumns is < 1 or > 64 || !double.IsFinite(gap) || gap < 0)
            throw new ArgumentOutOfRangeException(nameof(requestedColumns));
        _requestedColumns = requestedColumns;
        _gap = gap;
        SetCellGap(gap);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = AuthoredChildren.Where(child => child.IsVisible).ToArray();
        var minimum = visible.Length == 0 ? 240 : Math.Max(240, visible.Max(child => child.MinWidth));
        var columns = Math.Min(_requestedColumns, Math.Max(1, visible.Length));
        if (double.IsFinite(availableSize.Width))
            columns = Math.Min(columns, Math.Max(1, (int)Math.Min(64, Math.Floor((availableSize.Width + _gap) / (minimum + _gap)))));
        ((WrapPanel)Layout).ItemWidth = double.IsFinite(availableSize.Width)
            ? Math.Max(1, (availableSize.Width - (columns - 1) * _gap) / columns) : minimum;
        return base.MeasureOverride(availableSize);
    }
}
