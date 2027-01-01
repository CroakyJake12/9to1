using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Haven.Application.Automations;
using Haven.Application.Games;
using Haven.Infrastructure.Games.Unreal;
using Haven.SceneGraph;
using static Haven.Application.Games.GamesProjectPaths;

namespace Haven.Infrastructure.Games;

/// <summary>File-backed store for the engine-independent canonical games format.
/// It owns only 9to1 authored state: .9to1game, .scene, imported assets and the
/// derived GFA staging map. It never starts an engine, editor or compiler.</summary>
public sealed class GamesCanonicalProjectStore : IGamesCanonicalProjectStore
{
    private readonly Func<CancellationToken, Task>? _authorizeWrite;

    public GamesCanonicalProjectStore() { }

    public GamesCanonicalProjectStore(Func<CancellationToken, Task> authorizeWrite) =>
        _authorizeWrite = authorizeWrite ?? throw new ArgumentNullException(nameof(authorizeWrite));

    private async Task DemandWriteAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_authorizeWrite is not null) await _authorizeWrite(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private const string ScenesFolder = "scenes";
    private const string AssetsFolder = "assets";
    private const string ScriptsFolder = "scripts";
    private const string UiFolder = "ui";
    private const string StagingFolder = ".9to1/staging/ue6";
    private const int MaximumAssetBytes = 64 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 24
    };

    public async Task<GamesCanonicalProject> CreateAsync(string parentDirectory, string name, string dimension,
        string engineRevision, CancellationToken token)
    {
        ValidateName(name);
        ValidateDimension(dimension);
        ValidateRevision(engineRevision);
        if (!GameEngineFoundation.IsQualifiedRevision(engineRevision))
            throw new GamesCanonicalException("Choose the qualified UE6 revision for new projects.");
        var parent = RequireDirectory(parentDirectory, "The destination folder does not exist. Choose an existing folder.");
        if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("The destination folder is a link. Choose a regular folder inside the project location.");

        var root = Path.Combine(parent, name);
        if (Directory.Exists(root) || File.Exists(root))
            throw new GamesCanonicalException("A folder named " + name + " already exists in the destination. Choose another name.");

        var projectId = Guid.NewGuid().ToString("N");
        var sceneId = Guid.NewGuid().ToString("N");
        var entityId = Guid.NewGuid().ToString("N");
        var scenePath = ScenesFolder + "/main.scene";
        var scene = new GamesCanonicalScene(
            GamesCanonicalFormat.SceneSchema, GamesCanonicalFormat.SceneVersion, sceneId, "Main", dimension,
            GamesCanonicalFormat.InWorld,
            [
                new GamesCanonicalEntity(entityId, "Root", null, Identity(), [], null)
            ],
            null);
        var project = new GamesCanonicalProject(
            GamesCanonicalFormat.ProjectSchema, GamesCanonicalFormat.ProjectVersion, projectId, name,
            new GamesCanonicalEngine(GamesCanonicalFormat.EngineKind, engineRevision, GamesCanonicalFormat.EngineAdapter),
            sceneId,
            [new GamesCanonicalSceneRef(sceneId, "Main", scenePath, dimension)],
            [], [], null);

        // Publish the complete directory with a non-replacing rename. If another
        // creator wins the name, only our private sibling is ever cleaned up.
        var scratch = Path.Combine(parent, ".9to1-new-" + Guid.NewGuid().ToString("N"));
        var created = false;
        try
        {
            token.ThrowIfCancellationRequested();
            DemandUnlinkedPath(scratch);
            EnsureDirectory(scratch);
            created = true;
            foreach (var folder in new[] { ScenesFolder, AssetsFolder, ScriptsFolder, UiFolder })
            {
                token.ThrowIfCancellationRequested();
                EnsureDirectory(Path.Combine(scratch, folder));
            }
            // The scene is durable before the project entry references it.
            await WriteAtomicAsync(Path.Combine(scratch, scenePath), Serialize(scene), token).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(scratch, GamesCanonicalFormat.ProjectFileName), Serialize(project), token).ConfigureAwait(false);
            await DemandWriteAsync(token).ConfigureAwait(false);
            DemandUnlinkedPath(root);
            DemandUnlinkedPath(scratch);
            Directory.Move(scratch, root);
            return project;
        }
        catch (OperationCanceledException)
        {
            if (created) TryDeleteDirectory(scratch);
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (created) TryDeleteDirectory(scratch);
            throw new GamesCanonicalException("Games could not create the canonical project in " + root +
                ". No new project was registered. " + error.Message, error);
        }
    }

    public async Task<GamesCanonicalProject> OpenProjectAsync(string projectRoot, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var projectPath = Path.Combine(root, GamesCanonicalFormat.ProjectFileName);
        var project = ParseProject(await ReadTextBoundedAsync(projectPath, GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false));
        ValidateProject(project);
        foreach (var sceneRef in project.Scenes)
        {
            token.ThrowIfCancellationRequested();
            var scene = ParseScene(await ReadTextBoundedAsync(Path.Combine(root, sceneRef.Path),
                GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false));
            ValidateScene(scene);
            if (!string.Equals(scene.Id, sceneRef.Id, StringComparison.Ordinal)
                || !string.Equals(scene.Name, sceneRef.Name, StringComparison.Ordinal)
                || !string.Equals(scene.Dimension, sceneRef.Dimension, StringComparison.Ordinal))
                throw new GamesCanonicalException("Scene " + sceneRef.Path + " does not match its project entry " + sceneRef.Id +
                    ". The project manifest and the scene file disagree.");
        }
        return project;
    }

    public async Task<GamesCanonicalScene> OpenSceneAsync(string projectRoot, string scenePath, CancellationToken token)
    {
        var project = await OpenProjectAsync(projectRoot, token).ConfigureAwait(false);
        var relative = ValidateScenePath(scenePath);
        var sceneRef = project.Scenes.FirstOrDefault(scene => string.Equals(scene.Path, relative, StringComparison.Ordinal))
            ?? throw new GamesCanonicalException("The scene " + relative + " is not part of this project. Open a scene listed in project.9to1game.");
        var scene = ParseScene(await ReadTextBoundedAsync(Path.Combine(projectRoot, sceneRef.Path),
            GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false));
        ValidateScene(scene);
        if (!string.Equals(scene.Id, sceneRef.Id, StringComparison.Ordinal))
            throw new GamesCanonicalException("The scene file identity changed since the project was saved. Reload the project before editing.");
        return scene;
    }

    public async Task<GamesCanonicalSceneRef> AddSceneAsync(string projectRoot, string name, string dimension, CancellationToken token)
    {
        ValidateName(name);
        ValidateDimension(dimension);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.Any(scene => string.Equals(scene.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("This project already has a scene named " + name + ". Choose another scene name.");
        if (project.Scenes.Length >= GamesCanonicalFormat.MaximumScenes)
            throw new GamesCanonicalException("This project has reached the " + GamesCanonicalFormat.MaximumScenes + " scene limit.");

        var relative = UniquePath(root, ScenesFolder, Slug(name), GamesCanonicalFormat.SceneExtension);
        var sceneId = Guid.NewGuid().ToString("N");
        var entityId = Guid.NewGuid().ToString("N");
        var scene = new GamesCanonicalScene(
            GamesCanonicalFormat.SceneSchema, GamesCanonicalFormat.SceneVersion, sceneId, name, dimension,
            GamesCanonicalFormat.InWorld,
            [
                new GamesCanonicalEntity(entityId, "Root", null, Identity(), [], null)
            ],
            null);
        var sceneRef = new GamesCanonicalSceneRef(sceneId, name, relative, dimension);
        var updated = project with { Scenes = [.. project.Scenes, sceneRef] };
        ValidateProject(updated);
        var sceneAbsolute = Path.Combine(root, relative);
        var wroteScene = false;
        try
        {
            await WriteNewAsync(sceneAbsolute, Serialize(scene), token).ConfigureAwait(false);
            wroteScene = true;
            await CommitProjectAsync(root, project, updated, token).ConfigureAwait(false);
            return sceneRef;
        }
        catch (OperationCanceledException)
        {
            if (wroteScene) DeleteOwnDraft(sceneAbsolute, Serialize(scene));
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (wroteScene) DeleteOwnDraft(sceneAbsolute, Serialize(scene));
            throw new GamesCanonicalException("Could not add scene " + name + ". The project was not changed. " + error.Message, error);
        }
    }

    // Scene commands from independent tabs must compare the reviewed scene at
    // publication time. An undo never rewinds the rest of a project.
    private static readonly SemaphoreSlim SceneWrites = new(1, 1);

    private sealed record SceneChange(string Path, GamesCanonicalScene Before, GamesCanonicalScene After);

    private async Task CommitProjectAsync(string root, GamesCanonicalProject expected, GamesCanonicalProject updated,
        CancellationToken token, SceneChange? scene = null)
    {
        var manifest = Path.Combine(root, GamesCanonicalFormat.ProjectFileName);
        var suffix = ".9to1-save-" + Guid.NewGuid().ToString("N");
        var next = manifest + suffix;
        var path = scene is null ? null : Path.Combine(root, ValidateScenePath(scene.Path));
        var sceneNext = path + suffix;
        var backup = sceneNext + ".previous";
        var manifestBytes = Utf8.GetBytes(Serialize(updated));
        var sceneBytes = scene is null ? null : Utf8.GetBytes(Serialize(scene.After));
        if (manifestBytes.Length > GamesCanonicalFormat.MaximumDocumentBytes ||
            sceneBytes?.Length > GamesCanonicalFormat.MaximumDocumentBytes)
            throw new GamesCanonicalException("This edit would exceed the project document limit.");

        await SceneWrites.WaitAsync(token).ConfigureAwait(false);
        var manifestReady = false;
        var sceneReady = false;
        try
        {
            await CreateBytesAsync(next, manifestBytes, token).ConfigureAwait(false);
            manifestReady = true;
            if (sceneBytes is not null)
            {
                await CreateBytesAsync(sceneNext, sceneBytes, token).ConfigureAwait(false);
                sceneReady = true;
            }
            await DemandWriteAsync(token).ConfigureAwait(false);
            if (Serialize(await OpenProjectAsync(root, token).ConfigureAwait(false)) != Serialize(expected))
                throw new GamesCanonicalException("The project changed. Reopen it to review the current version.");
            if (scene is not null && Serialize(await OpenSceneAsync(root, scene.Path, token).ConfigureAwait(false))
                != Serialize(scene.Before))
                throw new GamesCanonicalException("The scene changed. Reopen it to review the current version.");
            DemandUnlinkedPath(manifest);
            DemandUnlinkedPath(next);
            token.ThrowIfCancellationRequested();
            if (path is not null)
            {
                DemandUnlinkedPath(path);
                DemandUnlinkedPath(sceneNext);
                DemandUnlinkedPath(backup);
                File.Replace(sceneNext, path, backup);
                sceneReady = false;
            }
            try
            {
                File.Move(next, manifest, overwrite: true);
                manifestReady = false;
            }
            catch
            {
                if (path is not null)
                {
                    DemandUnlinkedPath(path);
                    DemandUnlinkedPath(backup);
                    if (new FileInfo(path).Length != sceneBytes!.Length || !File.ReadAllBytes(path).SequenceEqual(sceneBytes))
                        throw new GamesCanonicalException("The scene changed during recovery. The previous scene is at " + backup);
                    File.Move(backup, path, overwrite: true);
                }
                throw;
            }
            if (path is not null) TryDeleteFile(backup);
        }
        finally
        {
            if (manifestReady) TryDeleteFile(next);
            if (sceneReady) TryDeleteFile(sceneNext);
            SceneWrites.Release();
        }
    }

    public async Task ApplySceneRevisionAsync(string projectRoot, string scenePath, GamesCanonicalScene expected,
        GamesCanonicalScene revision, CancellationToken token, Func<CancellationToken, Task>? admit = null)
    {
        var root = RequireDirectory(projectRoot, "The project folder is unavailable.");
        var relative = ValidateScenePath(scenePath);
        if (expected.Id != revision.Id || expected.Name != revision.Name || expected.Dimension != revision.Dimension)
            throw new GamesCanonicalException("This edit belongs to a different scene.");
        ValidateScene(revision);
        var baseline = Serialize(expected);
        var bytes = Utf8.GetBytes(Serialize(revision));
        if (bytes.Length > GamesCanonicalFormat.MaximumDocumentBytes)
            throw new GamesCanonicalException("This edit would exceed the scene size limit.");

        await SceneWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await WriteAtomicBytesAsync(Path.Combine(root, relative), bytes, token, async () =>
            {
                if (admit is not null) await admit(token).ConfigureAwait(false);
                var current = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
                if (!string.Equals(Serialize(current), baseline, StringComparison.Ordinal))
                    throw new GamesCanonicalException("This scene changed. Reopen the project to read the latest version.");
            }).ConfigureAwait(false);
        }
        finally { SceneWrites.Release(); }
    }

    public async Task<GamesCanonicalEntity> AddEntityAsync(string projectRoot, string scenePath, string name,
        string? parentEntityId, CancellationToken token)
    {
        ValidateName(name);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        var sceneRef = project.Scenes.FirstOrDefault(scene => string.Equals(scene.Path, relative, StringComparison.Ordinal))
            ?? throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        if (parentEntityId is not null && scene.Entities.All(entity => entity.Id != parentEntityId))
            throw new GamesCanonicalException("The parent entity " + parentEntityId + " does not exist in " + relative + ".");
        if (scene.Entities.Length >= GamesCanonicalFormat.MaximumEntities)
            throw new GamesCanonicalException("This scene has reached the " + GamesCanonicalFormat.MaximumEntities + " entity limit.");

        var entity = new GamesCanonicalEntity(Guid.NewGuid().ToString("N"), name, parentEntityId, Identity(), [], null);
        var updated = scene with { Entities = [.. scene.Entities, entity] };
        ValidateScene(updated);
        await ApplySceneRevisionAsync(root, relative, scene, updated, token).ConfigureAwait(false);
        return entity;
    }

    /// <summary>Renames one entity in its scene file while keeping its stable
    /// canonical entity id, parent, transform and components unchanged. Names are
    /// validated (1..80 chars, unsafe characters refused) and must be unique in
    /// the scene (case-insensitive). Writes atomically; other scenes are untouched.</summary>
    public async Task<GamesCanonicalEntity> SetEntityNameAsync(string projectRoot, string scenePath, string entityId,
        string newName, CancellationToken token)
    {
        var name = newName?.Trim() ?? "";
        ValidateName(name);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        if (scene.Entities.Any(item => item.Id != entityId
            && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("An entity named " + name + " already exists in " + relative + ".");
        if (string.Equals(entity.Name, name, StringComparison.Ordinal)) return entity;
        var updated = entity with { Name = name };
        var updatedScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updated : item).ToArray()
        };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return updated;
    }

    /// <summary>Changes one entity's parent within the same scene (null makes it a
    /// scene root) while keeping its stable id, name, transform and all components.
    /// An unknown parent (including an entity from another scene), self-parenting
    /// or a cycle (an entity under one of its descendants) is refused. Writes the
    /// scene atomically; other scenes are untouched.</summary>
    public async Task<GamesCanonicalEntity> SetEntityParentAsync(string projectRoot, string scenePath, string entityId,
        string? parentEntityId, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        if (parentEntityId is not null)
        {
            if (string.Equals(parentEntityId, entityId, StringComparison.Ordinal))
                throw new GamesCanonicalException("Entity " + entity.Name + " cannot be its own parent.");
            var parent = scene.Entities.FirstOrDefault(item => item.Id == parentEntityId)
                ?? throw new GamesCanonicalException("The parent entity " + parentEntityId +
                    " does not exist in " + relative + ". Parents must be in the same scene.");
            var cursor = parent;
            while (cursor is not null)
            {
                if (string.Equals(cursor.Id, entityId, StringComparison.Ordinal))
                    throw new GamesCanonicalException("Reparenting " + entity.Name + " under " + parent.Name +
                        " would create a cycle in the scene hierarchy.");
                cursor = cursor.Parent is null ? null :
                    scene.Entities.FirstOrDefault(item => item.Id == cursor.Parent);
            }
        }
        if (string.Equals(entity.Parent, parentEntityId, StringComparison.Ordinal)) return entity;
        var updated = entity with { Parent = parentEntityId };
        var updatedScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updated : item).ToArray()
        };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return updated;
    }

    /// <summary>Edits one entity's canonical transform position (X, Y, Z) in its
    /// scene file and writes the scene atomically. Values must be finite within
    /// ±1,000,000 like every transform read; no engine object, viewport or
    /// Play state is touched.</summary>
    public Task<GamesCanonicalEntity> SetEntityPositionAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token) =>
        SetEntityTransformVectorAsync(projectRoot, scenePath, entityId, x, y, z, "position",
            (transform, vector) => transform with { Position = vector }, token);

    /// <summary>Edits one entity's canonical transform rotation (X, Y, Z) in its
    /// scene file and writes the scene atomically. Values must be finite within
    /// ±1,000,000; position and scale are preserved. No engine object, viewport
    /// or Play state is touched.</summary>
    public Task<GamesCanonicalEntity> SetEntityRotationAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token) =>
        SetEntityTransformVectorAsync(projectRoot, scenePath, entityId, x, y, z, "rotation",
            (transform, vector) => transform with { Rotation = vector }, token);

    /// <summary>Edits one entity's canonical transform scale (X, Y, Z) in its
    /// scene file and writes the scene atomically. Values must be finite within
    /// ±1,000,000; position and rotation are preserved. No engine object,
    /// viewport or Play state is touched.</summary>
    public Task<GamesCanonicalEntity> SetEntityScaleAsync(string projectRoot, string scenePath, string entityId,
        double x, double y, double z, CancellationToken token) =>
        SetEntityTransformVectorAsync(projectRoot, scenePath, entityId, x, y, z, "scale",
            (transform, vector) => transform with { Scale = vector }, token);

    private async Task<GamesCanonicalEntity> SetEntityTransformVectorAsync(string projectRoot, string scenePath,
        string entityId, double x, double y, double z, string field,
        Func<GamesCanonicalTransform, double[], GamesCanonicalTransform> update, CancellationToken token)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)
            || Math.Abs(x) > 1_000_000d || Math.Abs(y) > 1_000_000d || Math.Abs(z) > 1_000_000d)
            throw new GamesCanonicalException("Transform " + field + " X, Y and Z must be finite numbers within ±1000000.");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var current = field switch
        {
            "position" => entity.Transform.Position,
            "rotation" => entity.Transform.Rotation,
            _ => entity.Transform.Scale
        };
        if (current.Length == 3 && current[0] == x && current[1] == y && current[2] == z)
            return entity;
        var updated = entity with { Transform = update(entity.Transform, [x, y, z]) };
        var updatedScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updated : item).ToArray()
        };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return updated;
    }

    /// <summary>Removes one component from one entity in its scene file while
    /// keeping the entity's stable id, name, parent, transform and all remaining
    /// components unchanged. A component referenced by CUI HUD bindings is refused
    /// with a clear error so scene wiring cannot be silently broken. Atomic write;
    /// other scenes are untouched.</summary>
    public async Task<GamesCanonicalEntity> RemoveComponentAsync(string projectRoot, string scenePath,
        string entityId, string componentId, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var component = entity.Components.FirstOrDefault(item => item.Id == componentId)
            ?? throw new GamesCanonicalException("The component " + componentId + " does not exist on entity " +
                entity.Name + " in " + relative + ".");
        var boundHud = scene.Entities.SelectMany(item => item.Components)
            .FirstOrDefault(item => item.Type == "cui" && item.Bindings is not null
                && item.Bindings.Any(binding => string.Equals(binding.TargetComponentId, componentId, StringComparison.Ordinal)));
        if (boundHud is not null)
            throw new GamesCanonicalException("Component " + component.Name + " is referenced by HUD " + boundHud.Name +
                " wiring; remove the HUD binding or HUD component before removing it.");
        var updatedEntity = entity with
        {
            Components = entity.Components.Where(item => item.Id != componentId).ToArray()
        };
        var updatedScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray()
        };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return updatedEntity;
    }

    /// <summary>Adds one registered authoring component ("csharp" or "cui") to
    /// one entity with a fresh stable id. The component name must be a valid
    /// identifier that is unique on the entity. A "csharp" reference is a
    /// scripts/*.cs path: an existing script is reused and a missing script gets
    /// the canonical starter template. A "cui" reference must be an existing UI
    /// asset listed in project.9to1game and valid CUI. The entity id, name,
    /// parent, transform and other components are preserved; only the one .scene
    /// file is written atomically; other entities and scenes are untouched.</summary>
    public async Task<GamesCanonicalComponent> AddComponentAsync(string projectRoot, string scenePath,
        string entityId, string type, string name, string reference, CancellationToken token)
    {
        var normalizedType = type?.Trim() ?? "";
        if (normalizedType is not ("csharp" or "cui"))
            throw new GamesCanonicalException("Component type '" + normalizedType +
                "' is not supported. Supported authoring component types are csharp and cui.");
        name = name?.Trim() ?? "";
        reference = reference?.Trim() ?? "";
        ValidateIdentifier(name, "component name");
        if (reference.Length == 0)
            throw new GamesCanonicalException(normalizedType == "csharp"
                ? "Enter a C# script path under scripts/ ending in .cs (for example scripts/Spinner.cs)."
                : "Enter an existing UI resource path under ui/ ending in .cui (for example ui/main.cui).");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var scriptReference = normalizedType == "csharp" ? ValidateScriptPath(reference) : null;
        var uiReference = normalizedType == "cui" ? ValidateUiPath(reference) : null;
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        if (uiReference is not null)
        {
            if (project.Ui.All(ui => !string.Equals(ui.Path, uiReference, StringComparison.Ordinal)))
                throw new GamesCanonicalException("The UI resource " + uiReference +
                    " is not listed in project.9to1game. A CUI component must reference an existing listed UI asset; " +
                    "Add HUD button creates the starter ui/main.cui.");
            var uiAbsolute = Path.Combine(root, uiReference);
            if (!File.Exists(uiAbsolute))
                throw new GamesCanonicalException("The UI resource " + uiReference + " does not exist in this project.");
            if ((File.GetAttributes(uiAbsolute) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("The UI resource " + uiReference +
                    " is a link. Games does not attach a linked UI resource.");
            var markup = await ReadTextBoundedAsync(uiAbsolute, GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            try { GamesHudHostContract.ReadButtons(markup); }
            catch (GamesHudWiringException error)
            {
                throw new GamesCanonicalException("The UI resource " + uiReference + " is not valid CUI: " + error.Message, error);
            }
        }
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        if (entity.Components.Length >= GamesCanonicalFormat.MaximumComponentsPerEntity)
            throw new GamesCanonicalException("This entity has reached the " + GamesCanonicalFormat.MaximumComponentsPerEntity + " component limit.");
        if (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("Entity " + entity.Name + " already has a component named " + name + ". Choose another name.");

        if (uiReference is not null)
        {
            var hud = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "cui", name, null, uiReference, null, null);
            var updatedHudEntity = entity with { Components = [.. entity.Components, hud] };
            var updatedScene = scene with
            {
                Entities = scene.Entities.Select(item => item.Id == entityId ? updatedHudEntity : item).ToArray()
            };
            ValidateScene(updatedScene);
            await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
            return hud;
        }

        var script = scriptReference!;
        var scriptAbsolute = Path.Combine(root, script);
        var updatedComponentEntity = entity;
        GamesCanonicalComponent component;
        if (File.Exists(scriptAbsolute))
        {
            if ((File.GetAttributes(scriptAbsolute) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("The C# script " + script + " is a link. Games does not attach a linked script.");
            var existingSource = await ReadTextBoundedAsync(scriptAbsolute, GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            component = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "csharp", name, script, null, null, null)
            { Methods = DetectPublicParameterlessMethods(existingSource) };
            var updatedExistingEntity = entity with { Components = [.. entity.Components, component] };
            var updatedExistingScene = scene with
            {
                Entities = scene.Entities.Select(item => item.Id == entityId ? updatedExistingEntity : item).ToArray()
            };
            ValidateScene(updatedExistingScene);
            await ApplySceneRevisionAsync(root, relative, scene, updatedExistingScene, token).ConfigureAwait(false);
            return component;
        }
        var scriptClassName = Path.GetFileNameWithoutExtension(script);
        ValidateIdentifier(scriptClassName, "C# script class name");
        var template = CsharpTemplate(scriptClassName, new Dictionary<string, JsonElement>());
        component = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "csharp", name, script, null, null, null)
        { Methods = DetectPublicParameterlessMethods(template) };
        updatedComponentEntity = entity with { Components = [.. entity.Components, component] };
        var updatedNewScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updatedComponentEntity : item).ToArray()
        };
        ValidateScene(updatedNewScene);
        var createdScript = false;
        try
        {
            await WriteNewAsync(scriptAbsolute, template, token).ConfigureAwait(false);
            createdScript = true;
            await ApplySceneRevisionAsync(root, relative, scene, updatedNewScene, token).ConfigureAwait(false);
            return component;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (createdScript) TryDeleteFile(scriptAbsolute);
            throw new GamesCanonicalException("Could not add the C# component " + name + ". The scene was not changed. " + error.Message, error);
        }
    }

    private static string[]? DetectPublicParameterlessMethods(string source)
    {
        var methods = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(source, @"\bpublic\s+void\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*\)"))
        {
            var name = match.Groups[1].Value;
            if (name.Length > 64 || !seen.Add(name)) continue;
            methods.Add(name);
            if (methods.Count == 64) break;
        }
        return methods.Count == 0 ? null : methods.ToArray();
    }

    public async Task<GamesCanonicalComponent> AttachCsharpComponentAsync(string projectRoot, string scenePath,
        string entityId, string name, string scriptPath, IReadOnlyDictionary<string, JsonElement> properties,
        CancellationToken token)
    {
        ValidateIdentifier(name, "component name");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var script = ValidateScriptPath(scriptPath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        if (entity.Components.Length >= GamesCanonicalFormat.MaximumComponentsPerEntity)
            throw new GamesCanonicalException("This entity has reached the " + GamesCanonicalFormat.MaximumComponentsPerEntity + " component limit.");
        if (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("Entity " + entity.Name + " already has a component named " + name + ". Choose another name.");

        var exposed = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in properties)
        {
            ValidateIdentifier(key, "property name");
            ValidatePropertyValue(value);
            exposed[key] = value.Clone();
        }
        if (exposed.Count > GamesCanonicalFormat.MaximumPropertiesPerComponent)
            throw new GamesCanonicalException("A component can expose at most " + GamesCanonicalFormat.MaximumPropertiesPerComponent + " properties.");

        var component = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "csharp", name, script, null,
            exposed.Count == 0 ? null : exposed, null) { Methods = ["OnSpinClicked"] };
        var updatedEntity = entity with { Components = [.. entity.Components, component] };
        var updated = scene with { Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray() };
        ValidateScene(updated);

        var scriptAbsolute = Path.Combine(root, script);
        var createdScript = false;
        try
        {
            if (!File.Exists(scriptAbsolute))
            {
                var className = Path.GetFileNameWithoutExtension(script);
                ValidateIdentifier(className, "C# script class name");
                await WriteNewAsync(scriptAbsolute, CsharpTemplate(className, exposed), token).ConfigureAwait(false);
                createdScript = true;
            }
            else if ((File.GetAttributes(scriptAbsolute) & FileAttributes.ReparsePoint) != 0)
            {
                throw new GamesCanonicalException("The C# script " + script + " is a link. Games does not attach a linked script.");
            }
            await ApplySceneRevisionAsync(root, relative, scene, updated, token).ConfigureAwait(false);
            return component;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (createdScript) TryDeleteFile(scriptAbsolute);
            throw new GamesCanonicalException("Could not attach the C# component " + name + ". The scene was not changed. " + error.Message, error);
        }
    }

    public async Task SetPropertyAsync(string projectRoot, string scenePath, string entityId, string componentId,
        string key, JsonElement value, CancellationToken token)
    {
        ValidateIdentifier(key, "property name");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var component = entity.Components.FirstOrDefault(item => item.Id == componentId)
            ?? throw new GamesCanonicalException("The component " + componentId + " does not exist on entity " + entity.Name + ".");
        if (string.Equals(component.Type, "component", StringComparison.Ordinal))
        {
            var definition = SharedRegistry.Resolve(component.Definition ?? "", component.DefinitionVersion)
                ?? throw new GamesCanonicalException("Component " + component.Name + " references an unregistered definition.");
            var property = definition.Properties.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.Ordinal))
                ?? throw new GamesCanonicalException("Component " + definition.DisplayName + " does not expose property '" + key + "'.");
            if (!property.Editable) throw new GamesCanonicalException("Property " + key + " is read-only runtime state on " + definition.DisplayName + ".");
            if (value.GetRawText().Length > GamesCanonicalFormat.MaximumPropertyValueBytes)
                throw new GamesCanonicalException("The property value exceeds the " + GamesCanonicalFormat.MaximumPropertyValueBytes + " byte limit.");
            var propertyError = SceneGraphValueValidator.Validate(property.Type, value, definition.DisplayName + "." + key);
            if (propertyError is not null) throw new GamesCanonicalException(propertyError);
        }
        else
        {
            ValidatePropertyValue(value);
            if (!string.Equals(component.Type, "csharp", StringComparison.Ordinal))
                throw new GamesCanonicalException("Only a C# or shared Scene Graph component exposes editable properties. " + component.Name + " is a " + component.Type + " component.");
        }
        var properties = component.Properties is null
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(component.Properties, StringComparer.Ordinal);
        if (!properties.ContainsKey(key) && properties.Count >= GamesCanonicalFormat.MaximumPropertiesPerComponent)
            throw new GamesCanonicalException("This component already has " + GamesCanonicalFormat.MaximumPropertiesPerComponent + " exposed properties.");
        properties[key] = value.Clone();
        var updatedComponent = component with { Properties = properties };
        var updatedEntity = entity with { Components = entity.Components.Select(item => item.Id == componentId ? updatedComponent : item).ToArray() };
        var updated = scene with { Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray() };
        ValidateScene(updated);
        await ApplySceneRevisionAsync(root, relative, scene, updated, token).ConfigureAwait(false);
    }

    public async Task<GamesCanonicalAssetRef> ImportAssetAsync(string projectRoot, string sourceFile, string name,
        string kind, CancellationToken token)
    {
        ValidateDisplayName(name, "asset name");
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || !kind.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            throw new GamesCanonicalException("Choose an asset kind made of letters, digits, '-' or '_' (for example texture, mesh, audio or material).");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var source = Path.GetFullPath(sourceFile);
        if (!File.Exists(source))
            throw new GamesCanonicalException("The asset to import does not exist: " + sourceFile + ".");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("Choose an asset file that is not a link.");
        byte[] bytes;
        try
        {
            bytes = await ReadBoundedAsync(source, MaximumAssetBytes, token).ConfigureAwait(false);
        }
        catch (GamesCanonicalException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new GamesCanonicalException("The asset could not be read: " + error.Message, error);
        }
        if (bytes.LongLength > MaximumAssetBytes)
            throw new GamesCanonicalException("The asset is larger than the 64 MiB import limit.");

        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        var extension = Path.GetExtension(source);
        if (extension.Length > 16 || extension.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '.'))
            extension = "";
        var relative = UniquePath(root, AssetsFolder, Slug(name), extension);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var asset = new GamesCanonicalAssetRef(Guid.NewGuid().ToString("N"), name, relative, kind, hash);
        var updated = project with { Assets = [.. project.Assets, asset] };
        ValidateProject(updated);

        var absolute = Path.Combine(root, relative);
        var wroteAsset = false;
        try
        {
            await WriteNewBytesAsync(absolute, bytes, token).ConfigureAwait(false);
            wroteAsset = true;
            await CommitProjectAsync(root, project, updated, token).ConfigureAwait(false);
            return asset;
        }
        catch (OperationCanceledException)
        {
            if (wroteAsset) TryDeleteFile(absolute);
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (wroteAsset) TryDeleteFile(absolute);
            throw new GamesCanonicalException("Could not import asset " + name + ". The project was not changed. " + error.Message, error);
        }
    }

    public async Task<GamesCanonicalStageDocument> StageAsync(string projectRoot, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        var entries = new List<GamesCanonicalStageEntry>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var projectBytes = await ReadBoundedAsync(Path.Combine(root, GamesCanonicalFormat.ProjectFileName),
            GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
        if (Serialize(ParseProject(Utf8.GetString(projectBytes))) != Serialize(project))
            throw new GamesCanonicalException("The project changed during staging. Reload it before continuing.");
        AppendDigest(digest, GamesCanonicalFormat.ProjectFileName, projectBytes);
        foreach (var asset in project.Assets.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            var bytes = await ReadBoundedAsync(Path.Combine(root, asset.Path), MaximumAssetBytes, token).ConfigureAwait(false);
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(asset.Sha256, actual, StringComparison.OrdinalIgnoreCase))
                throw new GamesCanonicalException("Asset " + asset.Path + " changed on disk. Review it before staging.");
            AppendDigest(digest, asset.Path, bytes);
            entries.Add(new GamesCanonicalStageEntry(asset.Id, "asset", asset.Path,
                "/Game/9to1/Assets/" + asset.Id, "sha256:" + actual, false));
        }
        foreach (var ui in project.Ui.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            var bytes = await ReadBoundedAsync(Path.Combine(root, ui.Path), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            AppendDigest(digest, ui.Path, bytes);
            entries.Add(new GamesCanonicalStageEntry(ui.Id, "ui", ui.Path,
                "/Game/9to1/Ui/" + ui.Id, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)), false));
        }
        var scripts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var sceneRef in project.Scenes.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            var bytes = await ReadBoundedAsync(Path.Combine(root, sceneRef.Path), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            AppendDigest(digest, sceneRef.Path, bytes);
            var sceneRevision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            entries.Add(new GamesCanonicalStageEntry(sceneRef.Id, "scene", sceneRef.Path,
                "/Game/9to1/Scenes/" + sceneRef.Id, sceneRevision, false));
            var scene = ParseScene(Utf8.GetString(bytes));
            ValidateScene(scene);
            if (scene.Id != sceneRef.Id || scene.Name != sceneRef.Name || scene.Dimension != sceneRef.Dimension)
                throw new GamesCanonicalException("Scene " + sceneRef.Path + " changed during staging. Reload the project.");
            foreach (var entity in scene.Entities)
            {
                entries.Add(new GamesCanonicalStageEntry(entity.Id, "entity", sceneRef.Path,
                    "/Game/9to1/Scenes/" + sceneRef.Id + "#entity/" + entity.Id, sceneRevision, false));
                foreach (var component in entity.Components)
                {
                    if (component.Type == "csharp" && component.Script is { } script)
                        scripts.Add(ValidateScriptPath(script));
                    entries.Add(new GamesCanonicalStageEntry(component.Id, "component", sceneRef.Path,
                        "/Game/9to1/Scenes/" + sceneRef.Id + "#entity/" + entity.Id + "/component/" + component.Id,
                        sceneRevision, false));
                }
            }
        }
        foreach (var script in scripts)
        {
            var bytes = await ReadBoundedAsync(Path.Combine(root, script), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            AppendDigest(digest, script, bytes);
        }

        var canonicalDigest = Convert.ToHexStringLower(digest.GetHashAndReset());
        var map = entries
            .OrderBy(entry => entry.Kind, StringComparer.Ordinal)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .ThenBy(entry => entry.CanonicalId, StringComparer.Ordinal)
            .ToArray();
        var stage = new GamesCanonicalStageDocument(
            GamesCanonicalFormat.StageSchema, GamesCanonicalFormat.StageVersion, GamesCanonicalFormat.EngineAdapter,
            project.Id, canonicalDigest, project.Engine.Revision, false,
            "This is 9to1's derived staging representation for the UE6 editor bridge. It contains no UE6-native file. " +
            "engineObjectPath values are 9to1 staging keys; no engine object exists until the editor bridge creates it, and nothing here is engine-verified.",
            map);
        var mapping = new GamesCanonicalMappingDocument(
            GamesCanonicalFormat.MappingSchema, GamesCanonicalFormat.StageVersion, project.Id, canonicalDigest, map);

        var stagingRoot = Path.Combine(root, StagingFolder);
        try
        {
            EnsureDirectory(stagingRoot);
            await WriteAtomicAsync(Path.Combine(stagingRoot, "mapping.json"), Serialize(mapping), token).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(stagingRoot, "stage.json"), Serialize(stage), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            throw new GamesCanonicalException("Could not write the derived staging map. Canonical project files were not changed. " + error.Message, error);
        }
        return stage;
    }

    public async Task<GamesCanonicalHudButton?> GetHudButtonAsync(string projectRoot, CancellationToken token) =>
        (await GetHudButtonsAsync(projectRoot, token).ConfigureAwait(false)).FirstOrDefault();

    public async Task<IReadOnlyList<GamesCanonicalHudButton>> GetHudButtonsAsync(string projectRoot, CancellationToken token) =>
        (await GetHudAssetsAsync(projectRoot, token).ConfigureAwait(false))
            .SelectMany(asset => asset.Buttons).ToArray();

    /// <summary>Reads every listed CUI HUD asset in project.9to1game, validates
    /// each CUI document and resolves every button binding across the scene's CUI
    /// components. Returns one HUD asset per listed UI file (even without wired
    /// buttons) in path order. A CUI component may reference only a listed UI
    /// asset; duplicate button events on one UI asset and more than 256 total
    /// bindings are refused.</summary>
    public async Task<IReadOnlyList<GamesCanonicalHudAsset>> GetHudAssetsAsync(string projectRoot, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        var parsed = new Dictionary<string, (GamesCanonicalUiRef Ui, string Markup, IReadOnlyDictionary<string, string> Buttons)>(StringComparer.Ordinal);
        foreach (var ui in project.Ui.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var markup = await ReadTextBoundedAsync(Path.Combine(root, ui.Path), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
            IReadOnlyDictionary<string, string> buttons;
            try { buttons = GamesHudHostContract.ReadButtons(markup); }
            catch (GamesHudWiringException error)
            {
                throw new GamesHudWiringException(error.Code, "HUD asset " + ui.Path + ": " + error.Message, error);
            }
            parsed[ui.Path] = (ui, markup, buttons);
        }
        var resolved = new Dictionary<string, List<GamesCanonicalHudButton>>(StringComparer.Ordinal);
        foreach (var path in parsed.Keys) resolved[path] = [];
        if (project.MainScene is { } mainScene)
        {
            var sceneRef = project.Scenes.FirstOrDefault(scene => scene.Id == mainScene);
            if (sceneRef is not null)
            {
                var scene = await OpenSceneAsync(root, sceneRef.Path, token).ConfigureAwait(false);
                var seenEvents = new HashSet<string>(StringComparer.Ordinal);
                var total = 0;
                foreach (var hud in scene.Entities.SelectMany(entity => entity.Components)
                    .Where(component => component.Type == "cui" && component.Resource is not null && component.Bindings is { Length: > 0 }))
                {
                    if (hud.Resource is null || !parsed.TryGetValue(hud.Resource, out var entry))
                        throw new GamesHudWiringException("ui_not_listed", "The HUD resource " + (hud.Resource ?? "(none)") + " is not listed in project.9to1game.");
                    foreach (var binding in GamesHudHostContract.ResolveAll(scene, hud, entry.Ui, entry.Buttons))
                    {
                        if (!seenEvents.Add(entry.Ui.Id + "\0" + binding.ButtonId + "\0" + GamesHudHostContract.ClickedEvent))
                            throw new GamesHudWiringException("duplicate_binding", "HUD button '" + binding.ButtonId + "' in " + entry.Ui.Path +
                                " is wired more than once across the scene's CUI components.");
                        resolved[entry.Ui.Path].Add(binding);
                        total++;
                        if (total > 256)
                            throw new GamesHudWiringException("invalid_binding", "The scene wires more than 256 HUD button events.");
                    }
                }
            }
        }
        return parsed.Values.OrderBy(item => item.Ui.Path, StringComparer.Ordinal)
            .Select(item => new GamesCanonicalHudAsset(item.Ui.Id, item.Ui.Name, item.Ui.Path, item.Markup,
                resolved[item.Ui.Path].ToArray()))
            .ToArray();
    }

    public async Task<string?> ReadHudMarkupAsync(string projectRoot, CancellationToken token)
    {
        var assets = await GetHudAssetsAsync(projectRoot, token).ConfigureAwait(false);
        return assets.Count == 0 ? null : assets[0].Markup;
    }

    public async Task<GamesCanonicalHudButton> AddHudButtonAsync(string projectRoot, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.MainScene is null)
            throw new GamesCanonicalException("This canonical project has no main scene.");
        var sceneRef = project.Scenes.FirstOrDefault(scene => scene.Id == project.MainScene)
            ?? throw new GamesCanonicalException("The main scene is missing from this project.");
        var scene = await OpenSceneAsync(root, sceneRef.Path, token).ConfigureAwait(false);
        if (scene.Entities.Length == 0)
            throw new GamesCanonicalException("Add an entity before adding a HUD button.");
        const string uiPath = "ui/main.cui";
        if (project.Ui.Any(ui => string.Equals(ui.Path, uiPath, StringComparison.Ordinal))
            || File.Exists(Path.Combine(root, uiPath)))
            throw new GamesCanonicalException("This project already has " + uiPath + ". Use a new project to create the starter HUD button.");
        if (scene.Entities.SelectMany(entity => entity.Components).Any(component => component.Type == "cui"
            && component.Bindings?.Any(binding => binding.SourceId == "spin") == true))
            throw new GamesCanonicalException("This project already has a HUD button wired as spin.");

        var handler = scene.Entities.SelectMany(entity => entity.Components)
            .FirstOrDefault(component => component.Type == "csharp" && component.Methods?.Contains("OnSpinClicked", StringComparer.Ordinal) == true);
        var sceneAfterHandler = scene;
        string? handlerScriptAbsolute = null;
        string? handlerBody = null;
        if (handler is null)
        {
            var rootEntity = scene.Entities.FirstOrDefault(entity => entity.Parent is null) ?? scene.Entities[0];
            var handlerName = "ButtonHandler";
            var index = 1;
            while (scene.Entities.SelectMany(entity => entity.Components).Any(component =>
                string.Equals(component.Name, handlerName, StringComparison.OrdinalIgnoreCase))
                || File.Exists(Path.Combine(root, ScriptsFolder, handlerName + ".cs")))
                handlerName = "ButtonHandler" + (++index);
            var script = ValidateScriptPath(ScriptsFolder + "/" + handlerName + ".cs");
            handlerScriptAbsolute = Path.Combine(root, script);
            handlerBody = CsharpTemplate(handlerName, new Dictionary<string, JsonElement>());
            handler = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "csharp", handlerName,
                script, null, null, null) { Methods = ["OnSpinClicked"] };
            var updatedRoot = rootEntity with { Components = [.. rootEntity.Components, handler] };
            sceneAfterHandler = scene with
            {
                Entities = scene.Entities.Select(entity => entity.Id == rootEntity.Id ? updatedRoot : entity).ToArray()
            };
        }

        var uiId = Guid.NewGuid().ToString("N");
        var ui = new GamesCanonicalUiRef(uiId, "Main HUD", uiPath);
        var indexHud = 1;
        var hudName = "Hud";
        while (sceneAfterHandler.Entities.Any(entity => entity.Components.Any(component =>
            string.Equals(component.Name, hudName, StringComparison.OrdinalIgnoreCase))))
            hudName = "Hud" + (++indexHud);
        var cuiText = HudCuiText(project.Name);
        var buttons = GamesHudHostContract.ReadButtons(cuiText);
        var binding = new GamesCanonicalUiBinding("spin", GamesHudHostContract.ClickedEvent, handler.Id, "OnSpinClicked");
        var hud = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "cui", hudName, null, uiPath, null, null)
        { Bindings = [binding] };
        var hudEntity = sceneAfterHandler.Entities.FirstOrDefault(entity =>
            entity.Components.Any(component => component.Id == handler!.Id)) ?? sceneAfterHandler.Entities[0];
        var updatedHudEntity = hudEntity with { Components = [.. hudEntity.Components, hud] };
        var updatedScene = sceneAfterHandler with
        {
            Entities = sceneAfterHandler.Entities.Select(entity => entity.Id == hudEntity.Id ? updatedHudEntity : entity).ToArray()
        };
        var resolved = GamesHudHostContract.Resolve(updatedScene, hud, ui, buttons);
        ValidateScene(updatedScene);
        var updatedProject = project with { Ui = [.. project.Ui, ui] };
        ValidateProject(updatedProject);

        var uiAbsolute = Path.Combine(root, uiPath);
        var createdUi = false;
        var createdHandler = false;
        try
        {
            if (handlerScriptAbsolute is not null && handlerBody is not null)
            {
                await WriteNewAsync(handlerScriptAbsolute, handlerBody, token).ConfigureAwait(false);
                createdHandler = true;
            }
            await WriteNewAsync(uiAbsolute, cuiText, token).ConfigureAwait(false);
            createdUi = true;
            await CommitProjectAsync(root, project, updatedProject, token,
                new(sceneRef.Path, scene, updatedScene)).ConfigureAwait(false);
            return resolved;
        }
        catch
        {
            if (createdUi) DeleteOwnDraft(uiAbsolute, cuiText);
            if (createdHandler) DeleteOwnDraft(handlerScriptAbsolute!, handlerBody!);
            throw;
        }
    }

    private static void DeleteOwnDraft(string path, string expected)
    {
        try
        {
            DemandUnlinkedPath(path);
            if (new FileInfo(path).Length == Utf8.GetByteCount(expected) && File.ReadAllText(path, Utf8) == expected)
                TryDeleteFile(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or GamesCanonicalException or DecoderFallbackException) { }
    }

    private static string HudCuiText(string projectName)
    {
        var escaped = System.Security.SecurityElement.Escape(projectName) ?? projectName;
        return "<Cui version=\"1\">\n" +
               "  <Page id=\"hud-page\" accessible-name=\"Game HUD\">\n" +
               "    <Container id=\"hud-content\" Type=\"Vertical Stack\" margin=\"16\" CellGap=\"12\">\n" +
               "      <Text id=\"hud-title\" text=\"" + escaped + "\" font-size=\"20\" font-weight=\"Bold\" />\n" +
               "      <Button id=\"spin\" Content=\"Spin\" AccessibleName=\"Spin the player\" MinHeight=\"34\" Padding=\"14 6\" FontWeight=\"650\" />\n" +
               "    </Container>\n" +
               "  </Page>\n" +
               "</Cui>\n";
    }

    public async Task<GamesCanonicalProjectListing?> DescribeAsync(string projectRoot, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(projectRoot)) return null;
        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!Directory.Exists(root)) return null;
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return null;
            var path = Path.Combine(root, GamesCanonicalFormat.ProjectFileName);
            if (!File.Exists(path)) return null;
            var fallbackName = Path.GetFileName(root);
            if (string.IsNullOrEmpty(fallbackName)) fallbackName = root;
            string text;
            try { text = await ReadTextBoundedAsync(path, GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false); }
            catch (GamesCanonicalException error)
            {
                return new GamesCanonicalProjectListing(root, fallbackName, null, false, error.Message);
            }
            // Other manifest formats must be left untouched.
            if (!LooksLikeCanonicalV2(text)) return null;
            try
            {
                var project = ParseProject(text);
                ValidateProject(project);
                return new GamesCanonicalProjectListing(root, project.Name, project.Id, true, null);
            }
            catch (GamesCanonicalException error)
            {
                return new GamesCanonicalProjectListing(root, fallbackName, null, false, error.Message);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            return new GamesCanonicalProjectListing(root, Path.GetFileName(root), null, false, error.Message);
        }
    }

    public async Task<IReadOnlyList<GamesCanonicalProjectListing>> ListAsync(string parentDirectory, CancellationToken token)
    {
        var parent = RequireDirectory(parentDirectory, "The Games folder does not exist.");
        var listings = new List<GamesCanonicalProjectListing>();
        try
        {
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) return listings;
            var directories = new DirectoryInfo(parent).EnumerateDirectories()
                .Where(directory => (directory.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderBy(directory => directory.Name, StringComparer.OrdinalIgnoreCase)
                .Take(128)
                .ToArray();
            foreach (var directory in directories)
            {
                token.ThrowIfCancellationRequested();
                var listing = await DescribeAsync(directory.FullName, token).ConfigureAwait(false);
                if (listing is not null) listings.Add(listing);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new GamesCanonicalException("Could not list the canonical UE6 projects in " + parent + ": " + error.Message, error);
        }
        return listings.OrderBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.Root, StringComparer.Ordinal).ToArray();
    }

    private static bool LooksLikeCanonicalV2(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 24 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String
                || schema.GetString() != GamesCanonicalFormat.ProjectSchema) return false;
            if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number)) return false;
            return number == GamesCanonicalFormat.ProjectVersion;
        }
        catch (JsonException) { return false; }
    }

    private static void AppendDigest(IncrementalHash digest, string path, byte[] bytes)
    {
        digest.AppendData(Utf8.GetBytes(path + "\n"));
        digest.AppendData(SHA256.HashData(bytes));
        digest.AppendData("\n"u8);
    }

    private static GamesCanonicalTransform Identity() => new([0, 0, 0], [0, 0, 0], [1, 1, 1]);

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions) + "\n";

    private static T Deserialize<T>(string text, string description)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, JsonOptions)
                ?? throw new GamesCanonicalException(description + " is empty.");
        }
        catch (JsonException error)
        {
            throw new GamesCanonicalException(description + " is not valid: " + error.Message, error);
        }
        catch (NotSupportedException error)
        {
            throw new GamesCanonicalException(description + " has an unsupported value: " + error.Message, error);
        }
    }

    private static GamesCanonicalProject ParseProject(string text) =>
        Deserialize<GamesCanonicalProject>(text, "The 9to1 game project file (project.9to1game)");

    private static GamesCanonicalScene ParseScene(string text) =>
        Deserialize<GamesCanonicalScene>(text, "The 9to1 game scene file");

    private static void ValidateProject(GamesCanonicalProject project)
    {
        if (project.Schema != GamesCanonicalFormat.ProjectSchema || project.Version != GamesCanonicalFormat.ProjectVersion)
            throw new GamesCanonicalException("The 9to1 game project needs schema " + GamesCanonicalFormat.ProjectSchema +
                " version " + GamesCanonicalFormat.ProjectVersion + ".");
        CanonicalId(project.Id, "project identity");
        ValidateDisplayName(project.Name, "project name");
        if (project.Engine is null)
            throw new GamesCanonicalException("The 9to1 game project is missing its engine record.");
        if (project.Engine.Kind != GamesCanonicalFormat.EngineKind || project.Engine.Adapter != GamesCanonicalFormat.EngineAdapter)
            throw new GamesCanonicalException("This project is not a UE6 project: its engine kind/adapter is " +
                project.Engine.Kind + "/" + project.Engine.Adapter + ".");
        ValidateRevision(project.Engine.Revision);
        if (project.Scenes is null || project.Assets is null || project.Ui is null)
            throw new GamesCanonicalException("The 9to1 game project is missing its scenes, assets or UI list.");
        if (project.Scenes.Length == 0 || project.Scenes.Length > GamesCanonicalFormat.MaximumScenes)
            throw new GamesCanonicalException("A project needs between 1 and " + GamesCanonicalFormat.MaximumScenes + " scenes.");
        var sceneIds = new HashSet<string>(StringComparer.Ordinal);
        var scenePaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scene in project.Scenes)
        {
            if (scene is null) throw new GamesCanonicalException("A scene entry is missing.");
            CanonicalId(scene.Id, "scene identity");
            ValidateName(scene.Name);
            ValidateDimension(scene.Dimension);
            ValidateScenePath(scene.Path);
            if (!sceneIds.Add(scene.Id)) throw new GamesCanonicalException("Two scenes share the identity " + scene.Id + ".");
            if (!scenePaths.Add(scene.Path)) throw new GamesCanonicalException("Two scenes share the path " + scene.Path + ".");
        }
        if (project.MainScene is not null && !sceneIds.Contains(project.MainScene))
            throw new GamesCanonicalException("The project's main scene " + project.MainScene + " is not one of its scenes.");
        var assetIds = new HashSet<string>(StringComparer.Ordinal);
        var assetPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in project.Assets)
        {
            if (asset is null) throw new GamesCanonicalException("An asset entry is missing.");
            CanonicalId(asset.Id, "asset identity");
            ValidateDisplayName(asset.Name, "asset name");
            ValidateAssetPath(asset.Path);
            ValidateSha256(asset.Sha256, "asset content hash");
            if (!assetIds.Add(asset.Id)) throw new GamesCanonicalException("Two assets share the identity " + asset.Id + ".");
            if (!assetPaths.Add(asset.Path)) throw new GamesCanonicalException("Two assets share the path " + asset.Path + ".");
        }
        var uiIds = new HashSet<string>(StringComparer.Ordinal);
        var uiPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ui in project.Ui)
        {
            if (ui is null) throw new GamesCanonicalException("A UI entry is missing.");
            CanonicalId(ui.Id, "UI identity");
            ValidateDisplayName(ui.Name, "UI name");
            ValidateUiPath(ui.Path);
            if (!uiIds.Add(ui.Id)) throw new GamesCanonicalException("Two UI assets share the identity " + ui.Id + ".");
            if (!uiPaths.Add(ui.Path)) throw new GamesCanonicalException("Two UI assets share the path " + ui.Path + ".");
        }
    }

    private static void ValidateScene(GamesCanonicalScene scene)
    {
        if (scene.Schema != GamesCanonicalFormat.SceneSchema || scene.Version != GamesCanonicalFormat.SceneVersion)
            throw new GamesCanonicalException("The 9to1 game scene needs schema " + GamesCanonicalFormat.SceneSchema +
                " version " + GamesCanonicalFormat.SceneVersion + ".");
        CanonicalId(scene.Id, "scene identity");
        ValidateName(scene.Name);
        ValidateDimension(scene.Dimension);
        if (scene.LightingStyle is not (GamesCanonicalFormat.InWorld or GamesCanonicalFormat.Lit))
            throw new GamesCanonicalException("The scene lighting style must be In World or Lit.");
        if (scene.Entities is null)
            throw new GamesCanonicalException("The scene is missing its entity list.");
        if (scene.Entities.Length > GamesCanonicalFormat.MaximumEntities)
            throw new GamesCanonicalException("The scene exceeds the " + GamesCanonicalFormat.MaximumEntities + " entity limit.");
        var entityIds = new HashSet<string>(StringComparer.Ordinal);
        var entityNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in scene.Entities)
        {
            if (entity is null) throw new GamesCanonicalException("An entity is missing.");
            CanonicalId(entity.Id, "entity identity");
            ValidateName(entity.Name);
            if (!entityIds.Add(entity.Id)) throw new GamesCanonicalException("Two entities share the identity " + entity.Id + ".");
            if (!entityNames.Add(entity.Name)) throw new GamesCanonicalException("Two entities share the name " + entity.Name + ".");
            ValidateTransform(entity.Transform);
            if (entity.Components is null)
                throw new GamesCanonicalException("Entity " + entity.Name + " is missing its component list.");
            if (entity.Components.Length > GamesCanonicalFormat.MaximumComponentsPerEntity)
                throw new GamesCanonicalException("Entity " + entity.Name + " exceeds the " +
                    GamesCanonicalFormat.MaximumComponentsPerEntity + " component limit.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var component in entity.Components)
            {
                if (component is null) throw new GamesCanonicalException("A component is missing.");
                CanonicalId(component.Id, "component identity");
                ValidateIdentifier(component.Name, "component name");
                if (!names.Add(component.Name))
                    throw new GamesCanonicalException("Entity " + entity.Name + " has two components named " + component.Name + ".");
                if (!componentIds.Add(component.Id))
                    throw new GamesCanonicalException("Two components share the identity " + component.Id + ".");
                switch (component.Type)
                {
                    case "csharp":
                        if (component.Script is null) throw new GamesCanonicalException("The C# component " + component.Name + " is missing its script path.");
                        ValidateScriptPath(component.Script);
                        if (component.Resource is not null)
                            throw new GamesCanonicalException("The C# component " + component.Name + " cannot also reference a UI resource.");
                        if (component.Properties is not null)
                        {
                            if (component.Properties.Count > GamesCanonicalFormat.MaximumPropertiesPerComponent)
                                throw new GamesCanonicalException("The C# component " + component.Name + " has too many exposed properties.");
                            foreach (var (key, value) in component.Properties)
                            {
                                ValidateIdentifier(key, "property name");
                                ValidatePropertyValue(value);
                            }
                        }
                        if (component.Bindings is not null)
                            throw new GamesCanonicalException("The C# component " + component.Name + " cannot declare HUD event bindings; bindings belong to a CUI component.");
                        if (component.Methods is not null)
                        {
                            if (component.Methods.Length > 64)
                                throw new GamesCanonicalException("The C# component " + component.Name + " has too many methods.");
                            var methodNames = new HashSet<string>(StringComparer.Ordinal);
                            foreach (var method in component.Methods)
                            {
                                ValidateIdentifier(method, "C# method name");
                                if (!methodNames.Add(method))
                                    throw new GamesCanonicalException("The C# component " + component.Name + " declares method " + method + " twice.");
                            }
                        }
                        break;
                    case "cui":
                        if (component.Resource is null) throw new GamesCanonicalException("The CUI component " + component.Name + " is missing its UI resource path.");
                        ValidateUiPath(component.Resource);
                        if (component.Script is not null)
                            throw new GamesCanonicalException("The CUI component " + component.Name + " cannot also reference a script.");
                        if (component.Methods is not null)
                            throw new GamesCanonicalException("The CUI component " + component.Name + " cannot declare C# methods.");
                        if (component.Bindings is not null)
                        {
                            if (component.Bindings.Length > 64)
                                throw new GamesCanonicalException("The CUI component " + component.Name + " has too many event bindings.");
                            foreach (var binding in component.Bindings)
                                if (binding is null || string.IsNullOrWhiteSpace(binding.SourceId)
                                    || string.IsNullOrWhiteSpace(binding.Event) || string.IsNullOrWhiteSpace(binding.TargetComponentId)
                                    || string.IsNullOrWhiteSpace(binding.TargetMethod) || binding.SourceId.Length > 128
                                    || binding.Event.Length > 64 || binding.TargetComponentId.Length > 64
                                    || binding.TargetMethod.Length > 64)
                                    throw new GamesCanonicalException("The CUI component " + component.Name +
                                        " has an event binding without a button id, event, target component and target method.");
                        }
                        break;
                    case "component":
                        ValidateBuiltInComponent(component, scene);
                        break;
                    default:
                        throw new GamesCanonicalException("Component " + component.Name + " has unknown type '" + component.Type +
                            "'. Supported authoring component types are csharp, cui and component.");
                }
            }
        }
        foreach (var entity in scene.Entities)
        {
            if (entity.Parent is null) continue;
            if (!entityIds.Contains(entity.Parent))
                throw new GamesCanonicalException("Entity " + entity.Name + " refers to missing parent " + entity.Parent + ".");
            var seen = new HashSet<string>(StringComparer.Ordinal) { entity.Id };
            var parent = entity.Parent;
            while (parent is not null)
            {
                if (!seen.Add(parent))
                    throw new GamesCanonicalException("Entity " + entity.Name + " has a parent cycle in the scene hierarchy.");
                parent = scene.Entities.First(item => item.Id == parent).Parent;
            }
        }
        foreach (var entity in scene.Entities)
            foreach (var source in entity.Components)
            {
                if (source.Type != "component" || source.EventBindings is null) continue;
                if (source.EventBindings.Length > SceneGraphSchema.MaximumBindingsPerComponent)
                    throw new GamesCanonicalException("Component " + source.Name + " has too many event bindings.");
                var sourceDefinition = SharedRegistry.Resolve(source.Definition!, source.DefinitionVersion)
                    ?? throw new GamesCanonicalException("Component " + source.Name + " references an unregistered definition.");
                var bindingIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var binding in source.EventBindings)
                {
                    if (binding is null || string.IsNullOrWhiteSpace(binding.Id) || string.IsNullOrWhiteSpace(binding.SourceEvent)
                        || string.IsNullOrWhiteSpace(binding.TargetComponentId) || string.IsNullOrWhiteSpace(binding.TargetMethod)
                        || binding.Id.Length > 64 || binding.SourceEvent.Length > 64 || binding.TargetComponentId.Length > 64 || binding.TargetMethod.Length > 64)
                        throw new GamesCanonicalException("Component " + source.Name + " has an event binding without an id, source event, target component and target method.");
                    if (!bindingIds.Add(binding.Id))
                        throw new GamesCanonicalException("Component " + source.Name + " declares binding id " + binding.Id + " twice.");
                    GamesCanonicalComponent? target = null;
                    foreach (var candidateEntity in scene.Entities)
                        foreach (var candidate in candidateEntity.Components)
                            if (string.Equals(candidate.Id, binding.TargetComponentId, StringComparison.Ordinal)) { target = candidate; break; }
                    if (target is null)
                        throw new GamesCanonicalException("The event binding " + binding.SourceEvent + " on " + source.Name +
                            " targets missing component " + binding.TargetComponentId + ".");
                    if (target.Type != "component")
                        throw new GamesCanonicalException("The event binding " + binding.SourceEvent + " on " + source.Name +
                            " must target a shared Scene Graph component; " + target.Name + " is a " + target.Type + " component.");
                    var targetDefinition = SharedRegistry.Resolve(target.Definition!, target.DefinitionVersion)
                        ?? throw new GamesCanonicalException("Component " + target.Name + " references an unregistered definition.");
                    var sharedBinding = ToSharedBinding(binding);
                    var issues = new List<SceneGraphValidationIssue>();
                    SceneGraphDocumentValidator.PlanBinding(sharedBinding, sourceDefinition, targetDefinition, issues);
                    if (issues.Count > 0)
                        throw new GamesCanonicalException("Event binding " + source.Name + "." + binding.SourceEvent + " -> " +
                            target.Name + "." + binding.TargetMethod + ": " + issues[0].Message);
                }
            }
        foreach (var entity in scene.Entities)
            foreach (var hud in entity.Components)
            {
                if (hud.Type != "cui" || hud.Bindings is null) continue;
                foreach (var binding in hud.Bindings)
                {
                    GamesCanonicalComponent? target = null;
                    foreach (var candidateEntity in scene.Entities)
                        foreach (var candidate in candidateEntity.Components)
                            if (string.Equals(candidate.Id, binding.TargetComponentId, StringComparison.Ordinal))
                            { target = candidate; break; }
                    if (target is null)
                        throw new GamesCanonicalException("The HUD " + hud.Name + " binding targets missing component " + binding.TargetComponentId + ".");
                    if (!string.Equals(target.Type, "csharp", StringComparison.Ordinal))
                        throw new GamesCanonicalException("The HUD " + hud.Name + " binding target " + target.Name + " is not a C# component.");
                    if (target.Methods is null || !target.Methods.Contains(binding.TargetMethod, StringComparer.Ordinal))
                        throw new GamesCanonicalException("The HUD " + hud.Name + " binds to C# method '" + binding.TargetMethod +
                            "' which component " + target.Name + " does not declare.");
                }
            }
    }

    private static void ValidateTransform(GamesCanonicalTransform? transform)
    {
        if (transform is null) throw new GamesCanonicalException("An entity is missing its transform.");
        ValidateVector(transform.Position, "position");
        ValidateVector(transform.Rotation, "rotation");
        ValidateVector(transform.Scale, "scale");
    }

    private static void ValidateVector(double[]? vector, string name)
    {
        if (vector is null || vector.Length != 3)
            throw new GamesCanonicalException("The transform " + name + " needs three finite numbers.");
        foreach (var value in vector)
            if (!double.IsFinite(value) || Math.Abs(value) > 1_000_000d)
                throw new GamesCanonicalException("The transform " + name + " contains an invalid or out-of-range number.");
    }

    private static void ValidatePropertyValue(JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            throw new GamesCanonicalException("Exposed properties accept only scalar string, number or boolean values.");
        if (value.GetRawText().Length > GamesCanonicalFormat.MaximumPropertyValueBytes)
            throw new GamesCanonicalException("The exposed property value exceeds the " +
                GamesCanonicalFormat.MaximumPropertyValueBytes + " byte limit.");
    }

    private static void ValidateName(string raw)
    {
        var name = raw?.Trim() ?? "";
        if (name.Length == 0 || name.Length > GamesCanonicalFormat.MaximumNameCharacters)
            throw new GamesCanonicalException("Enter a name from 1 to " + GamesCanonicalFormat.MaximumNameCharacters + " characters.");
        if (raw != name)
            throw new GamesCanonicalException("Remove spaces from the start or end of the name.");
        if (name is "." or ".." || name.StartsWith('.') || name.EndsWith('.'))
            throw new GamesCanonicalException("A name cannot start or end with a dot.");
        if (name.Any(character => char.IsControl(character) || character is '/' or '\\' or '"' or '*' or '?' or '<' or '>' or '|' or ':'
                || Path.GetInvalidFileNameChars().Contains(character)))
            throw new GamesCanonicalException("The name contains a character that is not allowed in a project or scene name.");
    }

    private static void ValidateDisplayName(string raw, string description)
    {
        var name = raw?.Trim() ?? "";
        if (name.Length == 0 || name.Length > GamesCanonicalFormat.MaximumNameCharacters
            || name.Any(char.IsControl))
            throw new GamesCanonicalException("The " + description + " must be 1 to " +
                GamesCanonicalFormat.MaximumNameCharacters + " printable characters.");
    }

    private static void ValidateIdentifier(string value, string description)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64 || !(char.IsAsciiLetter(value[0]) || value[0] == '_')
            || value.Skip(1).Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
            throw new GamesCanonicalException("The " + description + " must start with a letter or '_' and contain only letters, digits or '_'.");
    }

    private static void ValidateDimension(string dimension)
    {
        if (dimension is not ("2d" or "3d"))
            throw new GamesCanonicalException("A scene dimension must be 2d or 3d.");
    }

    private static void ValidateRevision(string revision)
    {
        if (string.IsNullOrEmpty(revision) || revision.Length != 40 || revision.Any(character => !Uri.IsHexDigit(character)))
            throw new GamesCanonicalException("The UE6 engine revision must be 40 hexadecimal characters.");
    }

    private static void CanonicalId(string value, string description)
    {
        if (!Guid.TryParse(value, out var id) || !string.Equals(id.ToString("N"), value, StringComparison.Ordinal))
            throw new GamesCanonicalException("The " + description + " must be a canonical 32-character GUID.");
    }

    private static void ValidateSha256(string value, string description)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64 || value.Any(character => !Uri.IsHexDigit(character)))
            throw new GamesCanonicalException("The " + description + " must be 64 hexadecimal characters.");
    }

    private static string ValidateRelativePath(string value, string description)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\\') || Path.IsPathRooted(value))
            throw new GamesCanonicalException("The " + description + " must be a project-relative path using forward slashes.");
        var parts = value.Split('/');
        if (parts.Length == 0 || parts.Any(part => part is "" or "." or ".."
                || part.StartsWith(".9to1-save-", StringComparison.Ordinal)
                || part.Any(character => char.IsControl(character) || character is ':' or '*' or '?' or '"' or '<' or '>' or '|')))
            throw new GamesCanonicalException("The " + description + " contains an unsafe path segment.");
        return string.Join('/', parts);
    }

    private static string ValidateScenePath(string value)
    {
        var path = ValidateRelativePath(value, "scene path");
        if (!path.StartsWith(ScenesFolder + "/", StringComparison.Ordinal)
            || !path.EndsWith(GamesCanonicalFormat.SceneExtension, StringComparison.OrdinalIgnoreCase))
            throw new GamesCanonicalException("A scene path must sit under scenes/ and end in .scene.");
        return path;
    }

    private static string ValidateAssetPath(string value)
    {
        var path = ValidateRelativePath(value, "asset path");
        if (!path.StartsWith(AssetsFolder + "/", StringComparison.Ordinal))
            throw new GamesCanonicalException("An asset path must sit under assets/.");
        return path;
    }

    private static string ValidateUiPath(string value)
    {
        var path = ValidateRelativePath(value, "UI resource path");
        if (!path.StartsWith(UiFolder + "/", StringComparison.Ordinal)
            || !path.EndsWith(GamesCanonicalFormat.UiExtension, StringComparison.OrdinalIgnoreCase))
            throw new GamesCanonicalException("A UI resource path must sit under ui/ and end in .cui.");
        return path;
    }

    private static string ValidateScriptPath(string value)
    {
        var path = ValidateRelativePath(value, "C# script path");
        if (!path.StartsWith(ScriptsFolder + "/", StringComparison.Ordinal)
            || !path.EndsWith(GamesCanonicalFormat.ScriptExtension, StringComparison.OrdinalIgnoreCase))
            throw new GamesCanonicalException("A C# script path must sit under scripts/ and end in .cs.");
        if (path.Split('/').Any(part => part.StartsWith(".", StringComparison.Ordinal)))
            throw new GamesCanonicalException("A C# script path cannot contain a hidden path segment.");
        return path;
    }

    // ---- Shared Scene Graph capability authoring ---------------------------------
    private const string CapabilitiesKey = "sceneGraphCapabilities";
    private const string PrefabsFolder = "assets/prefabs";
    private static readonly SceneGraphComponentRegistry SharedRegistry = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true);

    private static void ValidateBuiltInComponent(GamesCanonicalComponent component, GamesCanonicalScene scene)
    {
        if (string.IsNullOrWhiteSpace(component.Definition) || component.Definition.Length > 96)
            throw new GamesCanonicalException("The shared component " + component.Name + " is missing its definition id.");
        if (string.IsNullOrWhiteSpace(component.DefinitionVersion))
            throw new GamesCanonicalException("The shared component " + component.Name + " is missing its definition version.");
        if (component.Script is not null || component.Resource is not null)
            throw new GamesCanonicalException("The shared component " + component.Name + " cannot also reference a script or UI resource; its implementation is a registered capability.");
        if (component.Bindings is not null)
            throw new GamesCanonicalException("The shared component " + component.Name + " cannot declare CUI HUD bindings; use EventBindings.");
        if (component.Methods is not null)
            throw new GamesCanonicalException("The shared component " + component.Name + " derives its methods from its registered definition and cannot declare C# methods.");
        var definition = SharedRegistry.Resolve(component.Definition!, component.DefinitionVersion)
            ?? throw new GamesCanonicalException("The shared component " + component.Name + " needs definition '" + component.Definition +
                "' version " + component.DefinitionVersion + ", which is not registered or not compatible.");
        if (component.Properties is not null)
        {
            if (component.Properties.Count > GamesCanonicalFormat.MaximumPropertiesPerComponent)
                throw new GamesCanonicalException("The shared component " + component.Name + " has too many properties.");
            foreach (var (key, value) in component.Properties)
            {
                var property = definition.Properties.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.Ordinal))
                    ?? throw new GamesCanonicalException("Component " + definition.DisplayName + " does not expose property '" + key + "'.");
                if (value.GetRawText().Length > GamesCanonicalFormat.MaximumPropertyValueBytes)
                    throw new GamesCanonicalException("Property " + key + " on " + component.Name + " exceeds the property value size limit.");
                var error = SceneGraphValueValidator.Validate(property.Type, value, definition.DisplayName + "." + key);
                if (error is not null) throw new GamesCanonicalException(error);
            }
        }
    }

    private static SceneGraphEventBinding ToSharedBinding(GamesCanonicalEventBinding binding) =>
        new(binding.Id, "", binding.SourceEvent, binding.TargetComponentId, binding.TargetMethod,
            (binding.Arguments ?? []).Select(argument => new SceneGraphBindingArgument(argument.ParameterName, argument.Source, argument.Literal)).ToArray());

    private static GamesCanonicalEventBinding ToCanonicalBinding(SceneGraphEventBinding binding) =>
        new(binding.Id, binding.SourceEvent, binding.TargetComponentId, binding.TargetMethod,
            binding.Arguments.Select(argument => new GamesCanonicalBindingArgument(argument.ParameterName, argument.Source, argument.Literal)).ToArray());

    private static GamesCanonicalTransform TransformFromShared(SceneGraphTransform transform) =>
        new([transform.Position.X, transform.Position.Y, transform.Position.Z],
            [transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z],
            [transform.Scale.X, transform.Scale.Y, transform.Scale.Z]);

    private static GamesCanonicalEntity ToCanonicalEntity(SceneGraphEntity entity) =>
        new(entity.Id, entity.Name, entity.ParentId, TransformFromShared(entity.Transform),
            entity.Components.Select(component => new GamesCanonicalComponent(
                component.Id, "component", component.Name, null, null,
                component.Properties is null ? null : new Dictionary<string, JsonElement>(component.Properties, StringComparer.Ordinal), null)
            {
                Definition = component.DefinitionId,
                DefinitionVersion = component.DefinitionVersion,
                EventBindings = component.Bindings is { Count: > 0 }
                    ? component.Bindings.Select(ToCanonicalBinding).ToArray()
                    : null
            }).ToArray(), null);

    private static string[] ReadCapabilityArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return [];
        return value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? "").Where(item => item.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static GamesCapabilityState ReadCapabilities(GamesCanonicalProject project)
    {
        if (project.Metadata is not null && project.Metadata.TryGetValue(CapabilitiesKey, out var element)
            && element.ValueKind == JsonValueKind.Object)
        {
            var features = ReadCapabilityArray(element, "enabledFeatures");
            var components = ReadCapabilityArray(element, "enabledComponents");
            if (element.TryGetProperty("enabledFeatures", out _) && element.TryGetProperty("enabledComponents", out _))
                return NormalizeCapabilities(features, components);
        }
        var defaultFeatures = SharedRegistry.Features.Where(feature => feature.DefaultEnabled && !feature.Hidden)
            .Select(feature => feature.Id).ToArray();
        var defaultComponents = SceneGraphBuiltInCatalog.ProvidedComponentIds(defaultFeatures, SharedRegistry);
        return NormalizeCapabilities(defaultFeatures, defaultComponents);
    }

    private static GamesCapabilityState NormalizeCapabilities(IEnumerable<string> features, IEnumerable<string> components)
    {
        var featureSet = new HashSet<string>(features.Where(id => SharedRegistry.FindFeature(id) is not null), StringComparer.OrdinalIgnoreCase);
        var componentSet = new HashSet<string>(components.Where(id => SharedRegistry.Resolve(id) is not null), StringComparer.OrdinalIgnoreCase);
        foreach (var componentId in componentSet.ToArray())
        {
            var definition = SharedRegistry.Resolve(componentId);
            if (definition?.RequiredFeatureId is { Length: > 0 } featureId && SharedRegistry.FindFeature(featureId) is not null)
                featureSet.Add(featureId);
        }
        return new GamesCapabilityState(
            featureSet.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(),
            componentSet.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static GamesCanonicalProject WithCapabilities(GamesCanonicalProject project, GamesCapabilityState state)
    {
        var metadata = project.Metadata is null
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(project.Metadata, StringComparer.Ordinal);
        metadata[CapabilitiesKey] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?>
        {
            ["enabledFeatures"] = state.EnabledFeatures,
            ["enabledComponents"] = state.EnabledComponents
        });
        return project with { Metadata = metadata };
    }

    private static GamesCapabilityState EnsureCapabilities(GamesCapabilityState current, IEnumerable<string> requiredFeatures,
        IEnumerable<string> requiredComponents, List<string> newlyEnabled)
    {
        var featureSet = new HashSet<string>(current.EnabledFeatures, StringComparer.OrdinalIgnoreCase);
        var componentSet = new HashSet<string>(current.EnabledComponents, StringComparer.OrdinalIgnoreCase);
        var featuresToResolve = new HashSet<string>(requiredFeatures, StringComparer.OrdinalIgnoreCase);
        foreach (var componentId in requiredComponents)
        {
            var definition = SharedRegistry.Resolve(componentId)
                ?? throw new GamesCanonicalException("Shared component definition '" + componentId + "' is not registered.");
            if (definition.RequiredFeatureId is { Length: > 0 } requiredFeature) featuresToResolve.Add(requiredFeature);
        }
        // Resolve explicit features with dependencies and include all their provided components.
        if (featuresToResolve.Count > 0)
        {
            var resolution = SharedRegistry.ResolveFeatures(featuresToResolve);
            if (!resolution.IsComplete)
                throw new GamesCanonicalException("A required Scene Graph capability could not be resolved: " +
                    string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
            foreach (var feature in resolution.OrderedFeatures)
                if (featureSet.Add(feature.Id)) newlyEnabled.Add(feature.Id);
            foreach (var feature in resolution.OrderedFeatures)
                foreach (var provided in feature.ProvidedComponents)
                {
                    if (!componentSet.Add(provided)) continue;
                    if (!newlyEnabled.Contains(provided, StringComparer.OrdinalIgnoreCase)) newlyEnabled.Add(provided);
                }
        }
        // Resolve component dependencies (required dependencies become enabled too).
        var componentResolution = SharedRegistry.ResolveDependencies(requiredComponents);
        if (!componentResolution.IsComplete)
            throw new GamesCanonicalException("A required Scene Graph component could not be resolved: " +
                string.Join("; ", componentResolution.MissingRequired.Concat(componentResolution.Conflicts)));
        foreach (var feature in componentResolution.Features)
            if (featureSet.Add(feature.Id)) newlyEnabled.Add(feature.Id);
        foreach (var definition in componentResolution.Ordered)
        {
            if (componentSet.Add(definition.Id) && !newlyEnabled.Contains(definition.Id, StringComparer.OrdinalIgnoreCase))
                newlyEnabled.Add(definition.Id);
        }
        return NormalizeCapabilities(featureSet, componentSet);
    }

    public async Task<GamesCapabilityState> GetCapabilitiesAsync(string projectRoot, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        return ReadCapabilities(project);
    }

    public async Task<GamesCapabilityState> SetCapabilityAsync(string projectRoot, string capabilityId, bool enabled,
        CancellationToken token)
    {
        capabilityId = capabilityId?.Trim() ?? "";
        if (capabilityId.Length == 0) throw new GamesCanonicalException("Choose a component or feature to change.");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        var state = ReadCapabilities(project);
        var features = new HashSet<string>(state.EnabledFeatures, StringComparer.OrdinalIgnoreCase);
        var components = new HashSet<string>(state.EnabledComponents, StringComparer.OrdinalIgnoreCase);
        var feature = SharedRegistry.FindFeature(capabilityId);
        var definition = SharedRegistry.Resolve(capabilityId);
        if (feature is null && definition is null)
            throw new GamesCanonicalException("Capability '" + capabilityId + "' is not a registered component or feature.");
        if (feature is not null)
        {
            if (feature.Hidden) throw new GamesCanonicalException("Feature '" + feature.DisplayName + "' is hidden until its upstream capability is available.");
            if (enabled)
            {
                var resolution = SharedRegistry.ResolveFeatures([capabilityId, .. features]);
                if (!resolution.IsComplete)
                    throw new GamesCanonicalException("Feature " + feature.DisplayName + " has unresolved dependencies: " +
                        string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
                foreach (var item in resolution.OrderedFeatures) features.Add(item.Id);
                foreach (var provided in feature.ProvidedComponents) components.Add(provided);
            }
            else
            {
                var remaining = features.Where(id => !string.Equals(id, feature.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
                var dependents = remaining.Where(id => FeatureDependsOn(id, feature.Id, new HashSet<string>(StringComparer.OrdinalIgnoreCase))).ToArray();
                if (dependents.Length > 0)
                    throw new GamesCanonicalException("Cannot disable " + feature.DisplayName + ": required by " +
                        string.Join(", ", dependents.Select(id => SharedRegistry.FindFeature(id)?.DisplayName ?? id)) + ".");
                var resolution = SharedRegistry.ResolveFeatures(remaining);
                if (!resolution.IsComplete)
                    throw new GamesCanonicalException("Cannot disable " + feature.DisplayName + ": " +
                        string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
                foreach (var provided in feature.ProvidedComponents) components.Remove(provided);
                features.Remove(feature.Id);
            }
        }
        else
        {
            if (enabled)
            {
                var resolution = SharedRegistry.ResolveDependencies([capabilityId]);
                if (!resolution.IsComplete)
                    throw new GamesCanonicalException("Component " + definition!.DisplayName + " has unresolved dependencies: " +
                        string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
                foreach (var item in resolution.Features) if (item.Id != definition!.RequiredFeatureId) features.Add(item.Id);
                if (definition!.RequiredFeatureId is { Length: > 0 } requiredFeature) features.Add(requiredFeature);
                foreach (var item in resolution.Ordered) components.Add(item.Id);
            }
            else
            {
                var dependents = components.Where(other => !string.Equals(other, capabilityId, StringComparison.OrdinalIgnoreCase)
                    && SharedRegistry.Resolve(other) is { } otherDefinition
                    && (otherDefinition.Dependencies.Any(dependency => string.Equals(dependency.DefinitionId, capabilityId, StringComparison.OrdinalIgnoreCase))
                        || SharedRegistry.ResolveDependencies([other]).Ordered.Any(item => string.Equals(item.Id, capabilityId, StringComparison.OrdinalIgnoreCase))))
                    .ToArray();
                if (dependents.Length > 0)
                    throw new GamesCanonicalException("Cannot disable " + definition!.DisplayName + ": required by " +
                        string.Join(", ", dependents.Select(id => SharedRegistry.Resolve(id)?.DisplayName ?? id)) + ".");
                components.Remove(capabilityId);
            }
        }
        var updated = WithCapabilities(project, NormalizeCapabilities(features, components));
        ValidateProject(updated);
        await CommitProjectAsync(root, project, updated, token).ConfigureAwait(false);
        return ReadCapabilities(updated);
    }

    private static bool FeatureDependsOn(string featureId, string targetId, HashSet<string> visited)
    {
        if (!visited.Add(featureId)) return false;
        var feature = SharedRegistry.FindFeature(featureId);
        if (feature is null) return false;
        foreach (var dependency in feature.Dependencies)
        {
            if (string.Equals(dependency.DefinitionId, targetId, StringComparison.OrdinalIgnoreCase)) return true;
            if (FeatureDependsOn(dependency.DefinitionId, targetId, visited)) return true;
        }
        return false;
    }

    public async Task<GamesCanonicalComponent> AttachBuiltInComponentAsync(string projectRoot, string scenePath,
        string entityId, string definitionId, string name, IReadOnlyDictionary<string, JsonElement>? properties, CancellationToken token)
    {
        name = name?.Trim() ?? "";
        ValidateIdentifier(name, "component name");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var definition = SharedRegistry.Resolve(definitionId)
            ?? throw new GamesCanonicalException("Shared component definition '" + definitionId + "' is not registered.");
        if (definition.Hidden) throw new GamesCanonicalException("Component " + definition.DisplayName + " is hidden until its upstream capability is available.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        if (entity.Components.Length >= GamesCanonicalFormat.MaximumComponentsPerEntity)
            throw new GamesCanonicalException("This entity has reached the " + GamesCanonicalFormat.MaximumComponentsPerEntity + " component limit.");
        if (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("Entity " + entity.Name + " already has a component named " + name + ". Choose another name.");
        var values = SceneGraphDefaults.Properties(definition);
        if (properties is not null)
        {
            foreach (var (key, value) in properties)
            {
                var property = definition.Properties.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.Ordinal))
                    ?? throw new GamesCanonicalException("Component " + definition.DisplayName + " does not expose property '" + key + "'.");
                var error = SceneGraphValueValidator.Validate(property.Type, value, definition.DisplayName + "." + key);
                if (error is not null) throw new GamesCanonicalException(error);
                values[key] = value.CloneElement();
            }
        }
        var capabilities = ReadCapabilities(project);
        var newlyEnabled = new List<string>();
        try
        {
            capabilities = EnsureCapabilities(capabilities, [definition.RequiredFeatureId ?? ""], [definition.Id], newlyEnabled);
        }
        catch (GamesCanonicalException) { throw; }
        var component = new GamesCanonicalComponent(Guid.NewGuid().ToString("N"), "component", name, null, null,
            values.Count == 0 ? null : values, null)
        {
            Definition = definition.Id,
            DefinitionVersion = definition.Version
        };
        var updatedEntity = entity with { Components = [.. entity.Components, component] };
        var updatedScene = scene with { Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray() };
        ValidateScene(updatedScene);
        var updatedProject = WithCapabilities(project, capabilities);
        ValidateProject(updatedProject);
        if (newlyEnabled.Count > 0)
            await CommitProjectAsync(root, project, updatedProject, token, new(relative, scene, updatedScene)).ConfigureAwait(false);
        else
            await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return component;
    }

    public async Task<GamesEntityTemplateResult> ApplyEntityTemplateAsync(string projectRoot, string scenePath,
        string templateId, string name, string? parentEntityId, CancellationToken token)
    {
        var template = SceneGraphBuiltInTemplates.Find(templateId)
            ?? throw new GamesCanonicalException("Template '" + templateId + "' is not registered in the shared Scene Graph foundation.");
        if (template.Hidden)
            throw new GamesCanonicalException("Template '" + template.Name + "' is not available yet" +
                (template.UnavailableCapability is null ? "." : ": " + template.UnavailableCapability + "."));
        ValidateName(name);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        if (scene.Entities.Any(entity => string.Equals(entity.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("An entity named " + name + " already exists in " + relative + ".");
        if (parentEntityId is not null && scene.Entities.All(entity => entity.Id != parentEntityId))
            throw new GamesCanonicalException("The parent entity " + parentEntityId + " does not exist in " + relative + ".");
        if (scene.Entities.Length >= GamesCanonicalFormat.MaximumEntities)
            throw new GamesCanonicalException("This scene has reached the " + GamesCanonicalFormat.MaximumEntities + " entity limit.");

        var requiredComponents = template.Components.Select(component => component.DefinitionId).ToArray();
        var capabilities = ReadCapabilities(project);
        var newlyEnabled = new List<string>();
        capabilities = EnsureCapabilities(capabilities, template.RequiredFeatures, requiredComponents, newlyEnabled);
        var createdResources = new List<string>();
        var sharedEntity = SceneGraphTemplateBuilder.InstantiateEntity(template, SharedRegistry, name);
        sharedEntity.ParentId = parentEntityId;
        if (template.Id == "main.user-interface")
            createdResources.AddRange(await EnsureUiTemplateResourceAsync(root, project, token).ConfigureAwait(false));
        var canonicalEntity = ToCanonicalEntity(sharedEntity);
        var updatedScene = scene with { Entities = [.. scene.Entities, canonicalEntity] };
        ValidateScene(updatedScene);
        var updatedProject = WithCapabilities(project, capabilities);
        var uiAdditions = template.Id == "main.user-interface" ? EnsureUiListed(project) : project;
        if (template.Id == "main.user-interface")
        {
            if (uiAdditions.Ui.Length > project.Ui.Length)
            {
                updatedProject = updatedProject with { Ui = uiAdditions.Ui };
                createdResources.Add("ui/main.cui");
            }
        }
        ValidateProject(updatedProject);
        if (newlyEnabled.Count > 0 || updatedProject.Ui.Length != project.Ui.Length)
            await CommitProjectAsync(root, project, updatedProject, token, new(relative, scene, updatedScene)).ConfigureAwait(false);
        else
            await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return new GamesEntityTemplateResult(canonicalEntity, newlyEnabled.ToArray(), createdResources.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static GamesCanonicalProject EnsureUiListed(GamesCanonicalProject project)
    {
        const string uiPath = "ui/main.cui";
        if (project.Ui.Any(ui => string.Equals(ui.Path, uiPath, StringComparison.Ordinal))) return project;
        return project with { Ui = [.. project.Ui, new GamesCanonicalUiRef(Guid.NewGuid().ToString("N"), "Main HUD", uiPath)] };
    }

    private async Task<IReadOnlyList<string>> EnsureUiTemplateResourceAsync(string root, GamesCanonicalProject project, CancellationToken token)
    {
        const string uiPath = "ui/main.cui";
        if (File.Exists(Path.Combine(root, uiPath))) return [];
        await WriteNewAsync(Path.Combine(root, uiPath), UiStarterCuiText(project.Name), token).ConfigureAwait(false);
        return [uiPath];
    }

    private static string UiStarterCuiText(string projectName)
    {
        var escaped = System.Security.SecurityElement.Escape(projectName) ?? projectName;
        return "<Cui version=\"1\">\n" +
               "  <Page id=\"hud-page\" accessible-name=\"Game HUD\">\n" +
               "    <Container id=\"hud-content\" Type=\"Vertical Stack\" margin=\"16\" CellGap=\"8\">\n" +
               "      <Text id=\"hud-title\" text=\"" + escaped + "\" font-size=\"20\" font-weight=\"Bold\" />\n" +
               "      <Text id=\"hud-hint\" text=\"Bind events from Scene Graph components or the Automations Graph.\" font-size=\"12\" />\n" +
               "    </Container>\n" +
               "  </Page>\n" +
               "</Cui>\n";
    }

    public async Task<GamesPrefabCreationResult> CreateEntityPrefabAsync(string projectRoot, string templateId,
        string name, CancellationToken token)
    {
        var template = SceneGraphBuiltInTemplates.Find(templateId)
            ?? throw new GamesCanonicalException("Template '" + templateId + "' is not registered in the shared Scene Graph foundation.");
        if (template.Hidden)
            throw new GamesCanonicalException("Template '" + template.Name + "' is not available yet" +
                (template.UnavailableCapability is null ? "." : ": " + template.UnavailableCapability + "."));
        ValidateName(name);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Assets.Any(asset => string.Equals(asset.Kind, "prefab", StringComparison.OrdinalIgnoreCase)
            && string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("A prefab named " + name + " already exists in this project. Choose another name.");
        var requiredComponents = template.Components.Select(component => component.DefinitionId).ToArray();
        var capabilities = ReadCapabilities(project);
        var newlyEnabled = new List<string>();
        capabilities = EnsureCapabilities(capabilities, template.RequiredFeatures, requiredComponents, newlyEnabled);
        var prefab = SceneGraphTemplateBuilder.InstantiatePrefab(template with { CreatesPrefab = true }, SharedRegistry, name, template.Description);
        var serialized = SceneGraphSerialization.WritePrefab(prefab, indented: true) + "\n";
        var bytes = Utf8.GetBytes(serialized);
        EnsureDirectory(Path.Combine(root, PrefabsFolder));
        var relative = UniquePath(root, PrefabsFolder, Slug(name), ".prefab");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var asset = new GamesCanonicalAssetRef(Guid.NewGuid().ToString("N"), name, relative, "prefab", hash);
        var updatedProject = WithCapabilities(project with { Assets = [.. project.Assets, asset] }, capabilities);
        ValidateProject(updatedProject);
        var absolute = Path.Combine(root, relative);
        await WriteNewAsync(absolute, serialized, token).ConfigureAwait(false);
        try
        {
            await CommitProjectAsync(root, project, updatedProject, token).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(absolute);
            throw;
        }
        return new GamesPrefabCreationResult(asset, newlyEnabled.ToArray());
    }

    public async Task<GamesPrefabCreationResult> CreatePrefabFromEntityAsync(string projectRoot, string scenePath,
        string entityId, string name, CancellationToken token)
    {
        ValidateName(name);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relativeScene = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relativeScene))
            throw new GamesCanonicalException("The scene " + relativeScene + " is not part of this project.");
        if (project.Assets.Any(asset => string.Equals(asset.Kind, "prefab", StringComparison.OrdinalIgnoreCase)
            && string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("A prefab named " + name + " already exists in this project. Choose another name.");
        var scene = await OpenSceneAsync(root, relativeScene, token).ConfigureAwait(false);
        var rootEntity = scene.Entities.FirstOrDefault(entity => entity.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relativeScene + ".");
        var children = scene.Entities.Where(entity => entity.Parent is not null)
            .GroupBy(entity => entity.Parent!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var ordered = new List<GamesCanonicalEntity>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Visit(GamesCanonicalEntity entity)
        {
            if (!seen.Add(entity.Id)) return;
            ordered.Add(entity);
            if (children.TryGetValue(entity.Id, out var next))
                foreach (var child in next) Visit(child);
        }
        Visit(rootEntity);
        if (ordered.Count > 256)
            throw new GamesCanonicalException("The entity tree has more than 256 entities and is too large for one prefab.");
        var entityIdMap = ordered.ToDictionary(entity => entity.Id, _ => Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        var componentIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var instances = new Dictionary<string, SceneGraphComponentInstance>(StringComparer.Ordinal);
        foreach (var entity in ordered)
        {
            foreach (var component in entity.Components)
            {
                if (component.Type != "component" || string.IsNullOrWhiteSpace(component.Definition)) continue;
                var instance = new SceneGraphComponentInstance
                {
                    Id = Guid.NewGuid().ToString("N"),
                    DefinitionId = component.Definition!,
                    DefinitionVersion = string.IsNullOrWhiteSpace(component.DefinitionVersion) ? "1.0.0" : component.DefinitionVersion!,
                    Name = component.Name,
                    Enabled = true,
                    Properties = component.Properties is null ? null
                        : component.Properties.ToDictionary(pair => pair.Key, pair => pair.Value.CloneElement(), StringComparer.Ordinal)
                };
                componentIdMap[component.Id] = instance.Id;
                instances[component.Id] = instance;
            }
        }
        foreach (var entity in ordered)
        {
            foreach (var component in entity.Components)
            {
                if (component.Type != "component" || component.EventBindings is null || !instances.TryGetValue(component.Id, out var instance)) continue;
                foreach (var binding in component.EventBindings)
                {
                    if (!componentIdMap.TryGetValue(binding.TargetComponentId, out var targetComponentId)) continue;
                    instance.Bindings ??= [];
                    instance.Bindings.Add(new SceneGraphEventBinding(
                        Guid.NewGuid().ToString("N"),
                        instance.Id,
                        binding.SourceEvent,
                        targetComponentId,
                        binding.TargetMethod,
                        binding.Arguments.Select(argument => new SceneGraphBindingArgument(argument.ParameterName, argument.Source,
                            argument.Literal is { } literal ? literal.CloneElement() : null)).ToArray()));
                }
            }
        }
        var prefabEntities = new List<SceneGraphEntity>();
        foreach (var entity in ordered)
        {
            var components = entity.Components
                .Where(component => component.Type == "component" && instances.ContainsKey(component.Id))
                .Select(component => instances[component.Id])
                .ToList();
            prefabEntities.Add(new SceneGraphEntity
            {
                Id = entityIdMap[entity.Id],
                Name = entity.Id == rootEntity.Id ? name.Trim() : entity.Name,
                ParentId = entity.Id == rootEntity.Id || entity.Parent is null ? null
                    : entityIdMap.TryGetValue(entity.Parent, out var mappedParent) ? mappedParent : null,
                Transform = new SceneGraphTransform(
                    new SceneGraphVector3(entity.Transform.Position.ElementAtOrDefault(0), entity.Transform.Position.ElementAtOrDefault(1), entity.Transform.Position.ElementAtOrDefault(2)),
                    new SceneGraphVector3(entity.Transform.Rotation.ElementAtOrDefault(0), entity.Transform.Rotation.ElementAtOrDefault(1), entity.Transform.Rotation.ElementAtOrDefault(2)),
                    new SceneGraphVector3(
                        entity.Transform.Scale.ElementAtOrDefault(0) == 0 ? 1 : entity.Transform.Scale.ElementAtOrDefault(0),
                        entity.Transform.Scale.ElementAtOrDefault(1) == 0 ? 1 : entity.Transform.Scale.ElementAtOrDefault(1),
                        entity.Transform.Scale.ElementAtOrDefault(2) == 0 ? 1 : entity.Transform.Scale.ElementAtOrDefault(2))),
                Components = components
            });
        }
        var prefab = new SceneGraphPrefab
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Description = "Customised entity saved as a reusable prefab from " + rootEntity.Name + " in " + relativeScene + ".",
            Category = "Custom",
            TemplateId = "custom.entity",
            TemplateVersion = 1,
            Entities = prefabEntities
        };
        var issues = SceneGraphDocumentValidator.ValidateDocument(new SceneGraphDocument
        {
            Id = prefab.Id,
            Name = prefab.Name,
            Entities = prefab.Entities,
            Dimension = scene.Dimension,
            LightingStyle = scene.LightingStyle
        }, SharedRegistry);
        if (issues.Count > 0) throw new GamesCanonicalException(issues[0].Message);
        var serialized = SceneGraphSerialization.WritePrefab(prefab, indented: true) + "\n";
        var bytes = Utf8.GetBytes(serialized);
        EnsureDirectory(Path.Combine(root, PrefabsFolder));
        var relative = UniquePath(root, PrefabsFolder, Slug(name), ".prefab");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var asset = new GamesCanonicalAssetRef(Guid.NewGuid().ToString("N"), name, relative, "prefab", hash);
        var updatedProject = project with { Assets = [.. project.Assets, asset] };
        ValidateProject(updatedProject);
        var absolute = Path.Combine(root, relative);
        await WriteNewAsync(absolute, serialized, token).ConfigureAwait(false);
        try
        {
            await CommitProjectAsync(root, project, updatedProject, token).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(absolute);
            throw;
        }
        return new GamesPrefabCreationResult(asset, []);
    }

    public async Task<GamesCanonicalEventBinding> AddEventBindingAsync(string projectRoot, string scenePath,
        string entityId, string sourceComponentId, string sourceEvent, string targetComponentId, string targetMethod,
        IReadOnlyDictionary<string, JsonElement>? arguments, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var source = entity.Components.FirstOrDefault(component => component.Id == sourceComponentId)
            ?? throw new GamesCanonicalException("The source component " + sourceComponentId + " does not exist on entity " + entity.Name + ".");
        if (source.Type != "component")
            throw new GamesCanonicalException("Event bindings start from a shared Scene Graph component; " + source.Name + " is a " + source.Type + " component.");
        GamesCanonicalComponent? target = null;
        foreach (var candidateEntity in scene.Entities)
            foreach (var candidate in candidateEntity.Components)
                if (string.Equals(candidate.Id, targetComponentId, StringComparison.Ordinal)) target = candidate;
        if (target is null) throw new GamesCanonicalException("The target component " + targetComponentId + " does not exist in " + relative + ".");
        if (target.Type != "component")
            throw new GamesCanonicalException("The target component " + target.Name + " must be a shared Scene Graph component.");
        var sourceDefinition = SharedRegistry.Resolve(source.Definition!, source.DefinitionVersion)
            ?? throw new GamesCanonicalException("Component " + source.Name + " references an unregistered definition.");
        var targetDefinition = SharedRegistry.Resolve(target.Definition!, target.DefinitionVersion)
            ?? throw new GamesCanonicalException("Component " + target.Name + " references an unregistered definition.");
        var eventDefinition = sourceDefinition.Events.FirstOrDefault(item => string.Equals(item.Name, sourceEvent, StringComparison.Ordinal))
            ?? throw new GamesCanonicalException("Component " + sourceDefinition.DisplayName + " does not expose event '" + sourceEvent + "'.");
        var method = targetDefinition.Methods.FirstOrDefault(item => string.Equals(item.Name, targetMethod, StringComparison.Ordinal))
            ?? throw new GamesCanonicalException("Component " + targetDefinition.DisplayName + " does not expose method '" + targetMethod + "'.");
        var bindings = new List<GamesCanonicalBindingArgument>();
        foreach (var parameter in method.Parameters)
        {
            string? sourceValue = null;
            JsonElement? literal = null;
            var payload = eventDefinition.Payload.FirstOrDefault(field => string.Equals(field.Name, parameter.Name, StringComparison.OrdinalIgnoreCase))
                ?? (eventDefinition.Payload.Length == 1 ? eventDefinition.Payload[0] : null);
            if (payload is not null && SceneGraphValueValidator.AreCompatible(payload.Type, parameter.Type))
                sourceValue = eventDefinition.Payload.Length == 1 && payload == eventDefinition.Payload[0]
                    ? "$" : "$payload." + payload.Name;
            else if (arguments is not null && arguments.TryGetValue(parameter.Name, out var given))
            {
                var error = SceneGraphValueValidator.Validate(parameter.Type, given, targetDefinition.DisplayName + "." + method.Name + "." + parameter.Name);
                if (error is not null) throw new GamesCanonicalException(error);
                sourceValue = "literal:" + given.GetRawText();
                literal = given.CloneElement();
            }
            else if (parameter.DefaultValue is { } fallback)
            {
                sourceValue = "literal:" + fallback.GetRawText();
                literal = fallback.CloneElement();
            }
            else if (parameter.Required)
                throw new GamesCanonicalException("Method " + targetDefinition.DisplayName + "." + method.Name + " needs argument '" +
                    parameter.Name + "'; the " + eventDefinition.Name + " event does not provide a compatible payload value.");
            if (sourceValue is not null)
                bindings.Add(new GamesCanonicalBindingArgument(parameter.Name, sourceValue, literal));
        }
        var binding = new GamesCanonicalEventBinding(Guid.NewGuid().ToString("N"), sourceEvent, targetComponentId, targetMethod, bindings.ToArray());
        var shared = ToSharedBinding(binding);
        var issues = new List<SceneGraphValidationIssue>();
        SceneGraphDocumentValidator.PlanBinding(shared, sourceDefinition, targetDefinition, issues);
        if (issues.Count > 0) throw new GamesCanonicalException(issues[0].Message);
        var existingBindings = source.EventBindings ?? [];
        if (existingBindings.Length >= SceneGraphSchema.MaximumBindingsPerComponent)
            throw new GamesCanonicalException("Component " + source.Name + " has too many event bindings.");
        var updatedSource = source with { EventBindings = [.. existingBindings, binding] };
        var updatedEntity = entity with { Components = entity.Components.Select(component => component.Id == sourceComponentId ? updatedSource : component).ToArray() };
        var updatedScene = scene with { Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray() };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return binding;
    }

    public async Task<GamesCanonicalEventBinding> RemoveEventBindingAsync(string projectRoot, string scenePath,
        string entityId, string componentId, string bindingId, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relative))
            throw new GamesCanonicalException("The scene " + relative + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var component = entity.Components.FirstOrDefault(item => item.Id == componentId)
            ?? throw new GamesCanonicalException("The component " + componentId + " does not exist on entity " + entity.Name + ".");
        if (component.Type != "component")
            throw new GamesCanonicalException("Event bindings belong to shared Scene Graph components; " + component.Name + " is a " + component.Type + " component.");
        var existingBindings = component.EventBindings ?? [];
        var binding = existingBindings.FirstOrDefault(item => string.Equals(item.Id, bindingId, StringComparison.Ordinal))
            ?? throw new GamesCanonicalException("The event binding " + bindingId + " does not exist on component " + component.Name + ".");
        var updatedComponent = component with
        {
            EventBindings = existingBindings.Where(item => !string.Equals(item.Id, bindingId, StringComparison.Ordinal)).ToArray()
        };
        var updatedEntity = entity with
        {
            Components = entity.Components.Select(item => item.Id == componentId ? updatedComponent : item).ToArray()
        };
        var updatedScene = scene with
        {
            Entities = scene.Entities.Select(item => item.Id == entityId ? updatedEntity : item).ToArray()
        };
        ValidateScene(updatedScene);
        await ApplySceneRevisionAsync(root, relative, scene, updatedScene, token).ConfigureAwait(false);
        return binding;
    }

    public async Task<GamesCanonicalScriptRef> CreateVisualGraphAsync(string projectRoot, string scenePath, string entityId,
        string name, string? folder, CancellationToken token)
    {
        name = name?.Trim() ?? "";
        ValidateIdentifier(name, "visual graph name");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relativeScene = ValidateScenePath(scenePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Scenes.All(scene => scene.Path != relativeScene))
            throw new GamesCanonicalException("The scene " + relativeScene + " is not part of this project.");
        var scene = await OpenSceneAsync(root, relativeScene, token).ConfigureAwait(false);
        var graph = GamesSceneGraphAutomationGraph.Build(scene, entityId, SharedRegistry);
        if (graph.Nodes.Count == 0)
            throw new GamesCanonicalException("Entity " + entityId + " has no typed event bindings to project into a visual graph. Add a binding in the Inspector first.");
        var content = AutomationGraphCodec.Serialize(graph);
        if (!AutomationGraphCodec.TryDeserialize(content, out _))
            throw new GamesCanonicalException("The generated Automations Graph document did not validate.");
        var folderRelative = (folder ?? "").Trim().Trim('/');
        if (folderRelative.Length == 0) folderRelative = ScriptsFolder;
        folderRelative = ValidateRelativePath(folderRelative, "script folder");
        if (!folderRelative.StartsWith(ScriptsFolder, StringComparison.Ordinal)
            || (folderRelative.Length > ScriptsFolder.Length && folderRelative[ScriptsFolder.Length] != '/'))
            throw new GamesCanonicalException("A script folder must be scripts or a folder under scripts/.");
        var absoluteFolder = Path.Combine(root, folderRelative.Replace('/', Path.DirectorySeparatorChar));
        EnsureDirectory(absoluteFolder);
        var relative = UniquePath(root, folderRelative, Slug(name), ".9to1graph.json");
        var bytes = Utf8.GetBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await WriteNewAsync(Path.Combine(root, relative), content, token).ConfigureAwait(false);
        return new GamesCanonicalScriptRef(name, "visual", relative, hash,
            "Shared Automations Graph visual script generated from " + (graph.Edges.Count) +
            " typed Scene Graph event binding" + (graph.Edges.Count == 1 ? "" : "s") + " on entity " + entityId +
            " (shared graph codec v" + graph.Version + "; nodes=" + graph.Nodes.Count + ", edges=" + graph.Edges.Count + ").");
    }

    public async Task<GamesCanonicalScriptRef> CreateScriptAsync(string projectRoot, string name, string language,
        string? folder, CancellationToken token)
    {
        name = name?.Trim() ?? "";
        ValidateIdentifier(name, "script name");
        var normalized = language?.Trim().ToLowerInvariant() ?? "";
        var languageInfo = (normalized switch
        {
            "csharp" or "c#" => (Id: "csharp", Extension: ".cs", Status: "C# source compiled and executed by the 9to1 C# host when attached to an entity."),
            "9sharp" or "9#" => (Id: "9sharp", Extension: ".9s", Status: "9# source resource on the shared language infrastructure; no UE6 runtime binding is claimed."),
            "verse" => (Id: "verse", Extension: ".verse", Status: "Verse source resource; UE6 Verse compilation and entity integration are engine-backed when the project enables Verse."),
            "cpp" or "c++" => (Id: "cpp", Extension: ".cpp", Status: "C++ source resource for modular UE6 extensions; build integration is required before execution."),
            "rust" => (Id: "rust", Extension: ".rs", Status: "Rust source resource on the shared language infrastructure; runtime host integration is required before execution."),
            "python" => (Id: "python", Extension: ".py", Status: "Python editor automation source; runs in the UE6 Python editor environment."),
            "visual" => (Id: "visual", Extension: ".9to1graph.json", Status: "Shared Automations Graph visual script resource; opens in the shared graph editor."),
            _ => throw new GamesCanonicalException("Script language '" + language + "' is not supported. Choose 9#, Verse, C++, Rust, Python, C# or Visual.")
        });
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        _ = project;
        var folderRelative = (folder ?? "").Trim().Trim('/');
        if (folderRelative.Length == 0) folderRelative = ScriptsFolder;
        folderRelative = ValidateRelativePath(folderRelative, "script folder");
        if (!folderRelative.StartsWith(ScriptsFolder, StringComparison.Ordinal)
            || (folderRelative.Length > ScriptsFolder.Length && folderRelative[ScriptsFolder.Length] != '/'))
            throw new GamesCanonicalException("A script folder must be scripts or a folder under scripts/.");
        var absoluteFolder = Path.Combine(root, folderRelative.Replace('/', Path.DirectorySeparatorChar));
        EnsureDirectory(absoluteFolder);
        var relative = UniquePath(root, folderRelative, Slug(name), languageInfo.Extension);
        var content = ScriptTemplate(languageInfo.Id, name);
        var bytes = Utf8.GetBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await WriteNewAsync(Path.Combine(root, relative), content, token).ConfigureAwait(false);
        return new GamesCanonicalScriptRef(name, languageInfo.Id, relative, hash, languageInfo.Status);
    }

    public async Task<GamesCanonicalAssetRef> CreateAssetResourceAsync(string projectRoot, string tileId, string name,
        string? sourcePath, CancellationToken token)
    {
        name = name?.Trim() ?? "";
        ValidateDisplayName(name, "asset name");
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Assets.Any(asset => string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new GamesCanonicalException("An asset named " + name + " already exists in this project. Choose another name.");
        var tile = tileId?.Trim().ToLowerInvariant() ?? "";
        var source = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath.Trim();
        switch (tile)
        {
            case "mesh.imported":
                if (source is null) throw new GamesCanonicalException("Choose a mesh file to import, then Create.");
                return await ImportAssetAsync(root, source, name, "mesh", token).ConfigureAwait(false);
            case "other.video":
                if (source is null) throw new GamesCanonicalException("Choose a video file to import, then Create.");
                return await ImportAssetAsync(root, source, name, "video", token).ConfigureAwait(false);
            case "other.font":
                if (source is null) throw new GamesCanonicalException("Choose a font file to import, then Create.");
                return await ImportAssetAsync(root, source, name, "font", token).ConfigureAwait(false);
            case "texture.2d" when source is not null:
                return await ImportAssetAsync(root, source, name, "texture", token).ConfigureAwait(false);
            case "sound.effect" when source is not null:
                return await ImportAssetAsync(root, source, name, "sound-effect", token).ConfigureAwait(false);
            case "sound.looping" when source is not null:
                return await ImportAssetAsync(root, source, name, "looping-audio", token).ConfigureAwait(false);
            case "animation.skeletal" when source is not null:
                return await ImportAssetAsync(root, source, name, "skeletal-animation", token).ConfigureAwait(false);
        }
        var (kind, folder, extension, bytes) = tile switch
        {
            "material.base" => ("material", "materials", ".9material.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.material.base", ["version"] = 1, ["name"] = name,
                    ["shadingModel"] = "DefaultLit", ["blendMode"] = "Opaque",
                    ["parameters"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "BaseColor", ["type"] = "Color", ["value"] = "#CCCCCCFF" },
                        new Dictionary<string, object?> { ["name"] = "Metallic", ["type"] = "Number", ["value"] = 0.0 },
                        new Dictionary<string, object?> { ["name"] = "Roughness", ["type"] = "Number", ["value"] = 0.5 }
                    }
                })),
            "material.object" => ("material-instance", "materials", ".9material-instance.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.material.instance", ["version"] = 1, ["name"] = name,
                    ["parent"] = "", ["parameters"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "Tint", ["type"] = "Color", ["value"] = "#FFFFFFFF" }
                    }
                })),
            "sound.effect" => ("sound-effect", "audio", ".wav", WavBytes(0.25, 440, true)),
            "sound.looping" => ("looping-audio", "audio", ".wav", WavBytes(1.0, 220, false)),
            "sound.pgc" => ("pgc-audio", "audio", ".9metasound.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.metasound", ["version"] = 1, ["name"] = name,
                    ["engine"] = "MetaSound", ["parameters"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "Pitch", ["type"] = "Number", ["value"] = 1.0 },
                        new Dictionary<string, object?> { ["name"] = "Gain", ["type"] = "Number", ["value"] = 1.0 }
                    },
                    ["graph"] = Array.Empty<object>()
                })),
            "vfx.niagara" => ("niagara", "vfx", ".9niagara.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.niagara.system", ["version"] = 1, ["name"] = name,
                    ["emitters"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "Spark", ["rate"] = 20.0, ["lifetime"] = 0.6, ["color"] = "#FFFFFFFF" }
                    }
                })),
            "mesh.modelled" => ("mesh", "meshes", ".obj", Utf8.GetBytes(ModelCubeObj(name))),
            "animation.skeletal" or "animation.object" => (tile == "animation.skeletal" ? "skeletal-animation" : "object-animation", "animations", ".9animation.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.animation", ["version"] = 1, ["name"] = name,
                    ["kind"] = tile == "animation.skeletal" ? "skeletal" : "object",
                    ["duration"] = 1.0, ["channels"] = Array.Empty<object>()
                })),
            "animation.graph" => ("animation-graph", "animations", ".9animation-graph.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.animation-graph", ["version"] = 1, ["name"] = name,
                    ["parameters"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "Speed", ["type"] = "Number", ["value"] = 0.0 },
                        new Dictionary<string, object?> { ["name"] = "Grounded", ["type"] = "Boolean", ["value"] = "true" }
                    },
                    ["states"] = Array.Empty<object>()
                })),
            "animation.sequence" => ("sequence", "sequences", ".9sequence.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.sequence", ["version"] = 1, ["name"] = name,
                    ["duration"] = 1.0, ["cues"] = Array.Empty<object>()
                })),
            "data.table" => ("data-table", "data", ".9data.json",
                JsonBytes(new Dictionary<string, object?>
                {
                    ["schema"] = "9to1.data-table", ["version"] = 1, ["name"] = name,
                    ["columns"] = new object[]
                    {
                        new Dictionary<string, object?> { ["name"] = "Id", ["type"] = "String" },
                        new Dictionary<string, object?> { ["name"] = "Value", ["type"] = "Number" }
                    },
                    ["rows"] = Array.Empty<object>()
                })),
            "texture.2d" => ("texture", "textures", ".png", CheckerPng(32)),
            "other.data-asset" => ("data-asset", "data", ".9data-asset.json",
                JsonBytes(new Dictionary<string, object?> { ["schema"] = "9to1.data-asset", ["version"] = 1, ["name"] = name, ["properties"] = new Dictionary<string, object?>() })),
            "other.physical-material" => ("physical-material", "materials", ".9physical-material.json",
                JsonBytes(new Dictionary<string, object?> { ["schema"] = "9to1.physical-material", ["version"] = 1, ["name"] = name, ["friction"] = 0.7, ["restitution"] = 0.1 })),
            _ => throw new GamesCanonicalException("Asset tile '" + tileId + "' is not supported.")
        };
        EnsureDirectory(Path.Combine(root, AssetsFolder, folder));
        var relative = UniquePath(root, AssetsFolder + "/" + folder, Slug(name), extension);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var asset = new GamesCanonicalAssetRef(Guid.NewGuid().ToString("N"), name, relative, kind, hash);
        var updated = project with { Assets = [.. project.Assets, asset] };
        ValidateProject(updated);
        var absolute = Path.Combine(root, relative);
        await WriteNewBytesAsync(absolute, bytes, token).ConfigureAwait(false);
        try
        {
            await CommitProjectAsync(root, project, updated, token).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(absolute);
            throw;
        }
        return asset;
    }

    public async Task<string> ReadResourceAsync(string projectRoot, string relativePath, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateStudioResourcePath(relativePath);
        return await ReadTextBoundedAsync(Path.Combine(root, relative), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
    }

    private static readonly SemaphoreSlim ResourceWrites = new(1, 1);

    public async Task WriteResourceAsync(string projectRoot, string relativePath, string text, CancellationToken token)
    {
        var project = await OpenProjectAsync(projectRoot, token).ConfigureAwait(false);
        var expected = await ReadResourceAsync(projectRoot, relativePath, token).ConfigureAwait(false);
        await WriteReviewedResourceAsync(projectRoot, project.Id, relativePath, expected, text, token).ConfigureAwait(false);
    }

    public async Task WriteReviewedResourceAsync(string projectRoot, string projectId, string relativePath,
        string expectedText, string text, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(expectedText);
        token.ThrowIfCancellationRequested();
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateStudioResourcePath(relativePath);
        if (!(relative.StartsWith(ScriptsFolder + "/", StringComparison.Ordinal) || relative.StartsWith(UiFolder + "/", StringComparison.Ordinal)))
            throw new GamesCanonicalException("Only project source resources under scripts/ or ui/ can be edited here.");
        if (text.Contains('\0') || Utf8.GetByteCount(text) > GamesCanonicalFormat.MaximumDocumentBytes)
            throw new GamesCanonicalException("Choose a UTF-8 source file within the project document limit.");
        if (relative.EndsWith(GamesCanonicalFormat.UiExtension, StringComparison.OrdinalIgnoreCase))
        {
            try { GamesHudHostContract.ReadButtons(text); }
            catch (GamesHudWiringException error) { throw new GamesCanonicalException("The CUI resource is not valid. " + error.Message, error); }
        }

        var absolute = Path.Combine(root, relative);
        await ResourceWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await OpenProjectAsync(root, token).ConfigureAwait(false);
            if (current.Id != projectId || string.IsNullOrWhiteSpace(projectId))
                throw new GamesCanonicalException("The project changed on disk. Reopen it to review the current source.");
            if (await ReadResourceAsync(root, relative, token).ConfigureAwait(false) != expectedText)
                throw new GamesCanonicalException("The source changed on disk. Your draft is still open. Copy it before reloading.");
            await WriteAtomicBytesAsync(absolute, Utf8.GetBytes(text), token, async () =>
            {
                var latest = await OpenProjectAsync(root, token).ConfigureAwait(false);
                if (latest.Id != projectId || await ReadResourceAsync(root, relative, token).ConfigureAwait(false) != expectedText)
                    throw new GamesCanonicalException("The project or source changed during save. Your draft is still open.");
            }).ConfigureAwait(false);
        }
        finally { ResourceWrites.Release(); }
    }

    public async Task<byte[]> ReadPictureResourceAsync(string projectRoot, string projectId, string relativePath, CancellationToken token)
    {
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var path = ValidateStudioResourcePath(relativePath);
        var project = await OpenProjectAsync(root, token).ConfigureAwait(false);
        if (project.Id != projectId || !path.StartsWith(AssetsFolder + "/", StringComparison.Ordinal) ||
            project.Assets.FirstOrDefault(asset => asset.Path == path) is not { } picture)
            throw new GamesCanonicalException("Choose an image listed in this project's assets.");
        var bytes = await ReadBoundedAsync(Path.Combine(root, path), MaximumAssetBytes, token).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(picture.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new GamesCanonicalException("The picture changed since it was added to this project. Review it before opening.");
        return bytes;
    }

    private static string ValidateStudioResourcePath(string value)
    {
        if (!GamesCanonicalFormat.IsProjectRelativePath(value))
            throw new GamesCanonicalException("Choose a visible project resource with a portable file name.");
        var path = ValidateRelativePath(value, "resource path");
        if (!(path.StartsWith(ScriptsFolder + "/", StringComparison.Ordinal) || path.StartsWith(UiFolder + "/", StringComparison.Ordinal)
            || path.StartsWith(AssetsFolder + "/", StringComparison.Ordinal)))
            throw new GamesCanonicalException("A project resource path must sit under scripts/, ui/ or assets/.");
        return path;
    }

    private static byte[] JsonBytes(Dictionary<string, object?> value) =>
        Utf8.GetBytes(JsonSerializer.Serialize(value, JsonOptions) + "\n");

    private static byte[] WavBytes(double seconds, double frequency, bool decay)
    {
        const int sampleRate = 44100;
        var samples = (int)Math.Round(seconds * sampleRate);
        var dataBytes = samples * 2;
        var buffer = new byte[44 + dataBytes];
        buffer[0] = (byte)'R'; buffer[1] = (byte)'I'; buffer[2] = (byte)'F'; buffer[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 36 + dataBytes);
        buffer[8] = (byte)'W'; buffer[9] = (byte)'A'; buffer[10] = (byte)'V'; buffer[11] = (byte)'E';
        buffer[12] = (byte)'f'; buffer[13] = (byte)'m'; buffer[14] = (byte)'t'; buffer[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34, 2), 16);
        buffer[36] = (byte)'d'; buffer[37] = (byte)'a'; buffer[38] = (byte)'t'; buffer[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40, 4), dataBytes);
        for (var index = 0; index < samples; index++)
        {
            var time = index / (double)sampleRate;
            var envelope = decay ? Math.Max(0, 1.0 - time / Math.Max(seconds, 1e-6)) : 1.0;
            var sample = (short)Math.Clamp(Math.Sin(2 * Math.PI * frequency * time) * envelope * 12000, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(44 + index * 2, 2), sample);
        }
        return buffer;
    }

    private static byte[] CheckerPng(int size)
    {
        var raw = new byte[(size * 4 + 1) * size];
        var offset = 0;
        for (var y = 0; y < size; y++)
        {
            raw[offset++] = 0;
            for (var x = 0; x < size; x++)
            {
                var bright = ((x / 4 + y / 4) % 2) == 0;
                raw[offset++] = bright ? (byte)0x33 : (byte)0x22;
                raw[offset++] = bright ? (byte)0x99 : (byte)0x66;
                raw[offset++] = bright ? (byte)0xE6 : (byte)0xAA;
                raw[offset++] = 255;
            }
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WritePngChunk(png, "IHDR", [.. BinaryBigEndian((uint)size), .. BinaryBigEndian((uint)size), 8, 6, 0, 0, 0]);
        WritePngChunk(png, "IDAT", compressed.ToArray());
        WritePngChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] BinaryBigEndian(uint value) => [ (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value ];

    private static void WritePngChunk(Stream stream, string name, byte[] data)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        stream.Write(BinaryBigEndian((uint)data.Length));
        stream.Write(nameBytes);
        stream.Write(data);
        var crc = Crc32([.. nameBytes, .. data]);
        stream.Write(BinaryBigEndian(crc));
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static string ModelCubeObj(string name) =>
        "# 9to1 modelled cube mesh: " + name + "\n" +
        "o " + Slug(name).Replace('-', '_') + "\n" +
        "v -50 -50 -50\nv 50 -50 -50\nv 50 50 -50\nv -50 50 -50\nv -50 -50 50\nv 50 -50 50\nv 50 50 50\nv -50 50 50\n" +
        "vt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n" +
        "f 1/1 2/2 3/3 4/4\nf 5/1 8/4 7/3 6/2\nf 1/1 5/2 6/3 2/4\nf 2/1 6/2 7/3 3/4\nf 3/1 7/2 8/3 4/4\nf 4/1 8/2 5/3 1/4\n";

    private static string ScriptTemplate(string language, string name) => language switch
    {
        "csharp" => CsharpTemplate(name, new Dictionary<string, JsonElement>()),
        "9sharp" => "// 9# source resource created by 9to1 Games.\n// Manage this source through the shared 9to1 language infrastructure and source editor.\n// Script: " + name + "\n",
        "verse" => "# Verse source resource created by 9to1 Games for Unreal Engine 6.\n# Script: " + name + "\nusing { /Verse.org/Simulation }\n\n" + name + " := class:\n    Name : string = \"" + name + "\"\n",
        "cpp" => "// C++ source resource created by 9to1 Games for a modular Unreal Engine 6 extension.\n// Script: " + name + "\nnamespace NineToOne::Games::" + name + "\n{\n    int Version() { return 1; }\n}\n",
        "rust" => "//! Rust source resource created by 9to1 Games on the shared language infrastructure.\n//! Script: " + name + "\n\npub struct " + name + ";\n\nimpl " + name + " {\n    pub fn version(&self) -> u32 { 1 }\n}\n",
        "python" => "\"\"\"Python editor automation script created by 9to1 Games.\n\nScript: " + name + "\nUse inside the Unreal Engine 6 Python editor environment or shared 9to1 tooling.\n\"\"\"\n\n\ndef run() -> str:\n    return \"" + name + " ready\"\n",
        "visual" => AutomationGraphCodec.Serialize(AutomationGraphDefinition.Empty),
        _ => ""
    };

    private static string CsharpTemplate(string className, IReadOnlyDictionary<string, JsonElement> properties)
    {
        var text = new StringBuilder();
        text.Append("namespace NineToOne.Games.Gameplay;\n\n");
        text.Append("// Generated starter for the canonical C# component. Games owns this file;\n");
        text.Append("// the 9to1 C# host compiles it and exposes the scalar properties below.\n");
        text.Append("public sealed class ").Append(className).Append("\n{\n");
        if (properties.Count == 0)
            text.Append("    // No exposed properties yet. Add them in the Games Inspector.\n");
        foreach (var (key, value) in properties)
        {
            var type = value.ValueKind switch
            {
                JsonValueKind.String => "string",
                JsonValueKind.True or JsonValueKind.False => "bool",
                _ => "double"
            };
            var literal = value.ValueKind switch
            {
                JsonValueKind.String => JsonSerializer.Serialize(value.GetString() ?? ""),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => value.GetRawText()
            };
            text.Append("    public ").Append(type).Append(' ').Append(key).Append(" { get; set; } = ").Append(literal).Append(";\n");
        }
        text.Append("    public int ClickCount { get; private set; } = 0;\n");
        text.Append("    public string LastAction { get; private set; } = \"Ready\";\n");
        text.Append("\n    // Invoked by the 9to1 HUD host when the bound HUD button is clicked.\n");
        text.Append("    public void OnSpinClicked()\n    {\n        ClickCount++;\n        LastAction = \"Spin clicked\";\n    }\n");
        text.Append("}\n");
        return text.ToString();
    }

    private static void EnsureDirectory(string path)
    {
        DemandUnlinkedPath(path);
        Directory.CreateDirectory(path);
        DemandUnlinkedPath(path);
    }

    private static string RequireDirectory(string? path, string message)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new GamesCanonicalException(message);
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new GamesCanonicalException(message + " " + error.Message, error); }
        DemandUnlinkedPath(full);
        if (!Directory.Exists(full)) throw new GamesCanonicalException(message);
        return full;
    }

    private static string UniquePath(string root, string folder, string slug, string extension)
    {
        for (var suffix = 1; suffix <= 1000; suffix++)
        {
            var name = suffix == 1 ? slug : slug + "-" + suffix;
            var relative = folder + "/" + name + extension;
            if (!File.Exists(Path.Combine(root, relative)) && !Directory.Exists(Path.Combine(root, relative)))
                return relative;
        }
        throw new GamesCanonicalException("Too many files already use the name " + slug + " in " + folder + ".");
    }

    private static string Slug(string value)
    {
        var text = new StringBuilder();
        var lastDash = true;
        foreach (var character in value.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character)) { text.Append(character); lastDash = false; }
            else if (!lastDash) { text.Append('-'); lastDash = true; }
        }
        var slug = text.ToString().Trim('-');
        return slug.Length == 0 ? "item" : slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }

    private async Task<string> ReadTextBoundedAsync(string path, int maximum, CancellationToken token)
    {
        var bytes = await ReadBoundedAsync(path, maximum, token).ConfigureAwait(false);
        try { return Utf8.GetString(bytes); }
        catch (System.Text.DecoderFallbackException error)
        {
            throw new GamesCanonicalException("The project file is not valid UTF-8: " + path + ".", error);
        }
    }

    private async Task<byte[]> ReadBoundedAsync(string path, int maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DemandUnlinkedPath(path);
        if (!File.Exists(path)) throw new GamesCanonicalException("The file does not exist: " + path + ".");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("Games cannot read a linked project file: " + path + ".");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > maximum)
            throw new GamesCanonicalException("The project file exceeds its " + maximum + " byte limit: " + path + ".");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() >= 0)
            throw new GamesCanonicalException("The project file changed during the read.");
        return bytes;
    }

    private async Task WriteAtomicAsync(string path, string text, CancellationToken token)
    {
        await WriteAtomicBytesAsync(path, Utf8.GetBytes(text), token).ConfigureAwait(false);
    }

    private async Task WriteNewAsync(string path, string text, CancellationToken token)
    {
        await WriteNewBytesAsync(path, Utf8.GetBytes(text), token).ConfigureAwait(false);
    }

    private async Task WriteNewBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        await DemandWriteAsync(token).ConfigureAwait(false);
        await CreateBytesAsync(path, bytes, token).ConfigureAwait(false);
    }

    private static async Task CreateBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        DemandUnlinkedPath(path);
        var created = false;
        try
        {
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            created = true;
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        catch
        {
            if (created) TryDeleteFile(path);
            throw;
        }
    }

    private async Task WriteAtomicBytesAsync(string path, byte[] bytes, CancellationToken token,
        Func<Task>? revalidate = null)
    {
        DemandUnlinkedPath(path);
        var directory = Path.GetDirectoryName(path) ?? throw new GamesCanonicalException("The project file has no directory: " + path + ".");
        EnsureDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(path) + ".9to1-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            await CreateBytesAsync(temp, bytes, token).ConfigureAwait(false);
            await DemandWriteAsync(token).ConfigureAwait(false);
            if (revalidate is not null) await revalidate().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            DemandUnlinkedPath(path);
            DemandUnlinkedPath(temp);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) TryDeleteFile(temp);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { DemandUnlinkedPath(path); if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { DemandUnlinkedPath(path); if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException) { }
    }
}
