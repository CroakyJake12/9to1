using System.Text;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>
/// Read-only detection of the project assets that the engine still has to process
/// before they can draw. An imported texture or audio file gets its own
/// <c>.import</c> sidecar the first time the engine imports the project. A copied project may retain
/// the sidecar but not its generated cache; a scene
/// that references one of those files without the sidecar is a valid scene that
/// draws nothing on its first Play. Only the saved scene's own
/// <c>ext_resource</c> headers are read, so a repeat Play after a successful
/// import does no work. This inspects the project; it never writes it or runs
/// the engine.
/// </summary>
public static class GodotAssetImports
{
    internal const int MaximumSceneBytes = 2 * 1024 * 1024;
    internal const int MaximumReferences = 512;
    internal const int MaximumReported = 8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    // Extensions the engine imports into its cache. Scenes, scripts and other
    // text resources are not importable, so they are never reported here.
    private static readonly HashSet<string> ImportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".svg", ".bmp", ".tga", ".exr", ".hdr", ".ktx", ".basis",
        ".wav", ".ogg", ".mp3", ".glb", ".gltf", ".fbx", ".obj", ".dae", ".ttf", ".otf", ".woff", ".woff2"
    };

    /// <summary>Project-relative assets this scene references without an import sidecar
    /// or without a populated local engine cache. Empty when the scene is unreadable, malformed or
    /// already prepared, so an inspection problem never blocks a normal Play.</summary>
    public static IReadOnlyList<string> Outstanding(string projectRoot, string sceneRelativePath)
    {
        if (string.IsNullOrWhiteSpace(projectRoot) || !Path.IsPathFullyQualified(projectRoot)
            || GodotDiagnostics.SafeProjectRelativePath(sceneRelativePath) != sceneRelativePath
            || !sceneRelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) return [];
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        string text;
        try
        {
            var scene = LocalGodotProjectWorkspace.Resolve(root, sceneRelativePath);
            var length = new FileInfo(scene).Length;
            if (length <= 0 || length > MaximumSceneBytes) return [];
            text = File.ReadAllText(scene, Utf8);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or DecoderFallbackException) { return []; }
        var cacheNeedsRebuild = EngineImportCacheNeedsRebuild(root);
        var outstanding = new SortedSet<string>(StringComparer.Ordinal);
        var references = 0;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("[ext_resource", StringComparison.Ordinal)) continue;
            if (++references > MaximumReferences) break;
            if (Reference(trimmed) is not { } relative) continue;
            if (!ImportedExtensions.Contains(Path.GetExtension(relative))) continue;
            if (Safe(relative) is not { } safe) continue;
            string asset;
            try { asset = LocalGodotProjectWorkspace.Resolve(root, safe); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            if (!cacheNeedsRebuild && File.Exists(asset + ".import")) continue;
            outstanding.Add(safe);
            if (outstanding.Count == MaximumReported) break;
        }
        return outstanding.ToArray();
    }

    // A fresh checkout can retain .import sidecars without the generated
    // .godot/imported tree. Inspect only the fixed engine directory names.
    // Never read sidecar-provided paths or traverse a linked cache directory.
    private static bool EngineImportCacheNeedsRebuild(string root)
    {
        var generated = Path.Combine(root, ".godot");
        var cache = Path.Combine(generated, "imported");
        try
        {
            foreach (var directory in new[] { generated, cache })
            {
                var attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0
                    || (attributes & FileAttributes.Directory) == 0) return false;
            }
            return !Directory.EnumerateFiles(cache).Any();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return false; }
    }

    /// <summary>The project-relative path of the <c>res://</c> path attribute on
    /// one <c>ext_resource</c> header line, or null when it is not a plain
    /// quoted project path.</summary>
    private static string? Reference(string header)
    {
        var at = header.IndexOf("path=\"res://", StringComparison.Ordinal);
        if (at < 0) return null;
        var start = at + "path=\"res://".Length;
        var end = header.IndexOf('"', start);
        return end <= start ? null : header[start..end];
    }

    private static string? Safe(string relative)
    {
        if (relative.Contains('\\') || Path.IsPathRooted(relative)) return null;
        return GodotDiagnostics.SafeProjectRelativePath(relative) == relative ? relative : null;
    }
}
