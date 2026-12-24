using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.SceneGraph;

/// <summary>Schema identities for the engine-independent shared Scene Graph format.
/// Engine providers (including Unreal Engine 6) adapt these documents to their own
/// native representations; Build does not need an engine to open or edit them.</summary>
public static class SceneGraphSchema
{
    public const string DocumentSchema = "9to1.scene-graph";
    public const string PrefabSchema = "9to1.scene-graph-prefab";
    public const string TemplateSchema = "9to1.scene-graph-template";
    public const int DocumentVersion = 1;
    public const int PrefabVersion = 1;
    public const int MaximumDocumentBytes = 4 * 1024 * 1024;
    public const int MaximumEntities = 8192;
    public const int MaximumComponentsPerEntity = 256;
    public const int MaximumBindingsPerComponent = 128;
    public const int MaximumNameCharacters = 96;
    public const int MaximumPropertyValueBytes = 32 * 1024;
}

/// <summary>A refusal from the shared Scene Graph foundation. The code is stable and
/// safe for automation; the message is written for an authoring user.</summary>
public sealed class SceneGraphException : Exception
{
    public SceneGraphException(string code, string message) : base(message) { Code = code; }
    public SceneGraphException(string code, string message, Exception inner) : base(message, inner) { Code = code; }
    public string Code { get; }
}

public sealed record SceneGraphVector3
{
    [JsonConstructor]
    public SceneGraphVector3(double x, double y, double z) { X = x; Y = y; Z = z; }
    [JsonPropertyName("x")] public double X { get; init; }
    [JsonPropertyName("y")] public double Y { get; init; }
    [JsonPropertyName("z")] public double Z { get; init; }

    public static SceneGraphVector3 Zero => new(0, 0, 0);
    public static SceneGraphVector3 One => new(1, 1, 1);

    public static SceneGraphVector3 FromArray(double[]? values, SceneGraphVector3 fallback) =>
        values is { Length: 3 } && values.All(double.IsFinite) ? new(values[0], values[1], values[2]) : fallback;
}

public sealed record SceneGraphTransform
{
    [JsonConstructor]
    public SceneGraphTransform(SceneGraphVector3 position, SceneGraphVector3 rotation, SceneGraphVector3 scale)
    {
        Position = position ?? SceneGraphVector3.Zero;
        Rotation = rotation ?? SceneGraphVector3.Zero;
        Scale = scale ?? SceneGraphVector3.One;
    }

    [JsonPropertyName("position")] public SceneGraphVector3 Position { get; init; }
    [JsonPropertyName("rotation")] public SceneGraphVector3 Rotation { get; init; }
    [JsonPropertyName("scale")] public SceneGraphVector3 Scale { get; init; }

    public static SceneGraphTransform Identity => new(SceneGraphVector3.Zero, SceneGraphVector3.Zero, SceneGraphVector3.One);
    public static SceneGraphTransform At(double x, double y, double z) => new(new SceneGraphVector3(x, y, z), SceneGraphVector3.Zero, SceneGraphVector3.One);
}

/// <summary>Component categories are shared vocabulary used by the Component and Feature
/// Directory, creation gallery, inspector grouping, search and automation. Categories can
/// be hidden while their upstream engine capability is unavailable (Fort Character).</summary>
public sealed record SceneGraphComponentCategory(
    string Id, string DisplayName, int Order, bool Hidden, string? UnavailableReason = null);

public static class SceneGraphComponentCategories
{
    public const string Core = "core";
    public const string Rendering = "rendering";
    public const string Character = "character";
    public const string FortCharacter = "fort-character";
    public const string Vehicle = "vehicle";
    public const string Inventory = "inventory";
    public const string Combat = "combat";
    public const string Physics = "physics";
    public const string ArtificialIntelligence = "ai";
    public const string Navigation = "navigation";
    public const string Input = "input";
    public const string Animation = "animation";
    public const string Sound = "sound";
    public const string VisualEffects = "vfx";
    public const string UserInterface = "ui";
    public const string Camera = "camera";
    public const string Networking = "networking";
    public const string Utilities = "utilities";
    public const string Environment = "environment";
    public const string GameplaySystems = "gameplay-systems";

