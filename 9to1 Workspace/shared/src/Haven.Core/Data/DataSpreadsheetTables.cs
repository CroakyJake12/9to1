namespace Haven.Core;

public static partial class DataSpreadsheetOperations
{
    /// <summary>Spreadsheet commands may replace plain range formatting, but
    /// cannot discard record identities or the views and keys attached to them.</summary>
    public static string? TableCreationError(DataWorkbook workbook, Guid sheetId, DataCellRange selection)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentNullException.ThrowIfNull(selection);
        if (!IsRange(selection) || !workbook.Sheets.Any(sheet => sheet.Id == sheetId))
            return "Choose a valid range on the current sheet.";
        foreach (var table in workbook.Tables.Where(item => item.SheetId == sheetId))
        {
            if (table.Range.EndRow < selection.StartRow || table.Range.StartRow > selection.EndRow ||
                table.Range.EndColumn < selection.StartColumn || table.Range.StartColumn > selection.EndColumn) continue;
            if (IsRecordTable(workbook, table))
                return $"The selection overlaps record table “{table.Name}”. Choose a separate range to keep its records and links.";
        }
        return null;
    }

    public static string? TableRemovalError(DataWorkbook workbook, Guid sheetId, DataTableDefinition table)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentNullException.ThrowIfNull(table);
        if (table.SheetId != sheetId || !workbook.Tables.Contains(table) || !workbook.Sheets.Any(sheet => sheet.Id == sheetId))
            return "The selected table has changed. Select it again.";
        return IsRecordTable(workbook, table)
            ? $"Removing “{table.Name}” would discard record identities or links. Keep this record table on the sheet."
            : null;
    }

    private static bool IsRecordTable(DataWorkbook workbook, DataTableDefinition table) =>
        table.RecordIdentityVersion != 0 || table.RelationalSchema is not null ||
        table.Records.Count != 0 || table.Fields.Count != 0 ||
        workbook.RecordViews.Any(view => view.TableID == table.Id) ||
        workbook.Relationships.Any(link => link.SourceTableID == table.Id || link.TargetTableID == table.Id);

    private static bool IsRange(DataCellRange range) => range.StartRow >= 0 && range.StartColumn >= 0 &&
        range.EndRow >= range.StartRow && range.EndColumn >= range.StartColumn;

    /// <summary>Subtract only the requested selection. Preserve the identity of
    /// the first surviving piece and give the other independent rules their own IDs.</summary>
    public static int ClearValidationRange(DataWorkbook workbook, Guid sheetId, DataCellRange selection)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentNullException.ThrowIfNull(selection);
        if (!IsRange(selection)) throw new ArgumentOutOfRangeException(nameof(selection));
        if (!workbook.Sheets.Any(sheet => sheet.Id == sheetId)) throw new InvalidOperationException("The sheet is no longer available.");
        var result = new List<DataValidationRule>();
        var changed = 0;
        foreach (var rule in workbook.Validations)
        {
            var range = rule.Range;
            var top = Math.Max(range.StartRow, selection.StartRow);
            var bottom = Math.Min(range.EndRow, selection.EndRow);
            var left = Math.Max(range.StartColumn, selection.StartColumn);
            var right = Math.Min(range.EndColumn, selection.EndColumn);
            if (rule.SheetId != sheetId || top > bottom || left > right)
            {
                result.Add(rule);
                continue;
            }

            changed++;
            var first = true;
            void Retain(int row, int column, int endRow, int endColumn)
            {
                result.Add(new DataValidationRule
                {
                    Id = first ? rule.Id : Guid.NewGuid(), SheetId = sheetId,
                    Range = new() { StartRow = row, StartColumn = column, EndRow = endRow, EndColumn = endColumn },
                    Kind = rule.Kind, AllowBlank = rule.AllowBlank, AllowedValues = [.. rule.AllowedValues],
                    Maximum = rule.Maximum, Minimum = rule.Minimum,
                    InputMessage = rule.InputMessage, ErrorMessage = rule.ErrorMessage
                });
                first = false;
            }
            if (range.StartRow < top) Retain(range.StartRow, range.StartColumn, top - 1, range.EndColumn);
            if (range.StartColumn < left) Retain(top, range.StartColumn, bottom, left - 1);
            if (right < range.EndColumn) Retain(top, right + 1, bottom, range.EndColumn);
            if (bottom < range.EndRow) Retain(bottom + 1, range.StartColumn, range.EndRow, range.EndColumn);
        }
        if (changed != 0) workbook.Validations = result;
        return changed;
    }
}
