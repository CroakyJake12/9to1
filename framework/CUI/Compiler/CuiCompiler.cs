using System.Collections.ObjectModel;
using System.Globalization;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace CakeOS.Cui.Compiler;

public sealed record CuiCompilerOptions(
    CuiCompilationMetadata Metadata,
    IReadOnlyList<CuiImportedSymbols>? Imports = null);

/// <summary>Symbols contributed by one indexed CUI package source.</summary>
public sealed record CuiImportedSymbols(
    string Source,
    IReadOnlyList<string> Symbols,
    IReadOnlyList<string> ImportedSources);

public enum CuiDependencyKind
{
    Definition,
    Template,
    Resource,
    Variable,
    Action,
    Import
}

public sealed record CuiCompilationDependency(CuiDependencyKind Kind, string Name);

public sealed class CuiDependencyGraph
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<CuiCompilationDependency>> _dependencies;

    internal CuiDependencyGraph(IEnumerable<KeyValuePair<string, IEnumerable<CuiCompilationDependency>>> dependencies)
    {
        _dependencies = new ReadOnlyDictionary<string, IReadOnlyList<CuiCompilationDependency>>(
            dependencies.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<CuiCompilationDependency>)Array.AsReadOnly(pair.Value
                    .Distinct()
                    .OrderBy(item => item.Kind)
                    .ThenBy(item => item.Name, StringComparer.Ordinal)
                    .ToArray()),
                StringComparer.Ordinal));
    }

    public IReadOnlyDictionary<string, IReadOnlyList<CuiCompilationDependency>> Entries => _dependencies;

    public IReadOnlyList<CuiCompilationDependency> GetDependencies(string stableId) =>
        _dependencies.GetValueOrDefault(stableId) ?? Array.Empty<CuiCompilationDependency>();
}

public sealed record CuiCompiledProperty(string Name, string LanguageType, CuiValue Value);

public sealed record CuiCompiledNode(
    string StableId,
    string Type,
    IReadOnlyDictionary<string, CuiCompiledProperty> Properties,
    IReadOnlyList<CuiCompiledNode> Children,
    IReadOnlyList<CuiCompiledNode> ElseChildren,
    CuiSourceSpan Source,
    bool IsDefinition);

public sealed record CuiCompiledTemplate(
    string Name,
    IReadOnlyList<string> Parameters,
    IReadOnlyList<CuiCompiledNode> Content,
    CuiSourceSpan Source);

public sealed record CuiCompilerSourceMapEntry(string StableId, CuiSourceSpan Source, string? AuthoredId, bool IsUnambiguous);

/// <summary>
/// Direct CUI runtime representation. It retains typed CUI values and never translates markup to AXAML.
/// </summary>
public sealed record CuiCompiledDocument(
    CuiCompilationMetadata Metadata,
    IReadOnlyList<CuiCompiledNode> Components,
    IReadOnlyDictionary<string, CuiCompiledTemplate> Templates,
    IReadOnlyList<CuiCompilerSourceMapEntry> SourceMap,
    CuiDependencyGraph Dependencies,
    CuiDocument Semantics);

