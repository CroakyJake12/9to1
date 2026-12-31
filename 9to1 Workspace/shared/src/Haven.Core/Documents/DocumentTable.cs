namespace Haven.Core;

/// <summary>Portable formatting carried by editable cells alongside their native text,
/// background and span. Absent values retain the original document defaults.</summary>
public sealed record DocumentCellFormat(bool Bold = false, bool Italic = false, bool Underline = false,
    string Foreground = "", string Alignment = "inherit", string Baseline = "normal");

public sealed record DocumentTableFormat(bool HeaderColumn = false, bool AlternatingRows = false,
    string Background = "", string BorderColor = "", double BorderWidth = 0, string BorderStyle = "inherit",
    double CornerRadius = 0, string Alignment = "inherit", double Width = 0,
    double[]? ColumnWidths = null, double[]? RowHeights = null);

/// <summary>The Notes table is Home's canonical editable transfer representation. Use one
/// geometry calculation for validation, covered cells and hit testing across surfaces.</summary>
public static partial class DocumentTable
{
    public const int MaxDocumentRows = 10_000;
    public const int MaxDocumentColumns = 500;

    /// <summary>Adapt compact Write rows without modifying the source or its edit history.</summary>
    public static NotesTableData Expand(NotesTableData source)
    {
        if (source.HasCoveredSlots ||
            source.Rows.All(r => r.Cells.Count == source.Rows[0].Cells.Count && r.Cells.All(c => c.ColumnSpan == 1 && c.RowSpan == 1)))
            return source;
        if (source.Rows.Count is 0 or > MaxDocumentRows)
            throw new InvalidDataException("The number of rows is unsupported.");
        var slots = new NotesTableCell?[source.Rows.Count, MaxDocumentColumns];
        var width = 0;
        for (var y = 0; y < source.Rows.Count; y++)
        {
            var x = 0;
            foreach (var cell in source.Rows[y].Cells)
            {
                while (x < MaxDocumentColumns && slots[y, x] is not null) x++;
                if (cell.ColumnSpan < 1 || cell.ColumnSpan > MaxDocumentColumns - x ||
                    cell.RowSpan < 1 || cell.RowSpan > source.Rows.Count - y)
                    throw new InvalidDataException("The merged cell falls outside the table.");
                for (var row = y; row < y + cell.RowSpan; row++)
                for (var col = x; col < x + cell.ColumnSpan; col++)
                {
                    if (slots[row, col] is not null) throw new InvalidDataException("Table merges overlap.");
                    slots[row, col] = row == y && col == x ? cell : new NotesTableCell { Background = cell.Background };
                }
                x += cell.ColumnSpan;
                width = Math.Max(width, x);
            }
        }
        var grid = new NotesTableData { HeaderRow = source.HeaderRow, RepeatHeader = source.RepeatHeader,
            Style = source.Style, Format = source.Format, HasCoveredSlots = true };
        for (var y = 0; y < source.Rows.Count; y++)
        {
            var row = new NotesTableRow { Id = source.Rows[y].Id, IsHeader = source.Rows[y].IsHeader };
            for (var x = 0; x < width; x++)
                row.Cells.Add(slots[y, x] ?? new NotesTableCell());
            grid.Rows.Add(row);
        }
        return grid;
    }

    public static double[] Edges(int count, double length, IReadOnlyList<double>? sizes)
    {
        var edges = new double[count + 1];
        var specified = sizes?.Where(value => double.IsFinite(value) && value > 0).ToArray();
        var fallback = specified is { Length: > 0 } ? specified.Average() : 1d;
        for (var i = 0; i < count; i++)
        {
            var size = sizes is not null && i < sizes.Count ? sizes[i] : 0;
            edges[i + 1] = edges[i] + (double.IsFinite(size) && size > 0 ? size : fallback);
        }
        for (var i = 1; i <= count; i++) edges[i] = length * (edges[i] / edges[count]);
        return edges;
    }

