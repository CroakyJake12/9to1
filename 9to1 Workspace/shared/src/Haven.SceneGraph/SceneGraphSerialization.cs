using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.SceneGraph;

/// <summary>Canonical, bounded JSON serialisation for shared Scene Graph documents and
/// prefabs. Engine providers convert to and from engine-native storage; Build and Games
/// read the same documents without requiring an engine. Unknown future fields are ignored
/// only inside metadata; schema and version are checked strictly.</summary>
public static class SceneGraphSerialization
{
    private static readonly JsonSerializerOptions CompactOptions = CreateOptions(false);
    private static readonly JsonSerializerOptions IndentedOptions = CreateOptions(true);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static JsonSerializerOptions CreateOptions(bool indented) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        WriteIndented = indented,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 48
    };

    public static string WriteDocument(SceneGraphDocument document, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, indented ? IndentedOptions : CompactOptions);
    }

    public static SceneGraphDocument ReadDocument(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var bytes = Utf8.GetByteCount(json);
        if (bytes > SceneGraphSchema.MaximumDocumentBytes)
            throw new SceneGraphException("document_too_large", "The Scene Graph document exceeds " + SceneGraphSchema.MaximumDocumentBytes + " bytes.");
        SceneGraphDocument? document;
        try { document = JsonSerializer.Deserialize<SceneGraphDocument>(json, CompactOptions); }
        catch (JsonException error) { throw new SceneGraphException("document_invalid", "The Scene Graph document is not valid: " + error.Message, error); }
        if (document is null) throw new SceneGraphException("document_invalid", "The Scene Graph document is empty.");
        if (!string.Equals(document.Schema, SceneGraphSchema.DocumentSchema, StringComparison.Ordinal))
            throw new SceneGraphException("schema_invalid", "The document schema is '" + document.Schema + "', not '" + SceneGraphSchema.DocumentSchema + "'.");
        if (document.Version != SceneGraphSchema.DocumentVersion)
            throw new SceneGraphException("version_unsupported", "Scene Graph document version " + document.Version + " is not supported.");
        if (document.Entities is null) throw new SceneGraphException("document_invalid", "The Scene Graph document has no entity list.");
        foreach (var entity in document.Entities)
        {
            if (entity is null) throw new SceneGraphException("document_invalid", "The Scene Graph document contains an empty entity.");
            entity.Components ??= [];
            entity.Transform ??= SceneGraphTransform.Identity;
        }
        return document;
    }

    public static byte[] WriteDocumentBytes(SceneGraphDocument document, bool indented = true) =>
        Utf8.GetBytes(WriteDocument(document, indented));

    public static byte[] WritePrefabBytes(SceneGraphPrefab prefab, bool indented = true) =>
        Utf8.GetBytes(WritePrefab(prefab, indented));

    public static SceneGraphPrefab ReadPrefab(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Utf8.GetByteCount(json) > SceneGraphSchema.MaximumDocumentBytes)
            throw new SceneGraphException("prefab_too_large", "The Scene Graph prefab exceeds " + SceneGraphSchema.MaximumDocumentBytes + " bytes.");
        SceneGraphPrefab? prefab;
        try { prefab = JsonSerializer.Deserialize<SceneGraphPrefab>(json, CompactOptions); }
        catch (JsonException error) { throw new SceneGraphException("prefab_invalid", "The Scene Graph prefab is not valid: " + error.Message, error); }
        if (prefab is null) throw new SceneGraphException("prefab_invalid", "The Scene Graph prefab is empty.");
        if (!string.Equals(prefab.Schema, SceneGraphSchema.PrefabSchema, StringComparison.Ordinal))
            throw new SceneGraphException("schema_invalid", "The prefab schema is '" + prefab.Schema + "', not '" + SceneGraphSchema.PrefabSchema + "'.");
        if (prefab.Version != SceneGraphSchema.PrefabVersion)
            throw new SceneGraphException("version_unsupported", "Scene Graph prefab version " + prefab.Version + " is not supported.");
        prefab.Entities ??= [];
        foreach (var entity in prefab.Entities)
        {
            if (entity is null) throw new SceneGraphException("prefab_invalid", "The prefab contains an empty entity.");
            entity.Components ??= [];
            entity.Transform ??= SceneGraphTransform.Identity;
        }
        return prefab;
    }

    public static string WritePrefab(SceneGraphPrefab prefab, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        return JsonSerializer.Serialize(prefab, indented ? IndentedOptions : CompactOptions);
    }

    /// <summary>Expands a prefab into an independently editable entity tree with fresh
    /// stable ids, placed at the requested transform relative to its new parent. Existing
    /// scene ids are never reused by the caller; this method only creates fresh ids.</summary>
    public static IReadOnlyList<SceneGraphEntity> Instantiate(SceneGraphPrefab prefab, string rootName,
        SceneGraphTransform rootTransform, string? parentEntityId = null)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        if (prefab.Entities.Count == 0) throw new SceneGraphException("prefab_empty", "Prefab '" + prefab.Name + "' has no entities to place.");
        if (string.IsNullOrWhiteSpace(rootName)) throw new SceneGraphException("invalid_name", "Enter a name for the prefab instance.");
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in prefab.Entities)
            idMap[entity.Id] = Guid.NewGuid().ToString("N");
        var componentIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in prefab.Entities)
            foreach (var component in entity.Components)
                componentIdMap[component.Id] = Guid.NewGuid().ToString("N");
        var result = new List<SceneGraphEntity>();
        var rootId = prefab.Entities[0].Id;
        foreach (var entity in prefab.Entities)
        {
            var isRoot = string.Equals(entity.Id, rootId, StringComparison.Ordinal);
            var copy = Clone(entity);
            copy.Id = idMap[entity.Id];
            copy.Name = isRoot ? rootName.Trim() : entity.Name;
            copy.ParentId = isRoot
                ? parentEntityId
                : entity.ParentId is { } parent && idMap.ContainsKey(parent) ? idMap[parent] : idMap[rootId];
            copy.Transform = isRoot ? rootTransform : entity.Transform;
            foreach (var component in copy.Components)
            {
                component.Id = componentIdMap[component.Id];
                if (component.Bindings is null) continue;
                component.Bindings = component.Bindings.Select(binding => binding with
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TargetComponentId = componentIdMap.GetValueOrDefault(binding.TargetComponentId, binding.TargetComponentId)
                }).ToList();
            }
            result.Add(copy);
        }
        return result;
    }

    private static SceneGraphEntity Clone(SceneGraphEntity entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        ParentId = entity.ParentId,
        Transform = entity.Transform with { },
        Components = entity.Components.Select(component => new SceneGraphComponentInstance
        {
            Id = component.Id,
            DefinitionId = component.DefinitionId,
            DefinitionVersion = component.DefinitionVersion,
            Name = component.Name,
            Enabled = component.Enabled,
            Properties = component.Properties?.ToDictionary(pair => pair.Key, pair => pair.Value.CloneElement()),
            Bindings = component.Bindings?.Select(binding => binding with { Arguments = binding.Arguments.ToArray() }).ToList(),
            Metadata = component.Metadata?.ToDictionary(pair => pair.Key, pair => pair.Value.CloneElement())
        }).ToList(),
        Metadata = entity.Metadata?.ToDictionary(pair => pair.Key, pair => pair.Value.CloneElement())
    };
}
