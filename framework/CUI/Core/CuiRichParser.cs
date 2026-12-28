using System.Xml;
using System.Xml.Linq;
using System.Text;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace CakeOS.Cui.Language;

/// <summary>
/// Parses rich CUI markup into a full CuiDocument with resources, styles, actions,
/// templates, component trees, bindings, conditions, and list definitions.
/// This is the authoritative CUI language parser — not a generic XML reader.
/// </summary>
public sealed class CuiRichParser
{
    private readonly CuiDiagnosticBag _diagnostics = new();
    private IReadOnlyDictionary<int, string> _textReferences = new Dictionary<int, string>();

    public CuiDiagnosticBag Diagnostics => _diagnostics;

    // Optional diagnostic evidence only: do not retain source text or change the document model,
    // equality, transport, or parsing semantics. The diagnostic consumer must match the parsed
    // text hash to an embedded resource before reporting it as authored shipped layout evidence.
    private sealed record ParsedFingerprint(string Sha256);
    private static readonly ConditionalWeakTable<CuiDocument, ParsedFingerprint> Fingerprints = new();
    public static string? TryGetParsedSourceFingerprint(CuiDocument document) =>
        Fingerprints.TryGetValue(document, out var value) ? value.Sha256 : null;


    public CuiDocument Parse(string source, string sourceName = "markup.cui")
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        _diagnostics.Clear();
        if (!CuiProjectItems.IsCuiSourceFamily(sourceName))
        {
            _diagnostics.Error("CUI044", "Production CUI input must be .cui, .cui-theme or .cui-prefab; AXAML/HUI input is not accepted.", CuiSourceSpan.At(sourceName, 1, 1));
            return CreateFailedDocument(sourceName);
        }
        var normalized = new CuiSyntaxNormalizer(_diagnostics).Normalize(source, sourceName);
        _textReferences = normalized.TextReferences;

