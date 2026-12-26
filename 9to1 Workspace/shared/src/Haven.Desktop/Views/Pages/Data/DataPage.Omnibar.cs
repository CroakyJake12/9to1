using Avalonia.Controls;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenSelect = Haven.UI.Components.Select;
using HavenButton = Haven.UI.Components.Button;
using static Haven.UI.Components.DocumentOmnibar;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private readonly List<(HavenButton Button, int Priority)> _compactTools = [];
    private readonly Dictionary<string, HavenButton> _marks = new();
    private HavenButton _insert = null!, _more = null!;
    private readonly HavenSelect _family = new() { Name = "Data.Toolbar.Font" };
    private readonly HavenSelect _pointSize = new() { Name = "Data.Toolbar.Size" };
    private bool _syncingCellFormat;
    private static readonly string[] WorkbookFonts =
        ["Montserrat", "Arial", "Calibri", "Cambria", "Georgia", "Times New Roman", "Cascadia Mono"];
    private HavenButton _alignment = null!, _review = null!;
    private double _editorWidth;
    private static readonly string[] WorkbookFontSizes = ["8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "36", "48", "72"];

    private void BuildWorkbookOmnibar()
    {
        _route.FileButton.Invoked += (_, _) => Menu("File", _route.FileButton);
        var column = 2;
        foreach (var (button, icon, label) in new[]
        {
            (_spreadsheetUndoButton!, "undo", "Undo (Ctrl+Z)"),
            (_spreadsheetRedoButton!, "redo", "Redo (Ctrl+Y)")
        })
        {
            button.Parent?.Remove(button);
            ConfigureCommand(button, icon, label);
            button.SetValue(HavenProperties.Column, column++);
            _route.MenuBar.Add(button);
        }

        var tools = new Haven.UI.Components.Container { Name = "Data.Workbook.QuickCommands", Layout = HavenLayout.Horizontal };
        tools.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        tools.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        _route.WorkbookToolbar.Layout = HavenLayout.Grid;
        _route.WorkbookToolbar.Columns = "1fr Auto";
        _route.WorkbookToolbar.Rows = "Auto";
        _route.WorkbookToolbar.Add(tools);

        HavenButton Tool(string id, string icon, string name, int priority, Action<HavenButton> run)
        {
            var button = new HavenButton { Name = "Data.Toolbar." + id };
            ConfigureCommand(button, icon, name);
            button.Invoked += (_, _) => { if (!_busy && !_disposed && BrowseAllowsWork) run(button); };
            tools.Add(button);
            if (priority >= 0) _compactTools.Add((button, priority));
            return button;
        }
        void Mark(string id, string icon, string key, string value, string name, int priority) =>
            _marks.Add(key, Tool(id, icon, name, priority, _ => ApplySelectionFormat(key, value, $"Applied {name.ToLowerInvariant()}.")));

        _insert = Tool("Insert", "plus", "Insert", 0, anchor => Menu("Insert", anchor));
        ConfigureChoice(_family, 138);
        ConfigureChoice(_pointSize, 64);
        _family.SelectionChanged += (_, _) =>
        {
            if (!_syncingCellFormat && _family.SelectedItem is { } family)
                ApplySelectionFormat(DataCellFormatMetadata.FontFamily, family, $"Applied {family}.");
        };
        _pointSize.SelectionChanged += (_, _) =>
        {
            if (!_syncingCellFormat && _pointSize.SelectedItem is { } size)
                ApplySelectionFormat(DataCellFormatMetadata.FontSize, size, $"Applied {size} pt.");
        };
        tools.Add(_family);
        tools.Add(_pointSize);
        Mark("Bold", "bold", DataCellFormatMetadata.FontWeight, "700", "Bold", 1);
        Mark("Italic", "italic", DataCellFormatMetadata.Italic, "true", "Italic", 2);
        Mark("Underline", "underline", DataCellFormatMetadata.Underline, "true", "Underline", 3);
        Mark("Fill", "fill", DataCellFormatMetadata.Fill, "AccentSubtle", "Cell fill", 6);
        _alignment = Tool("Align", "align-left", "Text alignment", 7, anchor => OpenMenu(anchor, "Alignment",
        [
            new("Align left", () => SetCellAlignment("left"), IconKey: "align-left"),
            new("Align centre", () => SetCellAlignment("center"), IconKey: "align-center"),
            new("Align right", () => SetCellAlignment("right"), IconKey: "align-right")
        ]));
        Tool("Number", "percent", "Number format", 8, OpenNumberMenu);
        Tool("Functions", "functions", "Functions and formula help", 4, _ => OpenFormulaEditor());
        var chart = _route.Root.DescendantsAndSelf().OfType<HavenButton>().Single(element => element.Name == "Data.Chart.Create");
        chart.Parent!.Remove(chart);
        ConfigureCommand(chart, "chart", "Charts · Create or view charts on this sheet");
        tools.Add(chart);
        _compactTools.Add((chart, 5));
        Tool("Filter", "filter", "Sort and filter", 9, _ => ToggleGridToolbar());
        Tool("Sql", "sql", "SQL query", 10, _ => ScrollToSql());
        _more = new HavenButton { Name = "Data.Toolbar.More" };
        ConfigureCommand(_more, "more", "More commands");
        _more.SetValue(HavenProperties.Column, 1);
        _more.Invoked += (_, _) => OpenMoreCommands(_more);
        _route.WorkbookToolbar.Add(_more);
        _review = new HavenButton { Name = "Data.Toolbar.ReviewAi" };
        ConfigureCommand(_review, "sparkles", "Review a proposed AI edit");
        _review.Invoked += (_, _) => OpenAiReview();
        _route.WorkbookActions.Add(_review);
    }

    private void OnDataSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (_disposed || _browseRetiring || !args.WidthChanged || args.NewSize.Width <= 0) return;
        _dataScene.UpdateScene(() => FitWorkbookControls(args.NewSize.Width));
    }

    private void FitWorkbookControls(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return;
        _editorWidth = width;
        var (left, right) = width switch
        {
            < 410 => (124, 48),
            < 545 => (150, 84),
            < 760 => (183, 120),
            < 910 => (228, 156),
            < 1080 => (252, 156),
            < 1280 => (295, 218),
            _ => (344, 218)
        };
        var centre = DocumentOmnibar.Arrange(_route.Header, _route.MenuBar, _route.WorkbookToolbar, _route.WorkbookActions, width, left, right);
        ConfigureCommand(_route.FileButton, "workbook", "File menu", width < 1000 ? "" : "File");
        ConfigureCommand(_route.ShareButton, "copy", "Copy cell reference");
        ConfigureCommand(_route.ExportButton, "file-export", "Export as Excel workbook", width < 1080 ? "" : "Export");
        Show(_spreadsheetUndoButton!, width >= 760);
        Show(_spreadsheetRedoButton!, width >= 760);
        Show(_route.ShareButton, width >= 545);
        Show(_route.ExportButton, width >= 410);
        Show(_review, width >= 760);

        // Reserve More first. Admit direct commands in priority order without
        // partially visible buttons. Every command is in a menu at every width.
        var space = centre - 48;
        var label = space >= 480;
        ConfigureCommand(_insert, "plus", "Insert", label ? "Insert" : "");
        if (label) { _insert.SetValue(HavenProperties.Width, HavenLength.Px(88)); space -= 54; }
        bool family = space >= 594, size = space >= 397;
        Show(_family, family);
        Show(_pointSize, size);
        if (family) space -= 140;
        if (size) space -= 66;
        foreach (var entry in _compactTools) Show(entry.Button, space >= 36 * (entry.Priority + 1));
        FitToolPanel();
    }

    private static void Show(HavenElement item, bool visible) =>
        item.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);

    private void Menu(string key, HavenButton anchor)
    {
        var definition = _menus["Data.Menu." + key];
        OpenMenu(anchor, definition.Label, definition.Items);
    }

    private void OpenMoreCommands(HavenButton button)
    {
        var items = new List<PopupMenuItem>();
        if (_editorWidth < 760)
        {
            items.Add(new("Undo", UndoSpreadsheetEdit, IconKey: "undo", Enabled: _spreadsheetUndo.Count > 0));
            items.Add(new("Redo", RedoSpreadsheetEdit, IconKey: "redo", Enabled: _spreadsheetRedo.Count > 0));
        }
        foreach (var (name, icon) in new[] { ("Edit", "edit"), ("Insert", "plus"), ("Format", "format-text"),
                     ("Data", "table"), ("Tools", "tools"), ("View", "vision"), ("Help", "help-circle") })
            items.Add(new(name, () => Menu(name, button), IconKey: icon));
        OpenMenu(button, "More commands", items);
    }

    private void RenameWorkbook()
    {
        if (_disposed || _busy || !BrowseAllowsWork || Workbook is null || !CommitEntry()) return;
        var title = _route.WorkbookTitleInput;
        _dataScene.FocusElement(title);
        title.SelectAll();
    }

    private void OpenWorkbookList()
    {
        var duplicates = _workbooks.GroupBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var items = _workbooks.Select(item => new PopupMenuItem(
            duplicates.Contains(item.Title) ? $"{item.Title} · v{item.Version} · {item.UpdatedAt.LocalDateTime:dd MMM HH:mm}" : item.Title,
            () => OpenLibraryItem(item.Id), IconKey: item.Id == Workbook?.Id ? "check" : "workbook")).ToList();
        if (items.Count == 0) items.Add(new("No saved workbooks", () => { }, Enabled: false));
        OpenMenu(_route.FileButton, "Open workbook", items);
    }

    private async void CopyWorkbookLink()
    {
        if (Workbook is not { Id: var id, Version: > 0 } || id == Guid.Empty) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) { _route.SetStatus("The clipboard is unavailable."); return; }
        try
        {
            await clipboard.SetTextAsync($"9to1://data/document/{id:D}");
            if (!_disposed) _route.SetStatus("Copied a link to this workbook on this profile.");
        }
        catch (Exception) { if (!_disposed) _route.SetStatus("Couldn’t copy the workbook link."); }
    }

    private void SetCellAlignment(string alignment) =>
        ApplySelectionFormat(DataCellFormatMetadata.HorizontalAlignment, alignment, "Updated text alignment.");

    private void OpenNumberMenu(HavenButton anchor)
    {
        var formats = new (string Label, string? Value)[] { ("General", null), ("Integer", "integer"),
            ("Two decimal places", "0.00"), ("Percentage", "percent"), ("Currency (£)", "gbp"), ("Date", "date") };
        OpenMenu(anchor, "Number format", formats.Select(pair => new PopupMenuItem(pair.Label,
            () => ApplySelectionFormat(DataCellFormatMetadata.NumberFormat, pair.Value, "Updated number format."))).ToArray());
    }

    private void OpenFontMenu(HavenButton anchor)
    {
        OpenMenu(anchor, "Font", WorkbookFonts.Select(name => new PopupMenuItem(name,
            () => ApplySelectionFormat(DataCellFormatMetadata.FontFamily, name, $"Applied {name}."))).ToArray());
    }

    private void OpenFontSizeMenu(HavenButton anchor) =>
        OpenMenu(anchor, "Font size", WorkbookFontSizes.Select(size => new PopupMenuItem(size,
            () => ApplySelectionFormat(DataCellFormatMetadata.FontSize, size, $"Applied {size} pt."))).ToArray());

    private static bool SelectionHasFormat(DataSheet sheet, DataSpreadsheetRange selection, string key, string value)
    {
        var target = (long)selection.RowCount * selection.ColumnCount;
        if (target > sheet.Cells.Count) return false;
        if (target == 1) return sheet.GetCell(selection.StartRow, selection.StartColumn)?.Metadata.GetValueOrDefault(key) == value;
        long found = 0;
        foreach (var cell in sheet.Cells)
        {
            if (cell.Row < selection.StartRow || cell.Row > selection.EndRow ||
                cell.Column < selection.StartColumn || cell.Column > selection.EndColumn) continue;
            if (cell.Metadata.GetValueOrDefault(key) != value) return false;
            found++;
        }
        return found == target;
    }

    private void SyncFormattingControls()
    {
        if (CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return;
        var cell = sheet.GetCell(surface.ActiveRow, surface.ActiveColumn);
        var metadata = cell?.Metadata;
        static void SetChoice(HavenSelect choice, string label, string current, string[] options)
        {
            var index = Array.FindIndex(options, option => option.Equals(current, StringComparison.OrdinalIgnoreCase));
            if (index < 0) { options = [current, .. options]; index = 0; }
            if (!choice.Items.SequenceEqual(options)) choice.Items = options;
            choice.SelectedIndex = index;
            choice.Accessibility.AccessibleName = label;
            choice.Accessibility.Description = $"{label} · {current}";
        }
        _syncingCellFormat = true;
        try
        {
            SetChoice(_family, "Font", metadata?.GetValueOrDefault(DataCellFormatMetadata.FontFamily) ?? "Montserrat", WorkbookFonts);
            SetChoice(_pointSize, "Font size", metadata?.GetValueOrDefault(DataCellFormatMetadata.FontSize) ?? "12", WorkbookFontSizes);
        }
        finally { _syncingCellFormat = false; }
        _alignment.IconKey = metadata?.GetValueOrDefault(DataCellFormatMetadata.HorizontalAlignment) switch
        {
            "center" => "align-center", "right" => "align-right", _ => "align-left"
        };
        foreach (var (key, button) in _marks)
        {
            var expected = key switch
            {
                DataCellFormatMetadata.FontWeight => "700", DataCellFormatMetadata.Fill => "AccentSubtle", _ => "true"
            };
            button.Variant = SelectionHasFormat(sheet, surface.Selection, key, expected) ? ButtonVariant.Primary : ButtonVariant.Ghost;
        }
    }
}
