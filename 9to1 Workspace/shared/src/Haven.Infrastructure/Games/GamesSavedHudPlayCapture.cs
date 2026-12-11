using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;
using HavenOS.Home.Core;

namespace Haven.Infrastructure.Games;

/// <summary>Read-only qualification of the already saved selected project scene. It does
/// not attach, install, run or dispatch. The canonical engine companion independently
/// verifies runtime members and consumes the game's typed registration.</summary>
public sealed class GamesSavedHudPlayCapture : IDisposable
{
    private readonly SafeFileHandle _root;
    private readonly GamesPrivateHudInstallFeed _feed;
    private readonly string _project;
    private readonly string _scenePath;
    private readonly string _sceneSha;
    private readonly string _csharpProject;
    private readonly GamesSavedHudPlayDeclaration _declaration;
    private readonly LinuxOriginalDownloadIdentity _sceneIdentity, _hudIdentity, _companionIdentity;
    private readonly Dictionary<string, (LinuxOriginalDownloadIdentity Identity, string Digest, int Limit)> _cleanInputs = new(StringComparer.Ordinal);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private GamesSavedHudPlayCapture(SafeFileHandle root, string project, GodotSourceSnapshot saved, bool usePrivateCanary,
        HomeCompletedGamesHudReview? completed)
    {
        _root = root; _project = project; _scenePath = saved.RelativePath; _sceneSha = saved.Sha256;
        _sceneIdentity = DemandBytes(_scenePath, _sceneSha, GodotSceneDocument.MaximumSourceBytes + 3, out var sceneBytes);
        var source = DecodeText(sceneBytes);
        if (source != saved.Text) throw new InvalidDataException("The selected scene text changed before Play.");
        var document = GodotSceneDocument.Parse(project, _scenePath, source);
        _declaration = document.ReadCanonicalSavedHud();
        _hudIdentity = DemandBytes(_declaration.AssetPath, _declaration.AssetSha256,
            GamesSavedHudPlayDeclaration.MaximumAssetBytes, requireUtf8: true);
        _companionIdentity = DemandBytes(GamesSavedHudPlayDeclaration.CompanionPath,
            GamesSavedHudPlayDeclaration.CompanionSha256, 64 * 1024);
        Pin(GamesPrivateCleanHudRuntime.SavedRuntimeManifest, _declaration.RuntimeManifestSha256, 8 * 1024);
        if (_declaration.SetupOperationId is { } operation)
        {
            GamesPrivateHudInstallFeed.DemandAllowedProjectRoot(project);
            var intent = completed?.Checkpoint.Intent
                ?? throw new InvalidDataException("This game HUD setup needs its original completed review before Play. No game was started.");
            if (intent.OperationId != operation || intent.Effects[3].Path != _scenePath || intent.Effects[3].AfterSha256 != _sceneSha
                || intent.HudAsset != _declaration.AssetPath || intent.HudSha256 != _declaration.AssetSha256
                || intent.CompiledRegistration != _declaration.CapabilityRegistration
                || intent.Effects[0].AfterSha256 != GamesSavedHudPlayDeclaration.CompanionSha256
                || intent.Effects[1].AfterSha256 != _declaration.RuntimeManifestSha256
                || document.ReadHudRootScript() != intent.RootActionScript || intent.RootActionScriptSha256 is null)
                throw new UnauthorizedAccessException("The current saved scene, HUD, or root C# source differs from the original completed setup.");
            _csharpProject = intent.Effects[2].Path;
            Pin(_csharpProject, intent.Effects[2].AfterSha256, 66560);
            var published = completed!.Checkpoint.Receipts;
            if (published.Length != 4
                || published[0].NativeIdentity != GamesHudNativeIdentityProof.Fingerprint(_companionIdentity)
                || published[1].NativeIdentity != GamesHudNativeIdentityProof.Fingerprint(_cleanInputs[GamesPrivateCleanHudRuntime.SavedRuntimeManifest].Identity)
                || published[2].NativeIdentity != GamesHudNativeIdentityProof.Fingerprint(_cleanInputs[_csharpProject].Identity)
                || published[3].NativeIdentity != GamesHudNativeIdentityProof.Fingerprint(_sceneIdentity))
                throw new UnauthorizedAccessException("An installed HUD file was replaced or changed since the exact completed setup.");
            Pin(intent.RootActionScript!, intent.RootActionScriptSha256, 64 * 1024);
            const string originalEngineProject = "project.godot";
            var engine = DemandBytes(originalEngineProject, digest: null, 64 * 1024, out var engineConfig);
            DecodeText(engineConfig);
            _cleanInputs.Add(originalEngineProject, (engine, Convert.ToHexStringLower(SHA256.HashData(engineConfig)), 64 * 1024));
            var feed = GamesPrivateHudInstallFeed.CaptureInstalled(); // no private fallback for an existing project
            var release = feed.ReleaseEvidence!;
            if (release.PackageSha != intent.PackageSha256 || release.SignerSha != intent.PackageSignerPublicKeySha256
                || release.SignatureSha != intent.PackageSignatureSha256)
            {
                feed.Dispose();
                throw new UnauthorizedAccessException("The installed HUD runtime differs from the original completed setup.");
            }
            _feed = feed;
        }
        else
        {
            if (completed is not null || _declaration.CapabilityRegistration != "hud.dismiss" || _declaration.AssetPath != GamesPreparedStarterHudDraft.Asset)
                throw new InvalidDataException("The saved HUD does not match this prepared capability.");
            _csharpProject = "GamesHudStarter.csproj";
            Pin("project.godot", GamesPrivateCleanHudRuntime.GameConfigSha, 64 * 1024);
            Pin(_csharpProject, GamesPrivateHudInstallFeed.PreparedProjectSha(usePrivateCanary), 64 * 1024);
            Pin("StarterGame.cs", GamesPrivateCleanHudRuntime.StarterGameSha, 64 * 1024);
            _feed = GamesPrivateHudInstallFeed.CaptureForReviewedStarter(usePrivateCanary);
        }

        void Pin(string member, string digest, int limit) => _cleanInputs.Add(member,
            (DemandBytes(member, digest, limit), digest, limit));
    }

