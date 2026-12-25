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

    public static string DiscoverEditorBridgeSource(string? explicitDirectory = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDirectory)) candidates.Add(explicitDirectory);
        var environment = Environment.GetEnvironmentVariable("NINE_TO_ONE_GAMES_EDITOR_BRIDGE");
        if (!string.IsNullOrWhiteSpace(environment)) candidates.Add(environment);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "Games", "Unreal", "GamesEditorBridge"));
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 12 && directory is not null; depth++, directory = directory.Parent)
        {
            candidates.Add(Path.Combine(directory.FullName, "9to1 Workspace", "Games", "Source", "Unreal", "GamesEditorBridge"));
            candidates.Add(Path.Combine(directory.FullName, "Games", "Source", "Unreal", "GamesEditorBridge"));
        }
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "9to1 Workspace", "Games", "Source", "Unreal", "GamesEditorBridge"));
            candidates.Add(Path.Combine(current.FullName, "Games", "Source", "Unreal", "GamesEditorBridge"));
        }
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\0')) continue;
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(Path.Combine(full, "GamesEditorBridge.uplugin"))) return full;
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            { }
        }
        throw new GamesCanonicalException("The 9to1 Games Editor Bridge plugin source was not found. Set NINE_TO_ONE_GAMES_EDITOR_BRIDGE or build from the Games repository.");
    }

    public static string DiscoverProjectExtensionSource(string? explicitDirectory = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDirectory)) candidates.Add(explicitDirectory);
        var environment = Environment.GetEnvironmentVariable("NINE_TO_ONE_GAMES_PROJECT_EXTENSION");
        if (!string.IsNullOrWhiteSpace(environment)) candidates.Add(environment);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "Games", "Unreal", "GamesProjectExtension"));
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 12 && directory is not null; depth++, directory = directory.Parent)
        {
            candidates.Add(Path.Combine(directory.FullName, "9to1 Workspace", "Games", "Source", "Unreal", "GamesProjectExtension"));
            candidates.Add(Path.Combine(directory.FullName, "Games", "Source", "Unreal", "GamesProjectExtension"));
        }
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "9to1 Workspace", "Games", "Source", "Unreal", "GamesProjectExtension"));
            candidates.Add(Path.Combine(current.FullName, "Games", "Source", "Unreal", "GamesProjectExtension"));
        }
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\0')) continue;
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(Path.Combine(full, "NineToOneExtension.verse"))) return full;
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            { }
        }
        throw new GamesCanonicalException("The 9to1 Games project extension Verse source was not found. Set NINE_TO_ONE_GAMES_PROJECT_EXTENSION or build from the Games repository.");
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

        var bridgeSource = DiscoverEditorBridgeSource(editorBridgeSourceDirectory);
        await CopyBridgeAsync(bridgeSource, bridgeFolder, token).ConfigureAwait(false);
        var extensionSource = DiscoverProjectExtensionSource();
        await CopyBridgeAsync(extensionSource, Path.Combine(pluginFolder, "Content"), token).ConfigureAwait(false);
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

    private static async Task WriteIfMissingAsync(string path, string text, CancellationToken token)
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
                var bytes = Utf8.GetBytes(text);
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

    private static async Task CopyBridgeAsync(string source, string destination, CancellationToken token)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new GamesCanonicalException("The 9to1 Games Editor Bridge plugin source is a link; Games does not copy a linked plugin.");
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part =>
                    part.StartsWith(".", StringComparison.Ordinal) || part == "__pycache__")) continue;
            var extension = Path.GetExtension(file);
            if (!PluginTextExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) continue;
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("The plugin source contains a linked file: " + relative);
            var target = Path.Combine(destination, relative);
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(target))
            {
                var existing = await File.ReadAllBytesAsync(target, token).ConfigureAwait(false);
                var incoming = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
                if (!existing.AsSpan().SequenceEqual(incoming))
                    throw new GamesCanonicalException("The project already has an edited GamesEditorBridge file at " + relative +
                        ". Games did not overwrite it.");
                continue;
            }
            var bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
            await WriteIfMissingAsync(target, Utf8.GetString(bytes), token).ConfigureAwait(false);
        }
    }
}
