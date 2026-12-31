using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Browse;

/// <summary>A resolved, genuine Mozilla Firefox/Gecko runtime. The launcher is the
/// exact executable to start (a verified Mozilla binary or the distribution's
/// snap command); the profile mapper keeps engine storage isolated while honoring
/// snap confinement when a caller's data directory lies outside the real home.</summary>
public sealed record FirefoxRuntime(string Launcher, string Binary, string Version, bool IsSnap, string Source)
{
    public string ResolveProfileDirectory(string requested)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requested);
        if (!Path.IsPathFullyQualified(requested))
            throw new ArgumentException("The Firefox profile directory must be absolute.", nameof(requested));
        var full = Path.GetFullPath(requested);
        if (!IsSnap) return full;
        var home = RealUserHome();
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The real user home directory is unavailable for the confined Firefox profile.");
        var realHome = Path.GetFullPath(home);
        if (!Path.IsPathFullyQualified(realHome) || realHome == Path.GetPathRoot(realHome))
            throw new InvalidOperationException("The real user home directory is not a valid absolute directory.");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16].ToLowerInvariant();
        var profiles = Path.Combine(realHome, "snap", "firefox", "common", ".9to1-browse-profiles");
        var mapped = Path.GetFullPath(Path.Combine(profiles, key));
        var prefix = profiles.EndsWith(Path.DirectorySeparatorChar) ? profiles : profiles + Path.DirectorySeparatorChar;
        if (!mapped.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The confined Firefox profile escaped the 9to1-owned snap profile directory.");
        return mapped;
    }

    internal static string? RealUserHome()
    {
        try
        {
            var user = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(user))
            {
                foreach (var line in File.ReadLines("/etc/passwd"))
                {
                    var parts = line.Split(':');
                    if (parts.Length >= 6 && parts[0] == user && !string.IsNullOrWhiteSpace(parts[5]) &&
                        Path.IsPathFullyQualified(parts[5]))
                    {
                        var home = Path.GetFullPath(parts[5]);
                        if (home != Path.GetPathRoot(home)) return home;
                    }
                }
            }
        }
        catch (Exception) { }
        var fallback = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(fallback) || !Path.IsPathFullyQualified(fallback)) return null;
        var resolved = Path.GetFullPath(fallback);
        return resolved == Path.GetPathRoot(resolved) ? null : resolved;
    }
}

/// <summary>
/// Resolves a real Firefox supplier for Linux x64. Priority is an installed or
/// bundled verified Mozilla runtime, then a scoped developer manifest override,
/// then the distribution's verified Mozilla snap. Missing, malformed, unpinned or
/// tampered candidates fail closed. This never reports Chromium or WebKit as
/// Firefox: the resolved launcher must be a Mozilla Firefox binary/snap.
/// </summary>
public class FirefoxRuntimeResolver
{
    public static readonly FirefoxRuntimeResolver Instance = new();

    internal const string EnvironmentKey = "HAVEN_FIREFOX_RUNTIME_MANIFEST";
    internal const string InstalledRoot = "/opt/9to1";
    // Generated from the signature-verified Mozilla archive by stage-firefox-linux.py.
    internal const string ManifestPin = "82f72e7b4aafa47e46863ca05c8ed35907d788cbaca718f3cd80490f96ce8951";
    internal const string ManifestRel = "engines/firefox/runtime-manifest.json";
    internal const string ManifestSchema = "9to1.firefox-explicit-runtime/v1";
    internal const string ReviewedVersion = "162.0.2";
    internal const string ReviewedLocale = "en-GB";
    internal const string ReviewedArchiveSha512 =
        "c4703e591f9a895aa4e4c7f157746d4df34213516628babff3ff3dd94d8607ee" +
        "fc854502e2c3c2da606c812d58c5367ca64cdbd3c47a76de6097642709539380";

    private sealed record ReviewedSupplier(string ManifestSha256, string Version, string Locale, string ArchiveSha512);
    // Add a new entry only after reviewing the signed Mozilla release and its staged inventory.
    private static readonly ReviewedSupplier[] ReviewedSuppliers =
    [
        new(ManifestPin, ReviewedVersion, ReviewedLocale, ReviewedArchiveSha512)
    ];

    private readonly Lock _cacheGate = new();
    private sealed record CacheEntry(string Manifest, long ManifestLength, long ManifestTicks, string Binary,
        long BinaryLength, long BinaryTicks, long RootTicks, FirefoxRuntime Value);
    private CacheEntry? _cache;