    /// <summary>Fort Character stays completely hidden until Epic officially exposes the
    /// necessary APIs. Its category and templates are filtered out while Hidden is true.</summary>
    public const bool FortCharacterAvailable = false;

    public static IReadOnlyList<SceneGraphComponentCategory> All { get; } =
    [
        new(Core, "Core", 10, false),
        new(Rendering, "Rendering", 20, false),
        new(Character, "Character", 30, false),
        new(FortCharacter, "Fort Character", 40, !FortCharacterAvailable,
            "Hidden until Epic officially exposes the Fort Character APIs."),
        new(Vehicle, "Vehicle", 50, false),
        new(Inventory, "Inventory", 60, false),
        new(Combat, "Combat", 70, false),
        new(Physics, "Physics", 80, false),
        new(ArtificialIntelligence, "Artificial Intelligence", 90, false),
        new(Navigation, "Navigation", 100, false),
        new(Input, "Input", 110, false),
        new(Animation, "Animation", 120, false),
        new(Sound, "Sound", 130, false),
        new(VisualEffects, "Visual Effects", 140, false),
        new(UserInterface, "User Interface", 150, false),
        new(Camera, "Camera", 160, false),
        new(Networking, "Networking", 170, false),
        new(Utilities, "Utilities", 180, false),
        new(Environment, "Environment", 190, false),
        new(GameplaySystems, "Gameplay Systems", 200, false)
    ];

    public static SceneGraphComponentCategory? Find(string id) =>
        All.FirstOrDefault(category => string.Equals(category.Id, id, StringComparison.OrdinalIgnoreCase));
}

public enum SceneGraphSourceKind
{
    /// <summary>A canonical capability registered by a 9to1 built-in provider.</summary>
    BuiltIn,
    /// <summary>A native engine component exposed by an engine provider (for example UE6 Entity Framework).</summary>
    Native,
    ThirdParty,
    UserAuthored
}

public enum SceneGraphExecutionEnvironment
{
    Editor,
    Runtime,
    UnrealEngine6,
    EngineIndependent
}

public enum SceneGraphLanguage
{
    CSharp,
    Verse,
    Cpp,
    Rust,
    Python,
    Visual
}

public sealed record SceneGraphLanguageBinding(SceneGraphLanguage Language, bool CanCreateType, bool CanDerive, bool CanBindEvents, bool CanImplementMethods, string Notes);

public sealed record SceneGraphProviderInfo(string ProviderId, string DisplayName, SceneGraphSourceKind SourceKind, string? PluginName, bool Installed, bool EnabledByDefault);

