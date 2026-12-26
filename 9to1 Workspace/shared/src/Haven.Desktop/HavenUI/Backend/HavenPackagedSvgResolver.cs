using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace Haven.Desktop.HavenUI.Backend;

/// <summary>
/// A narrow, strict packaged-SVG path/rect asset decoder for the typed CUI image-source seam. It
/// accepts only the genuine vector artwork used by authored surfaces (currently the enlarged rounded
/// plus), parsing SVG path and rounded-rect geometry with the pinned backend
/// <see cref="StreamGeometry"/> / <see cref="RectangleGeometry"/> primitives. The decoder is
/// truthful: unsupported or unrendered SVG features (scripts, external entities/hrefs, gradients,
/// embedded images, transforms, stroke, opacity, fill-rule, unknown attributes, nested non-white
/// content, anything else) are rejected. Monochrome paths track the owning control’s
/// foreground and scoped text colour without decoding the asset again.
/// </summary>
public sealed class HavenPackagedSvgResolver
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string CurrentColor = "currentColor";
    private const NumberStyles NumberStyle = NumberStyles.Float;

    /// <summary>The single resolver delegate handed to the CUI registry.</summary>
    public static Func<string, Control, IImage?> Resolve { get; } = (source, target) => TryResolve(source, target, out var image) ? image : null;

    public static bool TryResolve(string source, Control target, out IImage? image)
    {
        image = null;
        if (string.IsNullOrWhiteSpace(source) || !source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("avares" or "resm"))
            return false;
        using var stream = AssetLoader.Open(uri);
        image = Build(stream, target);
        return true;
    }

    private static DrawingImage Build(Stream stream, Control target)
    {
        XDocument document;
        try
        {
            // Explicit DTD prohibition and a null resolver: external entities/DTDs are never read.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException)
        {
            throw new InvalidOperationException("A packaged CUI SVG asset is not well-formed XML.", error);
        }

        var root = document.Root
            ?? throw new InvalidOperationException("A packaged CUI SVG asset has no root element.");
        // Exact SVG root identity: canonical namespace and exact local name.
        if (root.Name != XName.Get("svg", SvgNamespace))
            throw new InvalidOperationException($"A packaged CUI SVG asset has unexpected root '{root.Name}'.");

        ValidateAttributes(root);
        var viewBox = ParseViewBox(root);

        var geometries = new List<Geometry>();
        foreach (var element in root.Elements())
        {
            if (element.Name.NamespaceName != SvgNamespace)
                throw new InvalidOperationException($"An SVG child element '{element.Name}' is not in the SVG namespace.");
            if (element.Elements().Any())
                throw new InvalidOperationException($"An SVG '{element.Name.LocalName}' element in a packaged CUI asset must not contain nested elements.");
            switch (element.Name.LocalName)
            {
                case "path":
                    geometries.Add(ParsePath(element));
                    break;
                case "rect":
                    geometries.Add(ParseRect(element));
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported SVG element '{element.Name.LocalName}' in packaged CUI asset; only path and rect are accepted.");
            }
        }

        // Reject any non-whitespace text/comment-bearing content anywhere in the SVG.
        foreach (var text in root.DescendantNodes().OfType<XText>())
        {
            if (!string.IsNullOrWhiteSpace(text.Value))
                throw new InvalidOperationException("A packaged CUI SVG asset contains unsupported text content.");
        }

        // Supply an initial colour before the element attaches to its button.
        if (!target.TryFindResource("CuiTextBrush", out var resource) || resource is not IBrush brush)
            throw new InvalidOperationException("The packaged SVG's scoped CUI text brush is unavailable.");

        // Per-element painting: every path/rect becomes its own GeometryDrawing carrying its own
        // geometry, so overlapping shapes paint independently (as a renderer would) and cannot
        // cancel one another via cross-element opposite-winding interaction.
        var group = new DrawingGroup();
        foreach (var geometry in geometries)
            group.Children.Add(new GeometryDrawing { Geometry = geometry, Brush = brush });

        NineToOne.Web.BrowserCanonicalIcons.TrackInk(target, brush, ink =>
        {
            foreach (var child in group.Children)
                if (child is GeometryDrawing drawing) drawing.Brush = ink;
        });
        return new DrawingImage(group) { Viewbox = viewBox };
    }

    /// <summary>
    /// Strict per-element attribute allowlist. Root permits only namespace declarations, viewBox and
    /// fill="currentColor"; path/rect permit only their geometry attributes plus fill="currentColor".
    /// Anything else (transform, stroke, opacity, fill-rule, style, class, href, event handlers,
    /// unknown attributes) is rejected because the decoder does not render those features.
    /// </summary>
    private static void ValidateAttributes(XElement element)
    {
        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            // Reject foreign namespaced attributes (for example f:x / f:viewBox) by their
            // namespace rather than accepting the local name and looking it up plainly.
            if (attr.Name.Namespace != XNamespace.None)
                throw new InvalidOperationException($"Unsupported namespaced SVG attribute '{attr.Name}' on element '{element.Name.LocalName}' in packaged CUI asset.");
            var local = attr.Name.LocalName;
            var name = element.Name.LocalName;
            var allowed = name switch
            {
                "svg" => local.Equals("viewBox", StringComparison.Ordinal) || local.Equals("viewbox", StringComparison.Ordinal),
                "rect" => local is "x" or "y" or "width" or "height" or "rx" or "ry",
                "path" => local.Equals("d", StringComparison.Ordinal),
                _ => false
            };
            if (local.Equals("fill", StringComparison.Ordinal))
            {
                if (!attr.Value.Trim().Equals(CurrentColor, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A packaged CUI SVG 'fill' must be 'currentColor'; other colors/gradients are rejected.");
                continue;
            }
            if (!allowed)
                throw new InvalidOperationException($"Unsupported SVG attribute '{attr.Name.LocalName}' on element '{name}' in packaged CUI asset.");
        }
    }

    private static Rect ParseViewBox(XElement root)
    {
        var attr = root.Attribute("viewBox") ?? root.Attribute("viewbox");
        if (attr is null) return new Rect(0, 0, 32, 32);
        if (string.IsNullOrWhiteSpace(attr.Value)) return new Rect(0, 0, 32, 32);
        var parts = attr.Value.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4
            || !TryParseFinite(parts[0], out var x) || !TryParseFinite(parts[1], out var y)
            || !TryParseFinite(parts[2], out var width) || !TryParseFinite(parts[3], out var height)
            || width <= 0 || height <= 0)
            throw new InvalidOperationException("A packaged CUI SVG viewBox must contain four finite numbers with positive width/height.");
        return new Rect(x, y, width, height);
    }

    private static Geometry ParsePath(XElement element)
    {
        ValidateAttributes(element);
        var d = element.Attribute("d")?.Value
            ?? throw new InvalidOperationException("An SVG path in a packaged CUI asset requires a d attribute.");
        if (string.IsNullOrWhiteSpace(d)) throw new InvalidOperationException("An SVG path d in a packaged CUI asset is empty.");
        // A bounded genuine SVG path grammar/lexer runs BEFORE the backend parse: it rejects the
        // non-SVG fill-rule F0/F1 commands (CUI owns the fill rule) and any non-finite or
        // exponent-overflow number. The backend then parses the already-validated data.
        ValidatePathData(d);
        try
        {
            // SVG's default fill-rule is nonzero, but Avalonia's StreamGeometry mini-language
            // defaults to evenodd. After validating the genuine input, internally prepend an owned
            // nonzero (F1) prefix so nested same-direction subpaths fill exactly as SVG specifies.
            return StreamGeometry.Parse("F1 " + d);
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or InvalidDataException)
        {
            throw new InvalidOperationException("An SVG path d in a packaged CUI asset is invalid.", error);
        }
    }

    /// <summary>The only characters a genuine SVG path-data command may use.</summary>
    private static readonly char[] SvgPathCommands = ['M', 'm', 'L', 'l', 'H', 'h', 'V', 'v', 'C', 'c', 'S', 's', 'Q', 'q', 'T', 't', 'A', 'a', 'Z', 'z'];

    private static int SvgArgCount(char command) => char.ToUpperInvariant(command) switch
    {
        'M' or 'L' => 2,
        'H' or 'V' => 1,
        'C' => 6,
        'S' or 'Q' => 4,
        'T' => 2,
        'A' => 7,
        _ => 0
    };

    /// <summary>
    /// Validates SVG path data with a bounded genuine grammar/lexer: commands must come from the
    /// SVG path set, the path must open with a moveto, every number must be finite (rejecting NaN,
    /// infinity and exponent-overflow), and fill-rule (F0/F1) commands are rejected because CUI
    /// owns the fill rule. This runs before the backend parse so malformed or unsafe path data never
    /// reaches StreamGeometry.
    /// </summary>
    private static void ValidatePathData(string pathData)
    {
        var i = 0;
        char? pending = null;
        var remaining = 0;
        var firstCommand = true;
        var sawMove = false;
        while (i < pathData.Length)
        {
            SkipPathSeparators(pathData, ref i);
            if (i >= pathData.Length) break;
            var c = pathData[i];
            if (Array.IndexOf(SvgPathCommands, c) >= 0)
            {
                if (remaining > 0)
                    throw new InvalidOperationException("An SVG path has too few arguments before a command.");
                if (firstCommand && c is not ('M' or 'm'))
                    throw new InvalidOperationException("An SVG path must begin with a moveto (M/m) command.");
                pending = c;
                remaining = SvgArgCount(c);
                firstCommand = false;
                i++;
                if (c is 'M' or 'm') sawMove = true;
                if (c is 'Z' or 'z') pending = null;
                continue;
            }
            if (c is 'F' or 'f')
                throw new InvalidOperationException("A packaged CUI SVG path must not contain a fill-rule (F) command; CUI owns the SVG fill rule.");
            if (pending is null)
                throw new InvalidOperationException("An SVG path begins with a coordinate instead of a command.");
            if (remaining == 0)
            {
                // A coordinate after a completed command starts an implicit repetition of the same
                // drawing command. For a moveto the first implicit pair becomes a lineto, per SVG.
                var command = pending.Value;
                if (command is 'Z' or 'z')
                    throw new InvalidOperationException("An SVG path cannot place a coordinate after a closepath (Z) command.");
                if (command is 'M' or 'm') pending = char.IsUpper(command) ? 'L' : 'l';
                remaining = SvgArgCount(pending.Value);
            }
            var value = ConsumeSvgNumber(pathData, ref i);
            if (!double.IsFinite(value))
                throw new InvalidOperationException("An SVG path contains a non-finite number.");
            remaining--;
        }
        if (remaining > 0)
            throw new InvalidOperationException("An SVG path ends with an incomplete command.");
        if (!sawMove)
            throw new InvalidOperationException("An SVG path contains no moveto command.");
    }

    private static void SkipPathSeparators(string s, ref int i)
    {
        while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
    }

    /// <summary>Consumes one SVG number token (sign? digits[.digits][e[sign]digits]) and parses
    /// it with invariant culture. Any number that cannot be represented finitely throws.</summary>
    private static double ConsumeSvgNumber(string s, ref int i)
    {
        var start = i;
        if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
        var integerDigits = ConsumeSvgDigits(s, ref i);
        var hasFractionDigits = false;
        if (i < s.Length && s[i] == '.')
        {
            i++;
            hasFractionDigits = ConsumeSvgDigits(s, ref i) > 0;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            i++;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            if (ConsumeSvgDigits(s, ref i) == 0)
                throw new InvalidOperationException("An SVG path has a malformed exponent.");
        }
        if (integerDigits == 0 && !hasFractionDigits)
            throw new InvalidOperationException("An SVG path has a malformed number.");
        var token = s.Substring(start, i - start);
        if (!double.TryParse(token, NumberStyle, CultureInfo.InvariantCulture, out var value))
            throw new InvalidOperationException("An SVG path has an invalid number that overflows or is malformed.");
        return value;
    }

    private static int ConsumeSvgDigits(string s, ref int i)
    {
        var count = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9') { i++; count++; }
        return count;
    }

    private static Geometry ParseRect(XElement element)
    {
        ValidateAttributes(element);
        static double Attr(XElement e, string name, double fallback, bool required = false)
        {
            var attr = e.Attribute(name);
            if (attr is null)
            {
                if (required) throw new InvalidOperationException($"An SVG rect in a packaged CUI asset requires a '{name}' attribute.");
                return fallback;
            }
            if (!TryParseFinite(attr.Value, out var parsed))
                throw new InvalidOperationException($"An SVG rect '{name}' in a packaged CUI asset must be finite.");
            return parsed;
        }
        var x = Attr(element, "x", 0);
        var y = Attr(element, "y", 0);
        var width = Attr(element, "width", 0, required: true);
        var height = Attr(element, "height", 0, required: true);
        if (width <= 0 || height <= 0) throw new InvalidOperationException("An SVG rect in a packaged CUI asset must have positive width/height.");
        // Per SVG, a missing rx/ry inherits the other; negative radii are an error; radii are
        // clamped to half the box so the rounded end never exceeds the rect's extent.
        var rxAttr = element.Attribute("rx");
        var ryAttr = element.Attribute("ry");
        var rx = rxAttr is null ? 0d : Attr(element, "rx", 0);
        var ry = ryAttr is null ? 0d : Attr(element, "ry", 0);
        if (rxAttr is null && ryAttr is not null) rx = ry;
        else if (ryAttr is null && rxAttr is not null) ry = rx;
        if (rx < 0 || ry < 0)
            throw new InvalidOperationException("An SVG rect in a packaged CUI asset must not have a negative rounding radius.");
        rx = Math.Min(rx, width / 2);
        ry = Math.Min(ry, height / 2);
        return new RectangleGeometry(new Rect(x, y, width, height), rx, ry);
    }

    private static bool TryParseFinite(string text, out double value)
    {
        value = 0;
        return double.TryParse(text, NumberStyle, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
