using System.Text.Json;

namespace Haven.SceneGraph;

/// <summary>Interpreted preview data for a template. The preview is derived from the
/// template's real constituent components and bindings; no UI hardcodes a separate
/// descriptive list.</summary>
public sealed record SceneGraphTemplateComponentSpec(
    string DefinitionId,
    string Name,
    Dictionary<string, JsonElement>? Overrides = null,
    string? CustomName = null,
    bool? Enabled = null);

public sealed record SceneGraphTemplateBindingSpec(
    string SourceComponentName,
    string SourceEvent,
    string TargetComponentName,
    string TargetMethod,
    SceneGraphBindingArgument[] Arguments);

public sealed record SceneGraphTemplateDefinition(
    string Id,
    string Name,
    string Category,
    string Description,
    string IconKey,
    string[] Tags,
    SceneGraphTemplateComponentSpec[] Components,
    SceneGraphTemplateBindingSpec[] Bindings,
    bool CreatesPrefab)
{
    public string? IllustrationKey { get; init; }
    public bool Hidden { get; init; }
    public string? UnavailableCapability { get; init; }
    public string[] RequiredFeatures { get; init; } = [];
    public int Version { get; init; } = 1;
    public string? DefaultEntityName { get; init; }
    /// <summary>Default per-component runtime initialization entries are not used;
    /// every template value lives in the ordinary components and their properties.</summary>
    public Dictionary<string, JsonElement>? Metadata { get; init; }
}

/// <summary>Builds ordinary, inspectable Scene Graph entities/prefabs from templates.
/// A template is only a convenience: instantiation expands to plain components and
/// bindings, which an author can reproduce, remove, replace or extend manually. Each
/// component resolves through the shared registry to validate versions and properties.</summary>
public static class SceneGraphTemplateBuilder
{
    public static SceneGraphEntity InstantiateEntity(
        SceneGraphTemplateDefinition template,
        ISceneGraphComponentRegistry registry,
        string entityName,
        SceneGraphTransform? transform = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(registry);
        if (template.Hidden)
            throw new SceneGraphException("template_hidden", "Template '" + template.Name + "' is not available yet.");
        if (string.IsNullOrWhiteSpace(entityName))
            throw new SceneGraphException("invalid_name", "Enter a name for the new " + (template.CreatesPrefab ? "entity prefab" : "entity") + ".");
        entityName = entityName.Trim();
        if (entityName.Length > SceneGraphSchema.MaximumNameCharacters || entityName.Any(char.IsControl))
            throw new SceneGraphException("invalid_name", "The entity name is too long or contains control characters.");

        var entityId = Guid.NewGuid().ToString("N");
        var components = new List<SceneGraphComponentInstance>();
        var identities = new Dictionary<string, SceneGraphComponentInstance>(StringComparer.Ordinal);
        foreach (var spec in template.Components)
        {
            var definition = registry.Resolve(spec.DefinitionId)
                ?? throw new SceneGraphException("component_missing", "Template '" + template.Name + "' needs component definition '" + spec.DefinitionId +
                    "', which is not registered. Enable the capability that provides it and try again.");
            var name = string.IsNullOrWhiteSpace(spec.CustomName) ? spec.Name : spec.CustomName!;
            ValidateTemplateComponentName(name, components);
            var properties = SceneGraphDefaults.Properties(definition);
            if (spec.Overrides is not null)
                foreach (var (key, value) in spec.Overrides)
                    properties[key] = value.CloneElement();
            var instance = new SceneGraphComponentInstance
            {
                Id = Guid.NewGuid().ToString("N"),
                DefinitionId = definition.Id,
                DefinitionVersion = definition.Version,
                Name = name,
                Enabled = spec.Enabled ?? true,
                Properties = properties.Count == 0 ? null : properties,
                Bindings = []
            };
            components.Add(instance);
            identities[name] = instance;
        }
        foreach (var binding in template.Bindings)
        {
            if (!identities.TryGetValue(binding.SourceComponentName, out var source))
                throw new SceneGraphException("binding_invalid", "Template '" + template.Name + "' binds event " + binding.SourceEvent +
                    " from missing component '" + binding.SourceComponentName + "'.");
            if (!identities.TryGetValue(binding.TargetComponentName, out var target))
                throw new SceneGraphException("binding_invalid", "Template '" + template.Name + "' binds to missing component '" + binding.TargetComponentName + "'.");
            var resolved = new SceneGraphEventBinding(Guid.NewGuid().ToString("N"), source.Id, binding.SourceEvent,
                target.Id, binding.TargetMethod, binding.Arguments);
            source.Bindings ??= [];
            source.Bindings.Add(resolved);
        }
        return new SceneGraphEntity
        {
            Id = entityId,
            Name = entityName,
            ParentId = null,
            Transform = transform ?? SceneGraphTransform.Identity,
            Components = components
        };
    }

    public static SceneGraphPrefab InstantiatePrefab(
        SceneGraphTemplateDefinition template,
        ISceneGraphComponentRegistry registry,
        string prefabName,
        string description)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(registry);
        if (!template.CreatesPrefab)
            throw new SceneGraphException("template_not_prefab", "Template '" + template.Name + "' creates an entity, not an entity prefab.");
        var root = InstantiateEntity(template, registry, prefabName);
        return new SceneGraphPrefab
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = prefabName.Trim(),
            Description = description,
            Category = template.Category,
            TemplateId = template.Id,
            TemplateVersion = template.Version,
            Entities = [root]
        };
    }

    private static void ValidateTemplateComponentName(string name, List<SceneGraphComponentInstance> components)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || !(char.IsAsciiLetter(name[0]) || name[0] == '_')
            || name.Skip(1).Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new SceneGraphException("invalid_name", "Template component name '" + name + "' is not a valid identifier.");
        if (components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneGraphException("duplicate_name", "Template declares two components named '" + name + "'.");
    }
}

public static class SceneGraphDefaults
{
    public static Dictionary<string, JsonElement> Properties(SceneGraphComponentDefinition definition)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in definition.Properties)
        {
            if (!property.Editable) continue;
            if (property.DefaultValue is { } value)
                values[property.Name] = value.CloneElement();
        }
        return values;
    }
}
