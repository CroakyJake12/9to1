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
            var fontSize = RecoveredButton("Data.Format.FontSize", "11", CycleFontSize);
            fontSize.Accessibility.AccessibleName = "Cell font size (cycles 11, 12, 14, 16)";
            formatToolbar.Add(fontSize);
            var fontFamily = RecoveredButton("Data.Format.FontFamily", "Montserrat", CycleFontFamily);
            fontFamily.Accessibility.AccessibleName = "Cell font family (cycles Montserrat, Serif, Sans-serif)";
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
        return surface is null
            ? Workbook.Tables.FirstOrDefault(value => value.SheetId == sheet.Id)
            : Workbook.Tables.FirstOrDefault(value => value.SheetId == sheet.Id && value.Range.Contains(surface.ActiveRow, surface.ActiveColumn))
              ?? Workbook.Tables.FirstOrDefault(value => value.SheetId == sheet.Id);
    }

    private void ApplyWholeNumberValidation()
    {
        if (Workbook is null || CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return;
        var selection = surface.Selection; if (!ValidateCommandRange(selection, "apply validation")) return;
        var activity = BeginDataActivity("Data validation", $"Applying whole-number validation to {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}.");
        CaptureSpreadsheetUndo();
        Workbook.Validations.RemoveAll(rule => rule.SheetId == sheet.Id && RangesOverlap(rule.Range, selection));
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
        var selection = surface.Selection; var matches = Workbook.Validations.Where(rule => rule.SheetId == sheet.Id && RangesOverlap(rule.Range, selection)).ToArray(); if (matches.Length == 0) { _route.SetStatus("No validation rules overlap the selected range."); return; }
        CaptureSpreadsheetUndo(); foreach (var rule in matches) Workbook.Validations.Remove(rule); MarkDirty(); RenderCurrent(); _route.SetStatus($"Removed {matches.Length} validation rule(s).");
    }

    private void ApplySelectionFormat(string key, string value, string status)
    {
        if (CurrentSheet is not { } sheet || SpreadsheetSurface() is not { } surface) return; var selection = surface.Selection; if (!ValidateCommandRange(selection, "format this range")) return;
        var activity = BeginDataActivity("Format spreadsheet range", $"Formatting {Address(selection.StartRow, selection.StartColumn)}:{Address(selection.EndRow, selection.EndColumn)}.");
        CaptureSpreadsheetUndo(); DataSpreadsheetOperations.ApplyFormat(sheet, ToCoreRange(selection), new Dictionary<string, string?> { [key] = value }); MarkDirty(); RenderCurrent(); _route.SetStatus(status); CompleteDataActivity(activity, status);
    }

    // s5.B.d.i.1 toolbar font size: cycles the applied size for the selection.
    // The surface reads format.fontSize per cell (default 12); starting at the
    // Atlas-shown 11 matches the first-use label. Family stays the shared
    // Montserrat interface default per AGENTS.md; cell content families are
    // authored document data and are not overridden here.
    private void CycleFontSize()
    {
        var button = _route.Root.DescendantsAndSelf().OfType<HavenButton>().FirstOrDefault(element => element.Name == "Data.Format.FontSize");
        var current = button is not null && int.TryParse(button.Content?.ToString(), out var parsed) ? parsed : 11;
        var next = current switch { 11 => 12, 12 => 14, 14 => 16, _ => 11 };
        if (button is not null) button.Content = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ApplySelectionFormat(DataCellFormatMetadata.FontSize, next.ToString(System.Globalization.CultureInfo.InvariantCulture), $"Applied font size {next} to the selected cells.");
    }

    // s5.B.d.i.1 toolbar font family: cycles the applied cell-content family.
    // Interface chrome stays Montserrat via the shared theme (AGENTS.md);
    // this is authored document content formatting only.
    private void CycleFontFamily()
    {
        var button = _route.Root.DescendantsAndSelf().OfType<HavenButton>().FirstOrDefault(element => element.Name == "Data.Format.FontFamily");
        var current = button?.Content?.ToString() ?? "Montserrat";
        var (next, status) = current switch
        {
            "Montserrat" => ("Serif", "Applied Serif font family to the selected cells."),
            "Serif" => ("Sans-serif", "Applied Sans-serif font family to the selected cells."),
            _ => ("Montserrat", "Applied Montserrat font family to the selected cells."),
        };
        if (button is not null) button.Content = next;
        ApplySelectionFormat(DataCellFormatMetadata.FontFamily, next, status);
    }

    private DataValidationResult ValidateCellValue(DataSheet sheet, int row, int column, string value) => Workbook is null ? DataValidationResult.Valid : DataSpreadsheetOperations.ValidateValue(Workbook.Validations, sheet.Id, row, column, value);
    private static DataCellRange ToCoreRange(DataSpreadsheetRange range) => new() { StartRow = range.StartRow, StartColumn = range.StartColumn, EndRow = range.EndRow, EndColumn = range.EndColumn };
    private static bool RangesOverlap(DataCellRange left, DataSpreadsheetRange right) => left.StartRow <= right.EndRow && left.EndRow >= right.StartRow && left.StartColumn <= right.EndColumn && left.EndColumn >= right.StartColumn;

    private static HavenButton RecoveredButton(string name, string content, Action action)
    {
        var button = new HavenButton { Name = name, Content = content, Variant = ButtonVariant.Tertiary }; button.Accessibility.AccessibleName = content; DataHavenScene.StyleToolbarButton(button); button.Invoked += (_, _) => action(); return button;
    }

    private static Container RecoveredCard(string name)
    {
        var card = new Container { Name = name, Layout = HavenLayout.Vertical }; card.SetValue(HavenProperties.Background, "SurfaceRaised"); card.SetValue(HavenProperties.BorderColor, "Border"); card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)); card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14))); card.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px")); card.SetValue(HavenProperties.Gap, HavenLength.Px(8)); return card;
    }

    private static Container RecoveredToolbar(string name) { var toolbar = new Container { Name = name, Layout = HavenLayout.Wrap }; toolbar.SetValue(HavenProperties.Gap, HavenLength.Px(6)); toolbar.SetValue(HavenProperties.Overflow, HavenOverflow.Clip); return toolbar; }
    private static Input RecoveredInput(string name, string accessibleName, string placeholder) { var input = new Input { Name = name, Placeholder = placeholder }; input.Accessibility.AccessibleName = accessibleName; input.SetValue(HavenProperties.MinHeight, HavenLength.Px(38)); return input; }
}
