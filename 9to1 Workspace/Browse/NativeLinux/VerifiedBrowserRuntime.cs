using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace HavenOS.Apps.Browse;

/// <summary>Attach only a reviewed Linux x64 supplier. A ZIP is a transport
/// for pinned files, never a source of path names, permissions or launch args.</summary>
internal static class VerifiedBrowserRuntime
{
    private const string Manifest = "runtime-manifest.json";
    private static InvalidOperationException Refused() =>
        new("Choose a verified Linux x64 browser package. Its manifest and every file must match the selected engine.");

    internal static async Task<string> VerifyAsync(BrowseEngineKind engine, string source, string profileDirectory,
        CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(source)) throw Refused();
        token.ThrowIfCancellationRequested();
        var input = new FileInfo(source);
        if (!input.Exists || input.LinkTarget != null) throw Refused();
        try
        {
            if (input.Name == Manifest) return VerifyManifest(engine, input.FullName);
            if (!input.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || input.Length > 1_500_000_000)
                throw Refused();
            using var zip = ZipFile.OpenRead(input.FullName);
            if (zip.Entries.Count > 4096) throw Refused();
            var manifests = zip.Entries.Where(item => item.FullName == Manifest).ToArray();
            if (manifests.Length != 1 || manifests[0].Length is <= 0 or > 4_194_304) throw Refused();
            var inventory = new byte[(int)manifests[0].Length];
            using (var stream = manifests[0].Open())
            {
                await stream.ReadExactlyAsync(inventory, token).ConfigureAwait(false);
                if (stream.ReadByte() != -1) throw Refused();
            }
            var pin = engine == BrowseEngineKind.Chromium ? ExplicitChromiumRuntime.PinnedInventory :
                FirefoxRuntimeResolver.ManifestPin;
            if (Convert.ToHexStringLower(SHA256.HashData(inventory)) != pin) throw Refused();

            var cache = Path.Combine(profileDirectory, "verified-engines");
            for (DirectoryInfo? parent = new DirectoryInfo(cache); parent != null; parent = parent.Parent)
                if (parent.LinkTarget != null) throw Refused();
            Directory.CreateDirectory(cache, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var destination = Path.Combine(cache, pin);
            var staging = Path.Combine(cache, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                using var json = JsonDocument.Parse(inventory);
                var files = json.RootElement.GetProperty("files");
                if (files.GetArrayLength() is 0 or > 2048) throw Refused();
                long remaining = 2_500_000_000;
                foreach (var file in files.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    var name = file.GetProperty("path").GetString();
                    if (name == null || !name.StartsWith(engine == BrowseEngineKind.Chromium ? "chrome-linux64/" : "firefox/",
                        StringComparison.Ordinal) || name.Contains('\\') || name.Split('/').Any(p => p is "" or "." or ".."))
                        throw Refused();
                    var entries = zip.Entries.Where(item => item.FullName == name).ToArray();
                    var length = file.GetProperty("bytes").GetInt64();
                    if (entries.Length != 1 || length < 0 || entries[0].Length != length || (remaining -= length) < 0)
                        throw Refused();
                    var output = Path.Combine(staging, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    using var sourceFile = entries[0].Open();
                    await using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[64 * 1024];
                    while (length > 0)
                    {
                        var count = await sourceFile.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), token)
                            .ConfigureAwait(false);
                        if (count == 0) throw Refused();
                        hash.AppendData(buffer, 0, count);
                        await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        length -= count;
                    }
                    if (sourceFile.ReadByte() != -1 || !Convert.ToHexString(hash.GetHashAndReset())
                        .Equals(file.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase)) throw Refused();
                    if (name is "firefox/firefox" or "firefox/firefox-bin" or "firefox/glxtest" or "firefox/vaapitest" or
                        "chrome-linux64/chrome" or "chrome-linux64/chrome_crashpad_handler" or "chrome-linux64/chrome_sandbox")
                        File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                }
                await File.WriteAllBytesAsync(Path.Combine(staging, Manifest), inventory, token).ConfigureAwait(false);
                VerifyManifest(engine, Path.Combine(staging, Manifest));
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(destination)) return VerifyManifest(engine, Path.Combine(destination, Manifest));
                Directory.Move(staging, destination);
                return Path.Combine(destination, Manifest);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            throw Refused();
        }
    }

    private static string VerifyManifest(BrowseEngineKind engine, string manifest)
    {
        var verified = engine switch
        {
            BrowseEngineKind.Chromium => ExplicitChromiumRuntime.Find(manifest, requirePin: true) != null,
            BrowseEngineKind.Gecko => FirefoxRuntimeResolver.Instance.ForAttachment(manifest) != null,
            _ => false
        };
        return verified ? manifest : throw Refused();
    }
}
