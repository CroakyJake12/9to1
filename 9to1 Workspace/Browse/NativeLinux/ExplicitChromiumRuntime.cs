using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace HavenOS.Apps.Browse;

// Explicit private development runtime, independent of the pinned ARM bundle.
// A matching archive manifest proves retained bytes, not native readiness.
internal static class ExplicitChromiumRuntime
{
    internal const string EnvironmentKey = "HAVEN_CHROMIUM_RUNTIME_MANIFEST";
    internal const string InstalledRoot = "/opt/9to1";
    internal const string PinnedInventory = "edc4a0a8f29cc9d57f708bac52e78c0dac6c32b7e8bcf969d2c43dcc07921c13";

    // The Ubuntu installer provisions this exact executable for all accounts.
    // A path or environment variable alone never identifies it as our runtime.
    internal static string? FindInstalled()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        return FindBundledIn(InstalledRoot);
    }

    internal static string? FindConfigured() => Find(Environment.GetEnvironmentVariable(EnvironmentKey));

    // Packaged bundle staged at <application>/engines/chromium/runtime-manifest.json
    // (see publish-haven-linux.sh). Resolution is relative to the actual application
    // binary directory, following a symlinked entrypoint (e.g. a stable "current"
    // link) to its real release directory. The explicit environment override above
    // stays a separate, scoped developer opt-in and is consulted first.
    internal static string? FindBundledIn(string baseDirectory) =>
        Find(Path.Combine(baseDirectory, "engines", "chromium", "runtime-manifest.json"));

    internal static string? FindBundled()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        var candidates = new List<string>();
        void Add(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir) && !candidates.Contains(dir)) candidates.Add(dir);
        }
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            try
            {
                var resolved = new FileInfo(processPath).ResolveLinkTarget(true) as FileInfo;
                Add(resolved?.DirectoryName ?? Path.GetDirectoryName(processPath));
            }
            catch (Exception) { /* fall through to the other candidates */ }
        }
        Add(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        if (!string.IsNullOrWhiteSpace(processPath)) Add(Path.GetDirectoryName(processPath));
        foreach (var dir in candidates)
        {
            var binary = FindBundledIn(dir);
            if (binary is not null) return binary;
        }
        return null;
    }

    // Full inventory verification hashes every payload file; the resolver is queried
    // from UI bindings, so a verified positive result is memoised per process keyed
    // by the manifest/binary/directory stamps. Any change to those stamps (including
    // an appended or replaced binary) re-runs the full verification. Negative
    // results are never cached.
    private static readonly Lock CacheGate = new();
    private static (string Manifest, long ManifestLength, long ManifestTicks, long BinaryLength, long BinaryTicks,
        long BinDirTicks, long RootTicks, string Binary)? Cache;

    private static (long Length, long Ticks) Stamp(FileInfo file)
    {
        try { file.Refresh(); return file.Exists ? (file.Length, file.LastWriteTimeUtc.Ticks) : (0, 0); }
        catch (Exception) { return (0, 0); }
    }

    private static long DirTicks(DirectoryInfo dir)
    {
        try { dir.Refresh(); return dir.Exists ? dir.LastWriteTimeUtc.Ticks : 0; }
        catch (Exception) { return 0; }
    }

    internal static string? Find(string? manifestPath, bool requirePin = false)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            string.IsNullOrWhiteSpace(manifestPath) || !Path.IsPathFullyQualified(manifestPath)) return null;
        var installed = manifestPath == InstalledRoot + "/engines/chromium/runtime-manifest.json";
        var cacheManifest = new FileInfo(manifestPath);
        var cacheRoot = cacheManifest.Directory;
        var binDir = cacheRoot is null ? null : new DirectoryInfo(Path.Combine(cacheRoot.FullName, "chrome-linux64"));
        var cacheBinaryFile = binDir is null ? null : new FileInfo(Path.Combine(binDir.FullName, "chrome"));
        var (mLen, mTicks) = Stamp(cacheManifest);
        var (bLen, bTicks) = cacheBinaryFile is null ? (0L, 0L) : Stamp(cacheBinaryFile);
        var binDirTicks = binDir is null ? 0 : DirTicks(binDir);
        var rootTicks = cacheRoot is null ? 0 : DirTicks(cacheRoot);
        lock (CacheGate)
        {
            if (!requirePin && Cache is { } hit && hit.Manifest == manifestPath && hit.ManifestLength == mLen &&
                hit.ManifestTicks == mTicks && hit.BinaryLength == bLen && hit.BinaryTicks == bTicks &&
                hit.BinDirTicks == binDirTicks && hit.RootTicks == rootTicks)
                return hit.Binary;
        }
        try
        {
            var manifest = new FileInfo(manifestPath);
            if (!manifest.Exists || manifest.LinkTarget is not null || manifest.Length > 4 * 1024 * 1024) return null;
            var root = manifest.Directory!;
            for (DirectoryInfo? parent = root; parent is not null; parent = parent.Parent)
                if (parent.LinkTarget is not null) return null;
            var inventory = File.ReadAllBytes(manifest.FullName);
            if ((installed || requirePin) && Convert.ToHexStringLower(SHA256.HashData(inventory)) != PinnedInventory) return null;
            if (installed && !ProtectedPath(manifest.FullName)) return null;
            using var json = JsonDocument.Parse(inventory);
            var value = json.RootElement;
            if (value.GetProperty("schema").GetString() != "9to1.chromium-explicit-runtime/v1" ||
                value.GetProperty("platform").GetString() != "linux-x64" ||
                value.GetProperty("binary").GetString() != "chrome-linux64/chrome") return null;
            var files = value.GetProperty("files");
            if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is 0 or > 2048) return null;
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in files.EnumerateArray())
            {
                var relative = item.GetProperty("path").GetString();
                if (relative is null || !relative.StartsWith("chrome-linux64/", StringComparison.Ordinal) ||
                    relative.Contains('\\') || relative.Split('/').Any(part => part is "" or "." or "..") || !declared.Add(relative)) return null;
                var full = Path.Combine(root.FullName, relative);
                var file = new FileInfo(full);
                if (installed && !ProtectedPath(full)) return null;
                if (!file.Exists || file.LinkTarget is not null || file.Length != item.GetProperty("bytes").GetInt64()) return null;
                for (var parent = file.Directory; parent is not null && parent.FullName != root.FullName; parent = parent.Parent)
                    if (parent.LinkTarget is not null) return null;
                using var stream = file.OpenRead();
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(item.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase)) return null;
            }
            var binary = Path.Combine(root.FullName, "chrome-linux64", "chrome");
            if (!declared.Contains("chrome-linux64/chrome")) return null;
            foreach (var entry in new DirectoryInfo(Path.Combine(root.FullName, "chrome-linux64")).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            {
                if (entry.LinkTarget is not null) return null;
                if (entry is FileInfo && !declared.Contains(Path.GetRelativePath(root.FullName, entry.FullName).Replace('\\', '/'))) return null;
            }
            using var executable = File.OpenRead(binary);
            Span<byte> elf = stackalloc byte[20]; executable.ReadExactly(elf);
            if (elf[0] != 0x7f || elf[1] != 'E' || elf[2] != 'L' || elf[3] != 'F' || elf[4] != 2 || elf[5] != 1 || elf[18] != 62 || elf[19] != 0) return null;
            var mode = File.GetUnixFileMode(binary);
            if ((mode & UnixFileMode.UserExecute) == 0) return null;
            lock (CacheGate)
            {
                Cache = (manifestPath, mLen, mTicks, bLen, bTicks, binDirTicks, rootTicks, binary);
            }
            return binary;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or EntryPointNotFoundException)
        { return null; }
    }

    // The installed path and every ancestor must be regular, root-owned
    // objects. statx with AT_SYMLINK_NOFOLLOW checks the object itself.
    private static bool ProtectedPath(string path)
    {
        const int atCurrentDirectory = -100, noFollow = 0x100;
        const uint typeModeUidGid = 0x1b;
        var bytes = new byte[256];
        for (var file = true; path != "/"; file = false)
        {
            if (Statx(atCurrentDirectory, path, noFollow, typeModeUidGid, bytes) != 0 ||
                (BitConverter.ToUInt32(bytes, 0) & typeModeUidGid) != typeModeUidGid ||
                BitConverter.ToUInt32(bytes, 20) != 0 || BitConverter.ToUInt32(bytes, 24) != 0) return false;
            var mode = BitConverter.ToUInt16(bytes, 28);
            if ((mode & 0xf000) != (file ? 0x8000 : 0x4000) || (mode & 0xc12) != 0) return false;
            path = Path.GetDirectoryName(path) ?? throw new InvalidDataException("The browser path is incomplete.");
        }
        return true;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dir, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags, uint fields, [Out] byte[] data);
}
