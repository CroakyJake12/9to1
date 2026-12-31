using System.Xml.Linq;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class PresentPptxImportService
{
    private static void ReadTextRuns(PresentElement target, XElement? textBody, TitleSource source)
    {
        var body = ResolveThemeColors(textBody, source);
        if (body is null) return;
        var first = true;
        foreach (var paragraph in body.Elements(Drawing + "p"))
        {
            if (!first) target.TextRuns.Add(new PresentTextRunData { Text = "\n", Style = target.TextStyle.Copy() });
            first = false;
            foreach (var segment in paragraph.Elements())
            {
                var text = segment.Name == Drawing + "br" ? "\n" :
                    segment.Name == Drawing + "r" || segment.Name == Drawing + "fld"
                        ? (string?)segment.Element(Drawing + "t") : null;
                if (string.IsNullOrEmpty(text)) continue;
                var style = target.TextStyle.Copy();
                ApplyTextStyle(style, body, paragraph, segment);
                ResolveThemeFont(style, source);
                target.TextRuns.Add(new PresentTextRunData { Text = text, Style = style });
            }
        }
    }

    private static PresentElement ReadTable(XElement frame, XElement source, PresentSlideSize size, int order,
        TitleSource theme)
    {
        var rows = source.Elements(Drawing + "tr").ToArray();
        var cols = source.Element(Drawing + "tblGrid")?.Elements(Drawing + "gridCol").ToArray() ?? [];
        if (rows.Length is < 1 or > 100 || cols.Length is < 1 or > 100)
            throw new InvalidDataException("Choose a table with up to 100 rows and columns.");
        var props = source.Element(Drawing + "tblPr");
        static bool Flag(XElement? node, string name) => (string?)node?.Attribute(name) is "true" or "1";
        static double Dips(XAttribute? measure) => Math.Clamp(ParseLong(measure) / 9525d, 0, 5000);
        var edge = rows[0].Element(Drawing + "tc")?.Element(Drawing + "tcPr")?.Element(Drawing + "lnT");
        var table = PresentTable.Create(rows.Length, cols.Length);
        table.HeaderRow = Flag(props, "firstRow");
        table.Format = new DocumentTableFormat(
            HeaderColumn: Flag(props, "firstCol"), AlternatingRows: Flag(props, "bandRow"),
            BorderColor: ReadColor(ResolveThemeColors(edge?.Element(Drawing + "solidFill"), theme)) ?? "",
            BorderWidth: Math.Min(32, Dips(edge?.Attribute("w"))),
            BorderStyle: edge?.Element(Drawing + "noFill") is not null ? "none" :
                (string?)edge?.Element(Drawing + "prstDash")?.Attribute("val") switch
                { "dot" => "dotted", "dash" => "dashed", _ => "solid" },
            ColumnWidths: cols.Select(col => Dips(col.Attribute("w"))).ToArray(),
            RowHeights: rows.Select(row => Dips(row.Attribute("h"))).ToArray());
        for (var y = 0; y < rows.Length; y++)
        {
            var cells = rows[y].Elements(Drawing + "tc").ToArray();
            if (cells.Length != cols.Length) throw new InvalidDataException("The table is missing cells.");
            for (var x = 0; x < cols.Length; x++)
            {
                var item = cells[x];
                var cellPr = item.Element(Drawing + "tcPr");
                var cell = table.GetCell(y, x);
                cell.FillColor = ReadColor(ResolveThemeColors(cellPr?.Element(Drawing + "solidFill"), theme)) ?? "";
                var body = ResolveThemeColors(item.Element(Drawing + "txBody"), theme);
                cell.Text = ReadText(body);
                var style = new PresentTextStyle();
                ApplyTextStyle(style, body);
                cell.Format = new DocumentCellFormat(style.Bold, style.Italic, style.Underline,
                    style.Color, style.HorizontalAlignment.ToString());
                cell.VerticalAlignment = (string?)cellPr?.Attribute("anchor") switch
                { "t" => "Top", "b" => "Bottom", _ => "Middle" };
                if (Flag(item, "hMerge") || Flag(item, "vMerge")) continue;
                cell.RowSpan = (int)Math.Clamp(ParseLong(item.Attribute("rowSpan")), 1, rows.Length);
                cell.ColumnSpan = (int)Math.Clamp(ParseLong(item.Attribute("gridSpan")), 1, cols.Length);
            }
        }
        _ = DocumentTable.Anchors(DocumentTable.FromPresentation(table));
        var details = frame.Element(Presentation + "nvGraphicFramePr")?.Element(Presentation + "cNvPr");
        var element = new PresentElement
        {
            Kind = PresentElementKind.Table, Order = order, Visible = !Flag(details, "hidden"),
            AlternativeText = (string?)details?.Attribute("descr") ?? $"{rows.Length} by {cols.Length} table"
        };
        ApplyGeometry(element, frame, size);
        element.WriteTable(table);
        return element;
    }
}
