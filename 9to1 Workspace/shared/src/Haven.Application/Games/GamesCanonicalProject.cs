using System.Text.Json;

namespace Haven.Application.Games;

/// <summary>Version and schema identifiers for the canonical authored games format.
/// Version 2 is the UE6-project form: the .9to1game file is the sole project
/// entry and .scene is the sole scene form. Older manifests remain untouched.</summary>
public static class GamesCanonicalFormat
{
    public const string ProjectSchema = "9to1.game-project";
    public const string SceneSchema = "9to1.game-scene";
    public const string StageSchema = "9to1.game-stage";
    public const string MappingSchema = "9to1.game-stage-mapping";
    public const int ProjectVersion = 2;
    public const int SceneVersion = 1;
    public const int StageVersion = 1;
    public const string ProjectFileName = "project.9to1game";
    public const string SceneExtension = ".scene";
    public const string ScriptExtension = ".cs";
    public const string UiExtension = ".cui";
    public const string EngineKind = "unreal-ue6";
    public const string EngineAdapter = "unreal-ue6/1";
    public const string InWorld = "In World";
    public const string Lit = "Lit";
    public const int MaximumDocumentBytes = 2 * 1024 * 1024;

    /// <summary>Validate portable project paths before resolving them. Callers
    /// must still check on-disk ancestry, links and the current authority.</summary>
    public static bool IsProjectRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 ||
            path.Any(c => char.IsControl(c) || c is '\\' or ':' or '<' or '>' or '|' or '"' or '?' or '*'))
            return false;
        foreach (var segment in path.Split('/'))
            if (segment.Length == 0 || segment[0] == '.' || segment[^1] is ' ' or '.' ||
                segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    public const int MaximumScenes = 512;
    public const int MaximumEntities = 4096;
    public const int MaximumComponentsPerEntity = 128;
    public const int MaximumPropertiesPerComponent = 128;
    public const int MaximumNameCharacters = 80;
    public const int MaximumIdCharacters = 64;
    public const int MaximumPropertyValueBytes = 16 * 1024;
}

/// <summary>A project records exactly the engine revision it was created against
/// and the registered adapter. Recording it is not a claim that the engine or the
/// adapter is available or that it has opened this project.</summary>
public sealed record GamesCanonicalEngine(string Kind, string Revision, string Adapter);

public sealed record GamesCanonicalSceneRef(string Id, string Name, string Path, string Dimension);

public sealed record GamesCanonicalAssetRef(string Id, string Name, string Path, string Kind, string Sha256);

public sealed record GamesCanonicalUiRef(string Id, string Name, string Path);

public sealed record GamesCanonicalTransform(double[] Position, double[] Rotation, double[] Scale);

/// <summary>One explicit HUD event connection: a CUI button event to a C#
/// component method. Only "Clicked" is supported in protocol 1; unknown events
/// are refused by the host wiring contract.</summary>
public sealed record GamesCanonicalUiBinding(
    string SourceId,
    string Event,
    string TargetComponentId,
    string TargetMethod);

/// <summary>One typed event argument binding in a canonical scene. Source is "$" for the
/// sole payload field, "$payload.&lt;field&gt;" for a named payload field,
/// "property:&lt;component&gt;.&lt;property&gt;" for a live property or "literal:&lt;json&gt;"
/// with an explicit Literal value. Resolution and validation use the shared Scene Graph
/// binding planner, so authoring surfaces and runtime agree.</summary>
public sealed record GamesCanonicalBindingArgument(string ParameterName, string Source, JsonElement? Literal = null);

public sealed record GamesCanonicalEventBinding(
    string Id,
    string SourceEvent,
    string TargetComponentId,
    string TargetMethod,
    GamesCanonicalBindingArgument[] Arguments);

/// <summary>A component belongs to one entity. <see cref="Type"/> is one of the
/// registered authoring kinds: "csharp" (Script is a project-relative .cs file;
/// Properties are exposed scalar properties; Methods are callable public methods),
/// "cui" (Resource is a project-relative .cui UI asset; Bindings connect its button
/// events to C# component methods) or "component" (Definition identifies a versioned
/// capability from the shared Scene Graph registry; no source is copied into the
/// project). Unknown types are refused rather than reinterpreted.</summary>
public sealed record GamesCanonicalComponent(
    string Id,
    string Type,
    string Name,
    string? Script,
    string? Resource,
    Dictionary<string, JsonElement>? Properties,
    Dictionary<string, JsonElement>? Metadata)
{
    public string[]? Methods { get; init; }
    public GamesCanonicalUiBinding[]? Bindings { get; init; }
    /// <summary>Shared Scene Graph component definition id for Type "component".</summary>
    public string? Definition { get; init; }
    /// <summary>Definition version resolved through the shared registry.</summary>
    public string? DefinitionVersion { get; init; }
    /// <summary>Typed event-to-method bindings for a shared Scene Graph component.</summary>
    public GamesCanonicalEventBinding[]? EventBindings { get; init; }
}

