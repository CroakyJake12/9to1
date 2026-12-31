using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Reconcile details that the Impress PowerPoint filter replaces with
/// theme defaults. Use only the private, reviewed OpenDocument input. Never
/// resolve images or links from the presentation.</summary>
public static class OpenDocumentPresentation
{
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private static readonly XNamespace LibreOffice = "urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";

    public static void ApplyStyles(PresentDocument document, byte[] input, CancellationToken ct)
    {
        using var archive = new ZipArchive(new MemoryStream(input, writable: false), ZipArchiveMode.Read);
        XElement? Load(string name)
        {
            if (archive.GetEntry(name) is not { } entry) return null;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 * 1024
            });
            return XElement.Load(reader);
        }

        ct.ThrowIfCancellationRequested();
        if (Load("content.xml") is not { } content) return;
        var pages = content.Descendants(Draw + "page").ToArray();
        if (pages.Length != document.Slides.Count) return;
        var styles = new Dictionary<(string Family, string Name), XElement>();
        foreach (var root in new[] { Load("styles.xml"), content })
        foreach (var style in root?.Descendants(Style + "style") ?? [])
        {
            if ((string?)style.Attribute(Style + "name") is not { } name ||
                (string?)style.Attribute(Style + "family") is not { } family) continue;
            styles[(family, name)] = style;
        }

        for (var index = 0; index < pages.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var page = pages[index];
            var slide = document.Slides[index];
            if (string.IsNullOrWhiteSpace(slide.Title) && (string?)page.Attribute(Draw + "name") is { Length: > 0 } label)
                slide.Title = label == "page" + (index + 1) ? $"Slide {index + 1}" : label;
            var originals = page.Elements(Draw + "frame").Elements(Table + "table").ToArray();
            var targets = slide.Elements.Where(e => e.Kind == PresentElementKind.Table).ToArray();
            if (originals.Length == targets.Length)
                for (var i = 0; i < targets.Length; i++) RestoreTable(originals[i], targets[i]);

            // Transparent text frames can return as outline-free rectangles.
            // Only promote an unambiguous match with the same name and text.
            foreach (var shape in page.Elements(Draw + "custom-shape"))
            {
                var id = (string?)shape.Attribute(Draw + "name");
                var style = (string?)shape.Attribute(Draw + "style-name");
                if (id is null || style is null || !styles.TryGetValue(("graphic", style), out var source)) continue;
                var properties = source.Element(Style + "graphic-properties");
                if ((string?)properties?.Attribute(Draw + "fill") != "none" ||
                    (string?)properties?.Attribute(Draw + "stroke") != "none") continue;
                var text = string.Join("\n", shape.Elements(Text + "p").Select(p => p.Value));
                if (string.IsNullOrWhiteSpace(text)) continue;
                var matches = slide.Elements.Where(element => element.Kind == PresentElementKind.Shape &&
                    element.ShapeType == "rect" && element.Text == text && element.AlternativeText == id &&
                    element.Style.StrokeWidth == 0 && element.Style.FillColor == "#00000000").Take(2).ToArray();
                if (matches.Length != 1) continue;
                matches[0].Kind = PresentElementKind.Text;
                matches[0].ShapeType = "";
            }
        }

        void RestoreTable(XElement source, PresentElement element)
        {
            var table = element.ReadTable();
            var rows = source.Descendants(Table + "table-row").Where(row => row.Ancestors(Table + "table").First() == source).ToArray();
            if (rows.Length != table.Rows) return;
            for (var y = 0; y < rows.Length; y++)
            {
                var cells = rows[y].Elements().Where(node => node.Name == Table + "table-cell" ||
                    node.Name == Table + "covered-table-cell").ToArray();
                if (cells.Length != table.Columns) return;
                for (var x = 0; x < cells.Length; x++)
                {
                    var item = cells[x];
                    if (item.Name != Table + "table-cell") continue;
                    var actual = table.GetCell(y, x);
                    var text = string.Join("\n", item.Elements(Text + "p").Select(p => p.Value));
                    if (text != actual.Text) continue;
                    var name = (string?)item.Attribute(Table + "style-name") ??
                        (string?)rows[y].Attribute(Table + "default-cell-style-name");
                    for (var depth = 0; depth < 16 && !string.IsNullOrEmpty(name) &&
                        styles.TryGetValue(("table-cell", name), out var style); depth++)
                    {
                        // Impress writes table fills in loext even when shape fills use style.
                        var graphic = style.Element(Style + "graphic-properties") ??
                            style.Element(LibreOffice + "graphic-properties");
                        var fill = (string?)graphic?.Attribute(Draw + "fill") == "solid"
                            ? (string?)graphic?.Attribute(Draw + "fill-color")
                            : (string?)style.Element(Style + "table-cell-properties")?.Attribute(Fo + "background-color");
                        if (fill is { Length: 7 } && fill[0] == '#' && fill.Skip(1).All(Uri.IsHexDigit))
                        {
                            actual.FillColor = fill.ToUpperInvariant();
                            // A covered slot has no visible style of its own. Avoid
                            // resurfacing a fallback theme colour when splitting.
                            var bottom = y + Math.Clamp(actual.RowSpan, 1, table.Rows - y);
                            var right = x + Math.Clamp(actual.ColumnSpan, 1, table.Columns - x);
                            for (var row = y; row < bottom; row++)
                            for (var column = x; column < right; column++)
                            {
                                var slot = table.GetCell(row, column);
                                if (slot.Text.Length == 0) slot.FillColor = actual.FillColor;
                            }
                            break;
                        }
                        name = (string?)style.Attribute(Style + "parent-style-name");
                    }
                }
            }
            element.WriteTable(table);
        }
    }
}
