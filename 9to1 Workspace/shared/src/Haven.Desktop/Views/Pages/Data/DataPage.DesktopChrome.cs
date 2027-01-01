using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private void InitializeRecoveredDataUi()
    {
        var toolbar = _route.Root.DescendantsAndSelf().OfType<Container>().FirstOrDefault(element => element.Name == "Data.Grid.Toolbar");
        // Keep the nine recovered format/validation controls on their own scrollable row below the
        // grid toolbar: appending them to Data.Grid.Toolbar clipped essential controls at laptop widths.
        if (toolbar is not null && toolbar.Parent is Container editor && !editor.Children.Any(child => child.Name == "Data.Format.Toolbar"))
        {
            var formatToolbar = RecoveredToolbar("Data.Format.Toolbar");
            formatToolbar.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 22px"));
            formatToolbar.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
            formatToolbar.SetValue(HavenProperties.Background, "SurfaceRaised");
            formatToolbar.SetValue(HavenProperties.BorderColor, "Border");
            formatToolbar.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
            formatToolbar.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            formatToolbar.Add(RecoveredButton("Data.Validation.WholeNumber", "Whole #", ApplyWholeNumberValidation));
            formatToolbar.Add(RecoveredButton("Data.Validation.Clear", "Clear validation", ClearValidation));
            formatToolbar.Add(RecoveredButton("Data.Format.Bold", "Bold", () => ApplySelectionFormat(DataCellFormatMetadata.FontWeight, "700", "Applied bold formatting.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Italic", "Italic", () => ApplySelectionFormat(DataCellFormatMetadata.Italic, "true", "Applied italic formatting.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Underline", "Underline", () => ApplySelectionFormat(DataCellFormatMetadata.Underline, "true", "Applied underline formatting.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Fill", "Fill", () => ApplySelectionFormat(DataCellFormatMetadata.Fill, "AccentSubtle", "Applied cell fill.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Border", "Border", () => ApplySelectionFormat(DataCellFormatMetadata.Border, "Accent", "Applied cell border.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Left", "Align left", () => ApplySelectionFormat(DataCellFormatMetadata.HorizontalAlignment, "left", "Left-aligned selected cells.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Center", "Center", () => ApplySelectionFormat(DataCellFormatMetadata.HorizontalAlignment, "center", "Centered selected cells.")));
            var fontSize = RecoveredButton("Data.Format.FontSize", "Font size", () => OpenFontSizeMenu(_more));
            fontSize.Accessibility.AccessibleName = "Cell font size";
            formatToolbar.Add(fontSize);
            var fontFamily = RecoveredButton("Data.Format.FontFamily", "Font", () => OpenFontMenu(_more));
            fontFamily.Accessibility.AccessibleName = "Cell font family";
            formatToolbar.Add(fontFamily);
            formatToolbar.Add(RecoveredButton("Data.Format.Decimal", "0.00", () => ApplySelectionFormat(DataCellFormatMetadata.NumberFormat, "0.00", "Applied decimal number format.")));
            formatToolbar.Add(RecoveredButton("Data.Format.Percent", "%", () => ApplySelectionFormat(DataCellFormatMetadata.NumberFormat, "percent", "Applied percentage number format.")));
            var siblings = editor.Children.ToArray();
            foreach (var child in siblings) editor.Remove(child);
            foreach (var child in siblings) { editor.Add(child); if (ReferenceEquals(child, toolbar)) editor.Add(formatToolbar); }
        }
        InitializeCharting();
    }

    private void SyncRecoveredDataUi()
    {
        if (CurrentSheet is { } sheet && SpreadsheetSurface() is { } surface)
        {
            var table = Workbook?.Tables.FirstOrDefault(value => value.SheetId == sheet.Id && value.Range.Contains(surface.ActiveRow, surface.ActiveColumn))
                ?? Workbook?.Tables.FirstOrDefault(value => value.SheetId == sheet.Id);
            surface.ApplyTableDefinition(table);
        }
        SyncChartUi();
    }

    private DataTableDefinition? CurrentTableDefinition(DataSheet sheet, DataSpreadsheetSurface? surface = null)
    {
        if (Workbook is null) return null;
        surface ??= SpreadsheetSurface();
        // Operations apply to the active cell's table. Picking the first table
        // on an unrelated part of the sheet can delete or filter other data.
        return surface is null ? null : Workbook.Tables.FirstOrDefault(value =>
            value.SheetId == sheet.Id && value.Range.Contains(surface.ActiveRow, surface.ActiveColumn));
    }

    private void ApplyWholeNumberValidation()
    {
        if (Workbook is null || CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return;
        var selection = surface.Selection; if (!ValidateCommandRange(selection, "apply validation")) return;
        var activity = BeginDataActivity("Data validation", $"Applying whole-number validation to {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}.");
        CaptureSpreadsheetUndo();
        DataSpreadsheetOperations.ClearValidationRange(Workbook, sheet.Id, ToCoreRange(selection));
        Workbook.Validations.Add(new DataValidationRule
        {
            SheetId = sheet.Id, Range = ToCoreRange(selection), Kind = DataValidationKind.WholeNumber, AllowBlank = true,
            ErrorMessage = "Enter a whole number or leave the cell blank."
        });
        MarkDirty(); RenderCurrent(); var result = $"Whole-number validation applied to {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}."; _route.SetStatus(result); CompleteDataActivity(activity, result);
    }

    private void ClearValidation()
    {
        if (Workbook is null || CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return;
        var selection = surface.Selection;
        if (!ValidateCommandRange(selection, "clear validation")) return;
        if (!Workbook.Validations.Any(rule => rule.SheetId == sheet.Id && RangesOverlap(rule.Range, selection)))
        {
            _route.SetStatus("No validation rules overlap the selected range.");
            return;
        }
        CaptureSpreadsheetUndo();
        DataSpreadsheetOperations.ClearValidationRange(Workbook, sheet.Id, ToCoreRange(selection));
        MarkDirty();
        RenderCurrent();
        _route.SetStatus($"Cleared validation from {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}.");
    }

    private void ApplySelectionFormat(string key, string? value, string status)
    {
        if (CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return; var selection = surface.Selection; if (!ValidateCommandRange(selection, "format this range")) return;
        if (value is not null && (key is DataCellFormatMetadata.FontWeight or DataCellFormatMetadata.Italic
            or DataCellFormatMetadata.Underline or DataCellFormatMetadata.Fill or DataCellFormatMetadata.Border)
            && SelectionHasFormat(sheet, selection, key, value))
        {
            value = null;
            status = "Removed formatting from the selection.";
        }
        var activity = BeginDataActivity("Format spreadsheet range", $"Formatting {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}.");
        CaptureSpreadsheetUndo(); DataSpreadsheetOperations.ApplyFormat(sheet, ToCoreRange(selection), new Dictionary<string, string?> { [key] = value }); MarkDirty(); RenderCurrent(); _route.SetStatus(status); CompleteDataActivity(activity, status);
    }

    private DataValidationResult ValidateCellValue(DataSheet sheet, int row, int column, string value) => Workbook is null ? DataValidationResult.Valid : DataSpreadsheetOperations.ValidateValue(Workbook.Validations, sheet.Id, row, column, value);
    private static DataCellRange ToCoreRange(DataSpreadsheetRange range) => new() { StartRow = range.StartRow, StartColumn = range.StartColumn, EndRow = range.EndRow, EndColumn = range.EndColumn };
    private static bool RangesOverlap(DataCellRange left, DataSpreadsheetRange right) => left.StartRow <= right.EndRow && left.EndRow >= right.StartRow && left.StartColumn <= right.EndColumn && left.EndColumn >= right.StartColumn;

    private static HavenButton RecoveredButton(string name, string content, Action action)
    {
        var button = new HavenButton { Name = name, Content = content, Variant = ButtonVariant.Ghost }; button.Accessibility.AccessibleName = content; DataHavenScene.StyleToolbarButton(button); button.Invoked += (_, _) => action(); return button;
    }

    private static Container RecoveredCard(string name)
    {
        var card = new Container { Name = name, Layout = HavenLayout.Vertical }; card.SetValue(HavenProperties.Background, "SurfaceRaised"); card.SetValue(HavenProperties.BorderColor, "Border"); card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14))); card.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px")); card.SetValue(HavenProperties.Gap, HavenLength.Px(8)); return card;
    }

    private static Container RecoveredToolbar(string name) { var toolbar = new Container { Name = name, Layout = HavenLayout.Wrap }; toolbar.SetValue(HavenProperties.Gap, HavenLength.Px(6)); toolbar.SetValue(HavenProperties.Overflow, HavenOverflow.Clip); return toolbar; }
    private static Input RecoveredInput(string name, string accessibleName, string placeholder) { var input = new Input { Name = name, Placeholder = placeholder }; input.Accessibility.AccessibleName = accessibleName; input.SetValue(HavenProperties.MinHeight, HavenLength.Px(38)); return input; }
}
