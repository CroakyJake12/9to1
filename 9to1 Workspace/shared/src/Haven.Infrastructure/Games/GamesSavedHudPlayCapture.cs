using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Games;

/// <summary>Read-only qualification of the already saved selected project scene. It does
/// not attach, install, run or dispatch. The canonical engine companion independently
/// verifies runtime members and consumes the game's typed registration.</summary>
public sealed class GamesSavedHudPlayCapture : IDisposable
{
    private readonly SafeFileHandle _root;
    private readonly string _project;
    private readonly string _scenePath;
    private readonly string _sceneSha;
    private readonly GamesSavedHudPlayDeclaration _declaration;
    private readonly LinuxOriginalDownloadIdentity _sceneIdentity, _hudIdentity, _companionIdentity;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private GamesSavedHudPlayCapture(SafeFileHandle root, string project, GodotSourceSnapshot saved)
    {
        _root = root; _project = project; _scenePath = saved.RelativePath; _sceneSha = saved.Sha256;
        _sceneIdentity = DemandBytes(_scenePath, _sceneSha, GodotSceneDocument.MaximumSourceBytes + 3, out var sceneBytes);
        var source = DecodeText(sceneBytes);
        if (source != saved.Text) throw new InvalidDataException("The selected scene text changed before Play.");
        _declaration = GodotSceneDocument.Parse(project, _scenePath, source).ReadCanonicalSavedHud();
        _hudIdentity = DemandBytes(_declaration.AssetPath, _declaration.AssetSha256,
            GamesSavedHudPlayDeclaration.MaximumAssetBytes, requireUtf8: true);
        _companionIdentity = DemandBytes(GamesSavedHudPlayDeclaration.CompanionPath,
            GamesSavedHudPlayDeclaration.CompanionSha256, 64 * 1024);
    }

    public static Task<GamesSavedHudPlayCapture?> CaptureAsync(string projectRoot, GodotSourceSnapshot saved,
        CancellationToken token)
    {
        if (!GamesSavedHudPlayDeclaration.HasCanonicalOptIn(saved.Text))
            return Task.FromResult<GamesSavedHudPlayCapture?>(null);

        return Task.Run<GamesSavedHudPlayCapture?>(() =>
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new InvalidDataException("This saved CUI HUD needs the qualified Linux x64 Games runtime.");
            token.ThrowIfCancellationRequested();
            var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
            SafeFileHandle? root = null;
            try
            {
                root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(project, mutable: false);
                var capture = new GamesSavedHudPlayCapture(root, project, saved);
                token.ThrowIfCancellationRequested();
                root = null;
                return capture;
            }
            catch (System.ComponentModel.Win32Exception error)
            { throw new IOException("Games could not read the saved scene and CUI HUD inside this project. Review its attached files before Play.", error); }
            finally { root?.Dispose(); }
        }, token);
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

            DemandBytes(GamesSavedHudPlayDeclaration.RuntimeManifestPath, _declaration.RuntimeManifestSha256, 8 * 1024);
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

    private LinuxOriginalDownloadIdentity DemandBytes(string relative, string digest, int maximum, out byte[] bytes)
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
            || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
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

    public void Dispose() => _root.Dispose();
}