/// <summary>A value type in the shared reflection model. It supports primitives, enums,
/// arrays, nested structs, asset/entity/component references and optional values.</summary>
public sealed record SceneGraphValueType(SceneGraphValueKind Kind)
{
    public string[]? EnumValues { get; init; }
    public SceneGraphValueType? ElementType { get; init; }
    public SceneGraphStructField[]? Fields { get; init; }
    /// <summary>Asset kind for AssetReference values (mesh, material, texture, sound, niagara, animation, prefab...).</summary>
    public string? ReferenceKind { get; init; }
    public SceneGraphValueType? InnerType { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public bool Integer { get; init; }

    public static SceneGraphValueType String(int? maxLength = null, int? minLength = null) =>
        new(SceneGraphValueKind.String) { Minimum = minLength, Maximum = maxLength };
    public static SceneGraphValueType Boolean() => new(SceneGraphValueKind.Boolean);
    public static SceneGraphValueType Number(double? min = null, double? max = null) => new(SceneGraphValueKind.Number) { Minimum = min, Maximum = max };
    public static SceneGraphValueType IntegerValue(double? min = null, double? max = null, bool integer = true) => new(SceneGraphValueKind.Number) { Integer = integer, Minimum = min, Maximum = max };
    public static SceneGraphValueType Enumeration(params string[] values) => new(SceneGraphValueKind.Enum) { EnumValues = values };
    public static SceneGraphValueType Array(SceneGraphValueType element, int? maxItems = null) => new(SceneGraphValueKind.Array) { ElementType = element, Maximum = maxItems };
    public static SceneGraphValueType Struct(params SceneGraphStructField[] fields) => new(SceneGraphValueKind.Struct) { Fields = fields };
    public static SceneGraphValueType Asset(string kind) => new(SceneGraphValueKind.AssetReference) { ReferenceKind = kind };
    public static SceneGraphValueType EntityReference() => new(SceneGraphValueKind.EntityReference);
    public static SceneGraphValueType ComponentReference() => new(SceneGraphValueKind.ComponentReference);
    public static SceneGraphValueType Optional(SceneGraphValueType inner) => new(SceneGraphValueKind.Optional) { InnerType = inner };
    public static SceneGraphValueType Vector() => new(SceneGraphValueKind.Vector3);
    public static SceneGraphValueType Color() => new(SceneGraphValueKind.Color);

    public string DisplayName => Kind switch
    {
        SceneGraphValueKind.String => "Text",
        SceneGraphValueKind.Boolean => "On / Off",
        SceneGraphValueKind.Number => Integer ? "Whole number" : "Number",
        SceneGraphValueKind.Enum => "Choice",
        SceneGraphValueKind.Array => "List of " + (ElementType?.DisplayName ?? "values").ToLowerInvariant(),
        SceneGraphValueKind.Struct => "Record",
        SceneGraphValueKind.AssetReference => (ReferenceKind ?? "asset") + " asset",
        SceneGraphValueKind.EntityReference => "Entity reference",
        SceneGraphValueKind.ComponentReference => "Component reference",
        SceneGraphValueKind.Optional => "Optional " + (InnerType?.DisplayName ?? "value").ToLowerInvariant(),
        SceneGraphValueKind.Vector3 => "3D vector",
        SceneGraphValueKind.Color => "Colour",
        _ => Kind.ToString()
    };
}

public enum SceneGraphValueKind
{
    String,
    Boolean,
    Number,
    Enum,
    Array,
    Struct,
    AssetReference,
    EntityReference,
    ComponentReference,
    Optional,
    Vector3,
    Color
}

public sealed record SceneGraphStructField(string Name, SceneGraphValueType Type, string Summary, JsonElement? DefaultValue = null);

public sealed record SceneGraphCondition(string Property, JsonElement Value);

public sealed record SceneGraphPropertyDefinition(
    string Name,
    SceneGraphValueType Type,
    JsonElement? DefaultValue,
    string Summary,
    string Group = "General")
{
    /// <summary>False for read-only runtime state; true for authored configuration.</summary>
    public bool Editable { get; init; } = true;
    /// <summary>True when the value is produced or updated by the runtime.</summary>
    public bool Runtime { get; init; }
    public SceneGraphCondition? VisibleWhen { get; init; }
    public string[]? Choices { get; init; }
    public string? Unit { get; init; }
}

public sealed record SceneGraphParameterDefinition(string Name, SceneGraphValueType Type, string Summary, JsonElement? DefaultValue = null, bool Required = true);

public sealed record SceneGraphMethodDefinition(
    string Name,
    string Summary,
    SceneGraphParameterDefinition[] Parameters,
    SceneGraphValueType? Returns = null,
    bool ServerOnly = false,
    bool EditorOnly = false);

public sealed record SceneGraphPayloadField(string Name, SceneGraphValueType Type, string Summary);

public sealed record SceneGraphEventDefinition(string Name, string Summary, SceneGraphPayloadField[] Payload);

public enum SceneGraphDependencyKind
{
    Required,
    Optional
}

public sealed record SceneGraphComponentDependency(
    string DefinitionId,
    SceneGraphDependencyKind Kind,
    string? VersionRange = null,
    string? Reason = null);

public sealed record SceneGraphCapabilityState(
    string DefinitionId, bool Enabled, bool Installed);

/// <summary>An authoritative, versioned capability definition. One definition powers the
/// Component and Feature Directory, Inspector, template chooser, creation gallery, script
/// bindings, automation, documentation and validation. Built-in components refer to a
/// canonical implementation key instead of copying generated source into every project.</summary>
public sealed record SceneGraphComponentDefinition(
    string Id,
    string DisplayName,
    string Category,
    string Version,
    string Summary,
    string Documentation,
    SceneGraphSourceKind SourceKind,
    string ProviderId,
    string CanonicalImplementationKey,
    SceneGraphPropertyDefinition[] Properties,
    SceneGraphMethodDefinition[] Methods,
    SceneGraphEventDefinition[] Events,
    SceneGraphComponentDependency[] Dependencies,
    SceneGraphExecutionEnvironment[] Environments,
    SceneGraphLanguageBinding[] LanguageBindings,
    string[] Tags,
    string IconKey)
{
    public string? NativeMapping { get; init; }
    public string? RequiredFeatureId { get; init; }
    public bool Hidden { get; init; }
    public string[]? Examples { get; init; }
}

/// <summary>A larger optional engine capability, integration, editor tool or system that
/// may provide multiple components. Project-level capability management enables features
/// and resolves dependencies; native features map to real engine plugin names.</summary>
public sealed record SceneGraphFeatureDefinition(
    string Id,
    string DisplayName,
    string Category,
    string Version,
    string Summary,
    string Documentation,
    SceneGraphSourceKind SourceKind,
    string ProviderId,
    string[] ProvidedComponents,
    SceneGraphComponentDependency[] Dependencies,
    string[] RequiredPlugins,
    bool DefaultEnabled,
    string IconKey)
{
    public string[] Tags { get; init; } = [];
    public bool Hidden { get; init; }
    public string[]? Examples { get; init; }
    public string? NativeFeatureName { get; init; }
}

public sealed record SceneGraphBindingArgument(string ParameterName, string Source, JsonElement? Literal = null);
// Source syntax: "$" or "$payloadField" maps the typed event payload; "literal:<json>" or Literal supplies a constant;
// "property:<componentName>.<property>" reads a property at invocation time.

public sealed record SceneGraphEventBinding(
    string Id,
    string SourceComponentId,
    string SourceEvent,
    string TargetComponentId,
    string TargetMethod,
    SceneGraphBindingArgument[] Arguments)
{
    public string? ConditionRef { get; init; }
    public string? Note { get; init; }
}

public sealed class SceneGraphComponentInstance
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DefinitionId { get; set; } = "";
    public string DefinitionVersion { get; set; } = "1.0.0";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public Dictionary<string, JsonElement>? Properties { get; set; }
    public List<SceneGraphEventBinding>? Bindings { get; set; }
    public Dictionary<string, JsonElement>? Metadata { get; set; }
}