    public static Task<GamesSavedHudPlayCapture?> CaptureAsync(string projectRoot, GodotSourceSnapshot saved,
        CancellationToken token, HomeCompletedGamesHudReview? completed = null)
    {
        if (!GamesSavedHudPlayDeclaration.HasCanonicalOptIn(saved.Text))
            return Task.FromResult<GamesSavedHudPlayCapture?>(null);

        return Task.Run<GamesSavedHudPlayCapture?>(() =>
        {
            if (!GamesPreparedStarterHudDraft.IsPreparedReviewEnabled || !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new InvalidDataException(RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? "This saved CUI HUD needs the qualified Linux x64 Games runtime, and no qualified Linux ARM64 HUD runtime is packaged in this build. The saved HUD and scene were not changed. Plain C# Play without a saved HUD is unaffected."
                    : "This saved CUI HUD needs the qualified Linux x64 Games runtime.");
            token.ThrowIfCancellationRequested();
            var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
            SafeFileHandle? root = null;
            try
            {
                root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(project, mutable: false);
                var capture = new GamesSavedHudPlayCapture(root, project, saved, GamesPrivateCleanHudRuntime.Enabled, completed);
                root = null;
                if (token.IsCancellationRequested) { capture.Dispose(); token.ThrowIfCancellationRequested(); }
                return capture;
            }
            catch (System.ComponentModel.Win32Exception error)
            { throw new IOException("Games could not read the saved scene and CUI HUD inside this project. Review its attached files before Play.", error); }
            finally { root?.Dispose(); }
        }, token);
    }

    internal bool UsesInstalledRelease => _feed.IsInstalledRelease;
    internal void DemandOwnedBuildFeedCurrent() => _feed.DemandCurrent();

    internal Task<CsharpPackageSeedResult> PrepareIsolatedReleaseBuildAsync(GamesCsharpPackageCache seeder,
        string dotnet, ProcessStartInfo start, string scratch, IProgress<string>? progress, CancellationToken token)
        => _feed.PrepareReleaseBuildAsync(seeder, dotnet, start, scratch, progress, token);

    internal void ConfigureOwnedBuild(ProcessStartInfo start, string projectRoot, string relativeProjectFile)
    {
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)) != _project
            || relativeProjectFile != _csharpProject)
            throw new InvalidDataException("The prepared Games HUD build does not match this project.");
        _feed.ApplyToBuild(start);
    }

    public Task RecheckAfterBuildAsync(string currentProject, string currentScene, CancellationToken token) => Task.Run(() =>
    {
        if (currentProject != _project || currentScene != _scenePath)
            throw new InvalidDataException("The saved HUD project or scene changed before Play. Open it again.");
        token.ThrowIfCancellationRequested();
        try
        {
            if (!_sceneIdentity.SameReadVersion(DemandBytes(_scenePath, _sceneSha, GodotSceneDocument.MaximumSourceBytes + 3))
                || !_hudIdentity.SameReadVersion(DemandBytes(_declaration.AssetPath, _declaration.AssetSha256,
                    GamesSavedHudPlayDeclaration.MaximumAssetBytes))
                || !_companionIdentity.SameReadVersion(DemandBytes(GamesSavedHudPlayDeclaration.CompanionPath,
                    GamesSavedHudPlayDeclaration.CompanionSha256, 64 * 1024)))
                throw new InvalidDataException("The saved scene or HUD changed before Play. Review it and try again.");

            _feed.DemandCurrent();
        foreach (var (path, pin) in _cleanInputs)
            if (!pin.Identity.SameReadVersion(DemandBytes(path, pin.Digest, pin.Limit)))
                throw new InvalidDataException("The prepared HUD runtime package or source changed before Play.");
        DemandBytes(GamesSavedHudPlayDeclaration.RuntimeManifestPath, _declaration.RuntimeManifestSha256, 8 * 1024, out var manifest);
        var bin = Path.GetDirectoryName(GamesSavedHudPlayDeclaration.RuntimeManifestPath)!;
        var rows = DecodeText(manifest).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length != 33) throw new InvalidDataException("The prepared runtime closure is incomplete.");
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Length < 67 || row[64] != ' ') throw new InvalidDataException("Invalid runtime closure row.");
            var member = row[65..];
            if (GodotDiagnostics.SafeProjectRelativePath(member) != member)
                throw new InvalidDataException("Invalid prepared runtime member.");
            DemandBytes(bin + "/" + member, row[..64], 128 * 1024 * 1024);
        }
        }
        catch (System.ComponentModel.Win32Exception error)
        { throw new IOException("The saved CUI HUD or its qualified Play runtime is missing. Check the project’s HUD setup before Play.", error); }
        token.ThrowIfCancellationRequested();
    }, token);

    private LinuxOriginalDownloadIdentity DemandBytes(string relative, string digest, int maximum, bool requireUtf8 = false)
    {
        var identity = DemandBytes(relative, digest, maximum, out var bytes);
        if (requireUtf8) DecodeText(bytes);
        return identity;
    }

    private LinuxOriginalDownloadIdentity DemandBytes(string relative, string? digest, int maximum, out byte[] bytes)
    {
        LinuxOriginalDownloadPaths.DemandPath(_root, _project, directory: true);
        using var held = LinuxOriginalDownloadPaths.OpenAt(_root, relative, 0x80000UL | 0x800UL);
        var before = LinuxOriginalDownloadPaths.ReadIdentity(held);
        if (!before.IsRegular || before.Links != 1 || before.Size is 0 || before.Size > (ulong)maximum)
            throw new InvalidDataException("The selected saved HUD file is not an ordinary bounded project file: " + relative);
        using var stream = new FileStream(held, FileAccess.Read);
        bytes = new byte[checked((int)before.Size)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || !before.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(held))
            || digest is not null && Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException("The saved CUI HUD file changed or did not match its qualified version: " + relative);
        LinuxOriginalDownloadPaths.DemandPath(held, Path.Combine(_project, relative), directory: false);
        LinuxOriginalDownloadPaths.DemandPath(_root, _project, directory: true);
        return before;
    }

    private static string DecodeText(byte[] buffer)
    {
        var bytes = buffer.AsSpan();
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        string text;
        try { text = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException error)
        { throw new InvalidDataException("The saved scene and CUI HUD need valid UTF-8 text.", error); }
        if (text.Contains('\0')) throw new InvalidDataException("The saved scene and CUI HUD need text documents.");
        return text;
    }

    public void Dispose() { try { _feed.Dispose(); } finally { _root.Dispose(); } }
}