/// <summary>Project-level Scene Graph capability state. Built-in features and
/// components are enabled explicitly; creating a template or component enables missing
/// required capabilities and reports that change honestly.</summary>
public sealed record GamesCapabilityState(
    string[] EnabledFeatures,
    string[] EnabledComponents);

/// <summary>A created source resource in the canonical project. Runtime capabilities
/// differ per language and are described separately; creating a file is not a claim that
/// an engine compiled or executed it.</summary>
public sealed record GamesCanonicalScriptRef(
    string Name,
    string Language,
    string Path,
    string Sha256,
    string RuntimeStatus);

public sealed record GamesEntityTemplateResult(
    GamesCanonicalEntity Entity,
    string[] EnabledCapabilities,
    string[] CreatedResources);

public sealed record GamesPrefabCreationResult(
    GamesCanonicalAssetRef Asset,
    string[] EnabledCapabilities);

/// <summary>The resolved canonical HUD button and its explicit wiring. The host
/// event contract has resolved the CUI button id and event to a declared C# method;
/// this record does not assert that the handler has executed or that an engine
/// rendered the HUD.</summary>
public sealed record GamesCanonicalHudButton(
    string UiId,
    string UiPath,
    string ButtonId,
    string ButtonText,
    string TargetComponentId,
    string TargetComponentName,
    string TargetMethod,
    string HandlerScript);

/// <summary>One listed CUI HUD asset with its bounded authored markup and all
/// resolved button bindings. A listed asset may have no wired buttons yet; it
/// still renders. The panel renders one root per listed asset.</summary>
public sealed record GamesCanonicalHudAsset(
    string UiId,
    string UiName,
    string UiPath,
    string Markup,
    GamesCanonicalHudButton[] Buttons);

public sealed record GamesCanonicalEntity(
    string Id,
    string Name,
    string? Parent,
    GamesCanonicalTransform Transform,
    GamesCanonicalComponent[] Components,
    Dictionary<string, JsonElement>? Metadata);

public sealed record GamesCanonicalScene(
    string Schema,
    int Version,
    string Id,
    string Name,
    string Dimension,
    string LightingStyle,
    GamesCanonicalEntity[] Entities,
    Dictionary<string, JsonElement>? Metadata);

/// <summary>The canonical project document. MainScene is a stable scene identity,
/// never a path, so rename/move of a scene file does not break the reference.</summary>
public sealed record GamesCanonicalProject(
    string Schema,
    int Version,
    string Id,
    string Name,
    GamesCanonicalEngine Engine,
    string? MainScene,
    GamesCanonicalSceneRef[] Scenes,
    GamesCanonicalAssetRef[] Assets,
    GamesCanonicalUiRef[] Ui,
    Dictionary<string, JsonElement>? Metadata);

/// <summary>One mapping row from a canonical identity to the engine staging key
/// the editor bridge will use. <see cref="Materialized"/> is false until a real
/// UE6 editor has created and confirmed the object; this type never implies it.</summary>
public sealed record GamesCanonicalStageEntry(
    string CanonicalId,
    string Kind,
    string Path,
    string EngineObjectPath,
    string CanonicalRevision,
    bool Materialized);

public sealed record GamesCanonicalStageDocument(
    string Schema,
    int Version,
    string Adapter,
    string ProjectId,
    string CanonicalDigest,
    string EngineRevision,
    bool Materialized,
    string Note,
    GamesCanonicalStageEntry[] Map);

/// <summary>A listed canonical project. <see cref="IsValid"/> is false when a
/// v2 project file exists but cannot be opened; the card keeps its location and
/// reports the error instead of silently hiding it. Legacy version 1 manifests
/// are not listed here.</summary>
public sealed record GamesCanonicalProjectListing(
    string Root,
    string Name,
    string? Id,
    bool IsValid,
    string? Error)
{
    public override string ToString() => IsValid
        ? Name + " · " + Root
        : Name + " · unreadable: " + (Error ?? "unknown error");
}

/// <summary>The mapping table as its own derived document. It is regenerated from
/// canonical state and is never a second project database.</summary>
public sealed record GamesCanonicalMappingDocument(
    string Schema,
    int Version,
    string ProjectId,
    string CanonicalDigest,
    GamesCanonicalStageEntry[] Map);

/// <summary>An operation that the canonical store refuses because the input is
/// invalid, unsafe or would silently lose or overwrite authored state.</summary>
public sealed class GamesCanonicalException : Exception
{
    public GamesCanonicalException(string message) : base(message) { }
    public GamesCanonicalException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The canonical project/scene operations the engine-independent store
/// provides. The engine adapter and any UI consume these; no operation in this
/// interface starts an engine or writes an engine-native file.</summary>
public interface IGamesCanonicalProjectStore
{
    Task<GamesCanonicalProject> CreateAsync(string parentDirectory, string name, string dimension,
        string engineRevision, CancellationToken token);

    Task<GamesCanonicalProject> OpenProjectAsync(string projectRoot, CancellationToken token);

    Task<GamesCanonicalScene> OpenSceneAsync(string projectRoot, string scenePath, CancellationToken token);

