using System.Globalization;
using System.Xml;
using CakeOS.Cui;
using CakeOS.Cui.Compiler;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Dev;

public static partial class DeveloperCuiPropertyEditor
{
    private const string StackTextIdSuffix = "-text";
    private const string CanvasStarterOutline = "#767676";
    public const int MinimumCanvasDimension = 16, MaximumCanvasDimension = 4096;
    private enum ChildKind { Text, VerticalStack, Canvas }
    private sealed record CanvasBounds(string Width, string Height);
    public const int MaximumTextChildIdCharacters = 128;
    public const int MaximumStackChildIdCharacters = MaximumTextChildIdCharacters - 5;
    private sealed record ChildAnchor(string ElementName, int Offset, int ReplacedLength, bool Empty, int ElementCount,
        TagSite Opening, TagSite? Ancestor, TagSite? FirstChild);
    private sealed record TagSite(string Name, int Line, int Column);
    private sealed record TagLine(int Start, string Indent, string Newline);
    private sealed record ChildLayout(int Offset, string ParentIndent, string ChildIndent, string Step, string Newline);

    /// <summary>Adds one literal Text child to an exact original XML-shaped parent. XML reader
    /// locations are verified against original tag bytes; CUI parsing/compilation remains owned
    /// by the maintained language pipeline. Returns an unsaved draft only, with no IO or grant.</summary>
    public static DeveloperCuiPropertyChange AddTextChild(DeveloperCuiPropertyInspection inspection, string currentText,
        string childId, string value, CancellationToken token = default) =>
        AddLiteralChild(inspection, currentText, childId, value, ChildKind.Text, token);

    /// <summary>Adds a real Vertical Stack and one named literal Text child in the SAME draft splice.</summary>
    public static DeveloperCuiPropertyChange AddVerticalStackChild(DeveloperCuiPropertyInspection inspection, string currentText,
        string childId, string starterText, CancellationToken token = default) =>
        AddLiteralChild(inspection, currentText, childId, starterText, ChildKind.VerticalStack, token);

