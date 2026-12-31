using System.Globalization;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace CakeOS.Apps.Boards.App;

/// <summary>Compiled presentation for the real Boards navigation rows. The authored root and grid
/// bind the existing native Border/Grid ABI used by the navigation host, while CUI exclusively
/// owns layout, labels, disclosure controls and geometry. The actual identity-icon renderer is
/// an admitted native content slot, not another tree layout.</summary>
internal static class NavCuiRows
{
    private const string SectionSource = "NavSectionRowCui.cui";
    private const string PageSource = "NavPageRowCui.cui";
    private const string RenameSource = "NavRenameCui.cui";

    internal sealed record RowMount(Border Root, Grid Grid, Button Disclosure, Button Title,
        Border? Marker, CuiControlLoader Loader);
    internal sealed record RenameMount(Control Root, TextBox Field, CuiControlLoader Loader);

    internal sealed record RowCommands(Func<bool> Editable, bool Up, bool Down, bool Remove,
        bool Root, Func<string, Task> Invoke) : ICuiActionDispatcher
    {
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Editable()) return ValueTask.CompletedTask;
            var allowed = command switch
            {
                "Up" or "Nest" => Up, "Down" => Down, "Remove" => Remove,
                "MakeRoot" => Root, "Rename" or "Icon" or "Duplicate" or "Subpage" => true,
                _ => false
            };
            return allowed ? new ValueTask(Invoke(command)) : ValueTask.CompletedTask;
        }
    }

    internal static RowMount LoadSection(RichBoardSection section, bool collapsed, Control icon, RowCommands commands) => Load(
        SectionSource, "NavSection", icon, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Title"] = section.Title,
            ["TitleName"] = "Section " + section.Title,
            ["TitleHint"] = "Open first page of " + section.Title,
            ["DisclosureName"] = (collapsed ? "Expand " : "Collapse ") + section.Title,
            ["DisclosureHint"] = collapsed ? "Expand section" : "Collapse section",
            ["DisclosureIcon"] = "icon:" + (collapsed ? BoardsIcons.ChevronRight : BoardsIcons.ChevronDown),
        }, false, commands);

    internal static RowMount LoadPage(RichBoardPage page, int depth, bool hasChildren, bool collapsed,
        bool selected, Control icon, RowCommands commands) => Load(PageSource, "NavPage", icon,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Title"] = page.Title,
            ["TitleName"] = "Page " + page.Title,
            ["TitleHint"] = page.Title,
            ["HasChildren"] = hasChildren,
            ["DisclosureName"] = hasChildren ? (collapsed ? "Expand subpages of " : "Collapse subpages of ") + page.Title : "No subpages for " + page.Title,
            ["DisclosureHint"] = hasChildren ? (collapsed ? "Expand subpages" : "Collapse subpages") : "No subpages",
            ["DisclosureIcon"] = "icon:" + (collapsed ? BoardsIcons.ChevronRight : BoardsIcons.ChevronDown),
            ["RowRadius"] = selected ? "8" : "4",
            ["RowMargin"] = ((depth + 1) * 16).ToString(CultureInfo.InvariantCulture) + " 1 0 1",
        }, true, commands);

    private static RowMount Load(string source, string id, Control icon,
        Dictionary<string, object?> values, bool page, RowCommands commands)
    {
        var loader = BoardsCuiDocuments.CreateLoader();
        try
        {
            // Bind only these three platform adapter identities; no imperative duplicate row layout.
            // The root's child and concrete Grid remain the public native contract of NavBuilder.
            loader.BindAuthoredControl(id + "Row", _ => new Border());
            loader.BindAuthoredControl(id + "Grid", _ => new Grid());
            loader.BindAuthoredControl(id + "IconSlot", _ => icon);
            if (page) loader.BindAuthoredControl(id + "Marker", _ => new Border());
            values["Editable"] = commands.Editable();
            values["CanMoveUp"] = commands.Up;
            values["CanMoveDown"] = commands.Down;
            values["CanRemove"] = commands.Remove;
            values["CanMakeRoot"] = commands.Root;
            loader.SetActionDispatcher(commands);
            loader.SetBindingContext(new RowBindings(values));
            var (root, diagnostics) = loader.TryLoad(BoardsCuiDocuments.Load(source));
            var disclosure = root is null ? null : BoardsCuiControlFinder.FindByAutomationId<Button>(root, id + "Disclosure");
            var title = root is null ? null : BoardsCuiControlFinder.FindByAutomationId<Button>(root, id + "Title");
            var marker = root is null || !page ? null : BoardsCuiControlFinder.FindByAutomationId<Border>(root, id + "Marker");
            if (root is not Border border || border.Child is not Grid grid || disclosure is null || title is null || page && marker is null)
                throw new InvalidOperationException("Boards navigation row CUI: " + string.Join("; ", diagnostics.Select(d => d.Message)));
            loader.WireBindings(root);
            var menu = title.ContextMenu ?? throw new InvalidDataException("The navigation menu is unavailable.");
            // Check again when opened by keyboard or pointer, including the
            // interval while the old row is retiring on a mode change.
            menu.Opening += (_, args) => { if (!commands.Editable()) args.Cancel = true; };
            return new RowMount(border, grid, disclosure, title, marker, loader);
        }
        catch { loader.Dispose(); throw; }
    }

    internal static RenameMount LoadRename(string title)
    {
        var loader = BoardsCuiDocuments.CreateLoader();
        try
        {
            // The single existing canonical board history owns the text mutation; this native input is
            // only the temporary host-owned draft. No CUI write-back touches the persisted title.
            var (root, diagnostics) = loader.TryLoad(BoardsCuiDocuments.Load(RenameSource));
            if (root is null || BoardsCuiControlFinder.FindByAutomationId<TextBox>(root, "NavRenameField") is not { } field)
                throw new InvalidOperationException("Boards rename field CUI: " + string.Join("; ", diagnostics.Select(d => d.Message)));
            loader.WireBindings(root);
            // The field's draft is supplied by the accepted document, not a CUI binding/default.
            BoardsTextUndoOwner.SingleUndoOwner(field);
            field.Text = title;
            return new RenameMount(root, field, loader);
        }
        catch { loader.Dispose(); throw; }
    }

    private sealed class RowBindings(IReadOnlyDictionary<string, object?> values) : ICuiBindingContext
    {
        public bool TryGetValue(string path, out object? value) => values.TryGetValue(path, out value);
    }
}
