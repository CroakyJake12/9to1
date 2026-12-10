using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Games;

/// <summary>Exact read-only app-adjacent feed for the private clean HUD canary.
/// No project paths, user NuGet config, environment path or network feed can be
/// supplied. The folder and members stay pinned during review and managed Play.</summary>
internal sealed class GamesPrivateHudInstallFeed : IDisposable
{
    private const string Config = "NuGet.Config";
    private const string ReleasePackage = "NineToOne.Games.CuiHud.Runtime.0.1.0-preview.2.nupkg";
    private const string ReleaseManifest = "runtime-members.sha256";
    private const string ReleaseSignature = "owner-signature.bin";
    private const string ReleaseTrustResource = "Haven.Infrastructure.Games.HudReleaseOwner.spki";
    private const string FixtureTrustResource = "Haven.Infrastructure.Games.HudPrivateFixture.spki";
    private static readonly IReadOnlyDictionary<string, string> Sidecars = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["godot.net.sdk.4.7.2.nupkg"] = "805c4be14cffb6907498269501c2c27341553d79267beaeb4c9595d6bf216866",
        ["godot.sourcegenerators.4.7.2.nupkg"] = "4170a0666ce2d1137a8b2c9f7aab72a6782256c8c824a35e8a249f72b4445a42",
        ["godotsharp.4.7.2.nupkg"] = "3dfcc5c7a452d56e9ce103cac92bc46f25f23828b886064bf363474af287fad3",
        ["godotsharpeditor.4.7.2.nupkg"] = "faf33a701fbb99d27b93bee3a999613829a5cdadafc99f32a8125bffc0c38718",
        [Config] = "e497501960554d323eef45860c14474958accd1ae7f3ae6f95b10e4c1d340401",
    };
    private readonly SafeFileHandle _root;
    private readonly LinuxOriginalDownloadIdentity _identity;
    private readonly string _absolutePath;
    private readonly Dictionary<string, string> _members = new(Sidecars, StringComparer.Ordinal);
    internal GamesInstalledHudReleaseEvidence? ReleaseEvidence { get; }
    private readonly Dictionary<string, LinuxOriginalDownloadIdentity> _versions = new(StringComparer.Ordinal);

    internal static bool HasReleaseTrust =>
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        && (HasResource(ReleaseTrustResource) || IsPrivateGenericFixture);

    private static bool HasResource(string name) => typeof(GamesPrivateHudInstallFeed).Assembly.GetManifestResourceInfo(name) is not null;
    internal static bool IsPrivateGenericFixture => !HasResource(ReleaseTrustResource) && HasResource(FixtureTrustResource)
        && Environment.GetEnvironmentVariable("HAVEN_GAMES_PRIVATE_GENERIC_HUD_FIXTURE") == "1"
        && Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))
            .StartsWith("hud-generic-fixture-stage-", StringComparison.Ordinal)
        && Environment.GetEnvironmentVariable("HOME") is { } actualHome && IsFixtureRoot(actualHome);

    private static bool IsFixtureRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith("/tmp/9to1-games-hud-generic.", StringComparison.Ordinal)) return false;
        var leaf = full[5..].Split('/')[0];
        return leaf.Length > "9to1-games-hud-generic.".Length;
    }

    internal static void DemandAllowedProjectRoot(string path)
    {
        if (!HasResource(FixtureTrustResource)) return;
        var home = Environment.GetEnvironmentVariable("HOME");
        if (!IsPrivateGenericFixture || home is null || !IsFixtureRoot(path)
            || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.Combine(home, "Documents", "9to1"))
                + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The private HUD fixture can only use its own disposable test workspace.");
    }

    internal static string PreparedProjectSha(bool usePrivateCanary) => usePrivateCanary
        ? GamesPrivateCleanHudRuntime.ProjectSha
        : "671b888892b930aadb7a8cf85a90ec431f129a3fbc5d9d3f19b808bdc971fe7a";

    internal static GamesPrivateHudInstallFeed CaptureForReviewedStarter(bool usePrivateCanary)
        => usePrivateCanary ? Capture() : CaptureInstalled();

    internal static GamesPrivateHudInstallFeed Capture()
    {
        try { return new(installed: false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { throw new InvalidDataException("The installed Games HUD runtime is missing or does not match this build.", error); }
    }

    // Build-owned public trust does not come from the app data directory, a
    // developer environment variable, a manifest beside the key, or a project.
    // An ordinary build without distribution trust must not admit a release.
    internal static GamesPrivateHudInstallFeed CaptureInstalled()
    {
        try { return new(installed: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { throw new InvalidDataException("The installed Games HUD runtime is unavailable or unverified.", error); }
    }

    private GamesPrivateHudInstallFeed(bool installed)
    {
        _absolutePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "managed",
            installed ? "games-hud" : "games-hud-357e"));
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64
            || !installed && !GamesPrivateCleanHudRuntime.Enabled
            || _absolutePath.IndexOfAny([';', ',', '=', '%', '\n', '\r']) >= 0)
            throw new InvalidDataException("The installed Games HUD runtime is not enabled for this build.");
        if (installed)
        {
            _members.Add(ReleasePackage, "25a112d198c61b794acd07e8aba4667e586433ea27df5e0f5326df5069657f47");
            _members.Add(ReleaseManifest, GamesInstalledHudReleaseEvidence.RuntimeManifestSha);
            _members.Add(ReleaseSignature, ""); // Only a valid app-owner signature supplies this digest.
        }
        else _members.Add(GamesPrivateCleanHudRuntime.PackageFileName, GamesPrivateCleanHudRuntime.PackageSha);
        _root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(_absolutePath, mutable: false);
        try
        {
            _identity = LinuxOriginalDownloadPaths.ReadIdentity(_root);
            DemandFolder();
            if (installed)
            {
                var key = ReadReleaseTrust();
                var package = Observe(ReleasePackage, _members[ReleasePackage], capture: true);
                var manifest = Observe(ReleaseManifest, _members[ReleaseManifest], capture: true);
                var signature = Observe(ReleaseSignature, null, capture: true, maximum: 512);
                ReleaseEvidence = GamesInstalledHudReleaseEvidence.Verify(package.Bytes!, manifest.Bytes!, key, signature.Bytes!);
                _members[ReleaseSignature] = ReleaseEvidence.SignatureSha;
                _versions.Add(ReleasePackage, package.Identity);
                _versions.Add(ReleaseManifest, manifest.Identity);
                _versions.Add(ReleaseSignature, signature.Identity);
            }
            foreach (var (file, digest) in Sidecars) _versions.Add(file, Observe(file, digest).Identity);
            if (!installed)
                _versions.Add(GamesPrivateCleanHudRuntime.PackageFileName,
                    Observe(GamesPrivateCleanHudRuntime.PackageFileName, GamesPrivateCleanHudRuntime.PackageSha).Identity);
            DemandFolder();
        }
        catch { _root.Dispose(); throw; }
    }

    private static byte[] ReadReleaseTrust()
    {
        var configured = IsPrivateGenericFixture ? FixtureTrustResource : ReleaseTrustResource;
        using var trust = typeof(GamesPrivateHudInstallFeed).Assembly.GetManifestResourceStream(configured);
        if (trust is null || trust.Length is < 64 or > 1024)
            throw new InvalidDataException("This build does not contain the Games HUD distribution trust.");
        var key = new byte[checked((int)trust.Length)];
        trust.ReadExactly(key);
        return key;
    }

    // Read only: the owning new-project operation must separately authorize
    // its exact empty-folder creation before any member can be published.
    internal GamesPreparedHudStarterCatalogue ReadInstalledStarter()
    {
        if (ReleaseEvidence is not { } authenticated)
            throw new InvalidDataException("The starter requires the installed Games HUD release.");
        DemandCurrent();
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "managed", "games-hud-starter"));
        using var opened = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(folder, mutable: false);
        var directory = LinuxOriginalDownloadPaths.ReadIdentity(opened);
        DemandStarterDirectory();
        var sealedZip = ReadStarterMember("starter-members.zip", 64 * 1024);
        var signature = ReadStarterMember("owner-signature.bin", 512);
        if (Convert.ToHexStringLower(SHA256.HashData(sealedZip))
            != "367875ced51f7dda8fe2edcf2c55907241b3f0f7a62b1212addfb2f52e0bd68b")
            throw new InvalidDataException("The installed Games HUD starter archive does not match this build.");
        using var zip = new ZipArchive(new MemoryStream(sealedZip, writable: false), ZipArchiveMode.Read);
        var required = GamesPreparedHudStarterCatalogue.RequiredMembers;
        if (zip.Entries.Count != required.Count || zip.Entries.Select(entry => entry.FullName)
            .Distinct(StringComparer.Ordinal).Count() != required.Count)
            throw new InvalidDataException("The installed Games HUD starter has unexpected or duplicate files.");
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, limit) in required)
        {
            var entry = zip.GetEntry(name);
            if (entry is null || entry.FullName != name || entry.Length <= 0 || entry.Length > limit)
                throw new InvalidDataException("The installed Games HUD starter has an invalid member.");
            var bytes = new byte[checked((int)entry.Length)];
            using var input = entry.Open();
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1)
                throw new InvalidDataException("The installed Games HUD starter member length changed.");
            parts.Add(name, bytes);
        }
        var result = GamesPreparedHudStarterCatalogue.AdmitInstalled(authenticated, ReadReleaseTrust(), signature, parts);
        DemandStarterDirectory();
        DemandCurrent();
        return result;

        void DemandStarterDirectory()
        {
            LinuxOriginalDownloadPaths.DemandPath(opened, folder, directory: true);
            var current = LinuxOriginalDownloadPaths.ReadIdentity(opened);
            if (!current.IsDirectory || !directory.SamePermissions(current) || (current.Mode & 0x92) != 0
                || !Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)
                    .ToHashSet(StringComparer.Ordinal).SetEquals(["starter-members.zip", "owner-signature.bin"]))
                throw new InvalidDataException("The installed Games HUD starter is not an exact read-only source.");
        }

        byte[] ReadStarterMember(string name, int limit)
        {
            using var member = LinuxOriginalDownloadPaths.OpenAt(opened, name, 0x80000UL | 0x800UL);
            var before = LinuxOriginalDownloadPaths.ReadIdentity(member);
            if (!before.IsRegular || before.Links != 1 || (before.Mode & 0x92) != 0
                || before.Size == 0 || before.Size > (ulong)limit)
                throw new InvalidDataException("The installed Games HUD starter member is not an exact read-only file.");
            var bytes = new byte[checked((int)before.Size)];
            using var input = new FileStream(member, FileAccess.Read);
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1 || !before.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(member)))
                throw new InvalidDataException("The installed Games HUD starter changed during the operation.");
            LinuxOriginalDownloadPaths.DemandPath(member, Path.Combine(folder, name), directory: false);
            return bytes;
        }
    }

    internal void DemandCurrent()
    {
        DemandFolder();
        foreach (var (file, digest) in _members)
            if (!_versions[file].SameReadVersion(Observe(file, digest).Identity))
                throw new InvalidDataException("The installed Games HUD runtime changed during the operation.");
        DemandFolder();
    }

    internal bool IsInstalledRelease => ReleaseEvidence is not null;

    internal async Task<CsharpPackageSeedResult> PrepareReleaseBuildAsync(GamesCsharpPackageCache seeder,
        string dotnet, ProcessStartInfo start, string scratch, IProgress<string>? progress, CancellationToken token)
    {
        if (!IsInstalledRelease) throw new InvalidOperationException("Installed HUD feed required.");
        DemandCurrent();
        var cache = Path.Combine(scratch, "packages");
        // The held exact archives use lower-case NuGet filenames on a
        // case-sensitive install. Do not rediscover this proven package set
        // via the legacy Godot directory scanner's display-case filenames.
        var exact = GamesCsharpPackageCache.KnownPackageIds.Select(id => new CsharpPackage(id, "4.7.2")).ToArray();
        var result = await seeder.SeedFromFeedAsync(dotnet, _absolutePath, cache, "net10.0", progress, token, exact)
            .ConfigureAwait(false);
        if (!result.Ready)
            throw new InvalidDataException("The installed Games HUD could not prepare its C# dependencies. " + result.Output);
        DemandCurrent();
        start.Environment["NUGET_PACKAGES"] = cache;
        start.Environment["DOTNET_CLI_HOME"] = Path.Combine(scratch, "home");
        start.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Combine(scratch, "http");
        start.Environment["NUGET_PLUGINS_CACHE_PATH"] = Path.Combine(scratch, "plugins");
        start.ArgumentList.Add("-p:RestoreForce=true");
        start.ArgumentList.Add("-p:ImportDirectoryBuildProps=false");
        start.ArgumentList.Add("-p:ImportDirectoryBuildTargets=false");
        start.ArgumentList.Add("-p:ImportDirectoryPackagesProps=false");
        return result;
    }

    internal void ApplyToBuild(ProcessStartInfo start)
    {
        DemandCurrent();
        // This path is computed from the running app and never from a project.
        // The config has no sources or fallbacks. The single local source is
        // supplied for this owned build; ordinary projects use their old route.
        start.ArgumentList.Add("-p:RestoreConfigFile=" + Path.Combine(_absolutePath, Config));
        start.ArgumentList.Add("-p:RestoreSources=" + _absolutePath);
        start.ArgumentList.Add("-p:RestoreAdditionalProjectSources=");
        start.ArgumentList.Add("-p:RestoreFallbackFolders=");
        start.ArgumentList.Add("-p:NuGetAudit=false");
    }

    private void DemandFolder()
    {
        LinuxOriginalDownloadPaths.DemandPath(_root, _absolutePath, directory: true);
        var current = LinuxOriginalDownloadPaths.ReadIdentity(_root);
        if (!current.IsDirectory || !_identity.SamePermissions(current) || (current.Mode & 0x92) != 0
            || !Directory.EnumerateFileSystemEntries(_absolutePath).Select(Path.GetFileName)
                .ToHashSet(StringComparer.Ordinal).SetEquals(_members.Keys))
            throw new InvalidDataException("The installed Games HUD feed is not the exact read-only source.");
    }

    private (LinuxOriginalDownloadIdentity Identity, byte[]? Bytes) Observe(string file, string? digest,
        bool capture = false, ulong maximum = 48 * 1024 * 1024)
    {
        using var member = LinuxOriginalDownloadPaths.OpenAt(_root, file, 0x80000UL | 0x800UL);
        LinuxOriginalDownloadPaths.DemandPath(member, Path.Combine(_absolutePath, file), directory: false);
        var identity = LinuxOriginalDownloadPaths.ReadIdentity(member);
        if (!identity.IsRegular || identity.Links != 1 || (identity.Mode & 0x92) != 0
            || identity.Size == 0 || identity.Size > maximum)
            throw new InvalidDataException("The installed Games HUD runtime member is not an exact read-only file.");
        using var input = new FileStream(member, FileAccess.Read);
        byte[]? raw = capture ? new byte[checked((int)identity.Size)] : null;
        if (raw is not null) input.ReadExactly(raw);
        var hash = raw is null ? SHA256.HashData(input) : SHA256.HashData(raw);
        if (input.ReadByte() != -1 || digest is not null && Convert.ToHexStringLower(hash) != digest
            || !identity.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(member)))
            throw new InvalidDataException("The installed Games HUD runtime member did not match this build.");
        LinuxOriginalDownloadPaths.DemandPath(member, Path.Combine(_absolutePath, file), directory: false);
        return (identity, raw);
    }

    public void Dispose() => _root.Dispose();
}