/// <summary>Compiles the canonical language model against the runtime-owned element/property registry.</summary>
public sealed class CuiCompiler
{
    private static readonly HashSet<string> LanguageConstructs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Theme", "Style", "Property", "Variable", "Prefab", "ActionEvent", "Import", "Keyframe",
        "If", "Else", "Repeat"
    };

    private static readonly HashSet<string> InteractiveElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "Input"
    };

    private readonly CuiControlRegistry _registry;
    private readonly HashSet<string> _declaredTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declaredThemes = new(StringComparer.Ordinal);

    public CuiCompiler(CuiControlRegistry? registry = null) => _registry = registry ?? CuiControlRegistry.Default;

    public CuiCompilation Compile(string source, string sourceName, CuiCompilerOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Metadata);

        var diagnostics = new CuiDiagnosticBag();
        if (!string.Equals(options.Metadata.ComponentRegistryVersion, CuiControlRegistry.ComponentRegistryVersion, StringComparison.Ordinal))
            diagnostics.Error("CUIC024", $"Requested component registry '{options.Metadata.ComponentRegistryVersion}' does not match the actual canonical CUI registry '{CuiControlRegistry.ComponentRegistryVersion}'.", CuiSourceSpan.At(sourceName, 1, 1));
        var parser = new CuiRichParser();
        var document = parser.Parse(source, sourceName);
        foreach (var diagnostic in parser.Diagnostics.Diagnostics)
        {
            if (diagnostic.Severity == CuiDiagnosticSeverity.Error)
                diagnostics.Error(diagnostic.Code, diagnostic.Message, diagnostic.Span);
            else if (diagnostic.Severity == CuiDiagnosticSeverity.Warning)
                diagnostics.Warning(diagnostic.Code, diagnostic.Message, diagnostic.Span);
        }

        if (!IsCuiSource(sourceName))
        {
            diagnostics.Error("CUIC001", "CUI compilation accepts only .cui application markup.",
                CuiSourceSpan.At(sourceName, 1, 1));
        }

        if (document.Components.Count == 0)
        {
            diagnostics.Error("CUIC002", "A compiled CUI document must contain a root Page or component.", document.Span);
        }

        var definitions = CollectDefinitions(document);
        _declaredTypes.Clear();
        _declaredThemes.Clear();
        CollectDeclarationMetadata(document.Components);
        var importedSymbols = ApplyImports(document, options, definitions, diagnostics);
        ValidateDefinitions(document, definitions, diagnostics);
        ValidateComponents(document.Components, definitions, diagnostics);
        var outerTypes = _declaredTypes.ToArray();
        var outerThemes = _declaredThemes.ToArray();
        foreach (var template in document.Templates.Values)
        {
            var templateDefinitions = CollectDefinitions(template.Content, definitions);
            CollectDeclarationMetadata(template.Content);
            ValidateDefinitions(document, templateDefinitions, diagnostics);
            ValidateComponents(template.Content, templateDefinitions, diagnostics);
            // Template-local symbols do not become declarations in the next template
            // or in the consuming document merely because this body was checked first.
            _declaredTypes.Clear();
            _declaredTypes.UnionWith(outerTypes);
            _declaredThemes.Clear();
            _declaredThemes.UnionWith(outerThemes);
        }
        CuiDefinitionDependencies.Validate(document, diagnostics);
        foreach (var diagnostic in CuiActionEventContract.Validate(document))
            diagnostics.Error(diagnostic.Code, diagnostic.Message, diagnostic.Span);
        ValidateInputSubmitActions(document, diagnostics);
        ValidateLocalState(document, diagnostics);
        ValidateOrchestration(document, diagnostics);

        if (diagnostics.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
            return new CuiCompilation(null, Array.AsReadOnly(diagnostics.Diagnostics.ToArray()));

        var sourceMap = BuildSourceMap(document);
        var dependencies = BuildDependencies(document, definitions, importedSymbols);
        var compiledComponents = CompileNodes(document.Components, "document");
        var compiledTemplates = new ReadOnlyDictionary<string, CuiCompiledTemplate>(document.Templates.ToDictionary(
            pair => pair.Key,
            pair => new CuiCompiledTemplate(pair.Value.Name, Array.AsReadOnly(pair.Value.Parameters.ToArray()),
                CompileNodes(pair.Value.Content, $"template:{pair.Key}"), pair.Value.Span),
            StringComparer.Ordinal));
        if (diagnostics.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
            return new CuiCompilation(null, Array.AsReadOnly(diagnostics.Diagnostics.ToArray()));

        var stateful = document.Variables.Count > 0
            || document.Actions.Values.Any(action => action.LocalTarget is not null)
            || document.Effects.Count > 0;
        var requiresQueryViewport = DocumentUsesRuntimeScope(document, "QueryViewport");
        var requiresActionShelf = DocumentUsesRuntimeScope(document, "ActionShelf");
        var effectiveMetadata = options.Metadata;
        if (stateful || requiresQueryViewport || requiresActionShelf)
        {
            // Stateful documents (document-root local variables or pure-local actions) require the
            // distinct stateful ABI and V2 compiled transport. The ABI is derived from typed
            // semantics, so stripping/relabelling capability text cannot downgrade a stateful doc.
            // A query-only document (QueryViewport scope, no local-state Variables/Toggle) keeps its
            // stateless ABI but must still declare the derived query capability so a host that does
            // not support bounded paged query scopes fails at admission rather than at control
            // creation.
            var capabilities = new List<string>(options.Metadata.RequiredCapabilities);
            if (stateful)
            {
                capabilities.Add(CuiRuntimeCompatibility.LocalStateToggleCapability);
                if (document.Variables.Values.Any(declaration => !string.IsNullOrEmpty(declaration.Selection)))
                    capabilities.Add(CuiRuntimeCompatibility.LocalStateRandomSelectCapability);
            }
            if (document.Effects.Count > 0)
                capabilities.Add(CuiRuntimeCompatibility.DeclarativeEffectsCapability);
            if (requiresQueryViewport)
                capabilities.Add(CuiRuntimeCompatibility.QueryViewportCapability);
            if (requiresActionShelf)
                capabilities.Add(CuiRuntimeCompatibility.ActionShelfCapability);
            effectiveMetadata = new CuiCompilationMetadata(
                options.Metadata.LanguageVersion,
                stateful ? CuiCompiledArtifactCodec.V2RuntimeAbiVersion : options.Metadata.RuntimeAbiVersion,
                options.Metadata.ComponentRegistryVersion,
                capabilities.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        }

        var output = new CuiCompiledDocument(effectiveMetadata, compiledComponents, compiledTemplates, sourceMap, dependencies, document);
        return new CuiCompilation(document, Array.AsReadOnly(diagnostics.Diagnostics.ToArray()))
        {
            Output = output
        };
    }

    /// <summary>True if any component/template route in the document (component tree, definition
    /// bodies, template content, else-children/closure) contains the requested registered runtime scope. This
    /// drives declaration of the <c>query-viewport</c> capability for both stateful and stateless
    /// query documents.</summary>
    private static bool DocumentUsesRuntimeScope(CuiDocument document, string scopeType)
    {
        foreach (var component in document.Components)
            if (ComponentUsesRuntimeScope(component, scopeType))
                return true;
        foreach (var template in document.Templates.Values)
            if (template?.Content is not null)
                foreach (var component in template.Content)
                    if (ComponentUsesRuntimeScope(component, scopeType))
                        return true;
        return false;
    }

    /// <summary>Recursively tests a component (and its children/else-children closure) for a
    /// QueryViewport container: either a component whose native type is QueryViewport, or a
    /// Container whose authored Type literal names that scope. List/Repeat template bodies live in
    /// the document template table and are covered separately.</summary>
    private static bool ComponentUsesRuntimeScope(CuiComponent component, string scopeType)
    {
        foreach (var node in component.DescendantsAndSelf())
        {
            if (string.Equals(node.Type, scopeType, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(node.Type, "Container", StringComparison.OrdinalIgnoreCase))
            {
                var typeValue = node.Properties
                    .FirstOrDefault(pair => pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase)).Value;
                if (typeValue is CuiLiteralValue literal
                    && string.Equals(literal.Value, scopeType, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Validates the bounded local-state slice: document-root typed variables and pure-local Toggle
    /// actions. Nested state-bearing Variable/Page/Definition/Prefab/static combinations are rejected
    /// before any prior tree is retired, and a Toggle must target an unambiguous declared bool local
    /// variable (never a host/undeclared target). Source-driven choose-once variables follow a
    /// distinct strict contract: string type, a binding candidate-pool Source, no literal
    /// initializer, and exactly one supported Selection strategy.
    /// </summary>
    private static void ValidateLocalState(CuiDocument document, CuiDiagnosticBag diagnostics)
    {
        foreach (var declaration in document.Variables.Values)
        {
            var selection = string.IsNullOrEmpty(declaration.Selection) ? null : declaration.Selection;
            if (selection is not null)
            {
                if (!string.Equals(selection, "RandomOnce", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Error("CUIC035",
                        $"Local variable '{declaration.Name}' declares unsupported Selection '{declaration.Selection}'; only 'RandomOnce' is supported.",
                        declaration.Span);
                    continue;
                }
                if (!string.Equals(declaration.Type, "string", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Error("CUIC036",
                        $"RandomOnce local variable '{declaration.Name}' requires Type 'string'; got '{declaration.Type}'.",
                        declaration.Span);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(declaration.Source))
                {
                    diagnostics.Error("CUIC037",
                        $"RandomOnce local variable '{declaration.Name}' requires a Source binding candidate pool.",
                        declaration.Span);
                    continue;
                }
                if (declaration.Value.Length > 0)
                {
                    diagnostics.Error("CUIC038",
                        $"RandomOnce local variable '{declaration.Name}' cannot also carry a literal initializer '{declaration.Value}'.",
                        declaration.Span);
                }
                continue;
            }
            var isBool = string.Equals(declaration.Type, "bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(declaration.Type, "boolean", StringComparison.OrdinalIgnoreCase);
            var isCommandState = string.Equals(declaration.Type, "commandstate", StringComparison.OrdinalIgnoreCase);
            var isString = string.Equals(declaration.Type, "string", StringComparison.OrdinalIgnoreCase);
            if (!isBool && !isCommandState && !isString && !CuiLocalStateRules.IsInteger(declaration.Type))
            {
                diagnostics.Error("CUIC030",
                    $"Local variable '{declaration.Name}' has unsupported Type '{declaration.Type}'; supported types are bool, integer, string and commandstate in this bounded slice.",
                    declaration.Span);
                continue;
            }
            if (!string.IsNullOrEmpty(declaration.Source))
            {
                diagnostics.Error("CUIC039",
                    $"Local variable '{declaration.Name}' declares a Source without Selection; only a string RandomOnce variable can carry a candidate pool.",
                    declaration.Span);
            }
            if (isCommandState && declaration.Value.Length > 0)
            {
                diagnostics.Error("CUIC040",
                    $"Command-state local variable '{declaration.Name}' cannot carry a literal initializer.",
                    declaration.Span);
            }
            if (CuiLocalStateRules.IsInteger(declaration.Type) && !CuiLocalStateRules.AcceptsLiteral(declaration.Type, declaration.Value))
                diagnostics.Error("CUIC031", $"Local integer variable '{declaration.Name}' requires an Int32 literal.", declaration.Span);
            if (isBool && !bool.TryParse(declaration.Value, out _))
            {
                diagnostics.Error("CUIC031",
                    $"Local bool variable '{declaration.Name}' requires a literal true/false value.",
                    declaration.Span);
            }
        }

        // Reject state-bearing nested declarations anywhere in the visual tree (not the document root).
        foreach (var component in AllComponents(document.Components))
        {
            if (component.Type.Equals("Variable", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Error("CUIC032",
                    "A Variable declaration is supported only at the document root in this bounded slice; nested Page/Definition/Prefab/static state is not supported.",
                    component.Span);
            }
        }

        foreach (var action in document.Actions.Values.Where(action => action.LocalTarget is not null))
        {
            var target = action.LocalTarget!;
            if (!document.Variables.TryGetValue(target, out var declaration))
            {
                diagnostics.Error("CUIC033",
                    $"Local Toggle action '{action.Name}' targets '{target}', which is not a declared document-root local variable.",
                    action.Span);
                continue;
            }
            if (!string.Equals(declaration.Type, "bool", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Error("CUIC034",
                    $"Local Toggle action '{action.Name}' targets non-bool variable '{target}'.",
                    action.Span);
            }
        }
    }

    /// <summary>
    /// Validates declarative orchestration wiring in the bounded slice: action result targets must
    /// reference a declared commandstate variable, Set targets must reference declared settable
    /// bool/integer/string variables, and each effect must reference a declared action whose condition
    /// reads a boolean local, a commandstate member or an external boolean binding. These are the same invariants enforced
    /// by V2 compiled-artifact admission, so authored documents fail early at compile time.
    /// </summary>
    private static void ValidateOrchestration(CuiDocument document, CuiDiagnosticBag diagnostics)
    {
        var variableTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in document.Variables.Values)
            if (declaration is not null && !string.IsNullOrWhiteSpace(declaration.Name))
                variableTypes[declaration.Name] = declaration.Type ?? string.Empty;

        foreach (var action in document.Actions.Values)
        {
            if (action is null) continue;
            if (action.ResultTarget is { } resultTarget)
            {
                if (!variableTypes.TryGetValue(resultTarget, out var resultType)
                    || !string.Equals(resultType, "commandstate", StringComparison.OrdinalIgnoreCase))
                    diagnostics.Error("CUIC042",
                        $"Action '{action.Name}' references result target '{resultTarget}', which is not a declared commandstate variable.",
                        action.Span);
            }
            if (action.Sets is not null)
            {
                foreach (var set in action.Sets)
                {
                    if (set is null || string.IsNullOrWhiteSpace(set.Target)) continue;
                    if (!variableTypes.TryGetValue(set.Target, out var setType)
                        || !CuiLocalStateRules.IsSettable(setType))
                        diagnostics.Error("CUIC043",
                            $"Action '{action.Name}' Set target '{set.Target}' is not a declared settable bool/integer/string variable.",
                            set.Span);
                    else if (set.Value is not CuiLiteralValue literal || !CuiLocalStateRules.AcceptsLiteral(setType, literal.Value))
                        diagnostics.Error("CUIC043", $"Action '{action.Name}' Set value does not match '{setType}'.", set.Span);
                }
            }
        }

        foreach (var effect in document.Effects)
        {
            if (effect is null) continue;
            if (string.IsNullOrWhiteSpace(effect.ActionName))
            {
                diagnostics.Error("CUIC044", $"Effect '{effect.Name}' references no action.", effect.Span);
                continue;
            }
            if (!document.Actions.ContainsKey(effect.ActionName))
            {
                diagnostics.Error("CUIC045",
                    $"Effect '{effect.Name}' references undeclared action '{effect.ActionName}'.",
                    effect.Span);
            }
            if (effect.Condition?.Test is CuiBindingValue binding && binding.Path is { Length: > 0 } path)
            {
                if (!CuiLocalStateRules.AcceptsConditionPath(variableTypes, path))
                    diagnostics.Error("CUIC046",
                        $"Effect '{effect.Name}' condition path '{path}' does not reference a boolean local, commandstate member, or external boolean binding.",
                        binding.Span);
            }
        }
    }

    private static void ValidateInputSubmitActions(CuiDocument document, CuiDiagnosticBag diagnostics)
    {
        IEnumerable<CuiComponent> Components() => AllComponents(document.Components)
            .Concat(document.Templates.Values.SelectMany(template => AllComponents(template.Content)));

        foreach (var component in Components())
        {
            var route = component.Properties.FirstOrDefault(pair => pair.Key.Equals("SubmitAction", StringComparison.OrdinalIgnoreCase));
            if (route.Value is null) continue;
            if (!component.Type.Equals("Input", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Error("CUIC047", "SubmitAction is supported only on a text Input.", route.Value.Span);
                continue;
            }

            if (component.Actions.Count > 0 || component.Children.Any(CuiActionEventContract.IsActionEvent))
            {
                diagnostics.Error("CUIC051", "SubmitAction is the only action route supported by a text Input.", route.Value.Span);
                continue;
            }

            var inputType = component.Properties.FirstOrDefault(pair => pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase)).Value;
            if (inputType is not null &&
                (inputType is not CuiLiteralValue namedType || !namedType.Value.Equals("Text", StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Error("CUIC047", "SubmitAction requires Input Type=\"Text\".", route.Value.Span);
                continue;
            }

            if (route.Value is not CuiLiteralValue { Value.Length: > 0 } reference)
            {
                diagnostics.Error("CUIC048", "SubmitAction must name a declared CUI Action.", route.Value.Span);
                continue;
            }
            if (!document.Actions.TryGetValue(reference.Value, out var action))
            {
                diagnostics.Error("CUIC049", $"SubmitAction references undeclared Action '{reference.Value}'.", route.Value.Span);
                continue;
            }
            if (action.Parameter is not CuiBindingValue binding || !binding.Path.Equals("Event", StringComparison.OrdinalIgnoreCase) ||
                binding.Mode != CuiBindingMode.OneWay ||
                string.IsNullOrWhiteSpace(action.Command) || action.LocalTarget is not null || (action.Sets?.Count ?? 0) > 0)
                diagnostics.Error("CUIC050", "A SubmitAction must reference a command Action whose parameter is {Binding Event}.", route.Value.Span);
        }
    }

    private static bool IsCuiSource(string sourceName) =>
        CuiProjectItems.IsCuiSourceFamily(sourceName);

    private void CollectDeclarationMetadata(IEnumerable<CuiComponent> components)
    {
        foreach (var component in AllComponents(components).Where(component => component.IsDefinition))
        {
            if (component.Type == "Theme" && component.Name is not null)
                _declaredThemes.Add(component.Name);
            if (CuiLanguageVocabulary.VisualElements.Contains(component.Type)
                && component.TryGetLiteralAttribute("Type", out var typeName) && !string.IsNullOrWhiteSpace(typeName))
                _declaredTypes.Add(component.Type + "\0" + typeName);
        }
    }

    private static HashSet<string> CollectDefinitions(CuiDocument document) =>
        CollectDefinitions(document.Components, document.Templates.Keys);

    private static HashSet<string> CollectDefinitions(IEnumerable<CuiComponent> components, IEnumerable<string> outerDefinitions)
    {
        var definitions = new HashSet<string>(outerDefinitions, StringComparer.Ordinal);
        foreach (var component in AllComponents(components))
        {
            if (!component.IsDefinition) continue;
            // A named definition is reusable by its authored identity, whether it wraps a
            // built-in visual element (e.g. <Button (Definition) ID="Foo"/>) or a custom
            // element. This matches the runtime loader, which registers visual-element
            // definitions by name in the same dictionary.
            if (component.Name is not null)
            {
                definitions.Add(component.Name);
            }
            else if (!CuiLanguageVocabulary.VisualElements.Contains(component.Type))
            {
                definitions.Add(component.Type);
            }
            // A visual-element definition without a name is a Type="..." definition,
            // already tracked via _declaredTypes; it contributes no reusable element name.
        }
        return definitions;
    }

    private void ValidateDefinitions(CuiDocument document, HashSet<string> definitions, CuiDiagnosticBag diagnostics)
    {
        foreach (var definition in definitions)
        {
            if (_registry.TryResolveElement(definition, out _) || CuiLanguageVocabulary.IsForbiddenElement(definition))
            {
                var span = AllComponents(document.Components)
                    .FirstOrDefault(component => component.IsDefinition && component.Type == definition)?.Span
                    ?? document.Span;
                diagnostics.Error("CUIC010", $"Definition '{definition}' conflicts with a built-in CUI element name.", span);
            }
        }
    }

    private static Dictionary<string, string> ApplyImports(
        CuiDocument document,
        CuiCompilerOptions options,
        HashSet<string> definitions,
        CuiDiagnosticBag diagnostics)
    {
        var symbolSource = new Dictionary<string, string>(StringComparer.Ordinal);
        if (document.Imports.Count == 0) return symbolSource;

        var supplied = new Dictionary<string, CuiImportedSymbols>(StringComparer.Ordinal);
        foreach (var import in options.Imports ?? Array.Empty<CuiImportedSymbols>())
            supplied[import.Source] = import;

        var resolved = new List<(CuiImportDefinition Declaration, CuiImportedSymbols Symbols)>();
        foreach (var import in document.Imports)
        {
            if (!supplied.TryGetValue(import.Source, out var symbols))
            {
                diagnostics.Error("CUIC018",
                    $"Import '{import.Source}' is not present in the indexed CUI source roots.", import.Span);
                continue;
            }

            resolved.Add((import, symbols));
        }

        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Walk(string source, List<string> path, CuiSourceSpan owningImportSpan)
        {
            if (!visited.Add(source)) return;
            onStack.Add(source);
            path.Add(source);
            if (supplied.TryGetValue(source, out var symbols))
            {
                foreach (var dependency in symbols.ImportedSources)
                {
                    if (!supplied.ContainsKey(dependency))
                    {
                        diagnostics.Error("CUIC018",
                            $"Import '{dependency}' is not present in the indexed CUI source roots. "
                            + $"Dependency path: {string.Join(" -> ", path.Concat(new[] { dependency }))}.",
                            owningImportSpan);
                        continue;
                    }
                    if (onStack.Contains(dependency))
                    {
                        diagnostics.Error("CUIC020",
                            $"Circular CUI import dependency: {string.Join(" -> ", path.Concat(new[] { dependency }))}.",
                            owningImportSpan);
                        continue;
                    }

                    Walk(dependency, path, owningImportSpan);
                }
            }

            path.RemoveAt(path.Count - 1);
            onStack.Remove(source);
        }

        foreach (var (declaration, symbols) in resolved)
        {
            // The index carries dependency identities, not their authored spans. Attribute
            // a transitive failure to this actual consumer import and retain the full path.
            visited.Clear();
            Walk(symbols.Source, new List<string>(), declaration.Span);
        }

        var exporters = new Dictionary<string, List<CuiImportDefinition>>(StringComparer.Ordinal);
        foreach (var (declaration, symbols) in resolved)
        {
            foreach (var symbol in symbols.Symbols)
            {
                var name = declaration.Alias is null ? symbol : $"{declaration.Alias}.{symbol}";
                if (!exporters.TryGetValue(name, out var list)) exporters[name] = list = new List<CuiImportDefinition>();
                list.Add(declaration);
            }
        }

        foreach (var (symbol, sources) in exporters)
        {
            if (sources.Count > 1)
            {
                diagnostics.Error("CUIC019",
                    $"Ambiguous imported symbol '{symbol}' from imports "
                    + string.Join(", ", sources.Select(source => $"'{source.Source}'"))
                    + ". Disambiguate with an explicit alias such as As:SharedUI.",
                    sources[0].Span);
                continue;
            }

            definitions.Add(symbol);
            symbolSource[symbol] = sources[0].Source;
        }

        return symbolSource;
    }

    private static void ValidatePrefab(CuiComponent component, CuiDiagnosticBag diagnostics)
    {
        if (!string.Equals(component.Type, "Prefab", StringComparison.OrdinalIgnoreCase)) return;

        if (!component.TryGetLiteralAttribute("Type", out var prefabType)
            || string.IsNullOrWhiteSpace(prefabType))
        {
            diagnostics.Error("CUIC021", "A Prefab definition requires Type to be static or dynamic.", component.Span);
            return;
        }

        if (!string.Equals(prefabType, "static", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(prefabType, "dynamic", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Error("CUIC021",
                $"Prefab Type '{prefabType}' must be static or dynamic.", component.Span);
        }
    }

    private void ValidateComponents(
        IReadOnlyList<CuiComponent> components,
        HashSet<string> definitions,
        CuiDiagnosticBag diagnostics)
    {
        foreach (var component in components)
        {
            var isLanguageConstruct = component.IsThemeScope || LanguageConstructs.Contains(component.Type);
            var isDefinition = component.IsDefinition;
            var isKnownElement = _registry.TryResolveElement(component.Type, out var element);

            if (!isLanguageConstruct && !isDefinition && !isKnownElement && !definitions.Contains(component.Type))
            {
                var suggestion = Suggest(component.Type, _registryElementNames());
                diagnostics.Error("CUIC011", suggestion is null
                    ? $"Unknown CUI element '{component.Type}'."
                    : $"Unknown CUI element '{component.Type}'. Did you mean '{suggestion}'?", component.Span);
            }

            // Declarations supply the defaults that instances execute. They must receive
            // the same property validation as instances, including unused declarations.
            if (!isLanguageConstruct && (isDefinition || isKnownElement || definitions.Contains(component.Type)))
                ValidateProperties(component, element, diagnostics);

            if (component.IsThemeScope && component.DefaultTheme is { } theme)
                ValidateTheme(theme, component.Span, diagnostics);

            ValidatePrefab(component, diagnostics);
            ValidateAccessibility(component, diagnostics);
            ValidateComponents(component.Children, definitions, diagnostics);
            ValidateComponents(component.ElseChildren, definitions, diagnostics);
        }
    }

    private void ValidateProperties(
        CuiComponent component,
        CuiRuntimeElementDescriptor? element,
        CuiDiagnosticBag diagnostics)
    {
        var declaredType = component.Properties.FirstOrDefault(pair => pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase)).Value as CuiLiteralValue;
        var typeValues = CuiControlRegistry.TypesFor(component.Type);
        if (!component.IsDefinition && component.Type.Equals("Container", StringComparison.OrdinalIgnoreCase) && declaredType is null && !component.Properties.Keys.Any(key => key.Equals("Type", StringComparison.OrdinalIgnoreCase)))
            diagnostics.Error("CUIC022", "Container requires a registered Type.", component.Span);
        if (element is not null && declaredType is not null && component.Type is not ("Object" or "Audio" or "Video") && !typeValues.Contains(declaredType.Value)
            && !_declaredTypes.Contains(component.Type + "\0" + declaredType.Value) && !_registry.IsRegisteredControlType(declaredType.Value))
            diagnostics.Error("CUIC017", $"Unknown {component.Type} Type '{declaredType.Value}'. Supported Types: {string.Join(", ", typeValues)}.", declaredType.Span);
        foreach (var (name, value) in component.Properties)
        {
            if (!_registry.TryGetProperty(name, out var property))
            {
                var suggestion = Suggest(name, _registryPropertyNames());
                diagnostics.Error("CUIC012", suggestion is null
                    ? $"Unknown CUI property '{name}' on '{component.Type}'."
                    : $"Unknown CUI property '{name}' on '{component.Type}'. Did you mean '{suggestion}'?", value.Span);
                continue;
            }

            // A custom Definition has no built-in descriptor, but registered literal
            // types still apply. Do not let reuse turn an invalid number/bool into output.
            // The authored QueryViewport typed source is a scoped runtime port, not a native element
            // property, so it is allowed only on these registered scope containers.
            var isRuntimeScopeSource = declaredType is not null
                && (declaredType.Value.Equals("QueryViewport", StringComparison.OrdinalIgnoreCase) ||
                    declaredType.Value.Equals("ActionShelf", StringComparison.OrdinalIgnoreCase))
                && property.Name.Equals("Source", StringComparison.OrdinalIgnoreCase);
            if (!isRuntimeScopeSource && element is not null && !_registry.SupportsProperty(element, declaredType?.Value, property))
            {
                diagnostics.Error("CUIC013", $"Property '{property.Name}' is not allowed on '{component.Type}'.", value.Span);
                continue;
            }

            if (declaredType is not null && property.Name is "RowSizes" or "ColumnSizes" or "Rows" or "Columns"
                && !declaredType.Value.Equals("Grid", StringComparison.OrdinalIgnoreCase)
                && !declaredType.Value.Equals("Sidebar", StringComparison.OrdinalIgnoreCase)
                && !declaredType.Value.Equals("SpacesSidebar", StringComparison.OrdinalIgnoreCase)
                && !declaredType.Value.Equals("Spaces Sidebar", StringComparison.OrdinalIgnoreCase)
                && !declaredType.Value.Equals("spaces_sidebar", StringComparison.OrdinalIgnoreCase))
                diagnostics.Error("CUIC023", $"{property.Name} requires Container Type Grid.", value.Span);

            if (property.Name.Equals("TextSelection", StringComparison.OrdinalIgnoreCase) &&
                (value is CuiLiteralValue || value is CuiBindingValue { Mode: CuiBindingMode.TwoWay }))
                diagnostics.Error("CUIC015", "TextSelection requires a one-way typed selection request, never a literal or two-way text binding.", value.Span);
            else if (value is CuiLiteralValue literal && !IsValidLiteral(property.LanguageType, literal.Value)
                     && !IsOverflowHostDisclosure(property.Name, literal.Value))
                diagnostics.Error("CUIC015", $"Value '{literal.Value}' is not valid for {property.LanguageType} property '{property.Name}'.", value.Span);
            else if (IsStaticDirective(property.Name) && value is not CuiLiteralValue)
                diagnostics.Error("CUIC015", $"Property '{property.Name}' is a static boolean contract and requires a declared literal true/false.", value.Span);
            else if (value is CuiLiteralValue symbol && property.AllowedValues.Count > 0
                      && !property.AllowedValues.Contains(symbol.Value))
            {
                var suggestion = Suggest(symbol.Value, property.AllowedValues);
                diagnostics.Error("CUIC017", suggestion is null
                    ? $"Value '{symbol.Value}' is not allowed for property '{property.Name}'."
                    : $"Value '{symbol.Value}' is not allowed for property '{property.Name}'. Did you mean '{suggestion}'?", symbol.Span);
            }
        }
    }

    private static bool IsStaticDirective(string propertyName) =>
        propertyName is "CompoundFocus" or "OwnsBackdrop" or "EmbeddedInput";

    /// <summary>OverflowHost's authored contract is boolean PLUS the named-disclosure word
    /// "always" (BOARD-UI-001's Format control on the Boards compact toolbar): the loader consumes
    /// the literal directly (CuiOverflowHosts.SetAlways), so the type check gets one documented
    /// extension rather than a new language type that would dilute every other boolean property.</summary>
    private static bool IsOverflowHostDisclosure(string propertyName, string value) =>
        propertyName.Equals("OverflowHost", StringComparison.OrdinalIgnoreCase)
        && value.Equals("always", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidLiteral(string languageType, string value) => languageType switch
    {
        "boolean" => bool.TryParse(value, out _),
        "integer" => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        "number" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number),
        "length" => value.Equals("Auto", StringComparison.OrdinalIgnoreCase)
                    || value.Contains('%') || value.Contains("fr", StringComparison.OrdinalIgnoreCase)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var length) && double.IsFinite(length),
        "color" => value.StartsWith('#') || value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("transparent", StringComparison.OrdinalIgnoreCase)
                    || value.All(char.IsLetter),
        "text" or "content" or "symbol" or "brush" or "thickness" or "grid-definitions"
            or "font-family" or "font-style" or "text-decoration" => true,
        "font-weight" => Enum.TryParse<Avalonia.Media.FontWeight>(value, true, out _),
        "grid-sizes" => CuiGridSizes.IsValid(value),
        _ => true
    };

    private static void ValidateAccessibility(CuiComponent component, CuiDiagnosticBag diagnostics)
    {
        var hidden = IsTrue(component, "Hidden");
        if (!hidden) return;

        var focusable = IsTrue(component, "Focusable");
        if (focusable || InteractiveElements.Contains(component.Type))
        {
            diagnostics.Error("CUIA001",
                "An invisible interactive or focusable CUI element requires an explicit justified accessibility contract.",
                component.Span);
        }
    }

    private static bool IsTrue(CuiComponent component, string property) =>
        component.Properties.TryGetValue(property, out var value)
        && value is CuiLiteralValue literal
        && bool.TryParse(literal.Value, out var result)
        && result;

    private static bool IsFalse(CuiComponent component, string property) =>
        component.Properties.TryGetValue(property, out var value)
        && value is CuiLiteralValue literal
        && bool.TryParse(literal.Value, out var result)
        && !result;

    private void ValidateTheme(string theme, CuiSourceSpan span, CuiDiagnosticBag diagnostics)
    {
        if (_declaredThemes.Contains(theme) || CakeOS.Cui.Themes.CuiThemeCatalog.FindBuiltIn(theme) is not null) return;
        var supported = CakeOS.Cui.Themes.CuiThemeCatalog.All.Select(item => item.DisplayName)
            .Append("Default").Append("user_preference").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!supported.Contains(theme))
        {
            var suggestion = Suggest(theme, supported);
            diagnostics.Error("CUIC016", suggestion is null
                ? $"Unknown CUI theme '{theme}'."
                : $"Unknown CUI theme '{theme}'. Did you mean '{suggestion}'?", span);
        }
    }

    private IEnumerable<string> _registryElementNames()
    {
        var names = new HashSet<string>(LanguageConstructs, StringComparer.OrdinalIgnoreCase);
        foreach (var element in _registry.Elements)
            if (IsCompactElement(element.Name)) names.Add(element.Name);
        return names;
    }

    private IEnumerable<string> _registryPropertyNames() => _registry.Properties.Select(property => property.Name);

    private static bool IsCompactElement(string name) =>
        new[] { "Page", "Container", "Text", "Image", "Audio", "Video", "Object", "Button", "Input", "Layer", "Anchor" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? Suggest(string input, IEnumerable<string> candidates)
    {
        var nearest = candidates.Select(candidate => (Name: candidate, Distance: EditDistance(input, candidate)))
            .Where(candidate => candidate.Distance <= Math.Max(1, input.Length / 4))
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        return nearest.Length == 1 || nearest.Length == 2 && nearest[0].Distance < nearest[1].Distance
            ? nearest[0].Name
            : null;
    }

    private static int EditDistance(string first, string second)
    {
        first = first.ToUpperInvariant();
        second = second.ToUpperInvariant();
        var previous = Enumerable.Range(0, second.Length + 1).ToArray();
        var current = new int[second.Length + 1];
        for (var row = 1; row <= first.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= second.Length; column++)
                current[column] = Math.Min(Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + (first[row - 1] == second[column - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[second.Length];
    }

    private IReadOnlyList<CuiCompiledNode> CompileNodes(IReadOnlyList<CuiComponent> components, string parentStableId)
    {
        var typeCounts = components.GroupBy(component => component.Type, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var stableCounts = components.GroupBy(component => component.StableId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return Array.AsReadOnly(components.Select(component =>
        {
            var stableId = $"{parentStableId}/{IdentitySegment(component, typeCounts, stableCounts)}";
            var properties = new Dictionary<string, CuiCompiledProperty>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in component.Properties)
            {
                var languageType = CuiActionEventContract.IsActionEvent(component) && name.Equals("Bubble", StringComparison.OrdinalIgnoreCase)
                    ? "boolean" : _registry.TryGetProperty(name, out var descriptor)
                    ? descriptor.LanguageType
                    : "unresolved";
                properties[name] = new CuiCompiledProperty(name, languageType, value);
            }

            return new CuiCompiledNode(stableId, component.Type,
                new ReadOnlyDictionary<string, CuiCompiledProperty>(properties),
                CompileNodes(component.Children, stableId),
                CompileNodes(component.ElseChildren, stableId + "/else"),
                component.Span, component.IsDefinition);
        }).ToArray());
    }

    private static string IdentitySegment(
        CuiComponent component,
        IReadOnlyDictionary<string, int> typeCounts,
        IReadOnlyDictionary<string, int> stableCounts)
    {
        if (component.AuthoredId is not null)
            return $"id:{Uri.EscapeDataString(component.AuthoredId)}";
        if (typeCounts[component.Type] == 1)
            return $"type:{Uri.EscapeDataString(component.Type)}";
        if (stableCounts[component.StableId] == 1)
            return component.StableId;
        return $"ambiguous:{Uri.EscapeDataString(component.Type)}";
    }

    private static IReadOnlyList<CuiCompilerSourceMapEntry> BuildSourceMap(CuiDocument document)
    {
        var entries = new List<CuiCompilerSourceMapEntry>();
        void Add(IReadOnlyList<CuiComponent> components, string parentStableId)
        {
            var typeCounts = components.GroupBy(component => component.Type, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var stableCounts = components.GroupBy(component => component.StableId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            foreach (var component in components)
            {
                var segment = IdentitySegment(component, typeCounts, stableCounts);
                var stableId = $"{parentStableId}/{segment}";
                var unambiguous = component.AuthoredId is not null
                                  || typeCounts[component.Type] == 1
                                  || stableCounts[component.StableId] == 1;
                entries.Add(new CuiCompilerSourceMapEntry(stableId, component.Span, component.AuthoredId, unambiguous));
                Add(component.Children, stableId);
                Add(component.ElseChildren, stableId + "/else");
            }
        }
        Add(document.Components, "document");
        foreach (var template in document.Templates.Values)
            Add(template.Content, $"template:{template.Name}");
        return Array.AsReadOnly(entries.ToArray());
    }

    private static CuiDependencyGraph BuildDependencies(
        CuiDocument document,
        HashSet<string> definitions,
        IReadOnlyDictionary<string, string> importedSymbols)
    {
        var entries = new List<KeyValuePair<string, IEnumerable<CuiCompilationDependency>>>();
        void Add(IReadOnlyList<CuiComponent> components, string parentStableId, IReadOnlySet<string> visibleDefinitions)
        {
            var typeCounts = components.GroupBy(component => component.Type, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var stableCounts = components.GroupBy(component => component.StableId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            foreach (var component in components)
            {
                var stableId = $"{parentStableId}/{IdentitySegment(component, typeCounts, stableCounts)}";
                var dependencies = new List<CuiCompilationDependency>();
                if (document.Templates.ContainsKey(component.Type))
                    dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Template, component.Type));
                else if (visibleDefinitions.Contains(component.Type) && !component.IsDefinition)
                {
                    dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Definition, component.Type));
                    if (importedSymbols.TryGetValue(component.Type, out var importSource))
                        dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Import, importSource));
                }
                foreach (var value in component.Properties.Values)
                {
                    if (value is CuiResourceValue resource)
                        dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Resource, resource.Key));
                    if (value is CuiBindingValue binding)
                        dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Variable, binding.Path));
                }
                foreach (var action in component.Actions.Values)
                    dependencies.Add(new CuiCompilationDependency(CuiDependencyKind.Action, action.Name));
                entries.Add(new KeyValuePair<string, IEnumerable<CuiCompilationDependency>>(stableId, dependencies));
                Add(component.Children, stableId, visibleDefinitions);
                Add(component.ElseChildren, stableId + "/else", visibleDefinitions);
            }
        }
        Add(document.Components, "document", definitions);
        foreach (var template in document.Templates.Values)
            Add(template.Content, $"template:{template.Name}", CollectDefinitions(template.Content, definitions));
        return new CuiDependencyGraph(entries);
    }

    private static IEnumerable<CuiComponent> AllComponents(IEnumerable<CuiComponent> components)
    {
        foreach (var component in components)
        {
            yield return component;
            foreach (var child in AllComponents(component.Children)) yield return child;
            foreach (var child in AllComponents(component.ElseChildren)) yield return child;
        }
    }
}
