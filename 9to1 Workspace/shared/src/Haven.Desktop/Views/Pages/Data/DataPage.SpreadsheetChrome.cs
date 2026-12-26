using System.Globalization;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private DataSpreadsheetChromeController? _spreadsheetChrome;
    internal DataSpreadsheetChromeController SpreadsheetChrome => _spreadsheetChrome ??= new(_route, () => Workbook, () => _sheetIndex, OnSheetSelected, MarkDirty, AddSheet);
}

internal sealed class DataSpreadsheetChromeController
{
    private readonly DataHavenScene _route;
    private readonly Func<DataWorkbook?> _workbook;
    private readonly Func<int> _selectedSheet;
    private readonly Action<int> _selectSheet;
    private readonly Action _markDirty;
    private readonly Action? _addSheet;
    private DataSpreadsheetSurface? _boundSurface;
    private readonly Input _nameBox = new() { Name = "Data.Grid.NameBox", Placeholder = "A1" };
    private readonly Container _formulaBar = new() { Name = "Data.Grid.FormulaBar", Layout = HavenLayout.Vertical };
    private readonly Container _sheetTabs = new() { Name = "Data.Sheet.Tabs", Layout = HavenLayout.Horizontal };
    private readonly HavenButton _newSheetButton = new() { Name = "Data.Sheet.New" };
    private readonly HavenButton _functionButton = new() { Name = "Data.Grid.Function" };
    internal event Action? FormulaRequested;
    internal event Action? SheetOptionsRequested;
    private readonly HavenText _selectionSummary = new() { Name = "Data.Sheet.SelectionSummary", Level = TextLevel.Caption };
    private bool _suppressNameBox;

    public DataSpreadsheetChromeController(DataHavenScene route, Func<DataWorkbook?> workbook, Func<int> selectedSheet, Action<int> selectSheet, Action? markDirty = null, Action? addSheet = null)
    {
        _route = route; _workbook = workbook; _selectedSheet = selectedSheet; _selectSheet = selectSheet; _markDirty = markDirty ?? (() => { }); _addSheet = addSheet; ConfigureChrome();
        RefreshWorkbook();
    }

    public void RefreshWorkbook()
    {
        EnsureSurfaceBindings();
        SyncNameBox();
        RefreshSheetTabs();
    }

    internal Input NameBox => _nameBox; internal Container FormulaBar => _formulaBar; internal Container SheetTabs => _sheetTabs; internal HavenButton NewSheetButton => _newSheetButton; internal HavenText SelectionSummary => _selectionSummary;
    internal void SelectSheet(int index) => _selectSheet(index);

