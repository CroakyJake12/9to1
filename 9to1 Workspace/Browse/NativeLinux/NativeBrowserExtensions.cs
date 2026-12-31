using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Materialise only the reviewed content scripts. Never pass an original
/// manifest, a source path or a user-supplied launch argument to the engine.</summary>
internal static class NativeBrowserExtensions
{
    private static Dictionary<string, byte[]> Build(BrowserContentPackage package, bool firefox)
    {
        package.Validate();
        if (!package.Enabled || package.Firefox != firefox)
            throw new InvalidOperationException("Extension approval does not match this engine.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var declarations = new List<Dictionary<string, object>>();
        string AddFile(string content, string suffix)
        {
            var name = $"content-{files.Count}.{suffix}";
            files.Add(name, Encoding.UTF8.GetBytes(content));
            return name;
        }

        foreach (var rule in package.Rules)
        {
            var item = new Dictionary<string, object> { ["matches"] = rule.Matches, ["run_at"] = rule.RunAt };
            if (rule.Scripts.Length != 0) item["js"] = rule.Scripts.Select(s => AddFile(s, "js")).ToArray();
            if (rule.Styles.Length != 0) item["css"] = rule.Styles.Select(s => AddFile(s, "css")).ToArray();
            declarations.Add(item);
        }
        var manifest = new Dictionary<string, object>
        {
            ["manifest_version"] = package.ManifestVersion,
            ["name"] = package.Name,
            ["version"] = package.Version,
            ["content_scripts"] = declarations
        };
        if (firefox)
            manifest["browser_specific_settings"] = new { gecko = new { id = $"{package.Id:N}@extensions.9to1.invalid" } };
        files.Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest));
        return files;
    }

    internal static async Task InstallFirefoxAsync(GeckoBiDiClient client, BrowserContentPackage package,
        CancellationToken token)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in Build(package, true))
            {
                using var stream = archive.CreateEntry(name).Open();
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            }
        }
        // Temporary installation belongs to the original standard session only.
        // No privileged system-access flags or permanent browser installs.
        var receipt = await client.SendAsync("webExtension.install", new Dictionary<string, object?>
        {
            ["extensionData"] = new { type = "base64", value = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length) },
            ["moz:permanent"] = false
        }, token).ConfigureAwait(false);
        if (!receipt.TryGetProperty("extension", out var id) || id.GetString() != $"{package.Id:N}@extensions.9to1.invalid")
            throw new InvalidOperationException("Firefox could not confirm the requested extension.");
    }

    internal static async Task<string> StageChromiumAsync(DirectoryInfo root,
        IReadOnlyList<BrowserContentPackage> packages, CancellationToken token)
    {
        if (root.FullName.Contains(',')) throw new InvalidOperationException("This folder cannot contain Chromium extensions.");
        var folders = new List<string>();
        foreach (var package in packages)
        {
            var folder = root.CreateSubdirectory(package.Id.ToString("N"));
            foreach (var (name, bytes) in Build(package, false))
                await File.WriteAllBytesAsync(Path.Combine(folder.FullName, name), bytes, token).ConfigureAwait(false);
            folders.Add(folder.FullName);
        }
        return "--load-extension=" + string.Join(",", folders);
    }
}
