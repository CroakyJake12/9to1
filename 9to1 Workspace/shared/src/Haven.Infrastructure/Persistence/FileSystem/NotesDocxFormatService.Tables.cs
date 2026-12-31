using System.Xml.Linq;
using Haven.Core;

namespace Haven.Infrastructure;

internal static partial class NotesDocxFormatService
{
    // Word emits a single tc for a horizontal span. A vertical continuation
    // emits a separate tc of that width on each subsequent row.
    private static NotesBlock ReadTable(XElement element, int order)
    {
        var properties = element.Element(W + "tblPr");
        var layout = properties?.Element(W + "tblLook");
        var table = new NotesTableData
        {
            HasCoveredSlots = true, Style = Val(properties?.Element(W + "tblStyle")) ?? "grid"
        };
        var widths = element.Element(W + "tblGrid")?.Elements(W + "gridCol")
            .Select(col => ReadTrack(Attr(col, "w"))).ToArray() ?? [];
        var count = widths.Length;
        var heights = new List<double>();
        var previous = new Dictionary<int, NotesTableCell>();
        foreach (var tr in element.Elements(W + "tr"))
        {
            var trPr = tr.Element(W + "trPr");
            var row = new NotesTableRow { IsHeader = On(trPr?.Element(W + "tblHeader")) };
            var current = new Dictionary<int, NotesTableCell>();
            var before = ParseInt(Val(trPr?.Element(W + "gridBefore")), 0, 0, DocumentTable.MaxDocumentColumns);
            for (var i = 0; i < before; i++) row.Cells.Add(new NotesTableCell());
            foreach (var tc in tr.Elements(W + "tc"))
            {
                var col = row.Cells.Count;
                var cellPr = tc.Element(W + "tcPr");
                var span = ParseInt(Val(cellPr?.Element(W + "gridSpan")), 1, 1, DocumentTable.MaxDocumentColumns);
                if (col + span > DocumentTable.MaxDocumentColumns) throw new InvalidDataException("Too many table columns.");
                var vertical = cellPr?.Element(W + "vMerge");
                var paragraphs = tc.Elements(W + "p").ToArray();
                var pPr = paragraphs.FirstOrDefault()?.Element(W + "pPr");
                var marks = paragraphs.Elements(W + "r").FirstOrDefault()?.Element(W + "rPr");
                var cell = new NotesTableCell
                {
                    Text = string.Join("\n", paragraphs.Select(ParagraphText)),
                    ColumnSpan = span,
                    Background = NormaliseWordColour(Attr(cellPr?.Element(W + "shd"), "fill"), NotesTextRun.NoFill),
                    VerticalAlignment = ParseVerticalAlignment(Val(cellPr?.Element(W + "vAlign"))),
                    Format = new DocumentCellFormat(On(marks?.Element(W + "b")), On(marks?.Element(W + "i")),
                        UnderlineOn(marks?.Element(W + "u")), NormaliseWordColour(Val(marks?.Element(W + "color")), ""),
                        ParseAlignment(Val(pPr?.Element(W + "jc"))).ToString(),
                        Val(marks?.Element(W + "vertAlign")) ?? "normal")
                };
                if (vertical is not null)
                {
                    if (Val(vertical) != "restart" && previous.TryGetValue(col, out var anchor) && anchor.ColumnSpan == span)
                    {
                        anchor.RowSpan++;
                        current.Add(col, anchor);
                        cell.ColumnSpan = 1;
                    }
                    else current.Add(col, cell);
                }
                row.Cells.Add(cell);
                for (var i = 1; i < span; i++) row.Cells.Add(new NotesTableCell());
            }
            previous = current;
            if (row.Cells.Count == 0) continue;
            count = Math.Max(count, row.Cells.Count);
            if (count > DocumentTable.MaxDocumentColumns || table.Rows.Count >= DocumentTable.MaxDocumentRows ||
                count * (table.Rows.Count + 1) > 250_000)
                throw new InvalidDataException("This table is too large to edit.");
            table.Rows.Add(row);
            heights.Add(ReadTrack(Val(trPr?.Element(W + "trHeight"))));
        }
        if (table.Rows.Count == 0) throw new InvalidDataException("This table has no rows.");
        foreach (var row in table.Rows)
            while (row.Cells.Count < count) row.Cells.Add(new NotesTableCell());
        var edge = properties?.Element(W + "tblBorders")?.Element(W + "top");
        table.RepeatHeader = table.Rows[0].IsHeader;
        table.HeaderRow = table.RepeatHeader || Attr(layout, "firstRow") is "true" or "1";
        var width = properties?.Element(W + "tblW");
        table.Format = new DocumentTableFormat(
            HeaderColumn: Attr(layout, "firstColumn") is "true" or "1",
            AlternatingRows: Attr(layout, "noHBand") is "false" or "0",
            BorderColor: NormaliseWordColour(Attr(edge, "color"), ""),
            BorderWidth: ParseInt(Attr(edge, "sz"), 0, 0, 192) / 6d,
            BorderStyle: Val(edge) switch
            {
                "nil" or "none" => "none", "dashed" => "dashed", "dotted" => "dotted", _ => "solid"
            },
            Alignment: Val(properties?.Element(W + "jc")) ?? "inherit",
            Width: Attr(width, "type") == "dxa" ? ReadTrack(Attr(width, "w")) : 0,
            ColumnWidths: widths, RowHeights: [.. heights]);
        _ = DocumentTable.Anchors(table);
        return new NotesBlock { Kind = NotesBlockKind.Table, Table = table, Order = order };

        static double ReadTrack(string? twips) => ParseInt(twips, 0, 0, 75000) / 15d;
    }

