using System.Text.Json;

namespace Haven.SceneGraph;

/// <summary>Compact constructors shared by the built-in capability catalog and by
/// provider adapters that describe native engine components in the same vocabulary.</summary>
public static class SceneGraphDefinitionFactory
{
    private static readonly JsonSerializerOptions ElementOptions = new() { WriteIndented = false };

    public static JsonElement Copy(JsonElement value) => Parse(value.GetRawText());

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement Json(object? value) =>
        Parse(JsonSerializer.Serialize(value, ElementOptions));

    public static JsonElement Do(params (string Key, object? Value)[] fields)
    {
        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in fields) dictionary[key] = value;
        return Parse(JsonSerializer.Serialize(dictionary, ElementOptions));
    }

    public static JsonElement List(params object?[] items) => Parse(JsonSerializer.Serialize(items, ElementOptions));

    public static SceneGraphPropertyDefinition Str(string name, string? value, string summary, string group = "General",
        int? max = null, int? min = null, bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.String(max, min), value is null ? null : Json(value), summary, group) { Runtime = runtime, Editable = editable && !runtime };

    public static SceneGraphPropertyDefinition Bool(string name, bool value, string summary, string group = "General",
        bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.Boolean(), Json(value), summary, group) { Runtime = runtime, Editable = editable && !runtime };

    public static SceneGraphPropertyDefinition Num(string name, double value, string summary, string group = "General",
        double? min = null, double? max = null, string? unit = null, bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.Number(min, max), Json(value), summary, group) { Runtime = runtime, Editable = editable && !runtime, Unit = unit };

    public static SceneGraphPropertyDefinition Int(string name, int value, string summary, string group = "General",
        double? min = null, double? max = null, string? unit = null, bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.IntegerValue(min, max), Json(value), summary, group) { Runtime = runtime, Editable = editable && !runtime, Unit = unit };

    public static SceneGraphPropertyDefinition Enum(string name, string value, string[] choices, string summary, string group = "General",
        bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.Enumeration(choices), Json(value), summary, group) { Runtime = runtime, Editable = editable && !runtime, Choices = choices };

    public static SceneGraphPropertyDefinition Asset(string name, string value, string kind, string summary, string group = "General")
        => new(name, SceneGraphValueType.Asset(kind), Json(value), summary, group);

    public static SceneGraphPropertyDefinition Vector(string name, double x, double y, double z, string summary, string group = "General",
        bool runtime = false, bool editable = true)
        => new(name, SceneGraphValueType.Vector(), Json(new Dictionary<string, object?> { ["x"] = x, ["y"] = y, ["z"] = z }), summary, group) { Runtime = runtime, Editable = editable && !runtime };

    public static SceneGraphPropertyDefinition Color(string name, string value, string summary, string group = "General")
        => new(name, SceneGraphValueType.Color(), Json(value), summary, group);

    public static SceneGraphPropertyDefinition Array(string name, SceneGraphValueType element, object?[]? items, string summary,
        string group = "General", int? maxItems = null)
        => new(name, SceneGraphValueType.Array(element, maxItems), items is null ? null : List(items), summary, group);

    public static SceneGraphPropertyDefinition Record(string name, SceneGraphStructField[] fields,
        Dictionary<string, object?>? value, string summary, string group = "General")
        => new(name, SceneGraphValueType.Struct(fields), value is null ? null : Parse(JsonSerializer.Serialize(value, ElementOptions)), summary, group);

    public static SceneGraphPropertyDefinition RuntimeState(string name, SceneGraphValueType type, object? value, string summary, string group = "Runtime")
        => new(name, type, value is null ? null : Json(value), summary, group) { Runtime = true, Editable = false };

    public static SceneGraphStructField Field(string name, SceneGraphValueType type, string summary, object? defaultValue = null)
        => new(name, type, summary, defaultValue is null ? null : Json(defaultValue));

    public static SceneGraphParameterDefinition Param(string name, SceneGraphValueType type, string summary, object? defaultValue = null, bool required = true)
        => new(name, type, summary, defaultValue is null ? null : Json(defaultValue), required);

    public static SceneGraphMethodDefinition Method(string name, string summary, SceneGraphParameterDefinition[]? parameters = null,
        SceneGraphValueType? returns = null, bool serverOnly = false, bool editorOnly = false)
        => new(name, summary, parameters ?? [], returns, serverOnly, editorOnly);

    public static SceneGraphEventDefinition Event(string name, string summary, params SceneGraphPayloadField[] payload)
        => new(name, summary, payload);

    public static SceneGraphPayloadField Payload(string name, SceneGraphValueType type, string summary) => new(name, type, summary);

    public static SceneGraphComponentDependency Requires(string id, string? range = null, string? reason = null) =>
        new(id, SceneGraphDependencyKind.Required, range, reason);

    public static SceneGraphComponentDependency Optional(string id, string? range = null, string? reason = null) =>
        new(id, SceneGraphDependencyKind.Optional, range, reason);

    public static SceneGraphLanguageBinding[] Languages(bool verseNative = false)
    {
        var verseNote = verseNative
            ? "Verse can attach and call this capability through the UE6 Entity Framework adapter for its native mapping."
            : "Verse source can reference the capability through the shared Scene Graph adapter; no fabricated native Verse API is claimed.";
        return
        [
            new(SceneGraphLanguage.CSharp, true, false, true, true, "Canonical 9to1 C# binding: attach, configure, call methods and handle typed events."),
            new(SceneGraphLanguage.Verse, verseNative, false, verseNative, verseNative, verseNote),
            new(SceneGraphLanguage.Cpp, false, false, false, false, "C++ engine extensions can implement the canonical capability key; authoring code calls the shared runtime."),
            new(SceneGraphLanguage.Rust, false, false, false, false, "Rust source authoring is supported through the shared language infrastructure; runtime binding follows the integrated engine host."),
            new(SceneGraphLanguage.Python, false, false, false, false, "Python editor automation inspects and configures properties through shared reflection."),
            new(SceneGraphLanguage.Visual, false, false, true, false, "Shared Automations Graph can subscribe to typed events, call public methods and read properties; no separate visual scripting system.")
        ];
    }

    public static SceneGraphComponentDefinition Component(
        string id, string displayName, string category, string summary, string icon,
        SceneGraphPropertyDefinition[] properties,
        SceneGraphMethodDefinition[] methods,
        SceneGraphEventDefinition[] events,
        string[] tags,
        string documentation,
        SceneGraphComponentDependency[]? dependencies = null,
        string? nativeMapping = null,
        string? requiredFeatureId = null,
        string[]? examples = null,
        string version = "1.0.0",
        SceneGraphSourceKind sourceKind = SceneGraphSourceKind.BuiltIn,
        string providerId = SceneGraphBuiltInProvider.ProviderId,
        string? canonicalKey = null,
        SceneGraphExecutionEnvironment[]? environments = null)
        => new(
            id, displayName, category, version, summary, documentation,
            sourceKind, providerId, canonicalKey ?? ("9to1.runtime." + id.Replace("9to1.", "", StringComparison.Ordinal).Replace('.', '_')),
            properties, methods, events, dependencies ?? [], environments ?? [SceneGraphExecutionEnvironment.Editor, SceneGraphExecutionEnvironment.Runtime, SceneGraphExecutionEnvironment.EngineIndependent],
            Languages(nativeMapping is not null), tags, icon)
        {
            NativeMapping = nativeMapping,
            RequiredFeatureId = requiredFeatureId,
            Examples = examples
        };

    public static SceneGraphFeatureDefinition Feature(string id, string displayName, string category, string summary, string icon,
        string[] providedComponents, SceneGraphComponentDependency[]? dependencies = null, string[]? requiredPlugins = null,
        bool defaultEnabled = false, string[]? tags = null, string[]? examples = null,
        SceneGraphSourceKind sourceKind = SceneGraphSourceKind.BuiltIn, string providerId = SceneGraphBuiltInProvider.ProviderId,
        string version = "1.0.0", string? documentation = null, bool hidden = false, string? nativeFeatureName = null)
        => new(id, displayName, category, version, summary, documentation ?? summary, sourceKind, providerId,
            providedComponents, dependencies ?? [], requiredPlugins ?? [], defaultEnabled, icon)
        {
            Tags = tags ?? [], Examples = examples, Hidden = hidden, NativeFeatureName = nativeFeatureName
        };
}