    public static (int Row, int Column)[,] Anchors(NotesTableData table)
    {
        if (table.Rows is not { Count: > 0 and <= MaxDocumentRows } ||
            table.Rows[0]?.Cells is not { Count: > 0 and <= MaxDocumentColumns } first)
            throw new InvalidDataException("The table dimensions are outside the document limits.");
        var rows = table.Rows.Count;
        var columns = first.Count;
        if (table.Format is { } style &&
            (style.Background is null or { Length: > 64 } || style.BorderColor is null or { Length: > 64 } ||
             style.Alignment is null or { Length: > 32 } || style.BorderStyle is null or { Length: > 32 } ||
             !InRange(style.BorderWidth) || !InRange(style.CornerRadius) || !InRange(style.Width) ||
             !ValidSizes(style.RowHeights, rows) || !ValidSizes(style.ColumnWidths, columns)))
            throw new InvalidDataException("Unsupported table formatting.");
        var anchors = new (int Row, int Column)[rows, columns];
        for (var row = 0; row < rows; row++)
        {
            if (table.Rows[row]?.Cells?.Count != columns)
                throw new InvalidDataException("Every table row needs the same number of cells.");
            for (var col = 0; col < columns; col++)
            {
                var cell = table.Rows[row].Cells[col];
                if (cell is null || cell.ColumnSpan < 1 || cell.RowSpan < 1 ||
                    cell.ColumnSpan > columns - col || cell.RowSpan > rows - row ||
                    cell.Format is { } f && (f.Foreground is null or { Length: > 64 } ||
                        f.Alignment is null or { Length: > 32 } || f.Baseline is null or { Length: > 32 }))
                    throw new InvalidDataException("Unsupported table cell or merged region.");
                // One-based coordinates distinguish the first anchor from an unoccupied slot.
                var occupied = anchors[row, col].Row != 0;
                if (occupied && cell.ColumnSpan == 1 && cell.RowSpan == 1) continue;
                for (var y = row; y < row + cell.RowSpan; y++)
                for (var x = col; x < col + cell.ColumnSpan; x++)
                {
                    if (anchors[y, x].Row != 0) throw new InvalidDataException("Table merges overlap.");
                    anchors[y, x] = (row + 1, col + 1);
                }
            }
        }
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < columns; x++)
            anchors[y, x] = (anchors[y, x].Row - 1, anchors[y, x].Column - 1);
        return anchors;

        static bool InRange(double value) => double.IsFinite(value) && value is >= 0 and <= 100000;
        static bool ValidSizes(double[]? sizes, int count) => sizes is null || sizes.Length <= count && sizes.All(InRange);
    }

    public static NotesTableData FromPresentation(PresentTable source)
    {
        var table = new NotesTableData { HeaderRow = source.HeaderRow, Format = source.Format, HasCoveredSlots = true };
        for (var row = 0; row < source.Rows; row++)
        {
            var target = new NotesTableRow { IsHeader = source.HeaderRow && row == 0 };
            table.Rows.Add(target);
            for (var col = 0; col < source.Columns; col++)
            {
                var cell = source.GetCell(row, col);
                target.Cells.Add(new NotesTableCell
                {
                    Text = cell.Text, Background = cell.FillColor, Format = cell.Format,
                    RowSpan = cell.RowSpan, ColumnSpan = cell.ColumnSpan, VerticalAlignment = cell.VerticalAlignment
                });
            }
        }
        return table;
    }

    public static PresentTable ToPresentation(NotesTableData source)
    {
        source = Expand(source);
        var anchors = Anchors(source);
        var table = PresentTable.Create(anchors.GetLength(0), anchors.GetLength(1));
        table.HeaderRow = source.HeaderRow;
        table.Format = source.Format;
        for (var row = 0; row < table.Rows; row++)
        for (var col = 0; col < table.Columns; col++)
        {
            var cell = source.Rows[row].Cells[col];
            var target = table.GetCell(row, col);
            target.Text = cell.Text;
            target.FillColor = cell.Background;
            target.Format = cell.Format;
            target.RowSpan = cell.RowSpan;
            target.ColumnSpan = cell.ColumnSpan;
            target.VerticalAlignment = cell.VerticalAlignment;
        }
        return table;
    }
}
