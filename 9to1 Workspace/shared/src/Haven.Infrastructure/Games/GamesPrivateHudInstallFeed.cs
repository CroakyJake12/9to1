using System.Diagnostics;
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
    private static readonly IReadOnlyDictionary<string, string> ExactMembers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [GamesPrivateCleanHudRuntime.PackageFileName] = GamesPrivateCleanHudRuntime.PackageSha,
        ["godot.net.sdk.4.7.2.nupkg"] = "805c4be14cffb6907498269501c2c27341553d79267beaeb4c9595d6bf216866",
        ["godot.sourcegenerators.4.7.2.nupkg"] = "4170a0666ce2d1137a8b2c9f7aab72a6782256c8c824a35e8a249f72b4445a42",
        ["godotsharp.4.7.2.nupkg"] = "3dfcc5c7a452d56e9ce103cac92bc46f25f23828b886064bf363474af287fad3",
        ["godotsharpeditor.4.7.2.nupkg"] = "faf33a701fbb99d27b93bee3a999613829a5cdadafc99f32a8125bffc0c38718",
        [Config] = "e497501960554d323eef45860c14474958accd1ae7f3ae6f95b10e4c1d340401",
    };
    private readonly SafeFileHandle _root;
    private readonly LinuxOriginalDownloadIdentity _identity;
    private readonly string _absolutePath;
    private readonly Dictionary<string, LinuxOriginalDownloadIdentity> _versions = new(StringComparer.Ordinal);

    internal static GamesPrivateHudInstallFeed Capture()
    {
        try { return new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { throw new InvalidDataException("The installed Games HUD runtime is missing or does not match this build.", error); }
    }

    private GamesPrivateHudInstallFeed()
    {
        _absolutePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "managed", "games-hud-357e"));
        if (!GamesPrivateCleanHudRuntime.Enabled || _absolutePath.IndexOfAny([';', ',', '=', '%', '\n', '\r']) >= 0)
            throw new InvalidDataException("The installed Games HUD runtime is not enabled for this build.");
        _root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(_absolutePath, mutable: false);
        try
        {
            _identity = LinuxOriginalDownloadPaths.ReadIdentity(_root);
            DemandFolder();
            foreach (var (file, digest) in ExactMembers) _versions.Add(file, Observe(file, digest));
            DemandFolder();
        }
        catch { _root.Dispose(); throw; }
    }

    internal void DemandCurrent()
    {
        DemandFolder();
        foreach (var (file, digest) in ExactMembers)
            if (!_versions[file].SameReadVersion(Observe(file, digest)))
                throw new InvalidDataException("The installed Games HUD runtime changed during the operation.");
        DemandFolder();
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
                .ToHashSet(StringComparer.Ordinal).SetEquals(ExactMembers.Keys))
            throw new InvalidDataException("The installed Games HUD feed is not the exact read-only source.");
    }

    private LinuxOriginalDownloadIdentity Observe(string file, string digest)
    {
        using var member = LinuxOriginalDownloadPaths.OpenAt(_root, file, 0x80000UL | 0x800UL);
        LinuxOriginalDownloadPaths.DemandPath(member, Path.Combine(_absolutePath, file), directory: false);
        var identity = LinuxOriginalDownloadPaths.ReadIdentity(member);
        if (!identity.IsRegular || identity.Links != 1 || (identity.Mode & 0x92) != 0
            || identity.Size is 0 or > 48 * 1024 * 1024)
            throw new InvalidDataException("The installed Games HUD runtime member is not an exact read-only file.");
        using var input = new FileStream(member, FileAccess.Read);
        if (Convert.ToHexStringLower(SHA256.HashData(input)) != digest
            || !identity.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(member)))
            throw new InvalidDataException("The installed Games HUD runtime member did not match this build.");
        return identity;
    }

    public void Dispose() => _root.Dispose();
}