    /// <summary>Creates one genuinely sized, empty Canvas with an editable authored outline.</summary>
    public static DeveloperCuiPropertyChange AddCanvasChild(DeveloperCuiPropertyInspection inspection, string currentText,
        string childId, string width, string height, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!IsValidCanvasDimension(width) || !IsValidCanvasDimension(height))
            return new(currentText, $"Enter a width and height between {MinimumCanvasDimension} and {MaximumCanvasDimension} CUI units.");
        return AddLiteralChild(inspection, currentText, childId, "", ChildKind.Canvas, token,
            new(width.Trim(), height.Trim()));
    }

    public static bool IsValidCanvasDimension(string value) => value.Length <= 24 &&
        double.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var length) &&
        double.IsFinite(length) && length is >= MinimumCanvasDimension and <= MaximumCanvasDimension;

    private static DeveloperCuiPropertyChange AddLiteralChild(DeveloperCuiPropertyInspection inspection, string currentText,
        string childId, string value, ChildKind kind, CancellationToken token, CanvasBounds? bounds = null)
    {
        ArgumentNullException.ThrowIfNull(inspection); ArgumentNullException.ThrowIfNull(currentText);
        ArgumentNullException.ThrowIfNull(childId); ArgumentNullException.ThrowIfNull(value); token.ThrowIfCancellationRequested();
        if (!DeveloperCuiSourceAnalysis.Supports(inspection.RelativePath, currentText))
            return new(currentText, "Visual insertion supports .cui source up to 256,000 characters.");
        if (Hash(currentText) != inspection.ContentSha256)
            return new(currentText, "The source changed. Check CUI and select the current parent again.");
        var verticalStack = kind == ChildKind.VerticalStack;
        var maximumId = verticalStack ? MaximumStackChildIdCharacters : MaximumTextChildIdCharacters;
        if (childId.Length < 1 || childId.Length > maximumId || value.Length > MaximumPropertyCharacters)
            return new(currentText, $"Enter a component ID up to {maximumId} characters and text up to 16,000 characters.");
        if (verticalStack && string.IsNullOrWhiteSpace(value))
            return new(currentText, "Enter visible starter text so the new stack can be selected.");
        var starterId = verticalStack ? childId + StackTextIdSuffix : null;
        try
        {
            XmlConvert.VerifyNCName(childId);
            if (starterId is not null) XmlConvert.VerifyNCName(starterId);
            XmlConvert.VerifyXmlChars(value);
        }
        catch (XmlException) { return new(currentText, "Use a valid XML component ID and text characters."); }
        if (kind != ChildKind.Canvas &&
            CuiRichParser.ParseValue(value, CakeOS.Cui.Language.CuiSourceSpan.At(inspection.RelativePath, 1, 1)) is not CuiLiteralValue)
            return new(currentText, "Visual insertion accepts fixed text. Enter bindings and resources in source.");
        ChildAnchor anchor;
        try { anchor = FindChildAnchor(currentText, inspection.AuthoredId, childId, starterId, token); }
        catch (XmlException error) { return new(currentText, "Visual insertion needs XML-shaped CUI. Use source for shorthand. " + error.Message); }
        catch (NotSupportedException error) { return new(currentText, error.Message); }
        if (anchor.ElementCount + (verticalStack ? 2 : 1) > DeveloperCuiDraftPreviewCompiler.MaximumElements)
            return new(currentText, "Adding this child would exceed the 500-element designer limit.");
        var fresh = Capture(inspection.RelativePath, currentText, inspection.AuthoredId, token);
        var parent = fresh.Component;
        if (fresh.Element is null || fresh.Inspection.UnavailableReason is not null || parent is null || fresh.Document is null ||
            !(kind == ChildKind.Text ? fresh.Inspection.CanAddTextChild : fresh.Inspection.CanAddStaticLayoutChild))
            return new(currentText, fresh.Inspection.UnavailableReason ?? "Select a Page, basic layout Container or literal Canvas. Scene-controlled layouts stay in source.");
        static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("\r", "&#xD;", StringComparison.Ordinal)
            .Replace("\n", "&#xA;", StringComparison.Ordinal).Replace("\t", "&#x9;", StringComparison.Ordinal);
        var layout = FindChildLayout(currentText, anchor, token);
        var textChild = "<Text id=\"" + Escape(starterId ?? childId) + "\" text=\"" + Escape(value) + "\" />";
        var stackContents = layout is null ? textChild
            : layout.Newline + layout.ChildIndent + layout.Step + textChild + layout.Newline + layout.ChildIndent;
        var child = kind switch
        {
            ChildKind.VerticalStack => "<Container id=\"" + Escape(childId) + "\" Type=\"Vertical Stack\">" + stackContents + "</Container>",
            ChildKind.Canvas when bounds is not null => "<Container id=\"" + Escape(childId) + "\" Type=\"Canvas\" Width=\"" +
                bounds.Width + "\" Height=\"" + bounds.Height + "\" border-brush=\"" + CanvasStarterOutline + "\" border-thickness=\"1\" />",
            _ => textChild
        };
        var offset = layout?.Offset ?? anchor.Offset;
        var insertion = (anchor.Empty, layout) switch
        {
            (true, ChildLayout block) => ">" + block.Newline + block.ChildIndent + child + block.Newline + block.ParentIndent + "</" + anchor.ElementName + ">",
            (true, null) => ">" + child + "</" + anchor.ElementName + ">",
            (false, ChildLayout block) => block.ChildIndent + child + block.Newline,
            _ => child
        };
        if ((long)currentText.Length - anchor.ReplacedLength + insertion.Length > DeveloperCuiSourceAnalysis.MaximumAnalysisCharacters)
            return new(currentText, "The changed source would exceed the 256,000-character designer limit.");
        var revised = string.Concat(currentText.AsSpan(0, offset), insertion.AsSpan(), currentText.AsSpan(offset + anchor.ReplacedLength));
        token.ThrowIfCancellationRequested();
        CuiDocument compiled;
        if (kind != ChildKind.Text || !IsBasicAuthoringContext(fresh.Document, parent))
        {
            // Use exactly the editor's existing static admission for a stack and
            // for a Text insertion in a Canvas scope that the basic editor did not admit.
            var preview = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, revised, token);
            if (!preview.Succeeded || preview.Document is null)
                return new(currentText, "The visual edit could not be previewed. " + string.Join(" ", preview.Diagnostics.Take(5)));
            compiled = preview.Document;
        }
        else
        {
            var options = new CuiCompilerOptions(new(CuiRuntimeCompatibility.LanguageVersion,
                CuiRuntimeCompatibility.RuntimeAbiVersion, CuiControlRegistry.ComponentRegistryVersion));
            // Compiler-only CPU work, with no import resolver, runtime scene or execution adapter.
            var compilation = new CuiCompiler().Compile(revised, inspection.RelativePath, options);
            token.ThrowIfCancellationRequested();
            if (!compilation.Succeeded || compilation.Output is null)
                return new(currentText, "The change did not compile. " + string.Join(" ", compilation.Diagnostics.Take(5)));
            compiled = compilation.Output.Semantics;
        }
        var parents = Descendants(compiled.Components)
            .Concat(compiled.Templates.Values.SelectMany(template => Descendants(template.Content)))
            .Where(component => component.AuthoredId == inspection.AuthoredId).ToArray();
        var children = parents.Length == 1 ? parents[0].Children.Where(component => component.AuthoredId == childId).ToArray() : Array.Empty<CuiComponent>();
        if (children.Length != 1 || (IsLiteralCanvas(parent) || kind != ChildKind.Text) && children[0].Properties.Keys.Any(IsCanvasPosition))
            return Unverified();
        var inserted = children[0];
        var matches = kind switch
        {
            ChildKind.VerticalStack => HasLiteralContainerLayout(inserted, "Vertical Stack") &&
                inserted.Children is [var starter] && starter.AuthoredId == starterId && MatchesText(starter),
            ChildKind.Canvas => bounds is not null && IsLiteralCanvas(inserted) && inserted.Children.Count == 0 &&
                ExactLiteral(inserted, "Width", bounds.Width) && ExactLiteral(inserted, "Height", bounds.Height) &&
                ExactRegisteredLiteral(inserted, "BorderBrush", CanvasStarterOutline) && ExactRegisteredLiteral(inserted, "BorderThickness", "1"),
            _ => MatchesText(inserted)
        };
        if (!matches) return Unverified();

        DeveloperCuiPropertyChange Unverified() =>
            new(currentText, "The compiler could not verify the new component in the selected parent. The draft is unchanged.");
        static bool ExactLiteral(CuiComponent component, string property, string expected) =>
            component.TryGetLiteralAttribute(property, out var actual) && actual == expected;
        static bool ExactRegisteredLiteral(CuiComponent component, string canonicalName, string expected) =>
            component.Properties.Where(pair => CuiControlRegistry.Default.TryGetProperty(pair.Key, out var descriptor) &&
                descriptor.Name == canonicalName).Select(pair => pair.Value).Take(2).ToArray() is [CuiLiteralValue literal] &&
            literal.Value == expected;
        bool MatchesText(CuiComponent component) => component.Type == "Text" &&
            component.TryGetLiteralAttribute("text", out var actual) && actual == value;
        return new(revised);
    }

    private static bool IsLiteralCanvas(CuiComponent component) => HasLiteralContainerLayout(component, "Canvas");

    private static bool HasLiteralContainerLayout(CuiComponent component, string expectedLayout) =>
        component.Type == "Container" && component.Properties
            .Where(pair => pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value).Take(2).ToArray() is [CuiLiteralValue literal] && literal.Value == expectedLayout;

    private static bool CanAddStaticLayoutChild(CuiComponent parent, string source, CancellationToken token) =>
        (SupportsTextChild(parent) || IsLiteralCanvas(parent)) &&
        DeveloperCuiDraftPreviewCompiler.HasStaticAuthoringSyntax(source, token);

    private static bool SupportsTextChild(CuiComponent parent)
    {
        if (parent.IsDefinition || parent.IsThemeScope || parent.List is not null || parent.Repeat is not null || parent.PropertyRegion is not null) return false;
        var type = parent.Properties.FirstOrDefault(pair => pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase)).Value;
        if (parent.Type.Equals("Page", StringComparison.OrdinalIgnoreCase)) return type is null;
        return parent.Type.Equals("Container", StringComparison.OrdinalIgnoreCase) && type is CuiLiteralValue literal &&
            new[] { "Vertical Stack", "Horizontal Stack", "Wrap", "Grid", "Absolute", "Overlay", "Overlay Float", "Floating" }.Contains(literal.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsBasicAuthoringContext(CuiDocument document, CuiComponent selected)
    {
        // Use the authoritative semantic scopes, not guessed XML tag spellings. Template
        // bodies are deliberately absent here; repeated/definition/region scopes stop traversal.
        var pending = new Stack<CuiComponent>(document.Components);
        while (pending.TryPop(out var node))
        {
            if (!SupportsTextChild(node)) continue;
            if (ReferenceEquals(node, selected)) return true;
            foreach (var child in node.Children) pending.Push(child);
            foreach (var child in node.ElseChildren) pending.Push(child);
        }
        return false;
    }

    private static ChildAnchor FindChildAnchor(string source, string parentId, string childId, string? starterId, CancellationToken token)
    {
        using var input = new StringReader(source);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = DeveloperCuiSourceAnalysis.MaximumAnalysisCharacters });
        ChildAnchor? anchor = null; var parents = 0; var count = 0; var parentDepth = -1; string? parentName = null;
        TagSite? opening = null, ancestor = null, firstChild = null;
        var openings = new TagSite?[DeveloperCuiDraftPreviewCompiler.MaximumDepth + 1];
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Depth > DeveloperCuiDraftPreviewCompiler.MaximumDepth)
                throw new NotSupportedException("Add Text supports at most 32 nested levels.");
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (++count > DeveloperCuiDraftPreviewCompiler.MaximumElements)
                    throw new NotSupportedException("Add Text supports at most 500 elements.");
                var name = reader.Name; var depth = reader.Depth; var empty = reader.IsEmptyElement;
                var line = ((IXmlLineInfo)reader).LineNumber; var column = ((IXmlLineInfo)reader).LinePosition; var selected = false;
                var site = new TagSite(name, line, column);
                openings[depth] = site;
                if (opening is not null && anchor is null && depth == parentDepth + 1) firstChild ??= site;
                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        if (reader.NamespaceURI.Length != 0 || !(reader.LocalName.Equals("id", StringComparison.OrdinalIgnoreCase) || reader.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))) continue;
                        if (reader.Value == childId || reader.Value == starterId)
                            throw new NotSupportedException("The component ID or its starter Text ID already exists. Choose a different ID.");
                        if (reader.Value == parentId) selected = true;
                    } while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                if (!selected) continue;
                if (++parents != 1) throw new NotSupportedException("The parent ID is duplicated. Give the parent a unique ID in source.");
                parentDepth = depth; parentName = name; opening = site;
                ancestor = depth > 0 ? openings[depth - 1] : null;
                if (empty)
                {
                    var start = VerifyTagAnchor(source, line, column, "<" + name, token);
                    var end = FindOriginalTagEnd(source, start, token);
                    if (end < 1 || source[end - 1] != '/') throw new NotSupportedException("The empty parent tag could not be verified.");
                    anchor = new(name, end - 1, 2, true, 0, opening, ancestor, null);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == parentDepth && reader.Name == parentName &&
                anchor is null && opening is not null)
            {
                var info = (IXmlLineInfo)reader;
                anchor = new(reader.Name, VerifyTagAnchor(source, info.LineNumber, info.LinePosition, "</" + reader.Name, token),
                    0, false, 0, opening, ancestor, firstChild);
            }
        }
        return parents == 1 && anchor is not null ? anchor with { ElementCount = count }
            : throw new NotSupportedException("Select one uniquely named XML-shaped parent. Shorthand stays in source.");
    }

    private static ChildLayout? FindChildLayout(string source, ChildAnchor anchor, CancellationToken token)
    {
        if (SourceTagLine(anchor.Opening) is not { } parent) return null;
        var spliceLine = anchor.Empty ? parent : LineAt(anchor.Offset);
        if (spliceLine is null || spliceLine.Newline.Length == 0) return null;

        var step = SourceTagLine(anchor.FirstChild) is { } existing ? IndentStep(parent.Indent, existing.Indent) : null;
        if (step is null && SourceTagLine(anchor.Ancestor) is { } ancestor)
            step = IndentStep(ancestor.Indent, parent.Indent);
        if (step is null) return null;

        // The leading whitespace of an existing close tag still belongs to that original
        // line. Insert before it rather than stealing it for the generated child.
        return new(anchor.Empty ? anchor.Offset : spliceLine.Start, parent.Indent, parent.Indent + step, step, spliceLine.Newline);

        TagLine? SourceTagLine(TagSite? site)
        {
            if (site is null) return null;
            try { return LineAt(VerifyTagAnchor(source, site.Line, site.Column, "<" + site.Name, token)); }
            catch (NotSupportedException) { return null; } // Formatting evidence only; compact splice remains supported.
        }
        TagLine? LineAt(int offset)
        {
            var start = offset;
            while (start > 0 && source[start - 1] is ' ' or '\t')
            {
                if ((start & 1023) == 0) token.ThrowIfCancellationRequested();
                start--;
            }
            if (start == 0) return new(start, source[start..offset], "");
            var newline = source[start - 1] switch
            {
                '\n' when start > 1 && source[start - 2] == '\r' => "\r\n",
                '\n' => "\n",
                '\r' => "\r",
                _ => null,
            };
            return newline is null ? null : new(start, source[start..offset], newline);
        }
        static string? IndentStep(string outer, string inner) =>
            inner.Length > outer.Length && inner.Length - outer.Length <= 32 && inner.StartsWith(outer, StringComparison.Ordinal)
                ? inner[outer.Length..] : null;
    }

    private static int VerifyTagAnchor(string source, int line, int column, string prefix, CancellationToken token)
    {
        if (DeveloperTextNavigation.TryResolve(source, FormattableString.Invariant($"{line}:{column}"), out var reported, token))
            for (var start = Math.Max(0, reported - 2); start <= reported; start++)
            {
                if (!source.AsSpan(start).StartsWith(prefix, StringComparison.Ordinal)) continue;
                var end = start + prefix.Length;
                if (end < source.Length && (char.IsWhiteSpace(source[end]) || source[end] is '/' or '>')) return start;
            }
        throw new NotSupportedException("The original parent tag position could not be verified. Edit this component in source.");
    }

    private static int FindOriginalTagEnd(string source, int start, CancellationToken token)
    {
        var quote = '\0';
        for (var index = start; index < source.Length; index++)
        {
            if ((index & 1023) == 0) token.ThrowIfCancellationRequested();
            var next = source[index];
            if (quote != '\0') { if (next == quote) quote = '\0'; }
            else if (next is '\'' or '"') quote = next;
            else if (next == '>') return index;
        }
        throw new NotSupportedException("The original parent tag is incomplete.");
    }
}
