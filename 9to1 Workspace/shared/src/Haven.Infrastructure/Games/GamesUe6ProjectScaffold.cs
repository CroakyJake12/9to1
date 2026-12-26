using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>The Unreal Engine 6 project layout that sits beside a canonical
/// .9to1game/.scene project. The canonical files remain the authored source;
/// these files only let the real UE6 editor open this folder with the shared
/// 9to1 Games Editor Bridge plugin and a Scene Graph-enabled project content
/// plugin. Nothing here starts or claims an Unreal Editor.</summary>
public sealed record GamesUe6ProjectLayout(
    string ProjectRoot,
    string ProjectFile,
    string ContentPluginName,
    string ContentPluginFolder,
    string DefaultMapPath);

/// <summary>Creates the minimal UE6 project skeleton for a canonical project.
/// Writes only new files under the project root, never touches the canonical
/// .9to1game/.scene files or an existing user-edited scaffold, and copies the
/// content-only 9to1 Games Editor Bridge plugin as real files.</summary>
public static class GamesUe6ProjectScaffold
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private static readonly string[] PluginTextExtensions = [".uplugin", ".py", ".md", ".json", ".txt", ".verse"];
    private static readonly string[] RequiredEditorBridgeFiles =
    [
        "GamesEditorBridge.uplugin",
        "Content/Python/init_unreal.py",
        "Content/Python/ninetoone_ue6_bridge/__init__.py",
        "Content/Python/ninetoone_ue6_bridge/protocol.py",
        "Content/Python/ninetoone_ue6_bridge/server.py",
        "Content/Python/ninetoone_ue6_bridge/editor_adapter.py"
    ];
    private static readonly string[] RequiredProjectExtensionFiles = ["NineToOneExtension.verse"];

    private sealed record ScaffoldSourceFile(string RelativePath, byte[] Bytes);
    private sealed record ScaffoldSources(
        string BridgeDirectory,
        ScaffoldSourceFile[] BridgeFiles,
        string ExtensionDirectory,
        ScaffoldSourceFile[] ExtensionFiles);

    private static string DiscoverCompleteSource(string? explicitDirectory, string environmentVariable,
        string leafFolder, string[] requiredFiles, string missingMessage, string incompletePrefix)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDirectory)) candidates.Add(explicitDirectory);
        var environment = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(environment)) candidates.Add(environment);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "Games", "Unreal", leafFolder));
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 12 && directory is not null; depth++, directory = directory.Parent)
        {
            candidates.Add(Path.Combine(directory.FullName, "9to1 Workspace", "Games", "Source", "Unreal", leafFolder));
            candidates.Add(Path.Combine(directory.FullName, "Games", "Source", "Unreal", leafFolder));
        }
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "9to1 Workspace", "Games", "Source", "Unreal", leafFolder));
            candidates.Add(Path.Combine(current.FullName, "Games", "Source", "Unreal", leafFolder));
        }
        string? incomplete = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\0')) continue;
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            { continue; }
            if (!seen.Add(full)) continue;
            if (!Directory.Exists(full)) continue;
            try
            {
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    incomplete ??= "the source folder is a link at " + full;
                    continue;
                }
                var missing = requiredFiles.FirstOrDefault(relative =>
                    !File.Exists(Path.Combine(full, relative.Replace('/', Path.DirectorySeparatorChar))));
                if (missing is null) return full;
                incomplete ??= full + " is missing " + missing.Replace('/', Path.DirectorySeparatorChar);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                incomplete ??= "the source folder cannot be read at " + full + " (" + error.Message + ")";
            }
        }
        if (incomplete is not null) throw new GamesCanonicalException(incompletePrefix + " " + incomplete);
        throw new GamesCanonicalException(missingMessage);
    }

    public static string DiscoverEditorBridgeSource(string? explicitDirectory = null) =>
        DiscoverCompleteSource(explicitDirectory, "NINE_TO_ONE_GAMES_EDITOR_BRIDGE", "GamesEditorBridge",
            RequiredEditorBridgeFiles,
            "The 9to1 Unreal Engine 6 editor bridge is missing from this Games package. Expected Games/Unreal/GamesEditorBridge/GamesEditorBridge.uplugin and Content/Python bridge files next to the Games application. Reinstall or use a complete 9to1 package.",
            "The 9to1 Unreal Engine 6 editor bridge is incomplete:");

    public static string DiscoverProjectExtensionSource(string? explicitDirectory = null) =>
        DiscoverCompleteSource(explicitDirectory, "NINE_TO_ONE_GAMES_PROJECT_EXTENSION", "GamesProjectExtension",
            RequiredProjectExtensionFiles,
            "The 9to1 Unreal Engine 6 project extension is missing from this Games package. Expected Games/Unreal/GamesProjectExtension/NineToOneExtension.verse next to the Games application. Reinstall or use a complete 9to1 package.",
            "The 9to1 Unreal Engine 6 project extension is incomplete:");

    /// <summary>Reads and validates every required packaged scaffold source before a caller writes a project.
    /// Missing or incomplete package assets fail here rather than after a partial project folder exists.</summary>
    public static async Task PreflightSourcesAsync(string? editorBridgeSourceDirectory, CancellationToken token) =>
        _ = await LoadScaffoldSourcesAsync(editorBridgeSourceDirectory, token).ConfigureAwait(false);

    private static async Task<ScaffoldSources> LoadScaffoldSourcesAsync(string? editorBridgeSourceDirectory, CancellationToken token)
    {
        var bridgeDirectory = DiscoverEditorBridgeSource(editorBridgeSourceDirectory);
        var extensionDirectory = DiscoverProjectExtensionSource();
        var bridgeFiles = await ReadSourceFilesAsync(bridgeDirectory, RequiredEditorBridgeFiles, token).ConfigureAwait(false);
        var extensionFiles = await ReadSourceFilesAsync(extensionDirectory, RequiredProjectExtensionFiles, token).ConfigureAwait(false);
        var pluginFile = bridgeFiles.FirstOrDefault(file =>
            string.Equals(file.RelativePath.Replace('\\', '/'), "GamesEditorBridge.uplugin", StringComparison.Ordinal));
        if (pluginFile is null)
            throw new GamesCanonicalException("The 9to1 Unreal Engine 6 editor bridge is incomplete: GamesEditorBridge.uplugin is missing.");
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(pluginFile.Bytes)) is not JsonObject)
                throw new GamesCanonicalException("The 9to1 Unreal Engine 6 editor bridge is incomplete: GamesEditorBridge.uplugin must contain a JSON object.");
        }
        catch (JsonException error)
        {
            throw new GamesCanonicalException("The 9to1 Unreal Engine 6 editor bridge is incomplete: GamesEditorBridge.uplugin is not valid JSON. " + error.Message, error);
        }
        return new ScaffoldSources(bridgeDirectory, bridgeFiles, extensionDirectory, extensionFiles);
    }

    private static async Task<ScaffoldSourceFile[]> ReadSourceFilesAsync(string source, string[] requiredFiles, CancellationToken token)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("The scaffold source folder is a link: " + source + ". Games does not copy a linked source.");
        var files = new List<ScaffoldSourceFile>();
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file);
            var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Any(part => part.StartsWith(".", StringComparison.Ordinal) || part == "__pycache__")) continue;
            var extension = Path.GetExtension(file);
            if (!PluginTextExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) continue;
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("The scaffold source contains a linked file: " + relative);
            try
            {
                var bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
                files.Add(new ScaffoldSourceFile(relative, bytes));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new GamesCanonicalException("The scaffold source file could not be read: " + relative + " (" + error.Message + ")", error);
            }
        }
        foreach (var required in requiredFiles)
        {
            var match = files.FirstOrDefault(file =>
                string.Equals(file.RelativePath.Replace('\\', '/'), required, StringComparison.Ordinal));
            if (match is null)
                throw new GamesCanonicalException("The scaffold source is incomplete: missing " + required.Replace('/', Path.DirectorySeparatorChar) + " in " + source + ".");
            if (match.Bytes.Length == 0)
                throw new GamesCanonicalException("The scaffold source file is empty: " + match.RelativePath.Replace('/', Path.DirectorySeparatorChar) + " in " + source + ".");
        }
        return files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray();
    }

    /// <summary>True when an existing canonical project folder still lacks required UE6 scaffold or derived staging files.
    /// Only such folders are eligible for additive completion; complete projects are not overwritten.</summary>
    public static bool NeedsScaffoldRecovery(string projectRoot, GamesCanonicalProject project)
    {
        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return true; }
        var identifier = SafeProjectIdentifier(project.Name);
        var contentPlugin = identifier + "Game";
        var expected = new List<string>
        {
            Path.Combine(root, identifier + ".uproject"),
            Path.Combine(root, "Config", "DefaultEngine.ini"),
            Path.Combine(root, "Config", "DefaultEditor.ini"),
            Path.Combine(root, "Plugins", "GamesEditorBridge", "GamesEditorBridge.uplugin"),
            Path.Combine(root, "Plugins", contentPlugin, contentPlugin + ".uplugin"),
            Path.Combine(root, "Plugins", contentPlugin, "Content", "NineToOneExtension.verse"),
            Path.Combine(root, ".9to1", "staging", "ue6", "mapping.json"),
            Path.Combine(root, ".9to1", "staging", "ue6", "stage.json")
        };
        foreach (var relative in RequiredEditorBridgeFiles)
            expected.Add(Path.Combine(root, "Plugins", "GamesEditorBridge", relative.Replace('/', Path.DirectorySeparatorChar)));
        return expected.Any(path => !File.Exists(path));
    }

    public static string SafeProjectIdentifier(string projectName)
    {
        var builder = new StringBuilder();
        foreach (var character in projectName ?? "")
            if (char.IsAsciiLetterOrDigit(character)) builder.Append(character);
        var value = builder.ToString();
        if (value.Length == 0) value = "GamesProject";
        if (char.IsAsciiDigit(value[0])) value = "G" + value;
        if (value.Length > 40) value = value[..40];
        return value;
    }

    public static string MapPathForScene(string contentPluginName, string sceneName)
    {
        var builder = new StringBuilder();
        foreach (var character in sceneName ?? "")
            if (char.IsAsciiLetterOrDigit(character) || character == '_') builder.Append(character);
        var name = builder.ToString();
        if (name.Length == 0) name = "Main";
        if (char.IsAsciiDigit(name[0])) name = "M" + name;
        return "/" + contentPluginName + "/Maps/" + name;
    }

    public static async Task<GamesUe6ProjectLayout> EnsureAsync(string projectRoot, string? editorBridgeSourceDirectory,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
            throw new GamesCanonicalException("The game project folder does not exist.");
        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new GamesCanonicalException("The game project folder path is not valid: " + error.Message, error); }
        if (!Directory.Exists(root)) throw new GamesCanonicalException("The game project folder does not exist.");
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("The game project folder is a link. Games does not scaffold a linked project.");
        var projectPath = Path.Combine(root, GamesCanonicalFormat.ProjectFileName);
        if (!File.Exists(projectPath))
            throw new GamesCanonicalException("This folder is not a canonical 9to1 game project: project.9to1game is missing.");
        var project = JsonSerializer.Deserialize<GamesCanonicalProject>(await File.ReadAllTextAsync(projectPath, Utf8, token).ConfigureAwait(false), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        }) ?? throw new GamesCanonicalException("project.9to1game could not be read.");
        if (project.Schema != GamesCanonicalFormat.ProjectSchema || project.Version != GamesCanonicalFormat.ProjectVersion)
            throw new GamesCanonicalException("Only a canonical version 2 project can be scaffolded for Unreal Engine 6.");
        if (string.IsNullOrWhiteSpace(project.Name))
            throw new GamesCanonicalException("The canonical project has no name.");

        var identifier = SafeProjectIdentifier(project.Name);
        var contentPlugin = identifier + "Game";
        var projectFile = Path.Combine(root, identifier + ".uproject");
        var pluginFolder = Path.Combine(root, "Plugins", contentPlugin);
        var bridgeFolder = Path.Combine(root, "Plugins", "GamesEditorBridge");
        var configFolder = Path.Combine(root, "Config");
        var defaultMap = MapPathForScene(contentPlugin, "Main");

        var uproject = new Dictionary<string, object?>
        {
            ["FileVersion"] = 3,
            ["EngineAssociation"] = "",
            ["Category"] = "",
            ["Description"] = project.Name + " — 9to1 Games UE6 project scaffolded from project.9to1game.",
            ["Plugins"] = new object[]
            {
                new Dictionary<string, object?> { ["Name"] = "EntityFramework", ["Enabled"] = true },
                new Dictionary<string, object?> { ["Name"] = "PythonScriptPlugin", ["Enabled"] = true },
                new Dictionary<string, object?> { ["Name"] = "EditorScriptingUtilities", ["Enabled"] = true },
                new Dictionary<string, object?> { ["Name"] = "EditorToolset", ["Enabled"] = true },
                new Dictionary<string, object?> { ["Name"] = "GamesEditorBridge", ["Enabled"] = true },
                new Dictionary<string, object?> { ["Name"] = contentPlugin, ["Enabled"] = true }
            }
        };
        var plugin = new Dictionary<string, object?>
        {
            ["FileVersion"] = 3,
            ["Version"] = 1,
            ["VersionName"] = "0.1",
            ["FriendlyName"] = project.Name + " (9to1 Games Scene Graph content)",
            ["Description"] = "Project content plugin mounted at /" + contentPlugin + "/ with UE6 Scene Graph enabled.",
            ["Category"] = "Games",
            ["CreatedBy"] = "9to1",
            ["CanContainContent"] = true,
            ["CanContainVerse"] = true,
            ["EnableSceneGraph"] = true,
            ["VerseScope"] = "PublicUser",
            ["EnabledByDefault"] = true,
            ["IsBetaVersion"] = true,
            ["Installed"] = false,
            ["Modules"] = Array.Empty<object>()
        };
        var engineIni = "[/Script/EngineSettings.GameMapsSettings]\n" +
            "EditorStartupMap=" + defaultMap + "\n" +
            "GameDefaultMap=" + defaultMap + "\n\n" +
            "[/Script/Engine.RendererSettings]\n" +
            "r.AllowStaticLighting=False\n\n" +
            "[/Script/LinuxTargetPlatform.LinuxTargetSettings]\n" +
            "-TargetedRHIs=SF_VULKAN_SM5_LINUX\n" +
            "+TargetedRHIs=SF_VULKAN_SM6_LINUX\n\n" +
            "[/Script/EngineSettings.GeneralProjectSettings]\n" +
            "ProjectName=" + project.Name + "\n" +
            "ProjectID=" + Guid.ParseExact(project.Id, "N").ToString() + "\n";
        var editorIni = "[/Script/UnrealEd.EditorLoadingSavingSettings]\n" +
            "bRestoreOpenAssetTabsOnRestart=False\n";
        // Read and validate every packaged source before the first scaffold write, so a
        // missing bridge/extension content cannot leave a half-written scaffold behind.
        var sources = await LoadScaffoldSourcesAsync(editorBridgeSourceDirectory, token).ConfigureAwait(false);

        await WriteIfMissingAsync(projectFile, JsonSerializer.Serialize(uproject, JsonOptions) + "\n", token).ConfigureAwait(false);
        var pluginFile = Path.Combine(pluginFolder, contentPlugin + ".uplugin");
        await WriteIfMissingAsync(pluginFile, JsonSerializer.Serialize(plugin, JsonOptions) + "\n", token).ConfigureAwait(false);
        Directory.CreateDirectory(Path.Combine(pluginFolder, "Content"));
        await WriteIfMissingAsync(Path.Combine(configFolder, "DefaultEngine.ini"), engineIni, token).ConfigureAwait(false);
        await WriteIfMissingAsync(Path.Combine(configFolder, "DefaultEditor.ini"), editorIni, token).ConfigureAwait(false);

        // Projects created by earlier scaffolds are upgraded additively (missing entries only)
        // so the content plugin can compile its Verse extension runtime and the engine has the
        // VersePrint/Verse simulation plugins the extension components use.
        var requiredPlugins = new[] { "EntityFramework", "PythonScriptPlugin", "EditorScriptingUtilities", "EditorToolset",
            "GamesEditorBridge", contentPlugin, "VersePrint", "UnrealEngineExperimental" };
        await EnsureJsonAsync(projectFile, rootJson =>
        {
            if (rootJson["Plugins"] is not JsonArray plugins)
            {
                plugins = new JsonArray();
                rootJson["Plugins"] = plugins;
            }
            var changed = false;
            foreach (var name in requiredPlugins)
            {
                var present = plugins.OfType<JsonObject>().Any(entry =>
                    string.Equals((string?)entry["Name"], name, StringComparison.OrdinalIgnoreCase));
                if (present) continue;
                plugins.Add(new JsonObject { ["Name"] = name, ["Enabled"] = true });
                changed = true;
            }
            return changed;
        }, token).ConfigureAwait(false);
        await EnsureJsonAsync(pluginFile, rootJson =>
        {
            var changed = false;
            if (rootJson["VersePath"] is null) { rootJson["VersePath"] = "/" + identifier + "/" + contentPlugin; changed = true; }
            if (rootJson["VerseVersion"] is null) { rootJson["VerseVersion"] = 0; changed = true; }
            if (rootJson["VerseScope"] is null) { rootJson["VerseScope"] = "PublicUser"; changed = true; }
            if (rootJson["EnableSceneGraph"] is null) { rootJson["EnableSceneGraph"] = true; changed = true; }
            return changed;
        }, token).ConfigureAwait(false);

        await CopyScaffoldFilesAsync(sources.BridgeFiles, bridgeFolder, "GamesEditorBridge file", token).ConfigureAwait(false);
        await CopyScaffoldFilesAsync(sources.ExtensionFiles, Path.Combine(pluginFolder, "Content"),
            "games project extension file", token).ConfigureAwait(false);
        return new GamesUe6ProjectLayout(root, projectFile, contentPlugin, pluginFolder, defaultMap);
    }

    private static async Task EnsureJsonAsync(string path, Func<JsonObject, bool> update, CancellationToken token)
    {
        if (!File.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
        JsonObject? rootJson;
        try
        {
            var existing = await File.ReadAllTextAsync(path, Utf8, token).ConfigureAwait(false);
            rootJson = JsonNode.Parse(existing) as JsonObject;
        }
        catch (JsonException) { return; }
        catch (IOException) { return; }
        if (rootJson is null) return;
        if (!update(rootJson)) return;
        var text = rootJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        var temp = path + ".9to1-save-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, text, Utf8, token).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Task WriteIfMissingAsync(string path, string text, CancellationToken token) =>
        WriteIfMissingBytesAsync(path, Utf8.GetBytes(text), token);

    private static async Task WriteIfMissingBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        if (File.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("The UE6 project scaffold file is a link: " + path + ". Games does not replace a linked file.");
            return;
        }
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".9to1-save-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            File.Move(temp, path, overwrite: false);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task CopyScaffoldFilesAsync(ScaffoldSourceFile[] files, string destination, string kind, CancellationToken token)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, file.RelativePath);
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(target))
            {
                var existing = await File.ReadAllBytesAsync(target, token).ConfigureAwait(false);
                if (!existing.AsSpan().SequenceEqual(file.Bytes))
                    throw new GamesCanonicalException("The project already has an edited " + kind + " at " + file.RelativePath +
                        ". Games did not overwrite it.");
                continue;
            }
            await WriteIfMissingBytesAsync(target, file.Bytes, token).ConfigureAwait(false);
        }
    }
}
