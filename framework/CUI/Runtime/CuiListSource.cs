using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace CakeOS.Cui.Runtime;

/// <summary>Short menus keep a simple panel. Larger catalogues retain one
/// ordered data source and recycle controls outside the visible scroll area.</summary>
public static class CuiListSource
{
    private const int LargeList = 24;
    private static readonly FuncTemplate<Panel?> Short = new(() => new StackPanel());
    private static readonly FuncTemplate<Panel?> Long = new(() => new VirtualizingStackPanel { CacheLength = .5 });

    /// <summary>Window for authored fixed-height repeats. Spacer extents are
    /// returned in authored units so the shared scale is applied exactly once.</summary>
    public readonly record struct Window(int Start, int Count, double Leading, double Trailing);

    public static Window VisibleRows(int length, double rowHeight, double offset, double viewport, double scale = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length <= LargeList) return new(0, length, 0, 0);
        if (!double.IsFinite(rowHeight) || rowHeight <= 0) throw new ArgumentOutOfRangeException(nameof(rowHeight));
        var step = rowHeight * CuiInterfaceScale.ValidScale(scale);
        var size = double.IsFinite(viewport) && viewport > 0 ? viewport : 400;
        var visible = (int)Math.Clamp(Math.Ceiling(size / step), 1, length);
        var start = (int)Math.Clamp(Math.Floor((double.IsFinite(offset) ? offset : 0) / step), 0, Math.Max(0, length - visible));
        var buffer = Math.Clamp(visible / 2, 5, 24);
        var first = Math.Max(0, start - buffer);
        var end = (int)Math.Min(length, (long)start + visible + buffer + 1);
        return new(first, end - first, first * rowHeight, (length - end) * rowHeight);
    }

    public static void Replace<T>(ItemsControl control, IReadOnlyList<T> rows)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(rows);
        var panel = rows.Count > LargeList ? Long : Short;
        if (!ReferenceEquals(control.ItemsPanel, panel)) control.ItemsPanel = panel;
        control.ItemsSource = rows;
    }
}
