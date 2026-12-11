using Avalonia.Headless.XUnit;
using Haven.Core;
using Haven.Desktop.Views.Pages.Data;
using Haven.UI;

namespace Haven.Desktop.Tests;

public sealed class DataSpreadsheetChromeTests
{
    [AvaloniaFact]
    public void Spreadsheet_chrome_places_name_formula_and_sheet_tabs_around_the_retained_grid()
    {
        var workbook = DataWorkbook.Create("Chrome"); workbook.Sheets.Add(DataSheet.Create(1, "Second")); workbook.Sheets[0].SetCell(0, 0, "2"); workbook.Sheets[0].SetCell(0, 1, "4"); workbook.Sheets[0].SetCell(1, 0, "6"); using var scene = new DataHavenScene(); var selectedSheet = 0; var addedSheets = 0; scene.CellSelected += (row, column) => scene.SetSelectedCell(workbook.Sheets[selectedSheet].GetCell(row, column), row, column); var chrome = new DataSpreadsheetChromeController(scene, () => workbook, () => selectedSheet, index => selectedSheet = index, addSheet: () => addedSheets++); scene.SetWorkbook(workbook, 0, 1, 0, 0, 0, 0, 0, 0, null);
        Assert.DoesNotContain(scene.Root.DescendantsAndSelf(), element => element.Name == "Data.Cell.Editor"); var children = scene.Editor.Children.ToArray(); var formulaIndex = Array.IndexOf(children, chrome.FormulaBar); var gridIndex = Array.IndexOf(children, scene.GridHost); var tabsIndex = Array.IndexOf(children, chrome.SheetTabs); Assert.True(formulaIndex >= 0 && formulaIndex < gridIndex && gridIndex < tabsIndex);
        // s5.B.d.i.3: the strip is New-sheet "+", the named sheets, then the derived selection summary.
        Assert.Equal(4, chrome.SheetTabs.Children.Count); Assert.Equal("Data.Sheet.New", chrome.SheetTabs.Children[0].Name); Assert.Equal("New sheet", chrome.NewSheetButton.Accessibility.AccessibleName); Assert.Equal("1 cell · Sum 2.00 · Average 2.00", chrome.SelectionSummary.Content);
        Assert.True(chrome.NewSheetButton.KeyDown(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None))); Assert.True(chrome.NewSheetButton.KeyUp(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None))); Assert.Equal(1, addedSheets);
        chrome.NameBox.Text = "C12"; var grid = Assert.Single(scene.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.Equal(11, grid.ActiveRow); Assert.Equal(2, grid.ActiveColumn); Assert.Equal("C12", chrome.NameBox.Text);
        grid.SelectCell(2, 1); Assert.Equal("B3", chrome.NameBox.Text);
        grid.SelectRange(0, 0, 1, 1); Assert.Equal("A1:B2", chrome.NameBox.Text); Assert.Equal("4 cells · Sum 12.00 · Average 4.00", chrome.SelectionSummary.Content);
        chrome.NameBox.Text = "B2:C3"; Assert.Equal(2, grid.ActiveRow); Assert.Equal(2, grid.ActiveColumn); Assert.Equal("B2:C3", chrome.NameBox.Text);
        chrome.SelectSheet(1); Assert.Equal(1, selectedSheet); scene.Root.ValidateUniqueNames();
    }

    [AvaloniaFact]
    public void Spreadsheet_layout_changes_persist_to_sheet_metadata_and_reload_with_freeze_controls()
    {
        var workbook = DataWorkbook.Create("Layout"); var dirty = false;
        using (var scene = new DataHavenScene())
        {
            _ = new DataSpreadsheetChromeController(scene, () => workbook, () => 0, _ => { }, () => dirty = true); scene.SetWorkbook(workbook, 0, 1, 0, 0, 0, 0, 0, 0, null);
            var grid = Assert.Single(scene.GridHost.Children.OfType<DataSpreadsheetSurface>()); grid.SetFrozenPanes(2, 1); grid.SetColumnWidth(0, 210);
            Assert.True(dirty); var state = DataSpreadsheetLayoutMetadata.Read(workbook.Sheets[0].Metadata); Assert.Equal(2, state.FrozenRows); Assert.Equal(1, state.FrozenColumns); Assert.Equal(210, state.ColumnWidths[0], 3);
            Assert.Contains(scene.Root.DescendantsAndSelf(), element => element.Name == "Data.Grid.Freeze"); Assert.Contains(scene.Root.DescendantsAndSelf(), element => element.Name == "Data.Grid.Unfreeze");
        }
        using var reloadedScene = new DataHavenScene(); _ = new DataSpreadsheetChromeController(reloadedScene, () => workbook, () => 0, _ => { }); reloadedScene.SetWorkbook(workbook, 0, 1, 0, 0, 0, 0, 0, 0, null);
        var reloaded = Assert.Single(reloadedScene.GridHost.Children.OfType<DataSpreadsheetSurface>()); Assert.Equal(2, reloaded.FrozenRows); Assert.Equal(1, reloaded.FrozenColumns); Assert.Equal(210, reloaded.ColumnWidthAt(0), 3);
    }
}