        try
        {
            var document = XDocument.Parse(normalized.XmlSource, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
            document.AddAnnotation(normalized);
            var root = document.Root;
            if (root is null)
            {
                _diagnostics.Error("CUI001", "CUI document has no root element.",
                    CuiSourceSpan.At(sourceName, 1, 1));
                return CreateFailedDocument(sourceName);
            }

            if (root.Name.Namespace != XNamespace.None)
            {
                _diagnostics.Error("CUI002", "CUI does not accept XML namespaces.",
                    SpanOf(root, sourceName));
                return CreateFailedDocument(sourceName);
            }
            if (root.DescendantsAndSelf().Attributes().Any(attribute => attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None))
            {
                _diagnostics.Error("CUI002", "CUI does not accept donor/XML namespace declarations or namespace-qualified properties.", SpanOf(root, sourceName));
                return CreateFailedDocument(sourceName);
            }

            var hasCuiDocumentRoot = IsKeyword(root, "Cui");

            var resources = hasCuiDocumentRoot
                ? ParseResources(root, sourceName)
                : new Dictionary<string, CuiResourceDefinition>(StringComparer.Ordinal);
            var styles = hasCuiDocumentRoot ? ParseStyles(root, sourceName) : Array.Empty<CuiStyleDefinition>();
            var actions = hasCuiDocumentRoot
                ? ParseActions(root, sourceName)
                : new Dictionary<string, CuiActionDefinition>(StringComparer.Ordinal);
            var variables = hasCuiDocumentRoot
                ? ParseVariables(root, sourceName)
                : new Dictionary<string, CuiVariableDeclaration>(StringComparer.Ordinal);
            var templates = hasCuiDocumentRoot
                ? ParseTemplates(root, sourceName)
                : new Dictionary<string, CuiTemplateDefinition>(StringComparer.Ordinal);
            var imports = hasCuiDocumentRoot
                ? ParseImports(root, sourceName)
                : Array.Empty<CuiImportDefinition>();
            var components = hasCuiDocumentRoot
                ? ParseComponents(root, sourceName, isRoot: true)
                : ParseComponent(root, sourceName) is { } singleRoot ? [singleRoot] : Array.Empty<CuiComponent>();
            var effects = hasCuiDocumentRoot
                ? ParseEffects(root, sourceName)
                : Array.Empty<CuiEffectDefinition>();

            ValidateAddressScopes(components);

            var parsed = new CuiDocument(
                sourceName,
                resources,
                styles,
                actions,
                templates,
                components,
                SpanOf(root, sourceName))
            {
                RootProperties = hasCuiDocumentRoot
                    ? ParseRootProperties(root, sourceName)
                    : new Dictionary<string, CuiValue>(StringComparer.Ordinal),
                Imports = imports,
                Variables = variables,
                Effects = effects,
            };
            if (source.Length <= 2_000_000 &&
                string.Equals(Environment.GetEnvironmentVariable("HAVEN_ROUTE_OWNER_RECEIPT"), "1", StringComparison.Ordinal))
                Fingerprints.Add(parsed, new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))));
            return parsed;
        }
        catch (XmlException ex)
        {
            _diagnostics.Error("CUI010", $"XML parse error: {ex.Message}",
                CuiSourceSpan.At(sourceName, ex.LineNumber, ex.LinePosition));
            return CreateFailedDocument(sourceName);
        }
    }

    public CuiDocument ParseFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        CuiProjectItems.RequireCui(fullPath);
        return Parse(File.ReadAllText(fullPath), fullPath);
    }

    private static CuiSourceSpan SpanOf(XObject element, string sourceName)
    {
        var info = (IXmlLineInfo)element;
        var xml = new CuiSourcePosition(info.LineNumber, info.LinePosition);
        var map = element.Document?.Annotation<CuiSyntaxNormalizationResult>()?.AuthoredPositions;
        var location = map != null && map.TryGetValue(xml, out var original) ? original : xml;
        return CuiSourceSpan.At(sourceName, location.Line, location.Column);
    }

    private CuiDocument CreateFailedDocument(string sourceName) =>
        new(sourceName, new Dictionary<string, CuiResourceDefinition>(),
            [], new Dictionary<string, CuiActionDefinition>(),
            new Dictionary<string, CuiTemplateDefinition>(),
            [], CuiSourceSpan.At(sourceName, 1, 1));

    private IReadOnlyDictionary<string, CuiValue> ParseRootProperties(
        XElement root,
        string sourceName)
    {
        var properties = new Dictionary<string, CuiValue>(StringComparer.Ordinal);
        foreach (var attribute in root.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None)
                continue;

            properties[attribute.Name.LocalName] = ParseMarkupValue(
                attribute.Value,
                SpanOf(attribute, sourceName));
        }

        return properties;
    }

    #region Resources

    private IReadOnlyDictionary<string, CuiResourceDefinition> ParseResources(
        XElement root, string sourceName)
    {
        var result = new Dictionary<string, CuiResourceDefinition>(StringComparer.Ordinal);

        var resourcesElement = root.Elements().FirstOrDefault(e => IsKeyword(e, "Resources"));
        if (resourcesElement is null) return result;

        foreach (var child in resourcesElement.Elements())
        {
            if (child.Name.Namespace != XNamespace.None) continue;
            if (!child.HasAttributes) continue;

            var keyAttr = child.Attribute("key");
            var valueAttr = child.Attribute("value");
            if (keyAttr is null || valueAttr is null) continue;

            var key = keyAttr.Value;
            if (string.IsNullOrWhiteSpace(key)) continue;

            var span = SpanOf(child, sourceName);
            var value = ParseMarkupValue(valueAttr.Value, span);
            result[key] = new CuiResourceDefinition(key, value, span);
        }

        return result;
    }

    #endregion

    #region Styles

    private IReadOnlyList<CuiStyleDefinition> ParseStyles(XElement root, string sourceName)
    {
        var result = new List<CuiStyleDefinition>();

        var stylesElement = root.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Styles", StringComparison.Ordinal));
        if (stylesElement is null) return result;

        foreach (var styleChild in stylesElement.Elements())
        {
            if (!IsKeyword(styleChild, "Style")) continue;
            var selector = styleChild.Attribute("selector")?.Value ?? string.Empty;
            var span = SpanOf(styleChild, sourceName);
            var setters = new List<CuiStyleSetter>();

            foreach (var setter in styleChild.Elements())
            {
                if (!IsKeyword(setter, "Setter")) continue;
                var property = setter.Attribute("property")?.Value;
                var val = setter.Attribute("value")?.Value;
                if (property is null || val is null) continue;

                var setterSpan = SpanOf(setter, sourceName);
                setters.Add(new CuiStyleSetter(property, ParseMarkupValue(val, setterSpan), setterSpan));
            }

            result.Add(new CuiStyleDefinition(selector, setters, span));
        }

        return result;
    }

    #endregion

    #region Actions

    private IReadOnlyDictionary<string, CuiActionDefinition> ParseActions(
        XElement root, string sourceName)
    {
        var result = new Dictionary<string, CuiActionDefinition>(StringComparer.Ordinal);

        var actionsElement = root.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Actions", StringComparison.Ordinal));
        if (actionsElement is null) return result;

        foreach (var child in actionsElement.Elements())
        {
            if (!IsKeyword(child, "Action")) continue;
            var name = ActionAttribute(child, "name", sourceName)?.Value;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var span = SpanOf(child, sourceName);
            var command = ActionAttribute(child, "command", sourceName)?.Value;
            var paramAttr = ActionAttribute(child, "parameter", sourceName);
            var parameter = paramAttr is not null ? ParseMarkupValue(paramAttr.Value, span) : null;
            var resultTarget = ActionAttribute(child, "result", sourceName)?.Value;

            // Pure-local Toggle form: <Action name="..." ><Toggle Target="Var"/></Action>.
            string? localTarget = null;
            var toggle = child.Elements().FirstOrDefault(element => IsKeyword(element, "Toggle"));
            if (toggle is not null)
            {
                var target = toggle.Attribute("Target") ?? toggle.Attribute("target");
                if (target is null || string.IsNullOrWhiteSpace(target.Value))
                {
                    _diagnostics.Error("CUI050", "A <Toggle> action requires a non-empty Target local-variable name.", SpanOf(toggle, sourceName));
                    continue;
                }
                localTarget = target.Value;
                if (command is not null)
                    _diagnostics.Error("CUI051", "A local <Toggle> action cannot also declare a command.", span);
            }

            // Generic declarative local-variable mutation: <Set Target="Var" Value="literal" When="{Binding...}"/>.
            var sets = new List<CuiSetDirective>();
            foreach (var setEl in child.Elements())
            {
                if (!IsKeyword(setEl, "Set")) continue;
                var targetAttr = ActionAttribute(setEl, "Target", sourceName) ?? ActionAttribute(setEl, "target", sourceName);
                if (targetAttr is null || string.IsNullOrWhiteSpace(targetAttr.Value))
                {
                    _diagnostics.Error("CUI057", "A <Set> mutation requires a non-empty Target local-variable name.", SpanOf(setEl, sourceName));
                    continue;
                }
                var valueAttr = ActionAttribute(setEl, "Value", sourceName) ?? ActionAttribute(setEl, "value", sourceName);
                if (valueAttr is null)
                {
                    _diagnostics.Error("CUI058", $"A <Set> mutation on '{targetAttr.Value}' requires a Value literal.", SpanOf(setEl, sourceName));
                    continue;
                }
                var setValue = ParseMarkupValue(valueAttr.Value, SpanOf(valueAttr, sourceName));
                if (setValue is CuiBindingValue)
                {
                    _diagnostics.Error("CUI059", $"A <Set> mutation on '{targetAttr.Value}' requires a literal Value, not a binding.", SpanOf(valueAttr, sourceName));
                    continue;
                }
                CuiCondition? when = null;
                var whenAttr = ActionAttribute(setEl, "When", sourceName) ?? ActionAttribute(setEl, "when", sourceName);
                if (whenAttr is not null)
                    when = ParseCondition(whenAttr.Value, SpanOf(whenAttr, sourceName));
                sets.Add(new CuiSetDirective(targetAttr.Value, setValue, SpanOf(setEl, sourceName), when));
            }

            if (localTarget is null && command is null && sets.Count == 0)
            {
                _diagnostics.Error("CUI052", "An Action requires a command, a local <Toggle> Target or at least one <Set> mutation.", span);
                continue;
            }
            if (localTarget is not null && sets.Count > 0)
            {
                _diagnostics.Error("CUI060", "An Action cannot combine a <Toggle> with <Set> mutations.", span);
                continue;
            }
            if (resultTarget is not null && command is null)
            {
                _diagnostics.Error("CUI061", $"An Action result target '{resultTarget}' requires a command.", span);
                continue;
            }

            result[name] = new CuiActionDefinition(name, command ?? string.Empty, parameter, span, localTarget, sets, resultTarget);
        }

        return result;
    }

    /// <summary>Parses the document-root <c>&lt;Effects&gt;</c> block into declarative
    /// auto-invocation effects. Each <c>&lt;Effect Condition="{Binding ...}" Action="..." /&gt;</c>
    /// fires when its condition transitions to true; the referenced action is validated at load time
    /// against the declared action table.</summary>
    private IReadOnlyList<CuiEffectDefinition> ParseEffects(
        XElement root, string sourceName)
    {
        var result = new List<CuiEffectDefinition>();
        var effectsElement = root.Elements()
            .FirstOrDefault(e => IsKeyword(e, "Effects"));
        if (effectsElement is null) return result;

        foreach (var child in effectsElement.Elements())
        {
            if (!IsKeyword(child, "Effect")) continue;
            var span = SpanOf(child, sourceName);
            var name = ActionAttribute(child, "name", sourceName)?.Value;
            if (string.IsNullOrWhiteSpace(name)) name = "effect";
            var conditionAttr = ActionAttribute(child, "Condition", sourceName) ?? ActionAttribute(child, "condition", sourceName);
            if (conditionAttr is null)
            {
                _diagnostics.Error("CUI062", "An <Effect> requires a Condition binding expression.", span);
                continue;
            }
            var condition = ParseCondition(conditionAttr.Value, SpanOf(conditionAttr, sourceName));
            var actionAttr = ActionAttribute(child, "Action", sourceName) ?? ActionAttribute(child, "action", sourceName);
            if (actionAttr is null || string.IsNullOrWhiteSpace(actionAttr.Value))
            {
                _diagnostics.Error("CUI063", "An <Effect> requires a referenced Action name.", span);
                continue;
            }
            result.Add(new CuiEffectDefinition(name, condition, actionAttr.Value, span));
        }
        return result;
    }

    /// <summary>Parses document-root ordinary <c>&lt;Variable Type="..." ID="..."&gt;value&lt;/Variable&gt;</c>
    /// declarations into the local-state table. Only root-level typed local variables are accepted;
    /// nested/state-bearing declarations are handled (and rejected) by the compiler instead.</summary>
    private IReadOnlyDictionary<string, CuiVariableDeclaration> ParseVariables(
        XElement root, string sourceName)
    {
        var result = new Dictionary<string, CuiVariableDeclaration>(StringComparer.Ordinal);
        foreach (var child in root.Elements())
        {
            if (!IsKeyword(child, "Variable")) continue;

            var span = SpanOf(child, sourceName);
            var idAttr = child.Attribute("ID") ?? child.Attribute("id") ?? child.Attribute("Name") ?? child.Attribute("name");
            if (idAttr is null || string.IsNullOrWhiteSpace(idAttr.Value))
            {
                _diagnostics.Error("CUI053", "A document-root <Variable> requires an ID/Name.", span);
                continue;
            }
            var typeAttr = child.Attribute("Type") ?? child.Attribute("type");
            if (typeAttr is null || string.IsNullOrWhiteSpace(typeAttr.Value))
            {
                _diagnostics.Error("CUI054", $"Variable '{idAttr.Value}' requires a Type.", span);
                continue;
            }

            var value = string.Concat(child.Nodes().OfType<XText>().Select(node => node.Value)).Trim();
            if (value.Length == 0 && child.Attribute("value") is { } valueAttr)
                value = valueAttr.Value;

            // Optional source-driven selection contract: a <Variable> may declare a binding source
            // (candidate pool) and a selection strategy (for example "RandomOnce" for a choose-once
            // string). The source is parsed with the same binding grammar as every other CUI value.
            var sourceAttr = child.Attribute("Source") ?? child.Attribute("source");
            var selectionAttr = child.Attribute("Selection") ?? child.Attribute("selection");
            string? sourcePath = null;
            if (sourceAttr is not null && !string.IsNullOrWhiteSpace(sourceAttr.Value))
            {
                if (ParseValue(sourceAttr.Value, span) is CuiBindingValue binding)
                    sourcePath = binding.Path;
                else
                    _diagnostics.Error("CUI056", $"Variable '{idAttr.Value}' Source must be a {{Binding}} expression.", span);
            }
            var selection = selectionAttr is { } sel && !string.IsNullOrWhiteSpace(sel.Value) ? sel.Value.Trim() : null;

            if (!result.TryAdd(idAttr.Value, new CuiVariableDeclaration(idAttr.Value, typeAttr.Value, value, span, sourcePath, selection)))
                _diagnostics.Error("CUI055", $"Variable ID '{idAttr.Value}' is duplicated at the document root.", span);
        }
        return result;
    }

    // Recognized CUI attributes are case-insensitive. Keep their canonical keys
    // and reject competing aliases rather than selecting a different command.
    private XAttribute? ActionAttribute(XElement element, string key, string sourceName)
    {
        var matches = element.Attributes().Where(attribute => attribute.Name.Namespace == XNamespace.None &&
            string.Equals(attribute.Name.LocalName, key, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length > 1)
        {
            _diagnostics.Error("CUI043", $"Action attribute '{key}' is repeated with different casing.", SpanOf(matches[1], sourceName));
            return null;
        }
        return matches.FirstOrDefault();
    }

    #endregion

    #region Templates

    private IReadOnlyDictionary<string, CuiTemplateDefinition> ParseTemplates(
        XElement root, string sourceName)
    {
        var result = new Dictionary<string, CuiTemplateDefinition>(StringComparer.Ordinal);

        var templatesElement = root.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Templates", StringComparison.Ordinal));
        if (templatesElement is null) return result;

        foreach (var child in templatesElement.Elements())
        {
            if (!IsKeyword(child, "Template")) continue;
            var name = child.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var span = SpanOf(child, sourceName);
            var paramAttr = child.Attribute("parameters")?.Value;
            var parameters = string.IsNullOrWhiteSpace(paramAttr)
                ? Array.Empty<string>()
                : paramAttr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

            var content = ParseChildComponents(child, sourceName);
            result[name!] = new CuiTemplateDefinition(name!, parameters, content, span);
        }

        return result;
    }

    #endregion

    #region Imports

    private IReadOnlyList<CuiImportDefinition> ParseImports(XElement root, string sourceName)
    {
        var result = new List<CuiImportDefinition>();

        foreach (var child in root.Elements())
        {
            if (!IsKeyword(child, "Import")) continue;

            var span = SpanOf(child, sourceName);
            var source = child.Attribute("Source")?.Value?.Trim().Trim('"');
            if (string.IsNullOrEmpty(source))
            {
                _diagnostics.Error("CUI044", "An Import requires a Source.", span);
                continue;
            }

            var alias = child.Attribute("As")?.Value?.Trim().Trim('"');
            result.Add(new CuiImportDefinition(source, string.IsNullOrEmpty(alias) ? null : alias, span));
        }

        return result;
    }

    #endregion

    #region Components

    private IReadOnlyList<CuiComponent> ParseComponents(
        XElement parent, string sourceName, bool isRoot)
    {
        var elements = new List<XElement>();
        foreach (var child in parent.Elements())
        {
            if (child.Name.Namespace != XNamespace.None) continue;
            if (isRoot && !string.Equals(child.Name.LocalName, "Cui", StringComparison.Ordinal))
            {
                // Inside <Cui>, top-level sections are Resources/Styles/Actions/Templates
                var localName = child.Name.LocalName;
                if (IsKeyword(child, "Resources") || IsKeyword(child, "Styles")
                    || IsKeyword(child, "Actions") || IsKeyword(child, "Templates") || IsKeyword(child, "Import")
                    || IsKeyword(child, "Variable") || IsKeyword(child, "Effects"))
                    continue;
            }
            elements.Add(child);
        }
        return ParseComponentSiblings(elements, sourceName);
    }

    private IReadOnlyList<CuiComponent> ParseChildComponents(
        XElement parent, string sourceName)
    {
        return ParseComponentSiblings(
            parent.Elements().Where(child => child.Name.Namespace == XNamespace.None),
            sourceName);
    }

    private IReadOnlyList<CuiComponent> ParseComponentSiblings(
        IEnumerable<XElement> elements,
        string sourceName)
    {
        var siblings = elements.ToArray();
        var result = new List<CuiComponent>(siblings.Length);
        for (var index = 0; index < siblings.Length; index++)
        {
            var element = siblings[index];
            if (IsKeyword(element, "Else"))
            {
                _diagnostics.Error("CUI021", "<Else> must immediately follow an <If> sibling.",
                    SpanOf(element, sourceName));
                continue;
            }

            XElement? elseElement = null;
            if (IsKeyword(element, "If") && index + 1 < siblings.Length
                && IsKeyword(siblings[index + 1], "Else"))
            {
                elseElement = siblings[++index];
            }

            var component = ParseComponent(element, sourceName, elseElement);
            if (component is not null) result.Add(component);
        }

        return result;
    }

    private static bool IsKeyword(XElement element, string keyword) =>
        element.Name.Namespace == XNamespace.None
        && string.Equals(element.Name.LocalName, keyword, StringComparison.OrdinalIgnoreCase);

    private CuiComponent? ParseComponent(
        XElement element,
        string sourceName,
        XElement? elseElement = null)
    {
        if (element.Name.Namespace != XNamespace.None)
        {
            _diagnostics.Error("CUI004", "CUI does not accept XML namespaces.",
                SpanOf(element, sourceName));
            return null;
        }

        var type = CanonicalBuiltInName(element.Name.LocalName);
        var span = SpanOf(element, sourceName);
        if (CuiLanguageVocabulary.IsForbiddenElement(type))
        {
            _diagnostics.Error("CUI045", $"'{type}' is not a public CUI element. {CuiLanguageVocabulary.ElementCorrection(type)}", span);
            return null;
        }

        // === DefaultTheme is a first-class CUI construct, not a visual control ===
        if (string.Equals(type, "DefaultTheme", StringComparison.Ordinal)
            || type == "Theme" && !element.Attributes().Any(attribute => attribute.Name.LocalName.Equals("Definition", StringComparison.OrdinalIgnoreCase) && attribute.Value.Equals("True", StringComparison.OrdinalIgnoreCase)))
        {
            return ParseDefaultTheme(element, sourceName);
        }

        // Parse attributes
        string? name = null;
        var idNameConflict = false;
        var classes = new List<string>();
        var groups = new List<string>();
        var properties = new Dictionary<string, CuiValue>(StringComparer.Ordinal);
        var actions = new Dictionary<string, CuiActionReference>(StringComparer.Ordinal);
        CuiCondition? condition = null;
        CuiListDefinition? list = null;
        string? repeatSource = null;
        CuiSourceSpan? repeatSourceSpan = null;
        string? repeatItemName = null;
        string? repeatKey = null;
        CuiSourceSpan? repeatKeySpan = null;
        string? repeatTemplate = null;
        CuiSourceSpan? repeatTemplateSpan = null;
        var isDefinition = false;
        string? propertyName = null;
        string? propertyValue = null;
        CuiSourceSpan? propertyValueSpan = null;

        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name.Namespace != XNamespace.None)
            {
                _diagnostics.Error("CUI004", "CUI does not accept XML namespaces.",
                    SpanOf(attr, sourceName));
                continue;
            }

            var attrName = attr.Name.LocalName;
            var attrSpan = SpanOf(attr, sourceName);
            var rawValue = attr.Value;
            if (CuiLanguageVocabulary.IsForbiddenProperty(attrName))
            {
                _diagnostics.Error("CUI046", $"'{attrName}' is donor layout syntax. Use canonical RowSizes/ColumnSizes, Row/Column, spans and X/Y placement properties.", attrSpan);
                continue;
            }

            if ((type == "If" && string.Equals(attrName, "Condition", StringComparison.OrdinalIgnoreCase))
                || string.Equals(attrName, "condition", StringComparison.OrdinalIgnoreCase))
            {
                condition = ParseCondition(rawValue, attrSpan);
                continue;
            }

            if (type == "Repeat")
            {
                if (string.Equals(attrName, "Source", StringComparison.OrdinalIgnoreCase))
                {
                    repeatSource = rawValue;
                    repeatSourceSpan = attrSpan;
                    continue;
                }
                if (string.Equals(attrName, "As", StringComparison.OrdinalIgnoreCase))
                {
                    repeatItemName = rawValue;
                    continue;
                }
                if (string.Equals(attrName, "Key", StringComparison.OrdinalIgnoreCase))
                {
                    repeatKey = rawValue;
                    repeatKeySpan = attrSpan;
                    continue;
                }
                if (string.Equals(attrName, "Template", StringComparison.OrdinalIgnoreCase))
                {
                    repeatTemplate = rawValue;
                    repeatTemplateSpan = attrSpan;
                    continue;
                }
            }

            if (type == "Property" && string.Equals(attrName, "Property", StringComparison.OrdinalIgnoreCase))
            {
                propertyName = rawValue;
                continue;
            }

            if (type == "Property" && string.Equals(attrName, "Value", StringComparison.OrdinalIgnoreCase))
            {
                propertyValue = rawValue;
                propertyValueSpan = attrSpan;
                continue;
            }

            switch (attrName.ToLowerInvariant())
            {
                case "id":
                case "name":
                    if (name is not null && !string.Equals(name, rawValue, StringComparison.Ordinal))
                        idNameConflict = true;
                    name = rawValue;
                    break;

                case "class":
                    classes.AddRange(rawValue.Split(' ',
                        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    break;

                case "group":
                    groups.AddRange(rawValue.Split(',',
                        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    break;

                case "definition":
                    isDefinition = bool.TryParse(rawValue, out var definitionValue) && definitionValue;
                    break;

                case "action":
                    if (actions.ContainsKey("action"))
                        _diagnostics.Error("CUI043", "Action attribute 'action' is repeated with different casing.", attrSpan);
                    else actions["action"] = new CuiActionReference(rawValue, attrSpan);
                    break;

                case "condition":
                    condition = ParseCondition(rawValue, attrSpan);
                    break;

                case "items":
                    if (element.Attribute("item-template") is { } itemTemplateAttr)
                    {
                        var emptyTemplate = element.Attribute("empty-template")?.Value;
                        list = new CuiListDefinition(
                            ParseMarkupValue(rawValue, attrSpan),
                            itemTemplateAttr.Value,
                            emptyTemplate,
                            attrSpan);
                    }
                    break;

                default:
                    if (attrName.StartsWith("action-", StringComparison.Ordinal))
                    {
                        // action-argument, action-enabled, etc. are action metadata
                        actions[attrName] = new CuiActionReference(rawValue, attrSpan);
                    }
                    else
                    {
                        properties[attrName] = rawValue.Length == 0 && attrName.ToLowerInvariant() is "text" or "content" or "value" or "placeholdertext" or "watermark"
                            ? new CuiLiteralValue(string.Empty, attrSpan) : ParseMarkupValue(rawValue, attrSpan);
                    }
                    break;
            }
        }

        var children = ParseChildComponents(element, sourceName);
        var elseChildren = elseElement is null
            ? Array.Empty<CuiComponent>()
            : ParseChildComponents(elseElement, sourceName);

        if (type == "If" && condition is null)
        {
            _diagnostics.Error("CUI022", "<If> requires a Condition attribute.", span);
        }
        if (idNameConflict)
        {
            _diagnostics.Error("CUI026", "ID and Name are aliases; an element can declare only one identity value.", span);
        }

        CuiRepeatDefinition? repeat = null;
        if (type == "Repeat")
        {
            if (string.IsNullOrWhiteSpace(repeatSource))
                _diagnostics.Error("CUI023", "<Repeat> requires a Source attribute.", span);
            if (string.IsNullOrWhiteSpace(repeatItemName))
                _diagnostics.Error("CUI024", "<Repeat> requires an As item name.", span);
            if (string.IsNullOrWhiteSpace(repeatKey))
                _diagnostics.Error("CUI025", "<Repeat> requires a stable Key expression.", span);

            if (!string.IsNullOrWhiteSpace(repeatSource)
                && !string.IsNullOrWhiteSpace(repeatItemName)
                && !string.IsNullOrWhiteSpace(repeatKey))
            {
                repeat = new CuiRepeatDefinition(
                    ParseMarkupValue(repeatSource, repeatSourceSpan ?? span),
                    repeatItemName,
                    ParseMarkupValue(repeatKey, repeatKeySpan ?? span),
                    span,
                    string.IsNullOrWhiteSpace(repeatTemplate)
                        ? null
                        : ParseMarkupValue(repeatTemplate, repeatTemplateSpan ?? span));
            }

            // A Template selects one of the Repeat's own Definition children per item, so a
            // single list can mix shapes. Without this the Repeat silently ignores Template
            // and instantiates every child for every row, which is how the mixed-template
            // chat transcript could not be expressed before.
            if (repeatTemplate is not null && !children.Any(child => child.IsDefinition))
            {
                _diagnostics.Error("CUI047",
                    "<Repeat Template=\"...\"> requires at least one child marked Definition=\"true\" to select from.",
                    repeatTemplateSpan ?? span);
            }
        }

        CuiPropertyRegionDefinition? propertyRegion = null;
        if (type == "Property")
        {
            if (string.IsNullOrWhiteSpace(propertyName))
            {
                _diagnostics.Error("CUI038", "A Property region requires a Property name.", span);
            }
            else
            {
                if (propertyValue is null
                    && element.Attribute(propertyName) is { } namedValueAttribute)
                {
                    propertyValue = namedValueAttribute.Value;
                    propertyValueSpan = SpanOf(namedValueAttribute, sourceName);
                }

                if (propertyValue is null)
                {
                    _diagnostics.Error("CUI039", $"Property region '{propertyName}' requires a value.", span);
                }
                else
                {
                    propertyRegion = new CuiPropertyRegionDefinition(
                        propertyName,
                        ParseMarkupValue(propertyValue, propertyValueSpan ?? span),
                        span);
                }
            }
        }

        return new CuiComponent(
            type, name, classes, properties, actions,
            children, condition, list, span,
            repeat: repeat,
            elseChildren: elseChildren,
            groups: groups,
            isDefinition: isDefinition,
            propertyRegion: propertyRegion)
        {
            Text = DecodeTextReferences(string.Concat(element.Nodes().OfType<XText>().Select(node => node.Value)).Trim(), span, out var textParts),
            TextParts = textParts,
        };
    }

    /// <summary>
    /// Parses a DefaultTheme element. Supports:
    ///   <DefaultTheme value="Glow">...</DefaultTheme>
    ///   <DefaultTheme = "Bubble">...</DefaultTheme>
    ///   <DefaultTheme="Retro">...</DefaultTheme>
    /// </summary>
    private CuiComponent? ParseDefaultTheme(XElement element, string sourceName)
    {
        var span = SpanOf(element, sourceName);

        // Resolve theme name from any of the supported attribute forms
        string? themeName = null;
        foreach (var attr in element.Attributes())
        {
            var localName = attr.Name.LocalName;
            if (string.Equals(localName, "value", StringComparison.OrdinalIgnoreCase) || string.Equals(localName, "Name", StringComparison.OrdinalIgnoreCase))
            {
                themeName = attr.Value;
                break;
            }
        }

        // Also check for the "DefaultTheme" attribute (for <DefaultTheme DefaultTheme="X">)
        if (themeName is null)
        {
            themeName = element.Attribute("DefaultTheme")?.Value;
        }

        // Also support attribute-less form where the text content is the theme name
        if (themeName is null)
        {
            themeName = element.Value?.Trim();
        }

        if (string.IsNullOrWhiteSpace(themeName))
        {
            _diagnostics.Error("CUI020", "DefaultTheme element requires a theme name (value, attribute, or content).",
                span);
            themeName = "Default";
        }

        var children = ParseChildComponents(element, sourceName);

        return new CuiComponent(
            "DefaultTheme",
            null,
            [],
            new Dictionary<string, CuiValue>(),
            new Dictionary<string, CuiActionReference>(),
            children,
            null,
            null,
            span,
            defaultTheme: themeName)
        {
            Text = string.Empty,
        };
    }

    #endregion

    private void ValidateAddressScopes(IReadOnlyList<CuiComponent> components)
    {
        var documentScope = new CuiAddressScope();
        foreach (var component in components)
            ValidateAddressComponent(component, documentScope, startsPageScope: false);
    }

    private void ValidateAddressComponent(
        CuiComponent component,
        CuiAddressScope parentScope,
        bool startsPageScope)
    {
        var scope = startsPageScope || component.Type == "Page" || component.Type == "Prefab" || component.IsDefinition
            ? new CuiAddressScope()
            : parentScope;

        if (component.AuthoredId is null)
        {
            if (scope.GeneratedIds.TryGetValue(component.StableId, out var firstSpan))
            {
                _diagnostics.Error("CUI029",
                    "Unnamed components have the same generated stable identity. Add distinct authored IDs to disambiguate them.",
                    component.Span,
                    firstSpan);
            }
            else
            {
                scope.GeneratedIds.Add(component.StableId, component.Span);
            }
        }

        if (component.Name is { Length: > 0 } id)
        {
            if (!scope.Ids.Add(id))
                _diagnostics.Error("CUI027", $"ID '{id}' is duplicated in the same CUI scope.", component.Span);
            if (scope.Groups.Contains(id))
                _diagnostics.Error("CUI028", $"ID '{id}' conflicts with a Group of the same name in the same CUI scope.", component.Span);
        }

        foreach (var group in component.Groups)
        {
            if (scope.Ids.Contains(group))
                _diagnostics.Error("CUI028", $"Group '{group}' conflicts with an ID of the same name in the same CUI scope.", component.Span);
            scope.Groups.Add(group);
        }

        foreach (var child in component.Children)
            ValidateAddressComponent(child, scope, startsPageScope: false);
        foreach (var child in component.ElseChildren)
            ValidateAddressComponent(child, scope, startsPageScope: false);
    }

    private static string CanonicalBuiltInName(string name)
    {
        var builtInNames = new[]
        {
            "Cui", "Page", "Container", "Text", "Image", "Audio", "Video", "Object",
            "Button", "Input", "Layer", "Anchor", "Theme", "Style", "Property", "Variable",
            "Prefab", "If", "Else", "Repeat", "Import", "Keyframe", "ActionEvent",
            "Resources", "Styles", "Actions", "Templates", "DefaultTheme",
        };
        return builtInNames.FirstOrDefault(candidate =>
            string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    private sealed class CuiAddressScope
    {
        public HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Groups { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, CuiSourceSpan> GeneratedIds { get; } = new(StringComparer.Ordinal);
    }

    private CuiCondition ParseCondition(string rawValue, CuiSourceSpan span)
    {
        var negate = rawValue.StartsWith('!');
        var expression = negate ? rawValue[1..] : rawValue;
        var test = ParseMarkupValue(expression, span);
        var isLive = test is not CuiBindingValue { Mode: CuiBindingMode.OneTime };
        return new CuiCondition(test, negate, span, isLive);
    }

    private CuiValue ParseMarkupValue(string raw, CuiSourceSpan span)
    {
        var value = ParseValue(raw, span);
        if (value is CuiInvalidValue invalid)
            _diagnostics.Error(invalid.DiagnosticCode, invalid.Message, invalid.Span);
        return value;
    }

    private string DecodeTextReferences(string rawText, CuiSourceSpan span, out IReadOnlyList<CuiTextPart> textParts)
    {
        var parts = new List<CuiTextPart>();
        var decodedText = new StringBuilder(rawText.Length);
        var literal = new StringBuilder();

        void FlushLiteral()
        {
            if (literal.Length == 0) return;
            var value = literal.ToString();
            parts.Add(new CuiLiteralTextPart(value, span));
            decodedText.Append(value);
            literal.Clear();
        }

        for (var index = 0; index < rawText.Length;)
        {
            if (rawText[index] == '\uE000')
            {
                var markerEnd = rawText.IndexOf('\uE001', index + 1);
                if (markerEnd > index + 1
                    && int.TryParse(rawText[(index + 1)..markerEnd], out var referenceId)
                    && _textReferences.TryGetValue(referenceId, out var referenceText))
                {
                    FlushLiteral();
                    var value = ParseMarkupValue(referenceText, span);
                    parts.Add(new CuiExpressionTextPart(value, span));
                    decodedText.Append(referenceText);
                    index = markerEnd + 1;
                    continue;
                }
            }

            literal.Append(rawText[index++]);
        }

        FlushLiteral();
        textParts = parts;
        return decodedText.ToString();
    }

    #region Value Parsing

    /// <summary>
    /// Parses a CUI attribute value. Detects {Binding ...} and {Resource ...} syntax.
    /// Plain strings become literal values.
    /// </summary>
    public static CuiValue ParseValue(string raw, CuiSourceSpan span)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (string.IsNullOrWhiteSpace(raw))
            return new CuiInvalidValue(raw, "CUI030", "CUI values cannot be empty.", span);

        if (raw[0] == '<' && raw[^1] == '>')
        {
            if (TryParseVariableReference(raw, span, out var reference, out var error))
                return reference;
            if (error is not null)
                return new CuiInvalidValue(raw, "CUI031", error, span);
        }

        // A malformed binding must not silently become visible literal text.
        // Do not interpret ordinary strings which merely contain a binding example.
        var trimmed = raw.AsSpan().Trim();
        if (trimmed[0] == '{')
        {
            var expression = trimmed[1..].TrimStart();
            const string keyword = "Binding";
            if (expression.StartsWith(keyword, StringComparison.OrdinalIgnoreCase) &&
                (expression.Length == keyword.Length || char.IsWhiteSpace(expression[keyword.Length]) ||
                 expression[keyword.Length] is '}' or ','))
            {
                if (expression[^1] != '}')
                    return new CuiInvalidValue(raw, "CUI033", expression.Contains('}')
                        ? "A binding must occupy the entire attribute value. Bind the complete label."
                        : "A Binding expression must end with '}'.", span);
                var body = expression[..^1].TrimEnd();
                if (body.Length <= keyword.Length || body[keyword.Length] == ',')
                    return new CuiInvalidValue(raw, "CUI033", "A Binding value requires a non-empty path.", span);
                return ParseBindingValue(body[keyword.Length..].Trim().ToString(), span);
            }
        }
        if (raw.Length > 2 && raw[0] == '{' && raw[^1] == '}')
        {
            var inner = raw[1..^1].Trim();

            if (inner.StartsWith("Resource ", StringComparison.OrdinalIgnoreCase) ||
                inner.StartsWith("resource ", StringComparison.OrdinalIgnoreCase))
            {
                var key = inner["Resource ".Length..].Trim();
                return string.IsNullOrWhiteSpace(key)
                    ? new CuiInvalidValue(raw, "CUI032", "A Resource value requires a non-empty key.", span)
                    : new CuiResourceValue(key, span);
            }
        }

        return new CuiLiteralValue(raw, span);
    }

    private static CuiValue ParseBindingValue(string inner, CuiSourceSpan span)
    {
        var parts = inner.Split(',', StringSplitOptions.TrimEntries);
        var path = parts[0];
        if (path.Length == 0 || path[0] == '.' || path[^1] == '.' ||
            path.Contains("..", StringComparison.Ordinal) || path.IndexOfAny(['{', '}', '=']) >= 0 ||
            path.Any(char.IsWhiteSpace))
            return new CuiInvalidValue(inner, "CUI033", "A Binding requires a path with no empty segments or whitespace.", span);

        var mode = CuiBindingMode.OneWay;
        string? fallback = null;
        string? targetType = null;
        var seenOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in parts.Skip(1))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0 || separator == part.Length - 1)
                return new CuiInvalidValue(inner, "CUI034", $"Binding option '{part}' must use name=value syntax.", span);
            var optionName = part[..separator].Trim();
            var optionValue = part[(separator + 1)..].Trim();
            if (!seenOptions.Add(optionName))
                return new CuiInvalidValue(inner, "CUI035", $"Binding option '{optionName}' is repeated.", span);

            if (string.Equals(optionName, "mode", StringComparison.OrdinalIgnoreCase))
            {
                mode = optionValue.ToLowerInvariant() switch
                {
                    "oneway" => CuiBindingMode.OneWay,
                    "twoway" => CuiBindingMode.TwoWay,
                    "onetime" or "static" => CuiBindingMode.OneTime,
                    _ => CuiBindingMode.Invalid,
                };
                if (mode == CuiBindingMode.Invalid)
                    return new CuiInvalidValue(inner, "CUI036", $"Unknown Binding mode '{optionValue}'.", span);
            }
            else if (string.Equals(optionName, "fallback", StringComparison.OrdinalIgnoreCase))
            {
                fallback = optionValue;
            }
            else if (string.Equals(optionName, "type", StringComparison.OrdinalIgnoreCase))
                targetType = optionValue;
            else
                return new CuiInvalidValue(inner, "CUI037", $"Unknown Binding option '{optionName}'.", span);
        }

        return new CuiBindingValue(path, mode, fallback, span, targetType);
    }

    private static bool TryParseVariableReference(
        string raw,
        CuiSourceSpan span,
        out CuiBindingValue reference,
        out string? error)
    {
        reference = null!;
        error = null;
        if (!raw.StartsWith('<') || !raw.EndsWith('>')) return false;

        var parts = raw[1..^1].Split(':');
        if (parts.Length != 3) return false;
        var targetType = parts[0].Length == 0 ? null : parts[0];
        var path = parts[1];
        var modeName = parts[2];
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "A variable reference requires a non-empty name or path.";
            return false;
        }

        var mode = modeName.ToLowerInvariant() switch
        {
            "" or "live" => CuiBindingMode.OneWay,
            "static" => CuiBindingMode.OneTime,
            _ => CuiBindingMode.Invalid,
        };
        if (mode == CuiBindingMode.Invalid)
        {
            error = $"Unknown variable-reference mode '{modeName}'. Use live or static.";
            return false;
        }

        reference = new CuiBindingValue(path, mode, null, span, targetType);
        return true;
    }

    #endregion
}
