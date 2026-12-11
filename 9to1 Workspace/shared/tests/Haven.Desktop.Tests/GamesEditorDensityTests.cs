using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    /// <summary>The owner's 20:28 note called the Outliner sparse: one hierarchy
    /// node filled a menu-height row. A selectable list row now owns the list
    /// density role, so the real fixture hierarchy stays compact enough to scan
    /// and the whole fixture fits the pane without scrolling at laptop size.</summary>
    [AvaloniaFact]
    public async Task Hierarchy_rows_stay_dense_and_show_type_at_laptop_geometry()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1366, height: 768);
        await host.Open(rig);
        var list = host.Get<ListBox>("authoring-nodes");
        host.Refresh();

        var rows = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.IsEffectivelyVisible).ToArray();
        Assert.True(rows.Length >= 5,
            $"The fixture hierarchy realized only {rows.Length} rows; density cannot be judged.");
        foreach (var row in rows)
        {
            Assert.InRange(row.Bounds.Height, 24, 31);
            // The name and its quieter type label stay on the one row.
            var labels = row.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => !string.IsNullOrWhiteSpace(label.Text)).ToArray();
            Assert.True(labels.Length >= 2,
                "A hierarchy row lost its name or type label while being tightened.");
        }

        // Six nodes in a 25 px rhythm must not need a scroll bar in the pane.
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroller.Extent.Height <= scroller.Viewport.Height + 1,
            $"The fixture hierarchy needs {scroller.Extent.Height:0} px inside a {scroller.Viewport.Height:0} px pane.");
    }

    /// <summary>The Contents menu used 42 px rows, 12 px of padding and a 24 px
    /// icon column, so a short command list read as a stack of cards. Rows now
    /// use the compact menu role, keep their real action icon, and put the label
    /// within a conventional inset instead of a wide empty gutter.</summary>
    [AvaloniaFact]
    public async Task Contents_context_menu_uses_compact_named_command_rows()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1366, height: 768);
        await host.Open(rig);
        await host.Act("contents");

        var files = host.Get<SelectingItemsControl>("files");
        var menu = files.ContextMenu ?? throw new InvalidOperationException("Contents has no contextual commands.");
        menu.Open();
        host.Refresh();
        Assert.True(menu.IsOpen);

        var commands = menu.Items.Cast<object>().OfType<MenuItem>().ToArray();
        Assert.NotEmpty(commands);
        var realized = commands.Where(item => item.IsEffectivelyVisible && item.Bounds.Height > 0).ToArray();
        Assert.True(realized.Length >= 4,
            $"Only {realized.Length} contextual commands realized; the compact row contract is unverified.");
        foreach (var item in realized)
            Assert.True(item.Bounds.Height <= 31,
                $"The contextual command '{item.Header}' is {item.Bounds.Height:0.#} px tall.");
        foreach (var item in commands)
        {
            Assert.True(item.MinHeight <= 30,
                $"The contextual command '{item.Header}' still reserves a {item.MinHeight:0.#} px row.");
            Assert.True(item.Padding.Left <= 10,
                $"The contextual command '{item.Header}' still indents {item.Padding.Left:0.#} px.");
        }

        // No blank icon column: every real command names itself with a glyph,
        // and the label begins at the glyph column, not after a second gutter.
        foreach (var item in commands)
            Assert.NotNull(item.Icon);
        var import = Assert.Single(commands, item => (item.Header as string) == "Import files…");
        var header = import.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => presenter.Name == "PART_HeaderPresenter");
        var inset = header.TranslatePoint(default(Point), import)!.Value.X;
        Assert.InRange(inset, 20, 40);

        // The New submenu inherits the same density and the same named actions.
        // Prefab joins Folder/C# script/Material/Visual script/Scene: spec §9
        // requires an entity-or-prefab creation command in Contents Add.
        var creation = Assert.Single(commands, item => (item.Header as string) == "New")
            .ItemsSource!.Cast<object>().OfType<MenuItem>().ToArray();
        Assert.Equal(6, creation.Length);
        Assert.Contains(creation, item => (item.Header as string) == "Prefab");
        foreach (var item in creation)
        {
            Assert.NotNull(item.Icon);
            Assert.True(item.MinHeight <= 30);
            Assert.True(item.Padding.Left <= 10);
        }
        menu.Close();
    }

    /// <summary>The inspector's own sections used menu-sized gaps and padding.
    /// At laptop geometry the base transform must remain fully visible in the
    /// pane, with every axis field on its single dense line.</summary>
    [AvaloniaFact]
    public async Task Inspector_keeps_the_base_transform_visible_at_laptop_geometry()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1366, height: 768);
        await host.Open(rig);
        await host.Select("Player");

        foreach (var key in new[] { "position-x", "position-y", "position-z",
                     "rotation-x", "rotation-y", "rotation-z", "scale-x", "scale-y", "scale-z" })
        {
            var field = host.Get<NumericUpDown>(key);
            Assert.True(field.IsEffectivelyVisible, "The inspector hid the " + key + " field.");
            Assert.True(field.Bounds.Height <= 26,
                $"The inspector grew {key} to {field.Bounds.Height:0.#} px.");
        }
        var scroller = host.Get<NumericUpDown>("scale-y").GetVisualAncestors()
            .OfType<ScrollViewer>().First(scroll => scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled);
        // The inspector scrolls independently (Games V3.1 §7); the requirement
        // is that the base transform is fully visible without scrolling, not
        // that every later section fits the pane height.
        var scaleY = host.Get<NumericUpDown>("scale-y");
        var scaleOrigin = scaleY.TranslatePoint(default, scroller)!.Value;
        Assert.True(scaleOrigin.Y + scaleY.Bounds.Height <= scroller.Viewport.Height + 1,
            $"The base transform ends at {scaleOrigin.Y + scaleY.Bounds.Height:0} px inside a {scroller.Viewport.Height:0} px inspector viewport.");
    }
}
