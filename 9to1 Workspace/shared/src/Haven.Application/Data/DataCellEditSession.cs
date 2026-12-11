using Haven.Core;

namespace Haven.Application;

/// <summary>
/// One pending cell expression edit (Specification s5.B.d.ii). The target sheet
/// and cell are pinned when the edit begins; later selection movement cannot
/// redirect a commit to a different cell. Begin/Update/InsertFunction/Cancel
/// never mutate the workbook. Only <see cref="DataCellEditSession.Commit"/>
/// applies the pending text, to the pinned cell, and recalculates from it so
/// the displayed value and any error come from the calculation result.
/// </summary>
public sealed record DataPendingCellEdit(
    Guid WorkbookId,
    Guid SheetId,
    string SheetName,
    int Row,
    int Column,
    string OriginalFormula,
    string OriginalValue,
    string PendingText)
{
    public string Address => DataFormulaReferenceUtility.ColumnName(Column) + (Row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool PendingIsFormula => PendingText.TrimStart().StartsWith("=", StringComparison.Ordinal);
}

public sealed record DataCellEditCommitResult(
    DataPendingCellEdit Edit,
    string Formula,
    string DisplayedValue,
    bool IsError,
    IReadOnlyList<DataFormulaIssue> Issues);

public sealed class DataCellEditSession(DataWorkbook workbook, DataFormulaEngine? formulaEngine = null)
{
    private static readonly string[] StaleFormulaMetadataKeys = ["xlsxCachedValue", "formulaCachedFallback", "formulaError"];
    private readonly DataFormulaEngine _engine = formulaEngine ?? new();

    public DataWorkbook Workbook { get; } = workbook ?? throw new ArgumentNullException(nameof(workbook));
    public DataPendingCellEdit? Pending { get; private set; }
    public bool IsEditing => Pending is not null;

    public DataPendingCellEdit BeginEdit(DataSheet sheet, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (Pending is not null) throw new InvalidOperationException("Finish or cancel the pending cell edit before beginning another.");
        if (row < 0) throw new ArgumentOutOfRangeException(nameof(row));
        if (column < 0) throw new ArgumentOutOfRangeException(nameof(column));
        if (!Workbook.Sheets.Any(value => value.Id == sheet.Id))
            throw new ArgumentException("The edit sheet does not belong to this workbook.", nameof(sheet));
        var cell = sheet.GetCell(row, column);
        var originalFormula = cell?.Formula ?? string.Empty;
        var originalValue = cell?.Value ?? string.Empty;
        Pending = new DataPendingCellEdit(
            Workbook.Id, sheet.Id, sheet.Name, row, column,
            originalFormula, originalValue,
            string.IsNullOrWhiteSpace(originalFormula) ? originalValue : originalFormula);
        return Pending;
    }

    public DataPendingCellEdit UpdatePendingText(string text)
    {
        var pending = RequirePending();
        Pending = pending with { PendingText = text ?? string.Empty };
        return Pending;
    }

    /// <summary>
    /// Inserts a function call into the current pending expression instead of
    /// replacing unrelated text (s5.B.d.ii.2). The insertion point is the end
    /// of the pending text (caret-at-end model): an empty edit becomes
    /// "=NAME(", a formula gains "NAME(" at the end, and a plain value is
    /// wrapped as "=NAME(value". Closing parentheses and arguments remain the
    /// user's next input, so nothing is silently completed.
    /// </summary>
    public DataPendingCellEdit InsertFunction(string functionName)
    {
        var pending = RequirePending();
        if (string.IsNullOrWhiteSpace(functionName) || functionName.Any(character => !(char.IsLetterOrDigit(character) || character == '.' || character == '_')))
            throw new ArgumentException("Function names contain only letters, digits, dots and underscores.", nameof(functionName));
        var token = functionName.Trim().ToUpperInvariant() + "(";
        var text = pending.PendingText;
        var updated = string.IsNullOrWhiteSpace(text)
            ? "=" + token
            : text.TrimStart().StartsWith("=", StringComparison.Ordinal)
                ? text + token
                : "=" + token + text.Trim();
        Pending = pending with { PendingText = updated };
        return Pending;
    }

    public DataCellEditCommitResult Commit()
    {
        var pending = RequirePending();
        var sheet = Workbook.Sheets.FirstOrDefault(value => value.Id == pending.SheetId)
            ?? throw new InvalidOperationException($"The sheet targeted by the pending edit ({pending.SheetName}) is no longer in this workbook. Cancel the edit; nothing was applied.");
        var text = pending.PendingText.Trim();
        if (text.StartsWith("=", StringComparison.Ordinal))
        {
            sheet.SetCell(pending.Row, pending.Column, string.Empty, text, DataCellKind.Formula);
        }
        else if (text.Length == 0 && !string.IsNullOrWhiteSpace(pending.OriginalFormula))
        {
            // Clearing a formula retains its last calculated value as a literal,
            // captured before the edit began rather than read back after it.
            sheet.SetCell(pending.Row, pending.Column, pending.OriginalValue, null, DataCell.InferKind(pending.OriginalValue));
        }
        else
        {
            sheet.SetCell(pending.Row, pending.Column, text, null, DataCell.InferKind(text));
        }
        var updated = sheet.GetCell(pending.Row, pending.Column);
        if (updated is not null) foreach (var key in StaleFormulaMetadataKeys) updated.Metadata.Remove(key);
        var report = _engine.Recalculate(Workbook, [DataFormulaEngine.Address(sheet, pending.Row, pending.Column)]);
        updated = sheet.GetCell(pending.Row, pending.Column);
        // Recalculation writes fresh formula-error metadata for error results; it is authoritative.
        var isError = updated is not null && updated.Metadata.TryGetValue("formulaError", out var error) && !string.IsNullOrWhiteSpace(error);
        Pending = null;
        return new DataCellEditCommitResult(
            pending,
            updated?.Formula ?? string.Empty,
            updated?.Value ?? string.Empty,
            isError,
            report.Issues.Where(issue => issue.SheetId == sheet.Id && string.Equals(issue.CellAddress, pending.Address, StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    /// <summary>Discards the pending expression. The workbook was never touched by Begin/Update/InsertFunction, so cancel needs no rollback write.</summary>
    public DataPendingCellEdit Cancel()
    {
        var pending = RequirePending();
        Pending = null;
        return pending;
    }

    private DataPendingCellEdit RequirePending() =>
        Pending ?? throw new InvalidOperationException("No cell edit is pending. Begin an edit before updating, committing or cancelling it.");
}
