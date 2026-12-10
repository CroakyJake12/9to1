using System.Xml;
using System.Xml.Linq;
using CakeOS.Cui;

namespace HavenOS.Apps.Dev;

public static partial class DeveloperCuiPropertyEditor
{
    private sealed record LayoutRemoval(CuiComponent Parent, int Index, IReadOnlyList<string> Descendants);

    private static LayoutRemoval? StaticLayoutRemovalContext(CuiDocument document, CuiComponent selected, XElement target)
    {
        if (target.Name != "Container" || !(IsLiteralCanvas(selected) || HasLiteralContainerLayout(selected, "Vertical Stack")) ||
            target.Parent is not { } xmlParent || xmlParent.Name.LocalName is not ("Container" or "Page") ||
            document.Imports.Count != 0 || document.Styles.Count != 0 || document.Templates.Count != 0 ||
            document.Actions.Count != 0 || document.Effects.Count != 0)
            return null;
        var compiled = Descendants(document.Components).ToArray();
        var semanticIds = CountIds(compiled.Select(node => node.AuthoredId));
        var syntaxIds = CountIds(target.Document!.Root!.DescendantsAndSelf()
            .SelectMany(node => node.Attributes().Where(IdentityAttribute).Select(attribute => attribute.Value)));
        var parents = compiled.Where(node => node.Children.Any(child => ReferenceEquals(child, selected))).ToArray();
        if (parents is not [var parent] || parent.AuthoredId is not { } parentId ||
            xmlParent.Name != parent.Type || !ExactlyNamed(xmlParent, parentId) || !Unique(parentId))
            return null;
        var siblings = xmlParent.Elements().ToArray();
        if (siblings.Length != parent.Children.Count) return null;
        var index = Array.FindIndex(siblings, item => ReferenceEquals(item, target));
        if (index < 0 || !ReferenceEquals(parent.Children[index], selected)) return null;
        var syntax = target.DescendantsAndSelf().ToArray();
        var semantic = Descendants([selected]).ToArray();
        if (syntax.Length != semantic.Length) return null;
        var descendants = new List<string>();
        for (var i = 0; i < semantic.Length; i++)
        {
            var node = semantic[i];
            if (node.AuthoredId is not { } id || !Unique(id) || syntax[i].Name != node.Type ||
                !ExactlyNamed(syntax[i], id) || syntax[i].Elements().Count() != node.Children.Count ||
                node.Actions.Count != 0 || node.Condition is not null || node.IsDefinition || node.IsThemeScope ||
                node.Repeat is not null || node.List is not null || node.PropertyRegion is not null ||
                node.Properties.Values.Any(value => value is not CuiLiteralValue)) return null;
            if (i != 0) descendants.Add(id);
        }
        return new(parent, index, descendants);

        bool Unique(string id) => semanticIds.GetValueOrDefault(id) == 1 && syntaxIds.GetValueOrDefault(id) == 1;
        static Dictionary<string, int> CountIds(IEnumerable<string?> ids)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in ids)
                if (id is not null) counts[id] = counts.GetValueOrDefault(id) + 1;
            return counts;
        }
        static bool ExactlyNamed(XElement node, string id) => node.Attributes().Count(IdentityAttribute) == 1 &&
            node.Attributes().Any(attribute => IdentityAttribute(attribute) && attribute.Value == id);
    }

    /// <summary>Remove only the exact original XML lexeme of an admitted static layout subtree.
    /// Nothing is published unless a full compile proves the remaining hierarchy by identity.</summary>
    public static DeveloperCuiPropertyChange RemoveStaticLayoutChild(DeveloperCuiPropertyInspection inspection,
        string currentText, int expectedDescendants, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Hash(currentText) != inspection.ContentSha256)
            return new(currentText, "The draft changed. Select the current layout again.");
        var fresh = Capture(inspection.RelativePath, currentText, inspection.AuthoredId, token);
        if (fresh.Inspection.RemovableLayoutDescendantCount != expectedDescendants ||
            fresh is not { Element: { } element, Document: { } source, Component: { } selected } ||
            StaticLayoutRemovalContext(source, selected, element) is not { } context ||
            !DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, currentText, token).Succeeded)
            return new(currentText, "Only a confirmed, fully named literal Canvas or Stack in this static draft can be removed.");
        int start, end;
        try { (start, end) = OriginalLayoutSpan(currentText, element, token); }
        catch (Exception error) when (error is XmlException or NotSupportedException)
        { return new(currentText, error.Message); }
        var revised = currentText.Remove(start, end - start);
        var preview = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, revised, token);
        var nodes = preview.Document is { } document ? Descendants(document.Components).ToArray() : [];
        var after = nodes.Where(node => node.AuthoredId == context.Parent.AuthoredId).ToArray();
        var remaining = context.Parent.Children.Where((_, index) => index != context.Index).Select(node => (node.Type, node.AuthoredId));
        var removed = context.Descendants.Append(inspection.AuthoredId).ToHashSet(StringComparer.Ordinal);
        if (!preview.Succeeded || after is not [var parent] ||
            !parent.Children.Select(node => (node.Type, node.AuthoredId)).SequenceEqual(remaining) ||
            nodes.Any(node => node.AuthoredId is { } id && removed.Contains(id)))
            return new(currentText, "The static compiler could not verify the exact removal. The draft is unchanged.");
        return new(revised);
    }

    private static (int Start, int End) OriginalLayoutSpan(string source, XElement target, CancellationToken token)
    {
        var targetLine = (IXmlLineInfo)target;
        var start = VerifyTagAnchor(source, targetLine.LineNumber, targetLine.LinePosition, "<" + target.Name.LocalName, token);
        using var input = new StringReader(source);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = DeveloperCuiSourceAnalysis.MaximumAnalysisCharacters });
        int depth = -1;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var line = (IXmlLineInfo)reader;
            if (reader.NodeType == XmlNodeType.Element && line.LineNumber == targetLine.LineNumber &&
                line.LinePosition == targetLine.LinePosition && reader.Name == target.Name.LocalName)
            {
                if (reader.IsEmptyElement) return (start, FindOriginalTagEnd(source, start, token) + 1);
                depth = reader.Depth;
            }
            else if (depth >= 0 && reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth &&
                reader.Name == target.Name.LocalName &&
                DeveloperTextNavigation.TryResolve(source, FormattableString.Invariant($"{line.LineNumber}:{line.LinePosition}"), out var nameStart, token) &&
                nameStart >= 2 && source.AsSpan(nameStart - 2).StartsWith("</" + reader.Name, StringComparison.Ordinal))
                return (start, FindOriginalTagEnd(source, nameStart - 2, token) + 1);
        }
        throw new NotSupportedException("The original layout boundaries could not be verified. The draft is unchanged.");
    }
}
