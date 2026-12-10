using System.Text;
using System.Xml;
using System.Xml.Linq;
using CakeOS.Cui;

namespace HavenOS.Apps.Dev;

public enum DeveloperCuiStackDropPlacement { Before, After }

public static partial class DeveloperCuiPropertyEditor
{
    /// <summary>Reorders literal direct siblings of one named Vertical Stack in a draft.
    /// The caller supplies the exact rendered parent and sibling; no position, reparenting or write authority.</summary>
    public static DeveloperCuiPropertyChange MoveVerticalStackChild(DeveloperCuiPropertyInspection inspection,
        string currentText, string parentId, string siblingId, DeveloperCuiStackDropPlacement placement,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentNullException.ThrowIfNull(currentText);
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(placement) || string.IsNullOrWhiteSpace(parentId) || string.IsNullOrWhiteSpace(siblingId) ||
            siblingId == inspection.AuthoredId || Hash(currentText) != inspection.ContentSha256)
            return new(currentText, "The drop no longer identifies a different child of the current stack.");

        var fresh = Capture(inspection.RelativePath, currentText, inspection.AuthoredId, token);
        if (fresh.Inspection.UnavailableReason is not null || fresh.Element is not { } selected ||
            selected.Parent is not { } xmlParent || xmlParent.Name != "Container" ||
            (string?)xmlParent.Attribute("Type") != "Vertical Stack" || AuthoredName(xmlParent) != parentId)
            return new(currentText, "Move within the same named literal Vertical Stack. The draft is unchanged.");

        var before = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, currentText, token);
        if (!before.Succeeded || before.Document is not { } beforeDocument ||
            !TryFindStack(beforeDocument, parentId, out var stack, out var stackPath))
            return new(currentText, "The current stack must render as a supported static CUI draft before moving its children.");

        var elements = xmlParent.Elements().ToArray();
        var ids = elements.Select(AuthoredName).ToArray();
        var sourceIds = xmlParent.Document!.Root!.DescendantsAndSelf()
            .SelectMany(element => element.Attributes().Where(IdentityAttribute).Select(attribute => attribute.Value))
            .ToLookup(id => id, StringComparer.Ordinal);
        var compiledIds = Descendants(beforeDocument.Components).Select(node => node.AuthoredId)
            .OfType<string>().ToLookup(id => id, StringComparer.Ordinal);
        if (sourceIds[parentId].Count() != 1 || elements.Length != stack.Children.Count ||
            ids.Any(id => string.IsNullOrWhiteSpace(id) || sourceIds[id].Count() != 1 || compiledIds[id].Count() != 1) ||
            !elements.Select((element, i) => (Type: element.Name.LocalName, AuthoredId: ids[i]))
                .SequenceEqual(stack.Children.Select(child => (child.Type, child.AuthoredId))) ||
            elements.Any(element => element.Name != "Text" && element.Name != "Container"))
            return new(currentText, "Only uniquely named direct Text and layout siblings can be reordered in this stack.");

        var sourceIndex = Array.IndexOf(elements, selected);
        var dropIndex = Array.IndexOf(ids, siblingId);
        if (sourceIndex < 0 || dropIndex < 0)
            return new(currentText, "Drop before or after a direct sibling in the same stack.");

        var order = Enumerable.Range(0, elements.Length).ToList();
        order.RemoveAt(sourceIndex);
        order.Insert(order.IndexOf(dropIndex) + (placement == DeveloperCuiStackDropPlacement.After ? 1 : 0), sourceIndex);
        if (order.Select((index, position) => index == position).All(same => same)) return new(currentText);

        var first = Math.Min(sourceIndex, order.IndexOf(sourceIndex));
        var last = Math.Max(sourceIndex, order.IndexOf(sourceIndex));
        var spans = new (int Start, int End)[last - first + 1];
        try
        {
            for (var i = first; i <= last; i++)
                spans[i - first] = OriginalLayoutSpan(currentText, elements[i], token);
        }
        catch (Exception error) when (error is XmlException or NotSupportedException)
        { return new(currentText, "The original sibling boundaries could not be verified. The draft is unchanged."); }
        for (var i = 1; i < spans.Length; i++)
            if (spans[i - 1].End > spans[i].Start)
                return new(currentText, "The original sibling boundaries overlap. The draft is unchanged.");

        var revised = new StringBuilder(currentText.Length).Append(currentText.AsSpan(0, spans[0].Start));
        for (var i = 0; i < spans.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var relocated = spans[order[i + first] - first];
            revised.Append(currentText.AsSpan(relocated.Start, relocated.End - relocated.Start));
            if (i + 1 < spans.Length)
                revised.Append(currentText.AsSpan(spans[i].End, spans[i + 1].Start - spans[i].End));
        }
        revised.Append(currentText.AsSpan(spans[^1].End));
        var proposed = revised.ToString();
        var after = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, proposed, token);
        if (!after.Succeeded || after.Document is not { } afterDocument ||
            !TryFindStack(afterDocument, parentId, out var afterStack, out var afterPath) ||
            !stackPath.SequenceEqual(afterPath) ||
            !afterStack.Children.Select(child => (child.Type, child.AuthoredId))
                .SequenceEqual(order.Select(i => (stack.Children[i].Type, stack.Children[i].AuthoredId))))
            return new(currentText, "The static compiler could not verify that exact sibling order. The draft is unchanged.");
        return new(proposed);
    }

    private static string? AuthoredName(XElement element) =>
        element.Attributes().Where(IdentityAttribute).Take(2).ToArray() is [var identity] ? identity.Value : null;

    private static bool TryFindStack(CuiDocument document, string id, out CuiComponent stack, out int[] stackPath)
    {
        var matches = new List<(CuiComponent Node, int[] Path)>();
        Collect(document.Components, []);
        if (matches is [(var node, var path)] && HasLiteralContainerLayout(node, "Vertical Stack"))
        {
            stack = node; stackPath = path;
            return true;
        }
        stack = null!; stackPath = [];
        return false;

        void Collect(IReadOnlyList<CuiComponent> nodes, int[] parentPath)
        {
            for (var index = 0; index < nodes.Count; index++)
            {
                var child = nodes[index];
                int[] path = [.. parentPath, index];
                if (child.AuthoredId == id) matches.Add((child, path));
                Collect(child.Children, path);
            }
        }
    }
}
