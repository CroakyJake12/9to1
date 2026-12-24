using System.Collections.Concurrent;
using System.Text.Json;

namespace Haven.SceneGraph;

/// <summary>A resolved dependency set. Ordered contains dependencies before dependents;
/// MissingRequired must be empty before a capability can be enabled. Native plugins are
/// resolved separately through feature metadata so an engine provider can verify them
/// against the actual engine installation.</summary>
public sealed record SceneGraphResolution(
    IReadOnlyList<SceneGraphComponentDefinition> Ordered,
    IReadOnlyList<SceneGraphFeatureDefinition> Features,
    IReadOnlyList<string> MissingRequired,
    IReadOnlyList<string> MissingOptional,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> RequiredPlugins)
{
    public bool IsComplete => MissingRequired.Count == 0 && Conflicts.Count == 0;
}

public sealed record SceneGraphFeatureResolution(
    IReadOnlyList<SceneGraphFeatureDefinition> OrderedFeatures,
    IReadOnlyList<SceneGraphComponentDefinition> Components,
    IReadOnlyList<string> MissingRequired,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> RequiredPlugins)
{
    public bool IsComplete => MissingRequired.Count == 0 && Conflicts.Count == 0;
}

/// <summary>The single versioned registry of Scene Graph capabilities. Definitions are
/// registered by providers: the built-in 9to1 provider (canonical capabilities with
/// language bindings), engine providers (for example Unreal Engine 6 Entity Framework
/// components) and third-party or user-authored providers. Every authoring interface reads
/// this same registry; no interface maintains a private manually synchronised list.</summary>
public interface ISceneGraphComponentRegistry
{
    void RegisterProvider(SceneGraphProviderInfo provider);
    void Register(SceneGraphComponentDefinition definition);
    void Register(SceneGraphFeatureDefinition feature);
    IReadOnlyList<SceneGraphProviderInfo> Providers { get; }
    IReadOnlyList<SceneGraphComponentDefinition> All { get; }
    IReadOnlyList<SceneGraphFeatureDefinition> Features { get; }
    IReadOnlyList<SceneGraphComponentDefinition> List(string? search = null, string? category = null,
        SceneGraphSourceKind? sourceKind = null, bool includeHidden = false);
    SceneGraphComponentDefinition? Resolve(string definitionId, string? versionRange = null);
    SceneGraphFeatureDefinition? FindFeature(string featureId, string? versionRange = null);
    SceneGraphResolution ResolveDependencies(IEnumerable<string> definitionIds, bool includeOptional = false);
    SceneGraphFeatureResolution ResolveFeatures(IEnumerable<string> featureIds);
    SceneGraphProviderInfo? FindProvider(string providerId);
}

