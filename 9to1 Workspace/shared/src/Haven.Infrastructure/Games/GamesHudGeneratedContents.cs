using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Haven.Application.Games;
using Haven.Infrastructure.Native.Linux;
using HavenOS.Home.Core;

namespace Haven.Infrastructure.Games;

/// <summary>Presentation only. Mark a listed artifact generated only when the
/// same completed, authenticated HUD attachment identifies its current inode
/// and bytes. Nothing is removed from the project or its Recovery view.</summary>
public static class GamesHudGeneratedContents
{
    public const string RuntimeManifest = "Hud/9to1-game-hud-runtime.sha256";

    public static bool IsPotentialScenePreimage(string relativePath)
    {
        var leaf = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        const string prefix = ".9to1-games-hud-";
        return leaf.Length == prefix.Length + 34 && leaf.StartsWith(prefix, StringComparison.Ordinal)
            && leaf.EndsWith("-3", StringComparison.Ordinal)
            && Guid.TryParseExact(leaf.AsSpan(prefix.Length, 32), "N", out var operation)
            && operation != Guid.Empty && leaf.AsSpan(prefix.Length, 32).SequenceEqual(operation.ToString("N"));
    }

    public static Task<IReadOnlyList<string>> ObserveAsync(string root, HomeCompletedGamesHudReview completed,
        CancellationToken token) => Task.Run<IReadOnlyList<string>>(() =>
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return [];
        var checkpoint = completed.Checkpoint;
        var intent = checkpoint.Intent;
        if (intent.OperationId == Guid.Empty || !checkpoint.Cursor.Terminal || checkpoint.ArmedEffect is not null
            || checkpoint.Receipts.Length != 4 || intent.Effects.Length != 4)
            return [];
        var matched = new List<string>(3);
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        using var directory = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(project, mutable: false);
        for (var index = 1; index <= 3; index++)
        {
            token.ThrowIfCancellationRequested();
            var receipt = checkpoint.Receipts[index];
            var effect = intent.Effects[index];
            if (receipt.Index != index || receipt.Path != effect.Path || receipt.AfterSha256 != effect.AfterSha256)
                return [];
            string path, digest, identity;
            if (index == 1)
            {
                if (effect.Path != RuntimeManifest) return [];
                path = RuntimeManifest;
                digest = receipt.AfterSha256;
                identity = receipt.NativeIdentity;
            }
            else
            {
                if (effect.BeforeSha256 is not { } originalDigest || receipt.PreservedPreimageIdentity is not { } originalIdentity
                    || GodotDiagnostics.SafeProjectRelativePath(effect.Path) != effect.Path)
                    return [];
                var separator = effect.Path.LastIndexOf('/');
                path = effect.Path[..(separator + 1)] + $".9to1-games-hud-{intent.OperationId:N}-{index}";
                digest = originalDigest;
                identity = originalIdentity;
            }

            // A coincidentally named user file, symlink or edited recovery copy
            // stays visible. Do not inspect any unverified candidate path.
            try
            {
                using var held = LinuxOriginalDownloadPaths.OpenAt(directory, path, 0x80000UL | 0x800UL);
                var before = LinuxOriginalDownloadPaths.ReadIdentity(held);
                if (!before.IsRegular || before.Links != 1 || before.Size == 0
                    || before.Size > (ulong)(index == 1 ? 8192 : GodotSceneDocument.MaximumSourceBytes + 3)
                    || GamesHudNativeIdentityProof.Fingerprint(before) != identity)
                    continue;
                using var stream = new FileStream(held, FileAccess.Read);
                var bytes = new byte[checked((int)before.Size)];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1 || !before.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(held))
                    || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
                    continue;
                LinuxOriginalDownloadPaths.DemandPath(held, Path.Combine(project, path), directory: false);
                LinuxOriginalDownloadPaths.DemandPath(directory, project, directory: true);
                matched.Add(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                // Generated is optional presentation, never permission or recovery.
            }
        }
        token.ThrowIfCancellationRequested();
        return matched.AsReadOnly();
    }, token);
}