    public virtual FirefoxRuntime? Find() => Resolve(launch: false);

    // A real tab launch re-hashes the complete inventory instead of trusting UI availability cache.
    internal FirefoxRuntime? ForLaunch() => Resolve(launch: true);

    internal FirefoxRuntime? ForAttachment(string manifestPath) =>
        FindVerified(manifestPath, requireProtectedRoot: manifestPath == Path.Combine(InstalledRoot, ManifestRel), launch: true);

    private FirefoxRuntime? Resolve(bool launch)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        return FindVerified(Path.Combine(InstalledRoot, ManifestRel), requireProtectedRoot: true, launch: launch)
            ?? FindBundledVerified(launch)
            ?? FindVerified(Environment.GetEnvironmentVariable(EnvironmentKey), requireProtectedRoot: false, launch: launch)
            ?? FindSnap();
    }

    private FirefoxRuntime? FindBundledVerified(bool launch)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<string>();
        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir)) return;
            candidates.Add(dir);
        }
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            try { AddDir((new FileInfo(processPath).ResolveLinkTarget(true) as FileInfo)?.DirectoryName ?? Path.GetDirectoryName(processPath)); }
            catch (Exception) { }
        }
        AddDir(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        if (!string.IsNullOrWhiteSpace(processPath)) AddDir(Path.GetDirectoryName(processPath));
        foreach (var dir in candidates)
        {
            var found = FindVerified(Path.Combine(dir, ManifestRel), requireProtectedRoot: false, launch: launch);
            if (found is not null) return found;
        }
        return null;
    }

    private FirefoxRuntime? FindVerified(string? manifestPath, bool requireProtectedRoot, bool launch)
    {
        if (!OperatingSystem.IsLinux()) return null;
        if (string.IsNullOrWhiteSpace(manifestPath) || !Path.IsPathFullyQualified(manifestPath)) return null;
        var manifest = new FileInfo(manifestPath);
        var root = manifest.Directory;
        var binary = root is null ? null : new FileInfo(Path.Combine(root.FullName, "firefox", "firefox"));
        // The shelf only needs an availability hint. Never re-hash the
        // whole bundle on every UI refresh. Real launches revalidate all files.
        var cacheable = !launch;
        var mStamp = Stamp(manifest);
        (long Length, long Ticks) bStamp = binary is null ? (0L, 0L) : Stamp(binary);
        var dirStamp = root is null ? 0L : DirTicks(root);
        var binaryName = binary?.FullName ?? "";
        if (cacheable)
        {
            lock (_cacheGate)
            {
                if (_cache is { } hit && hit.Manifest == manifestPath && hit.ManifestLength == mStamp.Length &&
                    hit.ManifestTicks == mStamp.Ticks && hit.Binary == binaryName &&
                    hit.BinaryLength == bStamp.Length && hit.BinaryTicks == bStamp.Ticks && hit.RootTicks == dirStamp)
                    return hit.Value;
            }
        }
        try
        {
            if (!manifest.Exists || manifest.LinkTarget is not null || manifest.Length > 4 * 1024 * 1024) return null;
            if (root is null) return null;
            for (DirectoryInfo? parent = root; parent is not null; parent = parent.Parent)
                if (parent.LinkTarget is not null) return null;
            var binRoot = Path.Combine(root.FullName, "firefox");
            if (!Directory.Exists(binRoot) || new DirectoryInfo(binRoot).LinkTarget is not null ||
                requireProtectedRoot && !ProtectedObject(binRoot, allowSymlink: false)) return null;
            if (requireProtectedRoot && (!ProtectedObject(manifest.FullName, allowSymlink: false) ||
                !ProtectedAncestors(root))) return null;
            var inventory = File.ReadAllBytes(manifest.FullName);
            var manifestSha = Convert.ToHexStringLower(SHA256.HashData(inventory));
            using var json = JsonDocument.Parse(inventory);
            var value = json.RootElement;
            if (value.ValueKind != JsonValueKind.Object ||
                GetString(value, "schema") != ManifestSchema ||
                GetString(value, "platform") != "linux-x64" ||
                GetString(value, "binary") != "firefox/firefox") return null;
            var version = GetString(value, "version");
            var locale = GetString(value, "locale");
            var archiveSha = GetString(value, "archiveSha512");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(locale) || string.IsNullOrWhiteSpace(archiveSha))
                return null;
            var reviewed = ReviewedSuppliers.FirstOrDefault(item =>
                manifestSha.Equals(item.ManifestSha256, StringComparison.OrdinalIgnoreCase));
            // Every supplier needs the reviewed inventory itself. Self-reported
            // release metadata is never sufficient to authorise an executable.
            if (reviewed is null || !string.Equals(reviewed.Version, version, StringComparison.Ordinal) ||
                !string.Equals(reviewed.Locale, locale, StringComparison.Ordinal) ||
                !archiveSha.Equals(reviewed.ArchiveSha512, StringComparison.OrdinalIgnoreCase)) return null;
            if (!value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array ||
                files.GetArrayLength() is 0 or > 2048) return null;
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in files.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return null;
                var rel = GetString(item, "path");
                if (rel is null || !rel.StartsWith("firefox/", StringComparison.Ordinal) ||
                    rel.Contains('\\') || rel.Split('/').Any(part => part is "" or "." or "..") || !declared.Add(rel)) return null;
                if (!item.TryGetProperty("bytes", out var bytesEl) || bytesEl.ValueKind != JsonValueKind.Number ||
                    !bytesEl.TryGetInt64(out var bytes) || bytes < 0) return null;
                var sha = GetString(item, "sha256");
                if (sha is null || !Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$")) return null;
                var full = Path.Combine(root.FullName, rel.Replace('/', Path.DirectorySeparatorChar));
                var file = new FileInfo(full);
                if (requireProtectedRoot && !ProtectedObject(full, allowSymlink: false)) return null;
                if (!file.Exists || file.LinkTarget is not null || file.Length != bytes) return null;
                if (!Sha256Equals(sha, full)) return null;
            }
            if (!declared.Contains("firefox/firefox") || !declared.Contains("firefox/application.ini")) return null;
            var dirs = new Stack<DirectoryInfo>();
            dirs.Push(new DirectoryInfo(binRoot));
            while (dirs.TryPop(out var dir))
            {
                if (dir.LinkTarget is not null) return null;
                if (requireProtectedRoot && !ProtectedObject(dir.FullName, allowSymlink: false)) return null;
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    if (entry.LinkTarget is not null) return null;
                    var relative = Path.GetRelativePath(binRoot, entry.FullName).Replace('\\', '/');
                    if (entry is DirectoryInfo child && declared.Any(path => path.StartsWith("firefox/" + relative + "/", StringComparison.Ordinal)))
                        dirs.Push(child);
                    else if (entry is not FileInfo || !declared.Contains("firefox/" + relative)) return null;
                    if (requireProtectedRoot && !ProtectedObject(entry.FullName, allowSymlink: false)) return null;
                }
            }
            var binaryPath = Path.Combine(binRoot, "firefox");
            using (var handle = File.OpenRead(binaryPath))
            {
                Span<byte> elf = stackalloc byte[20];
                handle.ReadExactly(elf);
                if (elf[0] != 0x7f || elf[1] != (byte)'E' || elf[2] != (byte)'L' || elf[3] != (byte)'F' ||
                    elf[4] != 2 || elf[5] != 1 || elf[18] != 62 || elf[19] != 0) return null;
            }
            var mode = File.GetUnixFileMode(binaryPath);
            if ((mode & UnixFileMode.UserExecute) == 0) return null;
            var identity = ReadFirefoxIdentity(Path.Combine(binRoot, "application.ini"));
            if (identity is null ||
                !string.Equals(identity.Value.Name, "Firefox", StringComparison.Ordinal) ||
                !string.Equals(identity.Value.Vendor, "Mozilla", StringComparison.Ordinal) ||
                !string.Equals(identity.Value.Version, reviewed.Version, StringComparison.Ordinal)) return null;
            var runtime = new FirefoxRuntime(binaryPath, binaryPath, reviewed.Version, IsSnap: false, Source: "verified");
            if (cacheable)
            {
                lock (_cacheGate)
                    _cache = new CacheEntry(manifestPath, mStamp.Length, mStamp.Ticks, binaryName, bStamp.Length, bStamp.Ticks, dirStamp, runtime);
            }
            return runtime;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or EntryPointNotFoundException)
        {
            return null;
        }
    }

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

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Sha256Equals(string expected, string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Name, string Vendor, string Version)? ReadFirefoxIdentity(string iniPath)
    {
        try
        {
            if (!File.Exists(iniPath)) return null;
            string? name = null, vendor = null, version = null;
            var inApp = false;
            foreach (var raw in File.ReadLines(iniPath).Take(160))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inApp = line.Equals("[App]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inApp) continue;
                var split = line.IndexOf('=');
                if (split <= 0) continue;
                var key = line[..split].Trim();
                var val = line[(split + 1)..].Trim();
                if (key.Equals("Name", StringComparison.OrdinalIgnoreCase)) name = val;
                else if (key.Equals("Vendor", StringComparison.OrdinalIgnoreCase)) vendor = val;
                else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase)) version = val;
            }
            return string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(vendor) || string.IsNullOrWhiteSpace(version)
                ? null : (name, vendor, version);
        }
        catch (Exception) { return null; }
    }

    private static FirefoxRuntime? FindSnap()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            const string launcher = "/snap/bin/firefox";
            const string current = "/snap/firefox/current";
            if (!File.Exists(launcher)) return null;
            var launcherInfo = new FileInfo(launcher);
            if (launcherInfo.LinkTarget is null || !ProtectedObject(launcher, allowSymlink: true)) return null;
            if (!ProtectedObject("/snap", allowSymlink: false) || !ProtectedObject("/snap/bin", allowSymlink: false) ||
                !ProtectedObject("/snap/firefox", allowSymlink: false)) return null;
            var currentInfo = new DirectoryInfo(current);
            if (currentInfo.LinkTarget is null || !ProtectedObject(current, allowSymlink: true)) return null;
            var resolved = currentInfo.ResolveLinkTarget(true) as DirectoryInfo;
            if (resolved is null || !resolved.Name.All(char.IsDigit) || !resolved.Exists) return null;
            if (!ProtectedObject(resolved.FullName, allowSymlink: false)) return null;
            var binary = new FileInfo(Path.Combine(current, "usr", "lib", "firefox", "firefox"));
            if (!binary.Exists || binary.LinkTarget is not null || !ProtectedObject(binary.FullName, allowSymlink: false)) return null;
            var mode = File.GetUnixFileMode(binary.FullName);
            if ((mode & UnixFileMode.UserExecute) == 0) return null;
            var ini = Path.Combine(current, "usr", "lib", "firefox", "application.ini");
            if (!File.Exists(ini) || !ProtectedObject(ini, allowSymlink: false)) return null;
            var meta = Path.Combine(current, "meta", "snap.yaml");
            if (!File.Exists(meta) || !ProtectedObject(meta, allowSymlink: false)) return null;
            var yaml = File.ReadAllText(meta);
            if (!Regex.IsMatch(yaml, @"(?m)^name:\s*firefox\s*$") ||
                !Regex.IsMatch(yaml, @"(?m)^confinement:\s*strict\s*$")) return null;
            var app = File.ReadAllText(ini);
            if (!Regex.IsMatch(app, @"(?m)^Name=Firefox\s*$") || !Regex.IsMatch(app, @"(?m)^Vendor=Mozilla\s*$")) return null;
            var versionMatch = Regex.Match(app, @"(?m)^Version=([0-9A-Za-z._-]+)\s*$");
            var version = versionMatch.Success ? versionMatch.Groups[1].Value : "unknown";
            return new FirefoxRuntime(launcher, binary.FullName, version, IsSnap: true, Source: "snap:" + resolved.Name);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The installed/firefox root and every ancestor must be regular root-owned objects and
    // never group/world writable. statx with AT_SYMLINK_NOFOLLOW checks each object itself.
    private static bool ProtectedAncestors(DirectoryInfo root)
    {
        for (DirectoryInfo? current = root; current is not null; current = current.Parent)
            if (!ProtectedObject(current.FullName, allowSymlink: false)) return false;
        return true;
    }

    private static bool ProtectedObject(string path, bool allowSymlink)
    {
        const int atCurrentDirectory = -100, noFollow = 0x100;
        const uint fields = 0x1b;
        var bytes = new byte[256];
        if (Statx(atCurrentDirectory, path, noFollow, fields, bytes) != 0 ||
            (BitConverter.ToUInt32(bytes, 0) & fields) != fields ||
            BitConverter.ToUInt32(bytes, 20) != 0 || BitConverter.ToUInt32(bytes, 24) != 0) return false;
        var type = BitConverter.ToUInt16(bytes, 28) & 0xf000;
        var mode = BitConverter.ToUInt16(bytes, 28) & 0x0fff;
        if (allowSymlink) return type == 0xa000;
        if (type is not (0x4000 or 0x8000)) return false;
        return (mode & 0x12) == 0; // group/world writable
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dir, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags, uint fields, [Out] byte[] data);
}
