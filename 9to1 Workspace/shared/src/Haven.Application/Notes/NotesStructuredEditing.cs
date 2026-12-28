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
    public static TItem? FindTextValue<TIdentity, TItem>(IEnumerable<TItem>? items, TIdentity id)
        where TItem : class, IStructuredNotesText<TIdentity> =>
        items?.FirstOrDefault(item => EqualityComparer<TIdentity>.Default.Equals(item.Id, id));

    public static NotesListItem? FindListItem(NotesBlock? block, Guid itemId) =>
        FindTextValue<Guid, NotesListItem>(block?.List?.Items, itemId);

    /// <summary>Null members mean leave that field unchanged. True means the exact item exists.</summary>
    public static bool UpdateListItem(NotesBlock? block, Guid itemId, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (FindListItem(block, itemId) is not { } item) return false;
        PatchListItem<Guid>(item, text, isChecked, level);
        return true;
    }

    /// <summary>Older retained controls must still refer to the same item instance they rendered.</summary>
    public static bool UpdateListItem(NotesBlock block, NotesListItem expected, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (!ReferenceEquals(FindListItem(block, expected.Id), expected)) return false;
        PatchListItem<Guid>(expected, text, isChecked, level);
        return true;
    }

    internal static int ClampListLevel(int level) => Math.Clamp(level, 0, 8);

    // The editor has already resolved this exact item before its synchronous
    // history boundary. Do not scan a large selected list a second time per key.
    public static void PatchListItem<TIdentity>(IStructuredNotesListItem<TIdentity> item, string? text = null,
        bool? isChecked = null, int? level = null)
    {
        if (text is not null) item.Text = text;
        if (isChecked is { } completed) item.Checked = completed;
        if (level is { } nesting) item.Level = ClampListLevel(nesting);
    }

    public static void SetListKind(NotesListData list, NotesListKind kind) => list.Kind = kind;

    public static void AddListItem(NotesListData list) =>
        AddListItem<Guid, NotesListItem>(list.Items, "New item", list.Items.Count);

    /// <summary>Create a default item with its own native identity; the caller supplies the
    /// insertion position and text. Imported previously assigned IDs are different operations.</summary>
    public static TItem AddListItem<TIdentity, TItem>(List<TItem> items, string? text, int index)
        where TItem : IStructuredNotesListItem<TIdentity>, new()
    {
        var item = new TItem { Text = text ?? string.Empty };
        items.Insert(Math.Clamp(index, 0, items.Count), item);
        return item;
    }

    public static TCell? FindCell<TIdentity, TRow, TCell>(IEnumerable<TRow>? rows, TIdentity id)
        where TRow : IStructuredNotesTableRow<TCell>
        where TCell : class, IStructuredNotesTableCell<TIdentity>
    {
        if (rows is null) return null;
        foreach (var row in rows)
            if (FindTextValue<TIdentity, TCell>(row.Cells, id) is { } cell) return cell;
        return null;
    }

    public static NotesTableCell? FindTableCell(NotesBlock? block, Guid cellId) =>
        FindCell<Guid, NotesTableRow, NotesTableCell>(block?.Table?.Rows, cellId);

    /// <summary>Null cell text becomes empty. True means the exact cell exists.</summary>
    public static bool UpdateTableCell(NotesBlock? block, Guid cellId, string? text)
    {
        if (FindTableCell(block, cellId) is not { } cell) return false;
        PatchTableCell<Guid>(cell, text);
        return true;
    }

    /// <summary>Older retained controls cannot update a replacement cell from a stale callback.</summary>
    public static bool UpdateTableCell(NotesBlock block, NotesTableCell expected, string? text)
    {
        if (!ReferenceEquals(FindTableCell(block, expected.Id), expected)) return false;
        PatchTableCell<Guid>(expected, text);
        return true;
    }

    // Same synchronous selected-cell identity as before; no second table scan.
    public static void PatchTableCell<TIdentity>(IStructuredNotesTableCell<TIdentity> cell, string? text) =>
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
        return InsertTableRow<NotesTableRow, NotesTableCell>(table.Rows, index, columns);
    }

    /// <summary>Physical row insertion over the caller's exact admitted model. Width/topology and
    /// any parallel track measurements are policies of the caller, not a cross-model conversion.</summary>
    public static TRow InsertTableRow<TRow, TCell>(List<TRow> rows, int index, int columns)
        where TRow : IStructuredNotesTableRow<TCell>, new()
        where TCell : new()
    {
        var row = new TRow();
        for (var column = 0; column < columns; column++) row.Cells.Add(new TCell());
        rows.Insert(Math.Clamp(index, 0, rows.Count), row);
        return row;
    }

    /// <summary>
    /// Insert the same logical column index in each row, or append individually
    /// when the index is null (the older Notes toolbar's ragged-row behavior).
    /// </summary>
    public static void InsertTableColumn(NotesTableData table, int? index) =>
        InsertTableColumn<NotesTableRow, NotesTableCell>(table.Rows, index, clampToRow: true);

    /// <summary>Physical column insertion. The rich Boards owner admits an exact rectangular
    /// coordinate; old Notes permits individually clamped/append positions in ragged rows.</summary>
    public static void InsertTableColumn<TRow, TCell>(List<TRow> rows, int? index, bool clampToRow)
        where TRow : IStructuredNotesTableRow<TCell>
        where TCell : new()
    {
        foreach (var row in rows)
        {
            var position = index ?? row.Cells.Count;
            row.Cells.Insert(clampToRow ? Math.Clamp(position, 0, row.Cells.Count) : position, new TCell());
        }
    }

    public static bool CanRemoveTableRow(NotesTableData table) => table.Rows.Count > 1;

    public static bool RemoveTableRow(NotesTableData table, int index)
    {
        if (!CanRemoveTableRow(table)) return false;
        RemoveTableRow(table.Rows, Math.Clamp(index, 0, table.Rows.Count - 1));
        return true;
    }

    /// <summary>Physical removal at a row coordinate already admitted by its host owner.</summary>
    public static void RemoveTableRow<TRow>(List<TRow> rows, int index) => rows.RemoveAt(index);

    // Empty legacy Notes tables still accept the no-op column removal; callers
    // independently retain their historical history/dirty behavior for that case.
    public static bool CanRemoveTableColumn(NotesTableData table) =>
        table.Rows.All(row => row.Cells.Count > 1);

    public static bool RemoveTableColumn(NotesTableData table, int? index)
    {
        if (!CanRemoveTableColumn(table)) return false;
        RemoveTableColumn<NotesTableRow, NotesTableCell>(table.Rows, index, clampToRow: true);
        return true;
    }

    /// <summary>Physical column removal. Permission, minimum dimensions, merge topology and
    /// parallel track state remain the caller's responsibility before and after this operation.</summary>
    public static void RemoveTableColumn<TRow, TCell>(List<TRow> rows, int? index, bool clampToRow)
        where TRow : IStructuredNotesTableRow<TCell>
    {
        foreach (var row in rows)
        {
            var position = index ?? row.Cells.Count - 1;
            row.Cells.RemoveAt(clampToRow ? Math.Clamp(position, 0, row.Cells.Count - 1) : position);
        }
    }

    /// <summary>Nearest cell to the old selected position after a row/column edit.</summary>
    public static Guid? TableCellAt(NotesTableData table, int row, int column)
    {
        if (table.Rows.Count == 0) return null;
        var cells = table.Rows[Math.Clamp(row, 0, table.Rows.Count - 1)].Cells;
        return cells.Count == 0 ? null : cells[Math.Clamp(column, 0, cells.Count - 1)].Id;
    }
}
