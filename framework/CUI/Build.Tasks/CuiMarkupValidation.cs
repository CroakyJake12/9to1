using System.Text;
using CakeOS.Cui;
using CakeOS.Cui.Language;

namespace CakeOS.Cui.Build;

/// <summary>One compile-time defect found in an authored CUI document. The owning build task
/// turns each issue into a real MSBuild error at the authored source span, so a bad control ID
/// or icon key fails the build instead of reaching Haven as a runtime load exception.</summary>
public sealed record CuiMarkupValidationIssue(string Code, string Message, CuiSourceSpan Span);

/// <summary>
/// Shared compile-time guard for authored CUI markup. It consumes the canonical parsed document
/// (never a second XML parser) and checks invariants that otherwise surface only when a
/// host loads the document at startup:
/// <list type="bullet">
/// <item>One authored control ID may name only one control in a document. Duplicate IDs make
/// authored-control bindings and stable runtime identities ambiguous.</item>
/// <item>Every literal <c>icon:</c> image source must name a key from the canonical interface
/// icon catalogue (the same embedded TSV read by <c>HavenIconCatalog</c>). A missing key makes
/// the host's image resolver return no image at mount.</item>
/// <item>Only the actual scene root can opt into ownership of its backdrop.</item>
/// </list>
/// </summary>
public static class CuiMarkupValidation
{
    public const string DuplicateIdCode = "CUIB020";
    public const string MissingIconCode = "CUIB021";
    public const string UnreadableIconCatalogueCode = "CUIB022";
    public const string NestedBackdropCode = "CUIB023";

    private const string IconPrefix = "icon:";
    private const int MaxIconKeyLength = 64;

    /// <summary>Reads the canonical interface icon catalogue. The table's second tab field is
    /// the space-separated alias list used by HavenIconCatalog's dictionary.</summary>
    public static IReadOnlySet<string> LoadIconKeys(string path)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('\t');
            if (fields.Length < 4 || fields[1].Length == 0) continue;
            foreach (var key in fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                keys.Add(key);
        }
        if (keys.Count == 0)
            throw new InvalidDataException("The canonical interface icon catalogue contains no icon keys.");
        return keys;
    }

    public static IReadOnlyList<CuiMarkupValidationIssue> Validate(
        CuiDocument document,
        IReadOnlySet<string>? iconKeys)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<CuiMarkupValidationIssue>();
        var firstById = new Dictionary<string, CuiSourceSpan>(StringComparer.Ordinal);

        void CheckComponent(CuiComponent component, bool hasControlParent)
        {
            var id = component.AuthoredId;
            if (!string.IsNullOrWhiteSpace(id) && !id.StartsWith('{'))
            {
                if (firstById.TryGetValue(id, out var first))
                {
                    issues.Add(new CuiMarkupValidationIssue(
                        DuplicateIdCode,
                        $"Duplicate CUI control ID '{id}'. The first control with this ID is at " +
                        $"{first.SourceName}:{first.Start.Line}:{first.Start.Column}. Control IDs must be unique " +
                        "within a document so authored-control bindings and runtime identities stay unambiguous.",
                        component.Span));
                }
                else
                {
                    firstById.Add(id, component.Span);
                }
            }

            foreach (var (name, value) in component.Properties)
            {
                if (value is not CuiLiteralValue literal) continue;
                if (hasControlParent && !component.IsDefinition &&
                    name.Replace("-", "", StringComparison.Ordinal).Equals("OwnsBackdrop", StringComparison.OrdinalIgnoreCase) &&
                    bool.TryParse(literal.Value, out var enabled) && enabled)
                    issues.Add(new CuiMarkupValidationIssue(NestedBackdropCode,
                        "Only the root control can own the scene backdrop. Remove OwnsBackdrop from this child.", literal.Span));
                if (!IsIconBearingProperty(name)) continue;
                if (!literal.Value.StartsWith(IconPrefix, StringComparison.Ordinal)) continue;
                var reference = literal.Value[IconPrefix.Length..].Trim();
                // Boards identity icons may append an authored colour override: icon:key|#RRGGBB.
                var separator = reference.IndexOf('|');
                var key = (separator < 0 ? reference : reference[..separator]).Trim();
                if (key.Length == 0 || key.Length > MaxIconKeyLength ||
                    key.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
                {
                    issues.Add(new CuiMarkupValidationIssue(
                        MissingIconCode,
                        $"Icon source '{literal.Value}' is not a valid canonical icon reference. Icon keys use " +
                        $"{MaxIconKeyLength} or fewer ASCII letters, digits and hyphens.",
                        literal.Span));
                    continue;
                }
                if (iconKeys is not null && !iconKeys.Contains(key))
                {
                    issues.Add(new CuiMarkupValidationIssue(
                        MissingIconCode,
                        $"Icon key '{key}' (from '{literal.Value}') is missing from the canonical interface icon " +
                        "catalogue (9to1 Workspace/shared/src/Haven.UI/Resources/interface-icons.tsv). " +
                        "Add the key/alias to that table (and its geometry) or correct the CUI source.",
                        literal.Span));
                }
            }
        }

        void Visit(IReadOnlyList<CuiComponent> components, bool hasControlParent = false)
        {
            foreach (var component in components)
            {
                CheckComponent(component, hasControlParent);
                // Match CuiControlLoader.LoadComponent. Theme scopes and
                // structural expressions do not consume a control depth.
                // Definitions and templates may themselves mount at the root.
                bool scope = component.IsThemeScope && component.DefaultTheme is not null ||
                    component.Type.Equals("Repeat", StringComparison.OrdinalIgnoreCase) ||
                    component.Type.Equals("If", StringComparison.OrdinalIgnoreCase);
                var nested = !component.IsDefinition && (hasControlParent || !scope);
                Visit(component.Children, nested);
                Visit(component.ElseChildren, nested);
            }
        }

        Visit(document.Components);
        foreach (var template in document.Templates.Values)
            Visit(template.Content);

        return issues;
    }

    private static bool IsIconBearingProperty(string property) =>
        property.Equals("Source", StringComparison.OrdinalIgnoreCase)
        || property.Equals("IconSource", StringComparison.OrdinalIgnoreCase)
        || property.Equals("Icon", StringComparison.OrdinalIgnoreCase);
}
