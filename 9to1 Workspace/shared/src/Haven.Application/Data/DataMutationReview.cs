using Haven.Core;

namespace Haven.Application;

public enum DataMutationReviewStatus { Pending, Approved, Rejected, Cancelled, Executed, Failed }

/// <summary>One exact before/after cell change proposed for review. Before values are captured from the workbook when the review is built.</summary>
public sealed record DataMutationCellChange(Guid SheetId, string SheetName, int Row, int Column, string BeforeValue, string BeforeFormula, string AfterValue, string AfterFormula)
{
    public string Address => DataFormulaReferenceUtility.ColumnName(Column) + (Row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string DescribeDifference() =>
        $"- {SheetName}!{Address} = {(string.IsNullOrWhiteSpace(BeforeFormula) ? BeforeValue : BeforeFormula)}\n+ {SheetName}!{Address} = {(string.IsNullOrWhiteSpace(AfterFormula) ? AfterValue : AfterFormula)}";
}

/// <summary>
/// Exact-action review for a proposed Data mutation (Specification s5.B.d.iv).
/// Creating, rejecting or cancelling a review never mutates the workbook.
/// Approval authorises only the displayed changes; it is not execution.
/// <see cref="Execute"/> re-checks the pinned workbook and every before-value
/// before applying anything, applies all changes or none (restoring originals
/// on failure), recalculates, and only then records the execution outcome as
/// a state separate from the proposal. A live-database change that requires a
/// recoverable backup cannot be approved until that backup is ready.
/// </summary>
public sealed class DataMutationReview
{
    private DataMutationReview(
        Guid workbookId, string description, IReadOnlyList<DataMutationCellChange> changes,
        string scopeSummary, bool schemaAffected, string recoverySummary,
        bool requiresBackup, bool backupReady, string? backupUnavailableReason)
    {
        WorkbookId = workbookId;
        Description = description;
        Changes = changes;
        ScopeSummary = scopeSummary;
        SchemaAffected = schemaAffected;
        RecoverySummary = recoverySummary;
        RequiresBackup = requiresBackup;
        BackupReady = backupReady;
        BackupUnavailableReason = backupUnavailableReason;
    }

    public Guid WorkbookId { get; }
    public string Description { get; }
    public IReadOnlyList<DataMutationCellChange> Changes { get; }
    public string ScopeSummary { get; }
    public bool SchemaAffected { get; }
    public string RecoverySummary { get; }
    public bool RequiresBackup { get; }
    public bool BackupReady { get; }
    public string? BackupUnavailableReason { get; }
    public DataMutationReviewStatus Status { get; private set; } = DataMutationReviewStatus.Pending;
    public string? ExecutionMessage { get; private set; }
    public int AffectedRecordCount => Changes.Count;
    public int AffectedFieldCount => Changes.Select(change => (change.SheetId, change.Column)).Distinct().Count();
    public bool CanApprove => Status == DataMutationReviewStatus.Pending && (!RequiresBackup || BackupReady);
    public bool HasExecuted => Status == DataMutationReviewStatus.Executed;

    /// <summary>Builds a review from proposed after-values, capturing each target cell's current value/formula as the before-state.</summary>
    public static DataMutationReview Propose(
        DataWorkbook workbook,
        string description,
        IReadOnlyList<(Guid SheetId, int Row, int Column, string AfterValue, string AfterFormula)> proposed,
        string? scopeSummary = null,
        string? recoverySummary = null,
        bool requiresBackup = false,
        bool backupReady = true,
        string? backupUnavailableReason = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(proposed);
        if (proposed.Count == 0) throw new ArgumentException("A mutation review must propose at least one cell change.", nameof(proposed));
        var changes = new List<DataMutationCellChange>();
        var seen = new HashSet<(Guid, int, int)>();
        foreach (var (sheetId, row, column, afterValue, afterFormula) in proposed)
        {
            if (row < 0) throw new ArgumentOutOfRangeException(nameof(proposed), "Review target rows cannot be negative.");
            if (column < 0) throw new ArgumentOutOfRangeException(nameof(proposed), "Review target columns cannot be negative.");
            if (!seen.Add((sheetId, row, column))) throw new ArgumentException("A mutation review cannot change the same cell twice.", nameof(proposed));
            var sheet = workbook.Sheets.FirstOrDefault(value => value.Id == sheetId)
                ?? throw new ArgumentException($"Review target sheet {sheetId} is not in this workbook.", nameof(proposed));
            var cell = sheet.GetCell(row, column);
            changes.Add(new DataMutationCellChange(sheetId, sheet.Name, row, column, cell?.Value ?? string.Empty, cell?.Formula ?? string.Empty, afterValue ?? string.Empty, afterFormula ?? string.Empty));
        }
        return new DataMutationReview(
            workbook.Id, description.Trim(), changes,
            scopeSummary ?? $"{changes.Count} cell(s) in {changes.Select(change => change.SheetName).Distinct(StringComparer.OrdinalIgnoreCase).Count()} sheet(s). No table or schema changes.",
            false,
            recoverySummary ?? "Workbook-local change. Before-values are retained in this review; restore them by rejecting a follow-up correction or reopening the last saved workbook revision.",
            requiresBackup, backupReady, backupUnavailableReason);
    }

