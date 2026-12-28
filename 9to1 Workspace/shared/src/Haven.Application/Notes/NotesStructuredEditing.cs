using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Model operations on an already admitted Notes block/table. Hosts own authorization,
/// page selection, history/dirty state and saving: this class performs no I/O or
/// session admission. The same persisted list/table is edited in place, retaining
/// untouched cell/item identity and formatting across both retained and older hosts.
/// </summary>
public static class NotesStructuredEditing
{
    public static NotesListItem? FindListItem(NotesBlock? block, Guid itemId) =>
        block?.List?.Items.FirstOrDefault(item => item.Id == itemId);

    /// <summary>Null members mean leave that field unchanged. True means the exact item exists.</summary>
    public static bool UpdateListItem(NotesBlock? block, Guid itemId, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (FindListItem(block, itemId) is not { } item) return false;
        PatchListItem(item, text, isChecked, level);
        return true;
    }

    /// <summary>Older retained controls must still refer to the same item instance they rendered.</summary>
    public static bool UpdateListItem(NotesBlock block, NotesListItem expected, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (!ReferenceEquals(FindListItem(block, expected.Id), expected)) return false;
        PatchListItem(expected, text, isChecked, level);
        return true;
    }

    internal static int ClampListLevel(int level) => Math.Clamp(level, 0, 8);

    // The editor has already resolved this exact item before its synchronous
    // history boundary. Do not scan a large selected list a second time per key.
    internal static void PatchListItem(NotesListItem item, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (text is not null) item.Text = text;
        if (isChecked is { } completed) item.Checked = completed;
        if (level is { } nesting) item.Level = ClampListLevel(nesting);
    }

    public static void SetListKind(NotesListData list, NotesListKind kind) => list.Kind = kind;

    public static void AddListItem(NotesListData list) =>
        list.Items.Add(new NotesListItem { Text = "New item" });

    public static NotesTableCell? FindTableCell(NotesBlock? block, Guid cellId) =>
        block?.Table?.Rows.SelectMany(row => row.Cells).FirstOrDefault(cell => cell.Id == cellId);

    /// <summary>Null cell text becomes empty. True means the exact cell exists.</summary>
    public static bool UpdateTableCell(NotesBlock? block, Guid cellId, string? text)
    {
        if (FindTableCell(block, cellId) is not { } cell) return false;
        PatchTableCell(cell, text);
        return true;
    }

    /// <summary>Older retained controls cannot update a replacement cell from a stale callback.</summary>
    public static bool UpdateTableCell(NotesBlock block, NotesTableCell expected, string? text)
    {
        if (!ReferenceEquals(FindTableCell(block, expected.Id), expected)) return false;
        PatchTableCell(expected, text);
        return true;
    }

    // Same synchronous selected-cell identity as before; no second table scan.
    internal static void PatchTableCell(NotesTableCell cell, string? text) =>
        cell.Text = text ?? string.Empty;

    /// <summary>
    /// The retained editor's existing selected-cell position; its fallback is the
    /// last row and first-row's last column, not the last cell of a ragged row.
    /// </summary>
    public static (int Row, int Column) TableCellPosition(NotesTableData table, Guid? selected)
    {
        if (selected is { } selectedId)
            for (var row = 0; row < table.Rows.Count; row++)
                for (var column = 0; column < table.Rows[row].Cells.Count; column++)
                    if (table.Rows[row].Cells[column].Id == selectedId) return (row, column);
        return (Math.Max(0, table.Rows.Count - 1), Math.Max(0, table.Rows.FirstOrDefault()?.Cells.Count - 1 ?? 0));
    }

    /// <summary>
    /// Insert at the given index. Legacy Notes append sizes a new row from the
    /// first row (minimum one cell); the retained editor uses the widest row.
    /// </summary>
    public static NotesTableRow InsertTableRow(NotesTableData table, int index, bool useFirstRowWidth)
    {
        var columns = useFirstRowWidth
            ? Math.Max(1, table.Rows.FirstOrDefault()?.Cells.Count ?? 1)
            : table.Rows.Select(row => row.Cells.Count).DefaultIfEmpty(0).Max();
        var row = new NotesTableRow();
        for (var column = 0; column < columns; column++) row.Cells.Add(new NotesTableCell());
        table.Rows.Insert(Math.Clamp(index, 0, table.Rows.Count), row);
        return row;
    }

    /// <summary>
    /// Insert the same logical column index in each row, or append individually
    /// when the index is null (the older Notes toolbar's ragged-row behavior).
    /// </summary>
    public static void InsertTableColumn(NotesTableData table, int? index)
    {
        foreach (var row in table.Rows)
            row.Cells.Insert(index is { } position ? Math.Clamp(position, 0, row.Cells.Count) : row.Cells.Count,
                new NotesTableCell());
    }

    public static bool CanRemoveTableRow(NotesTableData table) => table.Rows.Count > 1;

    public static bool RemoveTableRow(NotesTableData table, int index)
    {
        if (!CanRemoveTableRow(table)) return false;
        table.Rows.RemoveAt(Math.Clamp(index, 0, table.Rows.Count - 1));
        return true;
    }

    // Empty legacy Notes tables still accept the no-op column removal; callers
    // independently retain their historical history/dirty behavior for that case.
    public static bool CanRemoveTableColumn(NotesTableData table) =>
        table.Rows.All(row => row.Cells.Count > 1);

    public static bool RemoveTableColumn(NotesTableData table, int? index)
    {
        if (!CanRemoveTableColumn(table)) return false;
        foreach (var row in table.Rows)
            row.Cells.RemoveAt(index is { } position ? Math.Clamp(position, 0, row.Cells.Count - 1) : row.Cells.Count - 1);
        return true;
    }

    /// <summary>Nearest cell to the old selected position after a row/column edit.</summary>
    public static Guid? TableCellAt(NotesTableData table, int row, int column)
    {
        if (table.Rows.Count == 0) return null;
        var cells = table.Rows[Math.Clamp(row, 0, table.Rows.Count - 1)].Cells;
        return cells.Count == 0 ? null : cells[Math.Clamp(column, 0, cells.Count - 1)].Id;
    }
}