    private static XElement WriteTable(NotesTableData table, NotesPageSetup setup)
    {
        var grid = DocumentTable.Expand(table);
        var anchors = DocumentTable.Anchors(grid);
        var format = grid.Format ?? new DocumentTableFormat();
        var width = format.Width > 0 ? format.Width :
            Math.Max(1, setup.WidthPoints - setup.MarginLeftPoints - setup.MarginRightPoints) * 96d / 72;
        var cells = DocumentTable.Layout(grid, width).Cells.ToDictionary(cell => (cell.Row, cell.Column));
        var columns = DocumentTable.Edges(anchors.GetLength(1), width, format.ColumnWidths);
        var borders = new XElement(W + "tblBorders");
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
        {
            var line = format.BorderStyle switch
            {
                "none" => "nil", "dashed" => "dashed", "dotted" => "dotted", _ => "single"
            };
            borders.Add(new XElement(W + side, A("val", line),
                A("sz", Math.Clamp((int)Math.Round((format.BorderWidth > 0 ? format.BorderWidth : 1) * 6), 2, 96)),
                A("color", Rgb(format.BorderColor) ?? Rgb(DocumentTable.Rule)!)));
        }
        var properties = new XElement(W + "tblPr",
            new XElement(W + "tblStyle", A("val", string.IsNullOrWhiteSpace(table.Style) ||
                table.Style.Equals("grid", StringComparison.OrdinalIgnoreCase) ? "TableGrid" : table.Style)),
            new XElement(W + "tblW", A("w", format.Width > 0 ? Units(width) : 5000),
                A("type", format.Width > 0 ? "dxa" : "pct")),
            new XElement(W + "jc", A("val", format.Alignment is "right" or "center" ? format.Alignment : "left")),
            borders, new XElement(W + "tblLayout", A("type", "fixed")),
            new XElement(W + "tblLook", A("firstRow", grid.HeaderRow ? 1 : 0),
                A("firstColumn", format.HeaderColumn ? 1 : 0), A("noHBand", format.AlternatingRows ? 0 : 1)));
        var tracks = new XElement(W + "tblGrid");
        for (var c = 0; c + 1 < columns.Length; c++)
            tracks.Add(new XElement(W + "gridCol", A("w", Units(columns[c + 1] - columns[c]))));
        var result = new XElement(W + "tbl", properties, tracks);
        for (var r = 0; r < grid.Rows.Count; r++)
        {
            var row = grid.Rows[r];
            var height = format.RowHeights is { } heights && r < heights.Length && heights[r] > 0
                ? heights[r] : DocumentTable.RowHeight;
            var settings = new XElement(W + "trPr", new XElement(W + "trHeight",
                A("val", Units(height)), A("hRule", "atLeast")));
            if (row.IsHeader || grid.RepeatHeader && r == 0) settings.Add(new XElement(W + "tblHeader"));
            var tr = new XElement(W + "tr", settings);
            for (var c = 0; c < row.Cells.Count; c++)
            {
                var anchor = anchors[r, c];
                if (anchor.Column != c) continue;
                var visual = cells[anchor];
                var cell = visual.Cell;
                var continuation = anchor.Row != r;
                var tcPr = new XElement(W + "tcPr", new XElement(W + "tcW",
                    A("type", "dxa"), A("w", Units(visual.Width))));
                if (cell.ColumnSpan > 1) tcPr.Add(new XElement(W + "gridSpan", A("val", cell.ColumnSpan)));
                if (cell.RowSpan > 1) tcPr.Add(new XElement(W + "vMerge", A("val", continuation ? "continue" : "restart")));
                tcPr.Add(new XElement(W + "shd", A("val", "clear"), A("fill", Rgb(visual.Background) ?? "FFFFFF")));
                tcPr.Add(new XElement(W + "vAlign", A("val", cell.VerticalAlignment.ToLowerInvariant() switch
                {
                    "center" or "middle" => "center", "bottom" => "bottom", _ => "top"
                })));
                var tc = new XElement(W + "tc", tcPr);
                if (continuation) tc.Add(new XElement(W + "p"));
                else
                {
                    var style = cell.Format ?? new DocumentCellFormat();
                    var paragraph = new NotesParagraphFormat
                    {
                        SpaceAfter = 0, LineSpacing = 1,
                        Alignment = ParseAlignment(style.Alignment.ToLowerInvariant() == "justify"
                            ? "both" : style.Alignment)
                    };
                    var run = WriteRun(new NotesTextRun
                    {
                        Text = cell.Text, Bold = style.Bold || visual.Header, Italic = style.Italic,
                        Underline = style.Underline, FontSize = DocumentTable.TextSize * .75,
                        Foreground = DocumentTable.TextColour(visual)
                    });
                    var baseline = style.Baseline.ToLowerInvariant();
                    if (baseline is "subscript" or "superscript")
                        run.Element(W + "rPr")!.Add(new XElement(W + "vertAlign", A("val", baseline)));
                    tc.Add(new XElement(W + "p", WriteParagraphProperties(paragraph, null), run));
                }
                tr.Add(tc);
            }
            result.Add(tr);
        }
        return result;

        static int Units(double dips) => Math.Clamp((int)Math.Round(dips * 15), 1, 200000);
    }
}