    Task<GamesCanonicalSceneRef> AddSceneAsync(string projectRoot, string name, string dimension, CancellationToken token);

    Task<GamesCanonicalEntity> AddEntityAsync(string projectRoot, string scenePath, string name,
        string? parentEntityId, CancellationToken token);

    Task<GamesCanonicalComponent> AttachCsharpComponentAsync(string projectRoot, string scenePath,
        string entityId, string name, string scriptPath, IReadOnlyDictionary<string, JsonElement> properties,
        CancellationToken token);

    Task<GamesCanonicalEntity> RemoveComponentAsync(string projectRoot, string scenePath, string entityId,
        string componentId, CancellationToken token);

    Task<GamesCanonicalComponent> AddComponentAsync(string projectRoot, string scenePath, string entityId,
        string type, string name, string reference, CancellationToken token);

    Task<GamesCanonicalComponent> AttachBuiltInComponentAsync(string projectRoot, string scenePath, string entityId,
        string definitionId, string name, IReadOnlyDictionary<string, JsonElement>? properties, CancellationToken token);

    Task<GamesEntityTemplateResult> ApplyEntityTemplateAsync(string projectRoot, string scenePath, string templateId,
        string name, string? parentEntityId, CancellationToken token);

    Task<GamesPrefabCreationResult> CreateEntityPrefabAsync(string projectRoot, string templateId, string name,
        CancellationToken token);

    Task<GamesCanonicalEventBinding> AddEventBindingAsync(string projectRoot, string scenePath, string entityId,
        string sourceComponentId, string sourceEvent, string targetComponentId, string targetMethod,
        IReadOnlyDictionary<string, JsonElement>? arguments, CancellationToken token);

    Task<GamesCanonicalEventBinding> RemoveEventBindingAsync(string projectRoot, string scenePath, string entityId,
        string componentId, string bindingId, CancellationToken token);

    Task<GamesPrefabCreationResult> CreatePrefabFromEntityAsync(string projectRoot, string scenePath, string entityId,
        string name, CancellationToken token);

    Task<GamesCapabilityState> GetCapabilitiesAsync(string projectRoot, CancellationToken token);

    Task<GamesCapabilityState> SetCapabilityAsync(string projectRoot, string capabilityId, bool enabled, CancellationToken token);

    Task<GamesCanonicalScriptRef> CreateScriptAsync(string projectRoot, string name, string language, string? folder,
        CancellationToken token);

    Task<GamesCanonicalScriptRef> CreateVisualGraphAsync(string projectRoot, string scenePath, string entityId,
        string name, string? folder, CancellationToken token);

    Task<GamesCanonicalAssetRef> CreateAssetResourceAsync(string projectRoot, string tileId, string name,
        string? sourcePath, CancellationToken token);

    Task<string> ReadResourceAsync(string projectRoot, string relativePath, CancellationToken token);

    Task WriteResourceAsync(string projectRoot, string relativePath, string text, CancellationToken token);
    /// <summary>Refuse a stale project identity or resource revision at publication.</summary>
    Task WriteReviewedResourceAsync(string projectRoot, string projectId, string relativePath,
        string expectedText, string text, CancellationToken token);
    Task<byte[]> ReadPictureResourceAsync(string projectRoot, string projectId, string relativePath, CancellationToken token);

    Task SetPropertyAsync(string projectRoot, string scenePath, string entityId, string componentId,
        string key, JsonElement value, CancellationToken token);

    Task<GamesCanonicalEntity> SetEntityPositionAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token);

    Task<GamesCanonicalEntity> SetEntityNameAsync(string projectRoot, string scenePath, string entityId,
        string name, CancellationToken token);

    Task<GamesCanonicalEntity> SetEntityParentAsync(string projectRoot, string scenePath, string entityId,
        string? parentEntityId, CancellationToken token);

    Task<GamesCanonicalEntity> SetEntityRotationAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token);

    Task<GamesCanonicalEntity> SetEntityScaleAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token);

    Task<GamesCanonicalAssetRef> ImportAssetAsync(string projectRoot, string sourceFile, string name,
        string kind, CancellationToken token);

    Task<GamesCanonicalStageDocument> StageAsync(string projectRoot, CancellationToken token);

    Task<IReadOnlyList<GamesCanonicalProjectListing>> ListAsync(string parentDirectory, CancellationToken token);

    Task<GamesCanonicalProjectListing?> DescribeAsync(string projectRoot, CancellationToken token);

    Task<GamesCanonicalHudButton> AddHudButtonAsync(string projectRoot, CancellationToken token);

    Task<GamesCanonicalHudButton?> GetHudButtonAsync(string projectRoot, CancellationToken token);

    Task<IReadOnlyList<GamesCanonicalHudButton>> GetHudButtonsAsync(string projectRoot, CancellationToken token);

    Task<IReadOnlyList<GamesCanonicalHudAsset>> GetHudAssetsAsync(string projectRoot, CancellationToken token);

    Task<string?> ReadHudMarkupAsync(string projectRoot, CancellationToken token);
}
