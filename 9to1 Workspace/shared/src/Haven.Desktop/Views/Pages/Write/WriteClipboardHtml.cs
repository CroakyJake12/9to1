using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Avalonia.Media;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Convert clipboard HTML to Notes primitives. No browser, resource
/// loader, stylesheet evaluation, imported identifiers or active markup.</summary>
internal sealed class WriteClipboardHtml
{
    private readonly List<NotesBlock> _blocks = [];
    private readonly Dictionary<string, NotesNamedStyle> _styles = NotesNamedStyle.CreateDefaults().ToDictionary(s => s.Id);
    private NotesBlock _block = new();
    private bool _space;
    private int _nodes;
    private readonly Dictionary<IElement, int> _ordinals = new();

    public static IReadOnlyList<NotesBlock> Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > 1_048_576) return [];
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var html = reader.ReadToEnd().TrimEnd('\0');
        const string marker = "<!--StartFragment-->";
        int start = html.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        int end = html.LastIndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end >= start + marker.Length) html = html[(start + marker.Length)..end];
        using var document = new HtmlParser().ParseDocument(html);
        if (document.Body is null) return [];
        var parser = new WriteClipboardHtml();
        parser.Visit(document.Body, new NotesTextRun(), 0, false);
        parser.Flush();
        return parser._blocks;
    }

    private void Flush(bool force = false)
    {
        if (force || _block.Runs.Count > 0)
        {
            if (_blocks.Count >= 4096) throw new InvalidDataException("That fragment has too many paragraphs.");
            _block.PlainText = string.Concat(_block.Runs.Select(run => run.Text));
            _blocks.Add(_block);
        }
        _block = new();
        _space = false;
    }

    private static NotesTextRun Inherit(NotesTextRun from, string text = "") => new()
    {
        Text = text, FontFamily = from.FontFamily, FontSize = from.FontSize, Bold = from.Bold, Italic = from.Italic,
        Underline = from.Underline, StrikeThrough = from.StrikeThrough, Foreground = from.Foreground,
        Background = from.Background, Link = from.Link, Language = from.Language
    };

    private void AddText(string text, NotesTextRun style, bool pre)
    {
        if (text.Length == 0) return;
        if (!pre)
        {
            text = Regex.Replace(text, @"[ \r\n\t\f]+", " ", RegexOptions.NonBacktracking);
            bool leading = _space || text.StartsWith(' ');
            _space = text.EndsWith(' ');
            text = text.Trim(' ');
            if (text.Length == 0) return;
            if (leading && _block.Runs.Count > 0)
            {
                // Spaces between marks should not inherit the next word's link or underline.
                var previous = _block.Runs[^1];
                if (previous.Underline || previous.Link is not null || previous.Background != "#00000000")
                    _block.Runs.Add(new NotesTextRun { Text = " ", FontSize = style.FontSize });
                else previous.Text += " ";
            }
        }
        var visible = Inherit(style, text);
        // WebKit copies its computed black body ink even when the source has
        // no authored colour. Leave unpainted text adaptive on a dark canvas.
        if (visible.Background == "#00000000" && visible.Foreground is "#FF000000" or "#FFFFFFFF")
            visible.Foreground = "#FFEEEEEE";
        _block.Runs.Add(visible);
    }

    private void Visit(INode node, NotesTextRun inherited, int depth, bool pre)
    {
        if (++_nodes > 24000 || depth > 64) throw new InvalidDataException("That fragment is too complex to format.");
        if (node is IText text) { AddText(text.Data, inherited, pre); return; }
        if (node is not IElement element || element.HasAttribute("hidden")) return;
        var tag = element.LocalName;
        if (tag is "head" or "style" or "script" or "svg" or "math" or "object" or "iframe" or "template" or "noscript") return;
        if (tag == "br") { Flush(force: true); return; }
        if (tag == "img") { AddText(element.GetAttribute("alt") ?? "", inherited, pre); return; }

        var name = tag switch
        {
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "heading-" + tag[1],
            "blockquote" => "quote",
            "pre" => "code",
            "p" or "div" or "li" or "section" or "article" or "tr" => "normal",
            _ => null
        };
        var run = Inherit(inherited);
        if (name is not null)
        {
            Flush();
            var style = _styles[name];
            _block.StyleId = name;
            if (name != "normal")
            {
                run = Inherit(style.Character);
                _block.Paragraph = new NotesParagraphFormat
                {
                    IndentLeft = style.Paragraph.IndentLeft, IndentRight = style.Paragraph.IndentRight,
                    SpaceBefore = style.Paragraph.SpaceBefore, SpaceAfter = style.Paragraph.SpaceAfter,
                    KeepWithNext = style.Paragraph.KeepWithNext
                };
            }
            if (tag == "li")
            {
                var label = "•";
                if (element.ParentElement is { LocalName: "ol" } list)
                {
                    var index = _ordinals.GetValueOrDefault(list) + 1;
                    _ordinals[list] = index;
                    label = $"{index}.";
                }
                AddText(label + " ", run, false);
            }
        }
        if (tag is "b" or "strong") run.Bold = true;
        if (tag is "i" or "em") run.Italic = true;
        if (tag == "u") run.Underline = true;
        if (tag is "s" or "strike" or "del") run.StrikeThrough = true;
        if (tag == "mark") run.Background = "#FFF3BF";
        if (tag == "code") run.FontFamily = "Cascadia Mono";
        if (tag == "a" && SafeLink(element.GetAttribute("href")) is { } url) { run.Link = url; run.Underline = true; }
        if (element.GetAttribute("color") is { } ink) run.Foreground = Colour(ink, run.Foreground);
        if (element.GetAttribute("style") is { Length: <= 4096 } css) ApplyStyle(run, css);
        foreach (var child in element.ChildNodes) Visit(child, run, depth + 1, pre || tag == "pre");
        if (name is not null) Flush();
    }

    private static string? SafeLink(string? value) =>
        value is { Length: <= 2048 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "mailto" && !value.Any(char.IsControl) ? value : null;

    private static string Colour(string value, string fallback)
    {
        if (value.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return "#00000000";
        if (!Color.TryParse(value, out var colour)) return fallback;
        if (colour.A == 0) return "#00000000";
        return $"#{colour.A:X2}{colour.R:X2}{colour.G:X2}{colour.B:X2}";
    }

    private void ApplyStyle(NotesTextRun run, string css)
    {
        foreach (var pair in css.Split(';'))
        {
            var separator = pair.IndexOf(':');
            if (separator < 1) continue;
            var value = pair[(separator + 1)..].Trim();
            var lower = value.ToLowerInvariant();
            switch (pair[..separator].Trim().ToLowerInvariant())
            {
                case "font-weight": run.Bold = lower is "bold" or "bolder" || int.TryParse(value, out var w) && w >= 600; break;
                case "font-style": run.Italic = lower is "italic" or "oblique"; break;
                case "text-decoration": case "text-decoration-line":
                    run.Underline |= lower.Contains("underline", StringComparison.Ordinal);
                    run.StrikeThrough |= lower.Contains("line-through", StringComparison.Ordinal);
                    break;
                case "color": run.Foreground = Colour(value, run.Foreground); break;
                case "background-color": run.Background = Colour(value, run.Background); break;
                case "font-family":
                    var family = value.Split(',')[0].Trim(' ', '\'', '"');
                    if (SafeFamily(family)) run.FontFamily = family;
                    break;
                case "font-size":
                    if ((lower.EndsWith("pt", StringComparison.Ordinal) || lower.EndsWith("px", StringComparison.Ordinal))
                        && double.TryParse(value[..^2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size)
                        && size is >= 4 and <= 200) run.FontSize = size;
                    break;
                case "text-align":
                    if (lower is "left" or "right" or "justify" or "center")
                        _block.Paragraph.Alignment = Enum.Parse<NotesTextAlignment>(value, true);
                    break;
            }
        }
    }

    private static bool SafeFamily(string value) => value.Length is > 0 and <= 80 && !value.StartsWith('-') &&
        value is not ("sans-serif" or "serif" or "system-ui" or "inherit") &&
        value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');

    public static byte[] Encode(IReadOnlyList<NotesBlock> selection)
    {
        var html = new StringBuilder("<meta charset=\"utf-8\">");
        foreach (var block in selection)
        {
            var tag = block.Kind switch
            {
                NotesBlockKind.Heading => "h" + NotesNamedStyle.HeadingLevel(block.StyleId),
                NotesBlockKind.Code => "pre", NotesBlockKind.Quote => "blockquote", _ => "p"
            };
            html.Append($"<{tag} style=\"text-align:{block.Paragraph.Alignment.ToString().ToLowerInvariant()}\">");
            if (block.Runs.Count == 0) html.Append("<br>");
            foreach (var run in block.Runs)
            {
                var link = SafeLink(run.Link);
                if (link is not null) html.Append("<a href=\"").Append(WebUtility.HtmlEncode(link)).Append("\">");
                html.Append("<span style=\"");
                if (SafeFamily(run.FontFamily)) html.Append($"font-family:{run.FontFamily};");
                if (run.FontSize is >= 4 and <= 200) html.Append(FormattableString.Invariant($"font-size:{run.FontSize}px;"));
                if (run.Bold) html.Append("font-weight:bold;");
                if (run.Italic) html.Append("font-style:italic;");
                if (run.Underline || run.StrikeThrough)
                    html.Append("text-decoration:").Append(run.Underline ? " underline" : "").Append(run.StrikeThrough ? " line-through" : "").Append(';');
                if (run.Foreground != "#FFEEEEEE" && Color.TryParse(run.Foreground, out var ink)) html.Append($"color:#{ink.R:X2}{ink.G:X2}{ink.B:X2};");
                if (Color.TryParse(run.Background, out var fill) && fill.A != 0) html.Append($"background-color:#{fill.R:X2}{fill.G:X2}{fill.B:X2};");
                html.Append("\">").Append(WebUtility.HtmlEncode(run.Text)).Append("</span>");
                if (link is not null) html.Append("</a>");
            }
            html.Append($"</{tag}>");
        }
        return Encoding.UTF8.GetBytes(html.ToString());
    }
}
