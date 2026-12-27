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

    public static void Replace<T>(ItemsControl control, IReadOnlyList<T> rows)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(rows);
        var panel = rows.Count > LargeList ? Long : Short;
        if (!ReferenceEquals(control.ItemsPanel, panel)) control.ItemsPanel = panel;
        control.ItemsSource = rows;
    }
}
