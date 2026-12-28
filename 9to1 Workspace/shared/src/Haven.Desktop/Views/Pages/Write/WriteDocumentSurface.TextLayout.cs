using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WriteDocumentSurface
{
    private HavenParagraphLayout ShapeTextBlock(NotesBlock block, double width)
    {
        var source = block.Runs.Count > 0 ? block.Runs : [new NotesTextRun
        {
            Text = block.PlainText,
            FontFamily = block.Kind == NotesBlockKind.Code ? "Cascadia Mono" : "Montserrat",
            Bold = block.Kind == NotesBlockKind.Heading, FontSize = block.Kind == NotesBlockKind.Heading ? 24 : 14
        }];
        var runs = source.Select(run => new HavenParagraphRun(run.Text,
            string.IsNullOrWhiteSpace(run.FontFamily) ? "Montserrat" : run.FontFamily,
            Math.Max(4, run.FontSize) * _zoom, run.EffectiveFontWeight,
            run.Italic, DocumentTextColour(run.Foreground, run.Background), Colour(run.Background, transparentFallback: true),
            run.Underline || run.Link is { Length: > 0 }, run.StrikeThrough)).ToArray();
        var alignment = block.Paragraph.Alignment switch
        {
            NotesTextAlignment.Center => HavenParagraphAlignment.Center,
            NotesTextAlignment.Right => HavenParagraphAlignment.Right,
            NotesTextAlignment.Justify => HavenParagraphAlignment.Justify,
            _ => HavenParagraphAlignment.Left
        };
        return HavenSceneControl.ShapeParagraph(runs, width, Math.Clamp(block.Paragraph.LineSpacing, .7, 4), alignment);
    }

    private static HavenParagraphLayout ShapeTableCell(TableCellLayout cell) => cell.Paragraph;

    private MeasuredTable MeasureTable(NotesBlock block, double width)
    {
        if (block.Table is not { Rows.Count: > 0 } table) return new(50 * _zoom, []);
        var columns = Math.Max(1, table.Rows.Max(row => row.Cells.Sum(cell => Math.Max(1, cell.ColumnSpan))));
        var unit = width / columns;
        var rowCount = Math.Max(table.Rows.Count, table.Rows.SelectMany((row, index) =>
            row.Cells.Select(cell => index + Math.Max(1, cell.RowSpan))).DefaultIfEmpty(table.Rows.Count).Max());
        var heights = Enumerable.Repeat(42 * _zoom, rowCount).ToArray();
        // Keep the existing dark text on paper and standalone light header fills. In Continuous
        // there is no paper behind transparent body cells; use the same theme/workspace foreground
        // as ordinary authored text, resolved once per table rather than once per cell.
        var paperText = new HavenSolidBrush(255, 35, 42, 52);
        var headerText = _workspaceForeground ?? paperText;
        var bodyText = _workspaceForeground ?? (_editor?.View == WriteDocumentView.Continuous
            ? DefaultTextBrush() : paperText);
        var prepared = new List<(NotesTableCell Cell, int Row, int Column, int Span, int RowSpan,
            HavenParagraphLayout Paragraph, HavenBrush Foreground)>();
        for (var row = 0; row < table.Rows.Count; row++)
        {
            var column = 0;
            foreach (var cell in table.Rows[row].Cells)
            {
                var span = Math.Clamp(cell.ColumnSpan, 1, columns - Math.Min(column, columns - 1));
                var rowSpan = Math.Max(1, cell.RowSpan);
                var isHeader = row == 0 && table.HeaderRow;
                var weight = isHeader ? 600 : 400;
                // Cells have a background but no authored foreground. Derive an accessible brush
                // using the existing document highlight contrast rule, without changing the fill.
                // Shape, paint and caret all use this same resolved foreground.
                var foreground = DocumentTextColour(null, cell.Background, isHeader ? headerText : bodyText);
                var paragraph = HavenSceneControl.ShapeParagraph([new HavenParagraphRun(cell.Text, "Montserrat", 11 * _zoom,
                    weight, false, foreground)], Math.Max(1, unit * span - 12));
                prepared.Add((cell, row, column, span, rowSpan, paragraph, foreground));
                // Grow the same row/span allocation used by paint, hit testing and pagination.
                // Later growth is monotonic, so it cannot invalidate an earlier span's height.
                var allocated = heights.Skip(row).Take(rowSpan).Sum();
                var required = paragraph.Size.Height + 8;
                if (required > allocated) heights[row + rowSpan - 1] += required - allocated;
                column += span;
            }
        }
        var tops = new double[rowCount + 1];
        for (var row = 0; row < rowCount; row++) tops[row + 1] = tops[row] + heights[row];
        var cells = prepared.Select(cell => new TableCellLayout(block, cell.Cell, cell.Row, cell.Column,
            new HavenRect(cell.Column * unit, tops[cell.Row], cell.Span * unit,
                tops[cell.Row + cell.RowSpan] - tops[cell.Row]), cell.Paragraph, cell.Foreground)).ToArray();
        return new(Math.Max(50 * _zoom, tops[^1]), cells);
    }

    /// <summary>Per-section page geometry for the current zoom/viewport (s8.B.b.ii.7).</summary>
    private sealed record SectionGeometry(
        NotesSection Section, double PageWidth, double PageHeight,
        double MarginLeft, double MarginRight, double MarginTop, double MarginBottom, double ContentWidth)
    {
        public double[] Columns { get; init; } = [ContentWidth];
        public double Gap { get; init; }
        public double ColumnStart(int index) => MarginLeft + Columns.Take(index).Sum() + index * Gap;
        public double PageXFor(int slotIndex, double viewport, bool book, double gap)
        {
            if (!book) return Math.Max(10, (viewport - PageWidth) / 2);
            var spreadWidth = PageWidth * 2 + gap;
            var spreadX = Math.Max(10, (viewport - spreadWidth) / 2);
            return slotIndex == 0 ? spreadX : spreadX + PageWidth + gap;
        }
    }

    private sealed record MeasuredTable(double Height, IReadOnlyList<TableCellLayout> Cells);

    private static HavenTextLayout ParagraphDescriptor(HavenParagraphLayout paragraph, HavenPoint origin, double width)
    {
        var run = paragraph.Runs[0];
        return new HavenTextLayout(paragraph.Text, run.FontFamily, run.FontSize, run.FontWeight, width, false, run.Italic)
        {
            Paragraph = paragraph, ParagraphOrigin = origin, ParagraphStart = 0, ParagraphLength = paragraph.Text.Length
        };
    }
}
