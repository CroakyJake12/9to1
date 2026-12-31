using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;
using Haven.Desktop.Views.Pages.Work;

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

    private MeasuredTable MeasureTable(NotesBlock block, double width)
    {
        if (block.Table is not { Rows.Count: > 0 } table) return new(50 * _zoom, []);
        var paragraphs = new List<HavenParagraphLayout>();
        var layout = DocumentTable.Layout(table, Math.Max(1, width), scale: _zoom, measure: cell =>
        {
            var paragraph = WorkTableRenderer.Shape(cell, _zoom);
            paragraphs.Add(paragraph);
            return paragraph.Size.Height + 8 * _zoom;
        });
        var cells = layout.Cells.Select((cell, i) => new TableCellLayout(block, cell.Cell, cell.Row, cell.Column,
            new HavenRect(cell.X, cell.Y, cell.Width, cell.Height), paragraphs[i], cell)).ToArray();
        return new(Math.Max(50 * _zoom, layout.Height), cells);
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
