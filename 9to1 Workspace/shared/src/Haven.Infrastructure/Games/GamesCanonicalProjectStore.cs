using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>File-backed store for the engine-independent canonical games format.
/// It owns only 9to1 authored state: .9to1game, .scene, imported assets and the
/// derived GFA staging map. It never writes project.godot, .tscn, a .uproject or
/// an engine-native file, and it never starts an engine, editor or compiler.</summary>
public sealed class GamesCanonicalProjectStore : IGamesCanonicalProjectStore
{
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

        var created = false;
        try
        {
            Directory.CreateDirectory(root);
            created = true;
            foreach (var folder in new[] { ScenesFolder, AssetsFolder, ScriptsFolder, UiFolder })
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(root, folder));
            }
            // The scene is durable before the project entry references it.
            await WriteAtomicAsync(Path.Combine(root, scenePath), Serialize(scene), token).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(root, GamesCanonicalFormat.ProjectFileName), Serialize(project), token).ConfigureAwait(false);
            return project;
        }
        catch (OperationCanceledException)
        {
            if (created) TryDeleteDirectory(root);
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (created) TryDeleteDirectory(root);
            throw new GamesCanonicalException("Games could not create the canonical project in " + root +
                ". The files it wrote there were removed; no project was registered. " + error.Message, error);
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
            await WriteAtomicAsync(Path.Combine(root, GamesCanonicalFormat.ProjectFileName), Serialize(updated), token).ConfigureAwait(false);
            return sceneRef;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            if (wroteScene) TryDeleteFile(sceneAbsolute);
            throw new GamesCanonicalException("Could not add scene " + name + ". The project was not changed. " + error.Message, error);
        }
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
        await WriteAtomicAsync(Path.Combine(root, relative), Serialize(updated), token).ConfigureAwait(false);
        return entity;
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
            exposed.Count == 0 ? null : exposed, null);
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
            await WriteAtomicAsync(Path.Combine(root, relative), Serialize(updated), token).ConfigureAwait(false);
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
        ValidatePropertyValue(value);
        var root = RequireDirectory(projectRoot, "The game project folder does not exist.");
        var relative = ValidateScenePath(scenePath);
        var scene = await OpenSceneAsync(root, relative, token).ConfigureAwait(false);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in " + relative + ".");
        var component = entity.Components.FirstOrDefault(item => item.Id == componentId)
            ?? throw new GamesCanonicalException("The component " + componentId + " does not exist on entity " + entity.Name + ".");
        if (!string.Equals(component.Type, "csharp", StringComparison.Ordinal))
            throw new GamesCanonicalException("Only a C# component exposes editable properties. " + component.Name + " is a " + component.Type + " component.");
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
        await WriteAtomicAsync(Path.Combine(root, relative), Serialize(updated), token).ConfigureAwait(false);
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
            var info = new FileInfo(source);
            if (info.Length > MaximumAssetBytes)
                throw new GamesCanonicalException("The asset is larger than the 64 MiB import limit.");
            bytes = await File.ReadAllBytesAsync(source, token).ConfigureAwait(false);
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
        try
        {
            await WriteNewBytesAsync(absolute, bytes, token).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(root, GamesCanonicalFormat.ProjectFileName), Serialize(updated), token).ConfigureAwait(false);
            return asset;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            TryDeleteFile(absolute);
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
            AppendDigest(digest, GamesCanonicalFormat.ProjectFileName, projectBytes);
            foreach (var asset in project.Assets.OrderBy(item => item.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var bytes = await ReadBoundedAsync(Path.Combine(root, asset.Path), MaximumAssetBytes, token).ConfigureAwait(false);
                AppendDigest(digest, asset.Path, bytes);
            }
            foreach (var ui in project.Ui.OrderBy(item => item.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var bytes = await ReadBoundedAsync(Path.Combine(root, ui.Path), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
                AppendDigest(digest, ui.Path, bytes);
            }
            foreach (var sceneRef in project.Scenes.OrderBy(item => item.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var bytes = await ReadBoundedAsync(Path.Combine(root, sceneRef.Path), GamesCanonicalFormat.MaximumDocumentBytes, token).ConfigureAwait(false);
                AppendDigest(digest, sceneRef.Path, bytes);
                var sceneRevision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
                entries.Add(new GamesCanonicalStageEntry(sceneRef.Id, "scene", sceneRef.Path,
                    "/Game/9to1/Scenes/" + sceneRef.Id, sceneRevision, false));
                var scene = ParseScene(Utf8.GetString(bytes));
                ValidateScene(scene);
                foreach (var entity in scene.Entities)
                {
                    entries.Add(new GamesCanonicalStageEntry(entity.Id, "entity", sceneRef.Path,
                        "/Game/9to1/Scenes/" + sceneRef.Id + "#entity/" + entity.Id, sceneRevision, false));
                    foreach (var component in entity.Components)
                    {
                        entries.Add(new GamesCanonicalStageEntry(component.Id, "component", sceneRef.Path,
                            "/Game/9to1/Scenes/" + sceneRef.Id + "#entity/" + entity.Id + "/component/" + component.Id,
                            sceneRevision, false));
                    }
                }
            }
            foreach (var asset in project.Assets)
                entries.Add(new GamesCanonicalStageEntry(asset.Id, "asset", asset.Path,
                    "/Game/9to1/Assets/" + asset.Id, "sha256:" + asset.Sha256, false));
            foreach (var ui in project.Ui)
                entries.Add(new GamesCanonicalStageEntry(ui.Id, "ui", ui.Path,
                    "/Game/9to1/Ui/" + ui.Id, "sha256:", false));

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
            Directory.CreateDirectory(stagingRoot);
            await WriteAtomicAsync(Path.Combine(stagingRoot, "mapping.json"), Serialize(mapping), token).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(stagingRoot, "stage.json"), Serialize(stage), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            throw new GamesCanonicalException("Could not write the derived staging map. Canonical project files were not changed. " + error.Message, error);
        }
        return stage;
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
            // A legacy version 1 manifest is a project.9to1game sidecar for a
            // Godot project, not a canonical UE6 project. It stays with the
            // legacy path and is not listed here.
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
        foreach (var ui in project.Ui)
        {
            if (ui is null) throw new GamesCanonicalException("A UI entry is missing.");
            CanonicalId(ui.Id, "UI identity");
            ValidateDisplayName(ui.Name, "UI name");
            ValidateUiPath(ui.Path);
            if (!uiIds.Add(ui.Id)) throw new GamesCanonicalException("Two UI assets share the identity " + ui.Id + ".");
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
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in scene.Entities)
        {
            if (entity is null) throw new GamesCanonicalException("An entity is missing.");
            CanonicalId(entity.Id, "entity identity");
            ValidateName(entity.Name);
            if (!entityIds.Add(entity.Id)) throw new GamesCanonicalException("Two entities share the identity " + entity.Id + ".");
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
                        break;
                    case "cui":
                        if (component.Resource is null) throw new GamesCanonicalException("The CUI component " + component.Name + " is missing its UI resource path.");
                        ValidateUiPath(component.Resource);
                        if (component.Script is not null)
                            throw new GamesCanonicalException("The CUI component " + component.Name + " cannot also reference a script.");
                        break;
                    default:
                        throw new GamesCanonicalException("Component " + component.Name + " has unknown type '" + component.Type +
                            "'. Supported authoring component types are csharp and cui.");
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
        text.Append("}\n");
        return text.ToString();
    }

    private static string RequireDirectory(string? path, string message)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new GamesCanonicalException(message);
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new GamesCanonicalException(message + " " + error.Message, error); }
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
        if (!File.Exists(path)) throw new GamesCanonicalException("The file does not exist: " + path + ".");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("Games cannot read a linked project file: " + path + ".");
        var info = new FileInfo(path);
        if (info.Length > maximum)
            throw new GamesCanonicalException("The project file exceeds its " + maximum + " byte limit: " + path + ".");
        token.ThrowIfCancellationRequested();
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        if (bytes.LongLength > maximum)
            throw new GamesCanonicalException("The project file exceeds its " + maximum + " byte limit: " + path + ".");
        return bytes;
    }

    private static async Task WriteAtomicAsync(string path, string text, CancellationToken token)
    {
        await WriteAtomicBytesAsync(path, Utf8.GetBytes(text), token).ConfigureAwait(false);
    }

    private async Task WriteNewAsync(string path, string text, CancellationToken token)
    {
        await WriteNewBytesAsync(path, Utf8.GetBytes(text), token).ConfigureAwait(false);
    }

    private static async Task WriteNewBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task WriteAtomicBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new GamesCanonicalException("The project file has no directory: " + path + ".");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(path) + ".9to1-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            await WriteNewBytesAsync(temp, bytes, token).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) TryDeleteFile(temp);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
