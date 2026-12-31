namespace Haven.Core;

/// <summary>Device-independent content geometry. A region gets one visual, one
/// hit target and one accessible cell regardless of how many grid slots it spans.</summary>
public readonly record struct DocumentCellLayout(NotesTableCell Cell, int Row, int Column,
    double X, double Y, double Width, double Height, bool Header, string Background, string Foreground,
    string Border, double LineWidth);

public sealed record DocumentTableLayout(double Width, double Height, IReadOnlyList<DocumentCellLayout> Cells);

public static partial class DocumentTable
{
    // These colours belong to authored document content, including exported slides.
    public const string Paper = "#FFFFFFFF";
    public const string Heading = "#FFF0F3F8";
    public const string Alternate = "#FFF7F9FC";
    public const string Rule = "#FFBEC8D6";
    public const string Ink = "#FF232A34";
    public const double RowHeight = 42;
    public const double TextSize = 14;

    /// <summary>A fixed frame distributes the requested space over the stored track
    /// proportions. Flowing pages grow to fit their actual shaped paragraphs.</summary>
    public static DocumentTableLayout Layout(NotesTableData source, double width, double? height = null,
        double scale = 1, Func<DocumentCellLayout, double>? measure = null)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(scale) || scale <= 0 ||
            height is { } fixedHeight && (!double.IsFinite(fixedHeight) || fixedHeight <= 0))
            throw new ArgumentOutOfRangeException(nameof(width));
        var grid = Expand(source);
        var anchors = Anchors(grid);
        var rows = anchors.GetLength(0);
        var columns = anchors.GetLength(1);
        var format = grid.Format;
        var lefts = Edges(columns, width, format?.ColumnWidths);
        var heights = new double[rows];
        for (var i = 0; i < rows; i++)
            heights[i] = scale * (format?.RowHeights is { } sizes && i < sizes.Length && sizes[i] > 0
                ? sizes[i] : RowHeight);
        var visuals = new List<DocumentCellLayout>();
        for (var row = 0; row < rows; row++)
        for (var col = 0; col < columns; col++)
        {
            if (anchors[row, col] != (row, col)) continue;
            var cell = grid.Rows[row].Cells[col];
            var header = row == 0 && grid.HeaderRow || col == 0 && format?.HeaderColumn == true;
            var fill = header ? Heading : format?.AlternatingRows == true && row % 2 != 0 ? Alternate : Paper;
            if (HasFill(format?.Background)) fill = format!.Background;
            if (HasFill(cell.Background)) fill = cell.Background;
            var line = format?.BorderStyle == "none" ? 0 : format?.BorderWidth > 0 ? format.BorderWidth : 1;
            var ink = !string.IsNullOrWhiteSpace(cell.Format?.Foreground) ? cell.Format.Foreground : "";
            var visual = new DocumentCellLayout(cell, row, col, lefts[col], 0, lefts[col + cell.ColumnSpan] - lefts[col],
                0, header, fill, ink, HasFill(format?.BorderColor) ? format!.BorderColor : Rule, line * scale);
            visuals.Add(visual);
            if (height.HasValue || measure is null) continue;
            var required = measure(visual);
            var space = 0d;
            for (var y = row; y < row + cell.RowSpan; y++) space += heights[y];
            if (double.IsFinite(required) && required > space) heights[row + cell.RowSpan - 1] += required - space;
        }
        var total = height ?? heights.Sum();
        var tops = Edges(rows, total, heights);
        for (var i = 0; i < visuals.Count; i++)
        {
            var visual = visuals[i];
            var top = tops[visual.Row];
            visuals[i] = visual with { Y = top, Height = tops[visual.Row + visual.Cell.RowSpan] - top };
        }
        return new(width, total, visuals);
    }

    /// <summary>Resolve foreground against the actual document fill. Exports and
    /// native cells share the same choice for both pale and dark backgrounds.</summary>
    public static string TextColour(DocumentCellLayout cell)
    {
        if (HasFill(cell.Foreground)) return cell.Foreground;
        var hex = cell.Background.AsSpan();
        if (hex.Length > 0 && hex[0] == '#') hex = hex[1..];
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var pixels)) return Ink;
        var alpha = hex.Length == 8 ? (pixels >> 24) / 255d : 1;
        double Linear(uint value)
        {
            var c = (value & 255) / 255d * alpha + 1 - alpha;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        var luminance = .2126 * Linear(pixels >> 16) + .7152 * Linear(pixels >> 8) + .0722 * Linear(pixels);
        return luminance > .179 ? Ink : Paper;
    }

    private static bool HasFill(string? colour) => !string.IsNullOrWhiteSpace(colour) &&
        !colour.Equals("transparent", StringComparison.OrdinalIgnoreCase) &&
        !(colour.StartsWith("#00", StringComparison.Ordinal) && colour.Length == 9);
}