public sealed class SceneGraphComponentRegistry : ISceneGraphComponentRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<SceneGraphComponentDefinition>> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SceneGraphFeatureDefinition>> _features = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SceneGraphProviderInfo> _providers = new(StringComparer.OrdinalIgnoreCase);

    public SceneGraphComponentRegistry()
    {
        foreach (var category in SceneGraphComponentCategories.All.Where(category => !category.Hidden))
            _ = category;
    }

    public void RegisterProvider(SceneGraphProviderInfo provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (string.IsNullOrWhiteSpace(provider.ProviderId))
            throw new SceneGraphException("provider_invalid", "A provider needs a non-empty id.");
        lock (_gate) _providers[provider.ProviderId] = provider;
    }

    public void Register(SceneGraphComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateDefinition(definition);
        lock (_gate)
        {
            if (!_definitions.TryGetValue(definition.Id, out var versions))
                _definitions[definition.Id] = versions = [];
            if (versions.Any(existing => string.Equals(existing.Version, definition.Version, StringComparison.Ordinal)))
                throw new SceneGraphException("definition_duplicate", "Component definition " + definition.Id + " version " +
                    definition.Version + " is already registered by provider " + versions.First(existing => existing.Version == definition.Version).ProviderId + ".");
            versions.Add(definition);
            versions.Sort((left, right) => CompareVersions(left.Version, right.Version));
        }
    }

    public void Register(SceneGraphFeatureDefinition feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (string.IsNullOrWhiteSpace(feature.Id) || string.IsNullOrWhiteSpace(feature.DisplayName)
            || string.IsNullOrWhiteSpace(feature.Version))
            throw new SceneGraphException("feature_invalid", "Feature definitions need an id, display name and version.");
        lock (_gate)
        {
            if (!_features.TryGetValue(feature.Id, out var versions))
                _features[feature.Id] = versions = [];
            if (versions.Any(existing => string.Equals(existing.Version, feature.Version, StringComparison.Ordinal)))
                throw new SceneGraphException("feature_duplicate", "Feature definition " + feature.Id + " version " + feature.Version + " is already registered.");
            versions.Add(feature);
            versions.Sort((left, right) => CompareVersions(left.Version, right.Version));
        }
    }

    public IReadOnlyList<SceneGraphProviderInfo> Providers { get { lock (_gate) return _providers.Values.OrderBy(p => p.ProviderId, StringComparer.Ordinal).ToArray(); } }

    public IReadOnlyList<SceneGraphComponentDefinition> All
    {
        get { lock (_gate) return _definitions.Values.Select(versions => versions[^1]).OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray(); }
    }

    public IReadOnlyList<SceneGraphFeatureDefinition> Features
    {
        get { lock (_gate) return _features.Values.Select(versions => versions[^1]).OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray(); }
    }

    public IReadOnlyList<SceneGraphComponentDefinition> List(string? search = null, string? category = null,
        SceneGraphSourceKind? sourceKind = null, bool includeHidden = false)
    {
        var text = search?.Trim() ?? "";
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All.Where(definition =>
        {
            if (!includeHidden && definition.Hidden) return false;
            var definitionCategory = SceneGraphComponentCategories.Find(definition.Category);
            if (!includeHidden && definitionCategory is { Hidden: true }) return false;
            if (!includeHidden && string.Equals(definition.Category, SceneGraphComponentCategories.FortCharacter, StringComparison.OrdinalIgnoreCase)
                && !SceneGraphComponentCategories.FortCharacterAvailable) return false;
            if (!string.IsNullOrEmpty(category) && !string.Equals(definition.Category, category, StringComparison.OrdinalIgnoreCase)) return false;
            if (sourceKind is not null && definition.SourceKind != sourceKind) return false;
            if (tokens.Length == 0) return true;
            var haystack = definition.DisplayName + " " + definition.Id + " " + definition.Summary + " " + definition.Category + " " +
                string.Join(' ', definition.Tags) + " " + string.Join(' ', definition.Properties.Select(p => p.Name + " " + p.Summary)) + " " +
                string.Join(' ', definition.Methods.Select(m => m.Name + " " + m.Summary)) + " " +
                string.Join(' ', definition.Events.Select(e => e.Name + " " + e.Summary));
            return tokens.All(token => haystack.Contains(token, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
    }

    public SceneGraphComponentDefinition? Resolve(string definitionId, string? versionRange = null)
    {
        if (string.IsNullOrWhiteSpace(definitionId)) return null;
        lock (_gate)
        {
            if (!_definitions.TryGetValue(definitionId, out var versions)) return null;
            for (var index = versions.Count - 1; index >= 0; index--)
                if (VersionMatches(versions[index].Version, versionRange))
                    return versions[index];
            return null;
        }
    }

    public SceneGraphFeatureDefinition? FindFeature(string featureId, string? versionRange = null)
    {
        if (string.IsNullOrWhiteSpace(featureId)) return null;
        lock (_gate)
        {
            if (!_features.TryGetValue(featureId, out var versions)) return null;
            for (var index = versions.Count - 1; index >= 0; index--)
                if (VersionMatches(versions[index].Version, versionRange))
                    return versions[index];
            return null;
        }
    }

    public SceneGraphProviderInfo? FindProvider(string providerId)
    {
        lock (_gate) return _providers.GetValueOrDefault(providerId);
    }

    public SceneGraphResolution ResolveDependencies(IEnumerable<string> definitionIds, bool includeOptional = false)
    {
        var ordered = new List<SceneGraphComponentDefinition>();
        var features = new List<SceneGraphFeatureDefinition>();
        var missingRequired = new List<string>();
        var missingOptional = new List<string>();
        var conflicts = new List<string>();
        var plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string id, string? range, bool optional)
        {
            if (!visited.Add(id)) return;
            if (!visiting.Add(id))
            {
                conflicts.Add("Component dependency cycle includes " + id + ".");
                return;
            }
            var definition = Resolve(id, range);
            if (definition is null)
            {
                var known = Resolve(id) is not null;
                var message = known ? id + " has no version matching " + range + "." : id + " is not registered.";
                if (optional) missingOptional.Add(message); else missingRequired.Add(message);
                visiting.Remove(id);
                return;
            }
            if (definition.RequiredFeatureId is { Length: > 0 } featureId)
            {
                var feature = ResolveFeatureInternal(featureId, out var featureList);
                if (feature is not null)
                {
                    foreach (var item in featureList) if (!features.Contains(item)) features.Add(item);
                    foreach (var plugin in feature.RequiredPlugins) plugins.Add(plugin);
                    foreach (var provided in feature.ProvidedComponents)
                    {
                        if (!string.Equals(provided, id, StringComparison.OrdinalIgnoreCase)) Visit(provided, null, false);
                    }
                }
            }
            foreach (var dependency in definition.Dependencies)
            {
                if (dependency.Kind == SceneGraphDependencyKind.Optional && !includeOptional) continue;
                Visit(dependency.DefinitionId, dependency.VersionRange, dependency.Kind == SceneGraphDependencyKind.Optional);
            }
            visiting.Remove(id);
            ordered.Add(definition);
        }

        foreach (var id in definitionIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
            Visit(id, null, false);
        return new SceneGraphResolution(ordered, features, missingRequired, missingOptional, conflicts, plugins.ToArray());
    }

    public SceneGraphFeatureResolution ResolveFeatures(IEnumerable<string> featureIds)
    {
        var ordered = new List<SceneGraphFeatureDefinition>();
        var components = new List<SceneGraphComponentDefinition>();
        var missing = new List<string>();
        var conflicts = new List<string>();
        var plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string id, string? range)
        {
            if (!visited.Add(id)) return;
            if (!visiting.Add(id))
            {
                conflicts.Add("Feature dependency cycle includes " + id + ".");
                return;
            }
            var feature = ResolveFeatureInternal(id, out var versions);
            if (feature is null)
            {
                missing.Add(versions.Count > 0 && range is not null
                    ? "Feature " + id + " has no version matching " + range + "."
                    : "Feature " + id + " is not registered.");
                visiting.Remove(id);
                return;
            }
            foreach (var dependency in feature.Dependencies)
                Visit(dependency.DefinitionId, dependency.VersionRange);
            foreach (var plugin in feature.RequiredPlugins) plugins.Add(plugin);
            foreach (var componentId in feature.ProvidedComponents)
            {
                var definition = Resolve(componentId);
                if (definition is null)
                {
                    missing.Add("Feature " + feature.DisplayName + " provides component " + componentId + ", which is not registered.");
                    continue;
                }
                if (!components.Any(existing => string.Equals(existing.Id, definition.Id, StringComparison.OrdinalIgnoreCase)))
                    components.Add(definition);
            }
            visiting.Remove(id);
            ordered.Add(feature);
        }

        foreach (var id in featureIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
            Visit(id, null);
        return new SceneGraphFeatureResolution(ordered, components, missing, conflicts, plugins.ToArray());
    }

    private SceneGraphFeatureDefinition? ResolveFeatureInternal(string id, out List<SceneGraphFeatureDefinition> versions)
    {
        lock (_gate)
        {
            if (!_features.TryGetValue(id, out var list)) { versions = []; return null; }
            versions = [.. list];
            return list[^1];
        }
    }

    private static void ValidateDefinition(SceneGraphComponentDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id) || string.IsNullOrWhiteSpace(definition.DisplayName))
            throw new SceneGraphException("definition_invalid", "A component definition needs an id and display name.");
        if (!Version.TryParse(definition.Version, out _))
            throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " has an invalid version '" + definition.Version + "'.");
        if (SceneGraphComponentCategories.Find(definition.Category) is null)
            throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " has unknown category '" + definition.Category + "'.");
        if (string.IsNullOrWhiteSpace(definition.CanonicalImplementationKey))
            throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " needs a canonical implementation key.");
        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in definition.Properties)
        {
            if (string.IsNullOrWhiteSpace(property.Name) || !propertyNames.Add(property.Name))
                throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " has an empty or duplicate property name '" + property.Name + "'.");
            if (property.DefaultValue is { } value)
            {
                var error = SceneGraphValueValidator.Validate(property.Type, value, definition.Id + "." + property.Name);
                if (error is not null) throw new SceneGraphException("definition_invalid", error);
            }
        }
        if (definition.Methods.GroupBy(method => method.Name, StringComparer.Ordinal).Any(group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1)
            || definition.Events.GroupBy(item => item.Name, StringComparer.Ordinal).Any(group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1))
            throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " declares an empty or duplicate method/event name.");
        if (definition.Methods.Any(method => method.Name.Length > 64 || method.Parameters.Length > 32))
            throw new SceneGraphException("definition_invalid", "Component definition " + definition.Id + " has a method with an invalid signature.");
    }

    internal static bool VersionMatches(string version, string? range)
    {
        if (string.IsNullOrWhiteSpace(range) || range == "*") return true;
        var text = range.Trim();
        if (!Version.TryParse(version, out var actual)) return false;
        if (text.StartsWith(">=", StringComparison.Ordinal)) return Version.TryParse(text[2..].Trim(), out var min) && actual >= min;
        if (text.StartsWith("^", StringComparison.Ordinal))
        {
            if (!Version.TryParse(text[1..].Trim(), out var min)) return false;
            return actual.Major == min.Major && actual >= min;
        }
        if (text.StartsWith("~", StringComparison.Ordinal))
        {
            if (!Version.TryParse(text[1..].Trim(), out var min)) return false;
            return actual.Major == min.Major && actual.Minor == min.Minor && actual >= min;
        }
        return Version.TryParse(text, out var exact) && actual.Major == exact.Major && actual.Minor == exact.Minor && actual.Build == exact.Build;
    }

    internal static int CompareVersions(string left, string right)
    {
        if (!Version.TryParse(left, out var l)) return string.CompareOrdinal(left, right);
        if (!Version.TryParse(right, out var r)) return string.CompareOrdinal(left, right);
        return l.CompareTo(r);
    }
}

