using System.Text;

namespace NineToOne.V10.Information;

/// <summary>One bounded, already authorised element observation. No native
/// object, document access, binding values or executable input cross this seam.</summary>
public sealed record HavenInspectorElement(string Id, string? Parent, int Depth, string Tag, string Name,
    string Selector, string Location, string Bounds, IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyDictionary<string, string> Styles);

public sealed record HavenInspectorAnswer(string Text, string? First = null);

public sealed partial class HavenInspectorService
{
    public static string QueryHint => string.Join("   ·   ", CanonicalQueries) + "   ·   styles <selector>";

    public static bool Matches(HavenInspectorElement node, string term)
    {
        if (term is "" or "*") return true;
        if (term.StartsWith('#'))
            return string.Equals(node.Attributes.GetValueOrDefault("id"), term[1..], StringComparison.OrdinalIgnoreCase);
        if (term.StartsWith('.'))
            return (node.Attributes.GetValueOrDefault("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(term[1..], StringComparer.OrdinalIgnoreCase);
        return node.Tag.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            node.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            node.Selector.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pure snapshot queries. The owner rechecks the originating tab
    /// and live profile on every call. Query text never reaches a script engine.</summary>
    public static HavenInspectorAnswer Query(IReadOnlyList<HavenInspectorElement> rows, string query, string? selected)
    {
        if (query.Length > 256) return new("Query too long. " + QueryHint);
        var parts = query.Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
        var operation = parts[0].ToLowerInvariant();
        if (operation is "" or "help") return new(QueryHint + "\nUse * for all nodes, #id or .class, or leave the selector blank for the selected item.");
        if (operation is not ("count" or "find" or "attrs" or "bounds" or "styles"))
            return new("Unknown query. " + QueryHint);
        var selector = parts.ElementAtOrDefault(1) ?? "";
        var matches = rows.Where(item => selector.Length == 0 && operation is not ("count" or "find")
            ? item.Id == selected : Matches(item, selector)).ToArray();
        var result = new StringBuilder($"{matches.Length} match{(matches.Length == 1 ? "" : "es")} in this snapshot");
        if (operation == "count") return new(result.ToString());
        foreach (var match in matches.Take(operation == "find" ? 24 : 8))
        {
            if (result.Length > 6000) break;
            result.AppendLine().Append(match.Selector);
            if (operation == "bounds") result.Append("  ").Append(match.Bounds);
            if (operation is "attrs" or "styles")
            {
                var values = operation == "styles" ? match.Styles : match.Attributes;
                foreach (var pair in values.Take(48))
                {
                    if (result.Length > 6000) break;
                    result.AppendLine().Append("  ").Append(pair.Key).Append(" = ").Append(pair.Value);
                }
            }
        }
        return new(result.ToString(), operation == "find" ? matches.FirstOrDefault()?.Id : null);
    }
}