public sealed class SceneGraphEntity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string? ParentId { get; set; }
    public SceneGraphTransform Transform { get; set; } = SceneGraphTransform.Identity;
    public List<SceneGraphComponentInstance> Components { get; set; } = [];
    public Dictionary<string, JsonElement>? Metadata { get; set; }
}

public sealed class SceneGraphDocument
{
    public string Schema { get; set; } = SceneGraphSchema.DocumentSchema;
    public int Version { get; set; } = SceneGraphSchema.DocumentVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Dimension { get; set; } = "3d";
    public string LightingStyle { get; set; } = "In World";
    public List<SceneGraphEntity> Entities { get; set; } = [];
}

/// <summary>A reusable prefab asset: an ordinary Scene Graph entity tree that can be
/// instantiated independently into any scene without an engine-specific construct.</summary>
public sealed class SceneGraphPrefab
{
    public string Schema { get; set; } = SceneGraphSchema.PrefabSchema;
    public int Version { get; set; } = SceneGraphSchema.PrefabVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; } = 1;
    public List<SceneGraphEntity> Entities { get; set; } = [];
    public Dictionary<string, JsonElement>? Metadata { get; set; }
}


/// <summary>Detached JsonElement copies. Elements created by SerializeToElement or owned
/// by a parsed document must be copied through serialisation before being retained.</summary>
public static class SceneGraphJsonExtensions
{
    public static JsonElement CloneElement(this JsonElement value)
    {
        using var document = JsonDocument.Parse(value.GetRawText());
        return document.RootElement.Clone();
    }
}