/// <summary>Validates typed Scene Graph property values against shared reflection metadata.
/// The same rules run when a definition is registered, when a template instantiates,
/// when canonical data is loaded and when the Inspector commits an edit.</summary>
public static class SceneGraphValueValidator
{
    public static string? Validate(SceneGraphValueType type, JsonElement value, string path)
    {
        if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined)
            return type.Kind == SceneGraphValueKind.Optional ? null : path + " needs a " + type.DisplayName + ".";
        switch (type.Kind)
        {
            case SceneGraphValueKind.String:
                if (value.ValueKind != JsonValueKind.String) return path + " must be text.";
                var text = value.GetString() ?? "";
                if (type.Minimum is { } minLength && text.Length < minLength) return path + " must be at least " + minLength + " characters.";
                if (type.Maximum is { } maxLength && text.Length > maxLength) return path + " must be at most " + maxLength + " characters.";
                return null;
            case SceneGraphValueKind.Boolean:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : path + " must be On or Off.";
            case SceneGraphValueKind.Number:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
                    return path + " must be a number.";
                if (type.Integer && Math.Abs(number - Math.Round(number)) > 1e-9) return path + " must be a whole number.";
                if (type.Minimum is { } min && number < min) return path + " must be at least " + min + ".";
                if (type.Maximum is { } max && number > max) return path + " must be at most " + max + ".";
                return null;
            case SceneGraphValueKind.Enum:
                if (value.ValueKind != JsonValueKind.String) return path + " must choose one of: " + string.Join(", ", type.EnumValues ?? []);
                var choice = value.GetString() ?? "";
                return (type.EnumValues ?? []).Contains(choice, StringComparer.Ordinal) ? null
                    : path + " must be one of: " + string.Join(", ", type.EnumValues ?? []) + ".";
            case SceneGraphValueKind.Array:
                if (value.ValueKind != JsonValueKind.Array) return path + " must be a list.";
                if (type.Maximum is { } maxItems && value.GetArrayLength() > maxItems) return path + " can hold at most " + maxItems + " items.";
                var elementType = type.ElementType ?? throw new SceneGraphException("definition_invalid", path + " has no element type.");
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    var error = Validate(elementType, item, path + "[" + index + "]");
                    if (error is not null) return error;
                    index++;
                }
                return null;
            case SceneGraphValueKind.Struct:
                if (value.ValueKind != JsonValueKind.Object) return path + " must be a structured record.";
                foreach (var field in type.Fields ?? [])
                {
                    if (!value.TryGetProperty(field.Name, out var fieldValue))
                    {
                        if (field.Type.Kind == SceneGraphValueKind.Optional) continue;
                        return path + "." + field.Name + " is missing.";
                    }
                    var error = Validate(field.Type, fieldValue, path + "." + field.Name);
                    if (error is not null) return error;
                }
                foreach (var property in value.EnumerateObject())
                    if (!(type.Fields ?? []).Any(field => string.Equals(field.Name, property.Name, StringComparison.Ordinal)))
                        return path + " has an unknown field '" + property.Name + "'.";
                return null;
            case SceneGraphValueKind.AssetReference:
                if (value.ValueKind != JsonValueKind.String) return path + " must be an asset path.";
                var asset = value.GetString() ?? "";
                return asset.Length == 0 ? null : null;
            case SceneGraphValueKind.EntityReference:
            case SceneGraphValueKind.ComponentReference:
                if (value.ValueKind != JsonValueKind.String && value.ValueKind != JsonValueKind.Null)
                    return path + " must be a " + type.DisplayName.ToLowerInvariant() + " id.";
                return null;
            case SceneGraphValueKind.Optional:
                return Validate(type.InnerType ?? throw new SceneGraphException("definition_invalid", path + " has no optional inner type."), value, path);
            case SceneGraphValueKind.Vector3:
                if (value.ValueKind != JsonValueKind.Object) return path + " must be a 3D vector with x, y and z numbers.";
                foreach (var axis in new[] { "x", "y", "z" })
                {
                    if (!value.TryGetProperty(axis, out var axisValue) || axisValue.ValueKind != JsonValueKind.Number
                        || !axisValue.TryGetDouble(out var component) || !double.IsFinite(component))
                        return path + "." + axis + " must be a finite number.";
                }
                return null;
            case SceneGraphValueKind.Color:
                if (value.ValueKind == JsonValueKind.String)
                {
                    var hex = value.GetString() ?? "";
                    return hex.Length is 7 or 9 && hex[0] == '#' && hex[1..].All(Uri.IsHexDigit) ? null
                        : path + " must be a colour such as #RRGGBB or #RRGGBBAA.";
                }
                if (value.ValueKind != JsonValueKind.Object) return path + " must be a colour with red, green, blue and optional alpha.";
                foreach (var channel in new[] { "red", "green", "blue" })
                    if (!value.TryGetProperty(channel, out var channelValue) || channelValue.ValueKind != JsonValueKind.Number
                        || !channelValue.TryGetDouble(out var amount) || amount is < 0 or > 1)
                        return path + "." + channel + " must be between 0 and 1.";
                if (value.TryGetProperty("alpha", out var alpha) && (alpha.ValueKind != JsonValueKind.Number
                    || !alpha.TryGetDouble(out var alphaValue) || alphaValue is < 0 or > 1))
                    return path + ".alpha must be between 0 and 1.";
                return null;
            default:
                return path + " uses an unsupported value type.";
        }
    }

    /// <summary>Checks that two value types are compatible for event payload forwarding or
    /// method argument mapping. Numeric widths convert; lists and records must match element
    /// and field types recursively.</summary>
    public static bool AreCompatible(SceneGraphValueType source, SceneGraphValueType target)
    {
        if (target.Kind == SceneGraphValueKind.Optional) return source.Kind is SceneGraphValueKind.Optional or SceneGraphValueKind.EntityReference or SceneGraphValueKind.ComponentReference
            || (target.InnerType is not null && AreCompatible(source, target.InnerType));
        if (source.Kind == SceneGraphValueKind.Optional && source.InnerType is not null) return AreCompatible(source.InnerType, target);
        if (source.Kind == target.Kind)
        {
            return source.Kind switch
            {
                SceneGraphValueKind.Enum => source.EnumValues is null || target.EnumValues is null
                    || source.EnumValues.All(value => target.EnumValues.Contains(value, StringComparer.Ordinal)),
                SceneGraphValueKind.Array => source.ElementType is not null && target.ElementType is not null && AreCompatible(source.ElementType, target.ElementType),
                SceneGraphValueKind.Struct => FieldsCompatible(source.Fields, target.Fields),
                SceneGraphValueKind.AssetReference => string.Equals(source.ReferenceKind, target.ReferenceKind, StringComparison.OrdinalIgnoreCase)
                    || target.ReferenceKind == "asset",
                _ => true
            };
        }
        return false;
    }

    private static bool FieldsCompatible(SceneGraphStructField[]? source, SceneGraphStructField[]? target)
    {
        if (source is null || target is null) return false;
        foreach (var field in source)
        {
            var match = target.FirstOrDefault(item => string.Equals(item.Name, field.Name, StringComparison.Ordinal));
            if (match is null || !AreCompatible(field.Type, match.Type)) return false;
        }
        return true;
    }
}
