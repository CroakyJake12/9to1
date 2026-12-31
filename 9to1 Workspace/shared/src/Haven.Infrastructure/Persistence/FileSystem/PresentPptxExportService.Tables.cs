using System.Xml.Linq;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class PresentPptxExportService
{
    private static XElement TableFrame(int id, PresentElement element, PresentTheme theme, long slideWidth, long slideHeight)
    {
        var source = DocumentTable.FromPresentation(element.ReadTable());
        var anchors = DocumentTable.Anchors(source);
        var rows = anchors.GetLength(0);
        var columns = anchors.GetLength(1);
        var width = Math.Max(1, ToEmu(element.Width, slideWidth));
        var height = Math.Max(1, ToEmu(element.Height, slideHeight));
        var table = new XElement(A + "tbl", new XElement(A + "tblPr",
            new XAttribute("firstRow", source.HeaderRow ? 1 : 0),
            new XAttribute("firstCol", source.Format?.HeaderColumn == true ? 1 : 0),
            new XAttribute("bandRow", source.Format?.AlternatingRows == true ? 1 : 0)));
        var left = DocumentTable.Edges(columns, width, source.Format?.ColumnWidths);
        var top = DocumentTable.Edges(rows, height, source.Format?.RowHeights);
        static long Span(double[] edges, int i) => Math.Max(1, (long)Math.Round(edges[i + 1]) - (long)Math.Round(edges[i]));
        table.Add(new XElement(A + "tblGrid", Enumerable.Range(0, columns).Select(col =>
            new XElement(A + "gridCol", new XAttribute("w", Span(left, col))))));
        var cells = DocumentTable.Layout(source, width, height).Cells.ToDictionary(c => (c.Row, c.Column));
        for (var row = 0; row < rows; row++)
        {
            var tr = new XElement(A + "tr", new XAttribute("h", Span(top, row)));
            for (var col = 0; col < columns; col++)
            {
                var owner = anchors[row, col];
                var cell = cells[owner];
                var format = cell.Cell.Format ?? new DocumentCellFormat();
                var tc = new XElement(A + "tc");
                if (owner.Column != col) tc.Add(new XAttribute("hMerge", 1));
                else if (cell.Cell.ColumnSpan > 1) tc.Add(new XAttribute("gridSpan", cell.Cell.ColumnSpan));
                if (owner.Row != row) tc.Add(new XAttribute("vMerge", 1));
                else if (cell.Cell.RowSpan > 1) tc.Add(new XAttribute("rowSpan", cell.Cell.RowSpan));
                var style = new PresentTextStyle
                {
                    FontFamily = "Montserrat", FontSizePoints = DocumentTable.TextSize * .75,
                    Bold = cell.Header || format.Bold, Italic = format.Italic, Underline = format.Underline,
                    Color = DocumentTable.TextColour(cell),
                    HorizontalAlignment = format.Alignment.ToLowerInvariant() switch
                    {
                        "center" => PresentTextHorizontalAlignment.Center, "right" => PresentTextHorizontalAlignment.Right,
                        "justify" => PresentTextHorizontalAlignment.Justify, _ => PresentTextHorizontalAlignment.Left
                    }
                };
                var body = TextBody(owner == (row, col) ? cell.Cell.Text : "", style, theme, element.Opacity);
                body.Name = A + "txBody";
                tc.Add(body);
                var props = new XElement(A + "tcPr", new XAttribute("anchor",
                    cell.Cell.VerticalAlignment.ToLowerInvariant() switch { "top" => "t", "bottom" => "b", _ => "ctr" }),
                    new XAttribute("marL", 57150), new XAttribute("marR", 57150),
                    new XAttribute("marT", 38100), new XAttribute("marB", 38100));
                void Line(string name, bool outer)
                {
                    var line = new XElement(A + name, new XAttribute("w", (long)Math.Round(cell.LineWidth * 9525)));
                    if (!outer || cell.LineWidth == 0) line.Add(new XElement(A + "noFill"));
                    else
                    {
                        line.Add(SolidFill(cell.Border, DocumentTable.Rule, element.Opacity));
                        line.Add(new XElement(A + "prstDash", new XAttribute("val", source.Format?.BorderStyle switch
                        { "dotted" => "dot", "dashed" => "dash", _ => "solid" })));
                    }
                    props.Add(line);
                }
                Line("lnL", col == owner.Column);
                Line("lnR", col == owner.Column + cell.Cell.ColumnSpan - 1);
                Line("lnT", row == owner.Row);
                Line("lnB", row == owner.Row + cell.Cell.RowSpan - 1);
                props.Add(SolidFill(cell.Background, DocumentTable.Paper, element.Opacity));
                tc.Add(props);
                tr.Add(tc);
            }
            table.Add(tr);
        }

        return new XElement(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr",
                new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Table " + id),
                    new XAttribute("descr", element.AlternativeText ?? "")),
                new XElement(P + "cNvGraphicFramePr"), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", new XAttribute("rot", (long)Math.Round(element.RotationDegrees * 60000)),
                new XElement(A + "off", new XAttribute("x", ToEmu(element.X, slideWidth)),
                    new XAttribute("y", ToEmu(element.Y, slideHeight))),
                new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
            new XElement(A + "graphic", new XElement(A + "graphicData",
                new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/table"), table)));
    }
}