    private void ConfigureChrome()
    {
        _nameBox.Accessibility.AccessibleName = "Cell or range";
        _nameBox.Accessibility.Description = "Enter a cell or range, such as A1 or A1:C5";
        _nameBox.SetValue(HavenProperties.Width, HavenLength.Auto);
        _nameBox.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
        _nameBox.SetValue(HavenProperties.FontWeight, 600);
        _formulaBar.SetValue(HavenProperties.Background, "Surface");
        _formulaBar.SetValue(HavenProperties.Gap, HavenLength.Px(0));

        foreach (var element in new HavenElement[] { _route.SelectedCellText, _route.CellValueInput,
                     _route.CellFormulaInput, _route.FormulaStatusText })
            element.Parent?.Remove(element);
        var inputs = new Container { Name = "Data.Grid.FormulaInputs", Layout = HavenLayout.Grid,
            Columns = "104px Auto 1fr", Rows = "Auto" };
        inputs.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        inputs.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 14px 8px 14px"));
        DocumentOmnibar.ConfigureCommand(_functionButton, "formula", "Edit expression and insert a function");
        _functionButton.SetValue(HavenProperties.Column, 1);
        _functionButton.Invoked += (_, _) => FormulaRequested?.Invoke();
        var field = _route.CellFormulaInput;
        field.SetValue(HavenProperties.Column, 2);
        field.SetValue(HavenProperties.Width, HavenLength.Auto);
        field.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
        field.SetValue(HavenProperties.FontFamily, "Montserrat");
        field.Placeholder = "Enter a value or formula";
        field.Accessibility.AccessibleName = "Cell value or formula";
        foreach (var input in new[] { _nameBox, field })
        {
            input.SetValue(HavenProperties.Height, HavenLength.Px(34));
            input.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
            input.SetValue(HavenProperties.FontSize, 13d);
            input.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 13px"));
            input.SetValue(HavenProperties.Background, "SurfaceRaised");
            input.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
            input.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(17)));
        }
        inputs.Add(_nameBox);
        inputs.Add(_functionButton);
        inputs.Add(field);
        _formulaBar.Add(inputs);
        _route.FormulaStatusText.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 16px 6px 16px"));
        _formulaBar.Add(_route.FormulaStatusText);
        _sheetTabs.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        _sheetTabs.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 10px"));
        _sheetTabs.SetValue(HavenProperties.Background, "Surface");
        _sheetTabs.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _sheetTabs.SetValue(HavenProperties.Height, HavenLength.Px(42));
        DocumentOmnibar.ConfigureCommand(_newSheetButton, "plus", "Add sheet");
        _newSheetButton.Invoked += (_, _) => _addSheet?.Invoke();
        _selectionSummary.SetValue(HavenProperties.Foreground, "TextSecondary");
        _selectionSummary.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        _selectionSummary.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 8px"));

        var oldCellEditor = _route.Editor.Children.FirstOrDefault(child => child.Name == "Data.Cell.Editor"); var current = _route.Editor.Children.ToArray(); foreach (var child in current) _route.Editor.Remove(child);
        foreach (var child in current)
        {
            if (ReferenceEquals(child, oldCellEditor)) continue;
            if (ReferenceEquals(child, _route.GridHost)) { _route.Editor.Add(_formulaBar); _route.Editor.Add(child); _route.Editor.Add(_sheetTabs); } else _route.Editor.Add(child);
        }
    }

    internal void NavigateFromNameBox()
    {
        if (_suppressNameBox) return; var surface = MainSurface(); if (surface is null) return;
        if (TryParseRange(_nameBox.Text, out var range))
        {
            var selection = surface.Selection;
            if (selection.StartRow == range.StartRow && selection.StartColumn == range.StartColumn && selection.EndRow == range.EndRow && selection.EndColumn == range.EndColumn) return;
            if (range.RowCount == 1 && range.ColumnCount == 1) surface.SelectCell(range.StartRow, range.StartColumn);
            else surface.SelectRange(range.StartRow, range.StartColumn, range.EndRow, range.EndColumn, raiseChanged: true);
            SyncNameBox(); RefreshSelectionSummary();
        }
        else
        {
            SyncNameBox();
            _route.SetStatus("Enter a cell or range such as B2 or A1:C5.");
        }
    }

    private void SyncNameBox()
    {
        var surface = MainSurface(); var address = surface is null ? string.Empty : SelectionRangeText(surface.Selection);
        if (string.IsNullOrWhiteSpace(address) || string.Equals(_nameBox.Text, address, StringComparison.OrdinalIgnoreCase)) return; _suppressNameBox = true; try { _nameBox.Text = address; } finally { _suppressNameBox = false; }
    }

    private static string SelectionRangeText(DataSpreadsheetRange range)
    {
        var start = ColumnNameForChrome(range.StartColumn) + (range.StartRow + 1).ToString(CultureInfo.InvariantCulture);
        return range.RowCount == 1 && range.ColumnCount == 1 ? start : $"{start}:{ColumnNameForChrome(range.EndColumn)}{(range.EndRow + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    private void RefreshSheetTabs()
    {
        foreach (var child in _sheetTabs.Children.ToArray()) _sheetTabs.Remove(child);
        var workbook = _workbook();
        if (workbook is null) return;
        var selected = Math.Clamp(_selectedSheet(), 0, Math.Max(0, workbook.Sheets.Count - 1));
        _sheetTabs.Add(_newSheetButton);
        for (var index = 0; index < workbook.Sheets.Count; index++)
        {
            var captured = index;
            var sheet = workbook.Sheets[index];
            var button = new HavenButton { Name = $"Data.Sheet.Tab.{sheet.Id:N}", Content = sheet.Name,
                Variant = index == selected ? ButtonVariant.Primary : ButtonVariant.Ghost };
            button.Accessibility.AccessibleName = $"Sheet {sheet.Name}";
            button.SetValue(HavenProperties.Height, HavenLength.Px(34));
            button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
            button.SetValue(HavenProperties.MaxWidth, HavenLength.Px(198));
            button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 14px"));
            button.SetValue(HavenProperties.FontSize, 13d);
            button.SetValue(HavenProperties.FontWeight, 600);
            button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(17)));
            button.Invoked += (_, _) =>
            {
                if (captured == _selectedSheet()) SheetOptionsRequested?.Invoke();
                else SelectSheet(captured);
            };
            _sheetTabs.Add(button);
        }
        var options = new HavenButton { Name = "Data.Sheet.Options" };
        DocumentOmnibar.ConfigureCommand(options, "chevron-down", "Sheet options");
        options.Invoked += (_, _) => SheetOptionsRequested?.Invoke();
        _sheetTabs.Add(options);
        _sheetTabs.Add(_selectionSummary);
        RefreshSelectionSummary();
    }

    private void RefreshSelectionSummary()
    {
        var workbook = _workbook(); var surface = MainSurface();
        if (workbook is null || workbook.Sheets.Count == 0 || surface is null) { _selectionSummary.Content = string.Empty; _selectionSummary.Accessibility.AccessibleName = string.Empty; return; }
        var sheet = workbook.Sheets[Math.Clamp(_selectedSheet(), 0, workbook.Sheets.Count - 1)]; var selection = surface.Selection;
        long cells = (long)selection.RowCount * selection.ColumnCount;
        if (cells == 1)
        {
            _selectionSummary.Content = string.Empty;
            _selectionSummary.Accessibility.AccessibleName = $"Selected {surface.ActiveAddress}";
            return;
        }
        double sum = 0; var numeric = 0;
        foreach (var cell in sheet.Cells)
        {
            if (cell.Row < selection.StartRow || cell.Row > selection.EndRow || cell.Column < selection.StartColumn || cell.Column > selection.EndColumn) continue;
            if (double.TryParse(cell.Value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number)) { sum += number; numeric++; }
        }
        var text = $"{cells.ToString(CultureInfo.InvariantCulture)} cells";
        if (numeric > 0) text += $" · Sum {FormatSummaryNumber(sum)} · Average {FormatSummaryNumber(sum / numeric)}";
        _selectionSummary.Content = text; _selectionSummary.Accessibility.AccessibleName = $"Selected {text} · {SelectionRangeText(selection)}";
    }

    private static string FormatSummaryNumber(double value) => value.ToString("#,##0.00", CultureInfo.InvariantCulture);
    private static string ColumnNameForChrome(int column) { var value = column + 1; var result = string.Empty; while (value > 0) { value--; result = (char)('A' + value % 26) + result; value /= 26; } return result; }

    private void EnsureSurfaceBindings()
    {
        var surface = MainSurface(); if (surface is null) return;
        if (!ReferenceEquals(_boundSurface, surface))
        {
            if (_boundSurface is not null) { _boundSurface.LayoutChanged -= OnLayoutChanged; _boundSurface.SelectionRangeChanged -= OnSelectionRangeChanged; }
            _boundSurface = surface; _boundSurface.LayoutChanged += OnLayoutChanged; _boundSurface.SelectionRangeChanged += OnSelectionRangeChanged; EnsureGridTools();
        }
        var workbook = _workbook(); if (workbook is null || workbook.Sheets.Count == 0) return;
        var selected = Math.Clamp(_selectedSheet(), 0, workbook.Sheets.Count - 1);
        surface.ApplyLayoutState(DataSpreadsheetLayoutMetadata.Read(workbook.Sheets[selected].Metadata));
        RefreshSelectionSummary();
    }

    private void OnSelectionRangeChanged(DataSpreadsheetRange previous, DataSpreadsheetRange current) { SyncNameBox(); RefreshSelectionSummary(); }

    private void OnLayoutChanged(DataSpreadsheetLayoutState state)
    {
        var workbook = _workbook(); if (workbook is null || workbook.Sheets.Count == 0) return;
        var selected = Math.Clamp(_selectedSheet(), 0, workbook.Sheets.Count - 1);
        DataSpreadsheetLayoutMetadata.Write(workbook.Sheets[selected].Metadata, state); _markDirty();
    }

    private void EnsureGridTools()
    {
        var toolbar = _route.Root.DescendantsAndSelf().OfType<Container>().FirstOrDefault(element => element.Name == "Data.Grid.Toolbar");
        if (toolbar is null || toolbar.Children.Any(child => child.Name == "Data.Grid.Freeze")) return;
        var freeze = new HavenButton { Name = "Data.Grid.Freeze", Content = "Freeze panes", Variant = ButtonVariant.Tertiary }; freeze.Accessibility.AccessibleName = "Freeze panes above and left of the selected cell"; DataHavenScene.StyleToolbarButton(freeze);
        freeze.Invoked += (_, _) => { var surface = MainSurface(); if (surface is null) return; var rows = surface.ActiveRow; var columns = surface.ActiveColumn; if (rows == 0 && columns == 0) rows = 1; surface.SetFrozenPanes(rows, columns); };
        var unfreeze = new HavenButton { Name = "Data.Grid.Unfreeze", Content = "Unfreeze", Variant = ButtonVariant.Tertiary }; unfreeze.Accessibility.AccessibleName = "Unfreeze spreadsheet panes"; DataHavenScene.StyleToolbarButton(unfreeze); unfreeze.Invoked += (_, _) => MainSurface()?.SetFrozenPanes(0, 0);
        toolbar.Add(freeze); toolbar.Add(unfreeze);
    }

    private DataSpreadsheetSurface? MainSurface() => _route.GridHost.Children.OfType<DataSpreadsheetSurface>().FirstOrDefault();

    private static bool TryParseRange(string? text, out DataSpreadsheetRange range)
    {
        range = default; var value = (text ?? string.Empty).Trim(); if (value.Length == 0) return false;
        var parts = value.Split(':'); if (parts.Length == 1) { if (!TryParseAddress(parts[0], out var r, out var c)) return false; range = new DataSpreadsheetRange(r, c, r, c); return true; }
        if (parts.Length != 2 || !TryParseAddress(parts[0], out var r1, out var c1) || !TryParseAddress(parts[1], out var r2, out var c2)) return false;
        range = DataSpreadsheetRange.Normalize(r1, c1, r2, c2); return true;
    }

    private static bool TryParseAddress(string? text, out int row, out int column)
    {
        row = column = 0; var value = (text ?? string.Empty).Trim().Replace("$", string.Empty, StringComparison.Ordinal); if (value.Length < 2) return false; var split = 0; while (split < value.Length && char.IsLetter(value[split])) split++; if (split == 0 || split == value.Length || !int.TryParse(value[split..], out var oneBasedRow) || oneBasedRow < 1 || oneBasedRow > DataSpreadsheetSurface.MaximumRows) return false;
        long oneBasedColumn = 0; for (var index = 0; index < split; index++) { var letter = char.ToUpperInvariant(value[index]); if (letter is < 'A' or > 'Z') return false; oneBasedColumn = oneBasedColumn * 26 + letter - 'A' + 1; if (oneBasedColumn > DataSpreadsheetSurface.MaximumColumns) return false; } row = oneBasedRow - 1; column = (int)oneBasedColumn - 1; return column >= 0;
    }
}
