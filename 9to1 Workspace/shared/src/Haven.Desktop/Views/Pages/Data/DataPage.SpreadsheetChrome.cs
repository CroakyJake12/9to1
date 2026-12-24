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
    private readonly HavenButton _newSheetButton = new() { Name = "Data.Sheet.New", Content = "+", Variant = ButtonVariant.Ghost };
    private readonly HavenText _selectionSummary = new() { Name = "Data.Sheet.SelectionSummary", Level = TextLevel.Caption };
    private bool _suppressNameBox;

    public DataSpreadsheetChromeController(DataHavenScene route, Func<DataWorkbook?> workbook, Func<int> selectedSheet, Action<int> selectSheet, Action? markDirty = null, Action? addSheet = null)
    {
        _route = route; _workbook = workbook; _selectedSheet = selectedSheet; _selectSheet = selectSheet; _markDirty = markDirty ?? (() => { }); _addSheet = addSheet; ConfigureChrome();
        _nameBox.Invalidated += (_, _) => NavigateFromNameBox(); _route.SelectedCellText.Invalidated += (_, _) => SyncNameBox(); _route.GridHost.Invalidated += (_, _) => { EnsureSurfaceBindings(); SyncNameBox(); }; _route.Explorer.Invalidated += (_, _) => RefreshSheetTabs(); _route.SheetNameInput.Invalidated += (_, _) => RefreshSheetTabs();
        EnsureSurfaceBindings(); SyncNameBox(); RefreshSheetTabs();
    }

    internal Input NameBox => _nameBox; internal Container FormulaBar => _formulaBar; internal Container SheetTabs => _sheetTabs; internal HavenButton NewSheetButton => _newSheetButton; internal HavenText SelectionSummary => _selectionSummary;
    internal void SelectSheet(int index) { _selectSheet(index); RefreshSheetTabs(); }

    private void ConfigureChrome()
    {
        _nameBox.Accessibility.AccessibleName = "Name box"; _nameBox.SetValue(HavenProperties.Width, HavenLength.Px(108)); _nameBox.SetValue(HavenProperties.MinWidth, HavenLength.Px(108)); _nameBox.SetValue(HavenProperties.Height, HavenLength.Px(26)); _nameBox.SetValue(HavenProperties.MinHeight, HavenLength.Px(26)); _nameBox.SetValue(HavenProperties.FontSize, 12d); _nameBox.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px")); _nameBox.SetValue(HavenProperties.Background, "Transparent"); _nameBox.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        _formulaBar.SetValue(HavenProperties.Background, "SurfaceRaised"); _formulaBar.SetValue(HavenProperties.BorderColor, "Border"); _formulaBar.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); _formulaBar.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0))); _formulaBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px")); _formulaBar.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        foreach (var element in new HavenElement[] { _route.SelectedCellText, _route.CellValueInput, _route.CellFormulaInput, _route.FormulaStatusText }) if (element.Parent is not null) element.Parent.Remove(element);
        // Native retained controls keep their original input/change handlers. Atlas: name box, fx, expression, active cell.
        var inputs = new Container { Name = "Data.Grid.FormulaInputs", Layout = HavenLayout.Grid, Columns = "108px Auto 1fr 2fr Auto", Rows = "Auto" };
        inputs.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        inputs.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 22px"));
        inputs.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
        _nameBox.SetValue(HavenProperties.Column, 0);
        var fx = new Haven.UI.Components.Text("fx") { Name = "Data.Grid.FormulaLabel", Level = TextLevel.Caption };
        fx.SetValue(HavenProperties.Column, 1); fx.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        fx.SetValue(HavenProperties.Foreground, "TextSecondary"); fx.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px")); fx.SetValue(HavenProperties.FontFamily, "Montserrat Italic"); fx.Accessibility.AccessibleName = "Formula";
        _route.CellValueInput.SetValue(HavenProperties.Column, 2); _route.CellFormulaInput.SetValue(HavenProperties.Column, 3);
        _route.CellValueInput.SetValue(HavenProperties.Height, HavenLength.Px(26)); _route.CellValueInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(26)); _route.CellValueInput.SetValue(HavenProperties.FontSize, 12d); _route.CellValueInput.SetValue(HavenProperties.Background, "Transparent"); _route.CellValueInput.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        _route.CellFormulaInput.SetValue(HavenProperties.Height, HavenLength.Px(26)); _route.CellFormulaInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(26)); _route.CellFormulaInput.SetValue(HavenProperties.FontSize, 12d); _route.CellFormulaInput.SetValue(HavenProperties.Background, "Transparent"); _route.CellFormulaInput.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        // Percent(100) widths (from NewInput) size these inputs against the
        // whole bar during grid measurement and push the active-cell label
        // off the right edge; Auto lets the 1fr/2fr tracks own the sizing.
        _route.CellValueInput.SetValue(HavenProperties.Width, HavenLength.Auto);
        _route.CellFormulaInput.SetValue(HavenProperties.Width, HavenLength.Auto);
        _route.SelectedCellText.SetValue(HavenProperties.Column, 4); _route.SelectedCellText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center); _route.SelectedCellText.SetValue(HavenProperties.Foreground, "TextSecondary");
        inputs.Add(_nameBox); inputs.Add(fx); inputs.Add(_route.CellValueInput); inputs.Add(_route.CellFormulaInput); inputs.Add(_route.SelectedCellText);
        _formulaBar.Add(inputs); _route.FormulaStatusText.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 22px")); _formulaBar.Add(_route.FormulaStatusText);
        _sheetTabs.SetValue(HavenProperties.Gap, HavenLength.Px(8)); _sheetTabs.SetValue(HavenProperties.Padding, HavenThickness.Parse("4px 22px")); _sheetTabs.SetValue(HavenProperties.Background, "SurfaceRaised"); _sheetTabs.SetValue(HavenProperties.BorderColor, "Border"); _sheetTabs.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); _sheetTabs.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll); _sheetTabs.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        _newSheetButton.Accessibility.AccessibleName = "New sheet"; _newSheetButton.SetValue(HavenProperties.MinHeight, HavenLength.Px(30)); _newSheetButton.SetValue(HavenProperties.Height, HavenLength.Px(30)); _newSheetButton.SetValue(HavenProperties.MinWidth, HavenLength.Px(30)); _newSheetButton.SetValue(HavenProperties.Width, HavenLength.Px(30)); _newSheetButton.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px")); _newSheetButton.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        _newSheetButton.Invoked += (_, _) => _addSheet?.Invoke();
        _selectionSummary.SetValue(HavenProperties.Foreground, "TextSecondary"); _selectionSummary.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center); _selectionSummary.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 8px"));

        var oldCellEditor = _route.Editor.Children.FirstOrDefault(child => child.Name == "Data.Cell.Editor"); var current = _route.Editor.Children.ToArray(); foreach (var child in current) _route.Editor.Remove(child);
        foreach (var child in current)
        {
            if (ReferenceEquals(child, oldCellEditor)) continue;
            if (ReferenceEquals(child, _route.GridHost)) { _route.Editor.Add(_formulaBar); _route.Editor.Add(child); _route.Editor.Add(_sheetTabs); } else _route.Editor.Add(child);
        }
    }

    private void NavigateFromNameBox()
    {
        if (_suppressNameBox) return; var surface = MainSurface(); if (surface is null) return;
        if (TryParseRange(_nameBox.Text, out var range))
        {
            var selection = surface.Selection;
            if (selection.StartRow == range.StartRow && selection.StartColumn == range.StartColumn && selection.EndRow == range.EndRow && selection.EndColumn == range.EndColumn) return;
            if (range.RowCount == 1 && range.ColumnCount == 1) surface.SelectCell(range.StartRow, range.StartColumn);
            else surface.SelectRange(range.StartRow, range.StartColumn, range.EndRow, range.EndColumn);
            SyncNameBox(); RefreshSelectionSummary();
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

    private bool _refreshingSheetTabs;

    private void RefreshSheetTabs()
    {
        // Add/Remove raise invalidation that can re-enter this refresh through
        // the Explorer/GridHost invalidated handlers while a rebuild is in
        // flight; re-adding the retained New-sheet button then threw
        // "already has a parent" and crashed the host. Guard reentrancy and
        // detach the retained buttons defensively before re-adding them.
        if (_refreshingSheetTabs) return;
        _refreshingSheetTabs = true;
        try
        {
        _sheetTabs.Children.ToList().ForEach(child => _sheetTabs.Remove(child)); var workbook = _workbook(); if (workbook is null) return; var selected = Math.Clamp(_selectedSheet(), 0, Math.Max(0, workbook.Sheets.Count - 1));
        if (_newSheetButton.Parent is not null) _newSheetButton.Parent.Remove(_newSheetButton);
        if (_selectionSummary.Parent is not null) _selectionSummary.Parent.Remove(_selectionSummary);
        _sheetTabs.Add(_newSheetButton);
        for (var index = 0; index < workbook.Sheets.Count; index++) { var captured = index; var sheet = workbook.Sheets[index]; var button = new HavenButton { Name = $"Data.Sheet.Tab.{sheet.Id:N}", Content = sheet.Name, Variant = index == selected ? ButtonVariant.Secondary : ButtonVariant.Ghost }; button.Accessibility.AccessibleName = $"Sheet {sheet.Name}"; button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30)); button.SetValue(HavenProperties.Height, HavenLength.Px(30)); button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 12px")); button.SetValue(HavenProperties.FontSize, 12d); button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(7))); button.Invoked += (_, _) => SelectSheet(captured); _sheetTabs.Add(button); }
        _sheetTabs.Add(_selectionSummary); RefreshSelectionSummary();
        }
        finally { _refreshingSheetTabs = false; }
    }

    // s5.B.d.i.3: the strip summary is derived from the actual selected cells, never from a copy.
    private void RefreshSelectionSummary()
    {
        var workbook = _workbook(); var surface = MainSurface();
        if (workbook is null || workbook.Sheets.Count == 0 || surface is null) { _selectionSummary.Content = string.Empty; _selectionSummary.Accessibility.AccessibleName = string.Empty; return; }
        var sheet = workbook.Sheets[Math.Clamp(_selectedSheet(), 0, workbook.Sheets.Count - 1)]; var selection = surface.Selection;
        long cells = (long)selection.RowCount * selection.ColumnCount;
        double sum = 0; var numeric = 0;
        foreach (var cell in sheet.Cells)
        {
            if (cell.Row < selection.StartRow || cell.Row > selection.EndRow || cell.Column < selection.StartColumn || cell.Column > selection.EndColumn) continue;
            if (double.TryParse(cell.Value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number)) { sum += number; numeric++; }
        }
        var text = cells == 1 ? "1 cell" : $"{cells.ToString(CultureInfo.InvariantCulture)} cells";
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
