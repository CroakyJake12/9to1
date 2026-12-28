using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;

namespace Haven.CUI.DevTools;

/// <summary>Only structure and presentation of the active content subtree.
/// No data context, input value, action invocation, binding evaluation, or
/// automation peer is needed to inspect a declaration.</summary>
public sealed record CuiSurfaceNode(ElementId Id, ElementId? Parent, string Name, string Kind, string Selector,
    int Depth, Rect Bounds, CuiDeclarationTrace? Declaration, string Location, Control Element);

public sealed record CuiSurfaceTree(CuiElementTree Tree, IReadOnlyList<CuiSurfaceNode> Nodes, bool Partial)
{
    private const int MaximumEntries = 1200;
    private const int MaximumVisuals = 10000;
    public static CuiSurfaceTree Capture(Control root, Func<Control, bool> allowed)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(allowed);
        if (root is TopLevel || !root.IsEffectivelyVisible || !allowed(root))
            throw new InvalidOperationException("Select visible app content to inspect.");
        var nodes = new List<CuiSurfaceNode>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var children = new Dictionary<ElementId, List<CuiElementNode>>();
        var visited = 0;
        var partial = false;
        void Walk(Visual visual, ElementId? parent, int depth, int level, Rect clip)
        {
            if (!visual.IsEffectivelyVisible) return;
            if (++visited > MaximumVisuals || nodes.Count >= MaximumEntries || level > 96)
            { partial = true; return; }
            if (visual is Control blocked && (blocked is TopLevel || !allowed(blocked))) return;
            CuiSurfaceNode? node = null;
            if (visual is Control view)
            {
                var origin = ReferenceEquals(view, root);
                var trace = CuiControlLoader.DescribeDeclaration(view);
                var name = SafeName(trace?.Id ?? view.Name);
                var kind = trace?.Type ?? view.GetType().Name;
                if (view.TransformToVisual(root) is not { } transform) return;
                var rect = new Rect(view.Bounds.Size).TransformToAABB(transform);
                if (!double.IsFinite(rect.Width + rect.Height + rect.X + rect.Y)) return;
                if (view.ClipToBounds) clip = clip.Intersect(rect);
                if (origin || trace != null || view is TextBlock { Text.Length: > 0 } ||
                    name.Length > 0 && !name.StartsWith("PART_", StringComparison.Ordinal))
                {
                    var id = new ElementId("n" + nodes.Count.ToString(CultureInfo.InvariantCulture));
                    var source = trace?.Span;
                    var file = source.HasValue ? Path.GetFileName(source.Value.SourceName) : "";
                    var label = string.IsNullOrEmpty(file) ? "" : $"{file}:{source!.Value.Start.Line}:{source.Value.Start.Column}";
                    var stem = name.Length != 0 ? $"{kind}#{name}" : label.Length > 0 ? $"{kind}@{label}" : kind;
                    var index = occurrences.GetValueOrDefault(stem) + 1;
                    occurrences[stem] = index;
                    var locator = index == 1 ? stem : $"{stem}[{index}]";
                    node = new(id, parent, name, kind, locator, depth, rect.Intersect(clip), trace, label, view);
                    nodes.Add(node);
                    children.Add(id, []);
                }
                // Text and editor internals contain user data, never child markup.
                if (view is TextBox or TextBlock)
                {
                    if (node != null) Finish(node);
                    return;
                }
            }
            foreach (var child in visual.GetVisualChildren())
            {
                Walk(child, node?.Id ?? parent, depth + (node == null ? 0 : 1), level + 1, clip);
                if (visited >= MaximumVisuals || nodes.Count >= MaximumEntries) { partial = true; break; }
            }
            if (node != null) Finish(node);
        }
        CuiElementNode? tree = null;
        void Finish(CuiSurfaceNode node)
        {
            var element = new CuiElementNode(node.Id, node.Kind, node.Name, children: children[node.Id],
                isFocusable: node.Element.Focusable);
            if (node.Parent is { } parent) children[parent].Add(element);
            else tree = element;
        }
        Walk(root, null, 0, 0, new Rect(root.Bounds.Size));
        return new(new(tree ?? throw new InvalidOperationException("The app changed before capture.")), nodes, partial);
    }

    private static string SafeName(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':') ? value : "";

    public static IReadOnlyDictionary<string, string> VisualProperties(CuiSurfaceNode node)
    {
        var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!CuiPropertyPresentation.TryGetExisting(node.Element, out var store) || store == null) return rows;
        foreach (var property in store.Inspect())
        {
            if (!IsVisualProperty(property.Name)) continue;
            if (FormatValue(property.Value) is { } value) rows[property.Name] = value;
        }
        if (node.Declaration != null && !rows.ContainsKey("Margin") && node.Element.Margin == default)
            rows.Add("Margin", "0");
        if (node.Element is TextBlock { Text: { Length: > 0 and <= 2000 } text } &&
            node.Declaration is { Bindings.Count: 0, Actions.Count: 0 } declaration &&
            declaration.Properties.Any(key => key.Equals("Text", StringComparison.OrdinalIgnoreCase)))
            rows["text"] = text;
        return rows;
    }

    public static bool IsVisualProperty(string property) => property is
        "Background" or "Foreground" or "BorderBrush" or "BorderColor" or "BorderThickness" or "BorderWidth" or
        "FontSize" or "FontWeight" or "Padding" or "Margin" or "CornerRadius" or "CellGap" or "Spacing";

    private static string? FormatValue(object? value) => value switch
    {
        ISolidColorBrush b => b.Color.A == 255 ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : b.Color.ToString(),
        double n when double.IsFinite(n) => n.ToString("0.###", CultureInfo.InvariantCulture),
        Thickness t => FormattableString.Invariant($"{t.Left} {t.Top} {t.Right} {t.Bottom}"),
        CornerRadius r => FormattableString.Invariant($"{r.TopLeft} {r.TopRight} {r.BottomRight} {r.BottomLeft}"),
        FontWeight weight => weight.ToString(),
        null => "unset",
        _ => null
    };
}
