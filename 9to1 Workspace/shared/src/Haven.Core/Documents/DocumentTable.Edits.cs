using System.Text.Json;

namespace Haven.Core;

public enum DocumentTableAxis { Row, Column }

public static partial class DocumentTable
{
    public static NotesTableData Draft(NotesTableData source)
    {
        var grid = JsonSerializer.SerializeToElement(Expand(source)).Deserialize<NotesTableData>()
            ?? throw new InvalidDataException("The table could not be opened.");
        _ = Anchors(grid);
        return grid;
    }

    /// <summary>Apply to a detached editor draft. Keep a merge intact when a row or
    /// column crosses it. Removing the first track moves the surviving anchor with it.</summary>
    public static bool EditAxis(NotesTableData grid, DocumentTableAxis axis, int index, bool remove)
    {
        var rowAxis = axis == DocumentTableAxis.Row;
        var anchors = Anchors(grid);
        var height = anchors.GetLength(0);
        var width = anchors.GetLength(1);
        var count = rowAxis ? height : width;
        if (index < 0 || index > count || (remove ? index == count || count <= 1 : count >= 100))
            return false;
        for (var row = 0; row < height; row++)
        for (var col = 0; col < width; col++)
        {
            if (anchors[row, col] != (row, col)) continue;
            var cell = grid.Rows[row].Cells[col];
            var start = rowAxis ? row : col;
            var span = rowAxis ? cell.RowSpan : cell.ColumnSpan;
            if (index < start || index >= start + span) continue;
            if (index == start)
            {
                if (!remove || span == 1) continue;
                if (rowAxis) grid.Rows[row + 1].Cells[col] = cell;
                else grid.Rows[row].Cells[col + 1] = cell;
            }
            if (rowAxis) cell.RowSpan += remove ? -1 : 1;
            else cell.ColumnSpan += remove ? -1 : 1;
        }
        if (rowAxis)
        {
            if (remove) grid.Rows.RemoveAt(index);
            else grid.Rows.Insert(index, new NotesTableRow
                { Cells = Enumerable.Range(0, width).Select(_ => new NotesTableCell()).ToList() });
        }
        else
        {
            foreach (var row in grid.Rows)
            {
                if (remove) row.Cells.RemoveAt(index);
                else row.Cells.Insert(index, new NotesTableCell());
            }
        }
        if (grid.Format is { } style)
            grid.Format = rowAxis ? style with { RowHeights = Updated(style.RowHeights) }
                : style with { ColumnWidths = Updated(style.ColumnWidths) };
        grid.HasCoveredSlots = true;
        return true;

        double[]? Updated(double[]? values)
        {
            if (values is null || index >= values.Length) return values;
            var next = values.ToList();
            if (remove) next.RemoveAt(index);
            else next.Insert(index, values[index]);
            return next.ToArray();
        }
    }

    public static bool CanMergeRight(NotesTableData grid, int row, int column)
    {
        var anchors = Anchors(grid);
        if (anchors[row, column] != (row, column)) return false;
        var cell = grid.Rows[row].Cells[column];
        var next = column + cell.ColumnSpan;
        return next < anchors.GetLength(1) && anchors[row, next] == (row, next) &&
            cell.RowSpan == grid.Rows[row].Cells[next].RowSpan;
    }

    public static bool MergeRight(NotesTableData grid, int row, int column)
    {
        if (!CanMergeRight(grid, row, column)) return false;
        var cell = grid.Rows[row].Cells[column];
        var right = grid.Rows[row].Cells[column + cell.ColumnSpan];
        if (right.Text.Length > 0)
            cell.Text = cell.Text.Length == 0 ? right.Text : cell.Text + "\n" + right.Text;
        right.Text = "";
        cell.ColumnSpan += right.ColumnSpan;
        right.ColumnSpan = right.RowSpan = 1;
        grid.HasCoveredSlots = true;
        return true;
    }

    public static bool Split(NotesTableData grid, int row, int column)
    {
        var cell = grid.Rows[row].Cells[column];
        if (cell.RowSpan == 1 && cell.ColumnSpan == 1) return false;
        cell.RowSpan = cell.ColumnSpan = 1;
        return true;
    }

    public static void Resize(NotesTableData grid, int rows, int columns)
    {
        if (rows is < 1 or > 100 || columns is < 1 or > 100) throw new ArgumentOutOfRangeException();
        while (grid.Rows.Count != rows)
        {
            var remove = grid.Rows.Count > rows;
            if (!EditAxis(grid, DocumentTableAxis.Row, grid.Rows.Count - (remove ? 1 : 0), remove))
                throw new InvalidDataException("The requested table height is unavailable.");
        }
        while (grid.Rows[0].Cells.Count != columns)
        {
            var count = grid.Rows[0].Cells.Count;
            var remove = count > columns;
            if (!EditAxis(grid, DocumentTableAxis.Column, count - (remove ? 1 : 0), remove))
                throw new InvalidDataException("The requested table width is unavailable.");
        }
    }
}