    public void Approve()
    {
        EnsureStatus(DataMutationReviewStatus.Pending, "approve");
        if (!CanApprove)
            throw new InvalidOperationException($"Approval is unavailable: {BackupUnavailableReason ?? "the required recoverable backup is not ready."}");
        Status = DataMutationReviewStatus.Approved;
    }

    public void Reject()
    {
        EnsureStatus(DataMutationReviewStatus.Pending, "reject");
        Status = DataMutationReviewStatus.Rejected;
    }

    public void Cancel()
    {
        EnsureStatus(DataMutationReviewStatus.Pending, "cancel");
        Status = DataMutationReviewStatus.Cancelled;
    }

    /// <summary>
    /// Applies the approved changes exactly as proposed, or records why none
    /// were applied. Returns false (and marks the review Failed) when the
    /// workbook or any before-value changed since the review was built; the
    /// workbook is left untouched in that case.
    /// </summary>
    public bool Execute(DataWorkbook workbook, DataFormulaEngine? formulaEngine = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        EnsureStatus(DataMutationReviewStatus.Approved, "execute");
        if (workbook.Id != WorkbookId)
            return Fail($"Execution refused: this review targets workbook {WorkbookId}, not '{workbook.Title}' ({workbook.Id}). No data changed.");

        var sheets = new Dictionary<Guid, DataSheet>();
        foreach (var change in Changes)
        {
            if (!sheets.TryGetValue(change.SheetId, out var sheet))
            {
                var found = workbook.Sheets.FirstOrDefault(value => value.Id == change.SheetId);
                if (found is null) return Fail($"Execution refused: sheet '{change.SheetName}' is no longer in the workbook. No data changed.");
                sheets[change.SheetId] = sheet = found;
            }
            var cell = sheet.GetCell(change.Row, change.Column);
            var currentValue = cell?.Value ?? string.Empty;
            var currentFormula = cell?.Formula ?? string.Empty;
            if (!string.Equals(currentValue, change.BeforeValue, StringComparison.Ordinal) || !string.Equals(currentFormula, change.BeforeFormula, StringComparison.Ordinal))
                return Fail($"Execution refused: {change.SheetName}!{change.Address} changed after this review was created (now '{(string.IsNullOrWhiteSpace(currentFormula) ? currentValue : currentFormula)}'). Review the exact change again. No data changed.");
        }

        try
        {
            foreach (var change in Changes)
            {
                var sheet = sheets[change.SheetId];
                if (!string.IsNullOrWhiteSpace(change.AfterFormula))
                    sheet.SetCell(change.Row, change.Column, string.Empty, change.AfterFormula, DataCellKind.Formula);
                else
                    sheet.SetCell(change.Row, change.Column, change.AfterValue, null, DataCell.InferKind(change.AfterValue));
                var updated = sheet.GetCell(change.Row, change.Column);
                if (updated is not null) { updated.Metadata.Remove("xlsxCachedValue"); updated.Metadata.Remove("formulaCachedFallback"); updated.Metadata.Remove("formulaError"); }
            }
            if (formulaEngine is not null)
                _ = formulaEngine.Recalculate(workbook, Changes.Select(change => DataFormulaEngine.Address(sheets[change.SheetId], change.Row, change.Column)));
            Status = DataMutationReviewStatus.Executed;
            ExecutionMessage = $"Applied {Changes.Count} reviewed cell change(s) to {Description}.";
            return true;
        }
        catch (Exception exception)
        {
            foreach (var change in Changes)
            {
                var sheet = sheets[change.SheetId];
                if (!string.IsNullOrWhiteSpace(change.BeforeFormula))
                    sheet.SetCell(change.Row, change.Column, change.BeforeValue, change.BeforeFormula, DataCellKind.Formula);
                else
                    sheet.SetCell(change.Row, change.Column, change.BeforeValue, null, DataCell.InferKind(change.BeforeValue));
            }
            return Fail($"Execution failed and the reviewed cells were restored: {exception.Message}");
        }
    }

    private bool Fail(string message)
    {
        Status = DataMutationReviewStatus.Failed;
        ExecutionMessage = message;
        return false;
    }

    private void EnsureStatus(DataMutationReviewStatus required, string action)
    {
        if (Status != required) throw new InvalidOperationException($"Cannot {action} a mutation review in status {Status}; it must be {required}.");
    }
}
