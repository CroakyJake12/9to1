using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>
/// Read-only release-catalogue prerequisite for a distinct starter. Input belongs to
/// the installed application's trusted distribution, never a selected project or
/// environment override. No production provider until the clean runtime is qualified.
/// This neither authorizes project creation nor publishes files.
/// </summary>
internal sealed class GamesPreparedHudStarterCatalogue
{
    private static readonly (string Path, int Limit)[] Members =
    [
        ("project.godot", 64 * 1024),
        ("GamesHudStarter.csproj", 64 * 1024),
        ("StarterGame.cs", 64 * 1024),
        (GamesSavedHudPlayDeclaration.CompanionPath, 64 * 1024),
        ("Hud/Starter.cui", GamesSavedHudPlayDeclaration.MaximumAssetBytes),
        ("Hud/9to1-game-hud-runtime.sha256", 8 * 1024),
        ("scenes/main.tscn", 64 * 1024)
    ];
    private readonly Dictionary<string, byte[]> _members;
    internal string ClosureSha256 { get; }
    internal string RuntimeManifestSha256 { get; }
    internal string CatalogueSha256 { get; }

    private GamesPreparedHudStarterCatalogue(Dictionary<string, byte[]> members, string closure,
        string manifest, string catalogue)
    {
        _members = members;
        ClosureSha256 = closure;
        RuntimeManifestSha256 = manifest;
        CatalogueSha256 = catalogue;
    }

    internal static IReadOnlyList<(string Path, int Limit)> RequiredMembers => Array.AsReadOnly(Members);

    internal static GamesPreparedHudStarterCatalogue AdmitInstalled(GamesInstalledHudReleaseEvidence release,
        byte[] appReleasePublicKey, byte[] signature, IReadOnlyDictionary<string, byte[]> suppliedMembers)
    {
        if (Sha(appReleasePublicKey) != release.SignerSha)
            throw new InvalidDataException("The HUD runtime and starter were not authorised by the same distribution.");
        return Admit(appReleasePublicKey, GamesInstalledHudReleaseEvidence.ClosureSha,
            GamesInstalledHudReleaseEvidence.RuntimeManifestSha, signature, suppliedMembers);
    }

    internal byte[] ReadMember(string exactPath) => (byte[])_members[exactPath].Clone();

    /// <summary>
    /// Checks signed exact catalogue plus an independently qualified closure and runtime
    /// manifest pin supplied by the future app-owned release binder. No path or directory
    /// is consumed. The installed binder must hold that same native runtime at creation
    /// and Play; an old private closure or user-supplied key must never be configured.
    /// </summary>
    internal static GamesPreparedHudStarterCatalogue Admit(byte[] appReleasePublicKey,
        string qualifiedClosureSha256, string qualifiedRuntimeManifestSha256, byte[] signature,
        IReadOnlyDictionary<string, byte[]> suppliedMembers)
    {
        if (appReleasePublicKey.Length is < 64 or > 1024 || signature.Length is < 64 or > 512
            || !IsSha(qualifiedClosureSha256) || !IsSha(qualifiedRuntimeManifestSha256)
            || suppliedMembers.Count != Members.Length)
            throw new InvalidDataException("A separately qualified Games HUD runtime is unavailable.");

        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (path, limit) in Members)
        {
            if (!suppliedMembers.TryGetValue(path, out var member) || member.Length == 0 || member.Length > limit)
                throw new InvalidDataException("The installed HUD starter has a missing or invalid member.");
            entries.Add(path, (byte[])member.Clone());
        }
        // Treat dictionary lookups as untrusted even when the caller uses a case-insensitive
        // comparer. The canonical catalogue has only exact ordinal names and no aliases.
        if (suppliedMembers.Keys.Any(path => !entries.ContainsKey(path))
            || Sha(entries["Hud/9to1-game-hud-runtime.sha256"]) != qualifiedRuntimeManifestSha256
            || Sha(entries[GamesSavedHudPlayDeclaration.CompanionPath]) != GamesSavedHudPlayDeclaration.CompanionSha256)
            throw new InvalidDataException("The installed HUD starter cannot be matched to the qualified runtime.");

        var manifest = CanonicalBytes(entries, qualifiedClosureSha256, qualifiedRuntimeManifestSha256);
        try
        {
            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(appReleasePublicKey, out var keyBytes);
            if (keyBytes != appReleasePublicKey.Length || key.KeySize is < 2048 or > 4096
                || signature.Length != key.KeySize / 8
                || !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("The installed HUD starter signature could not be verified.");
        }
        catch (CryptographicException error)
        {
            throw new InvalidDataException("The installed HUD starter signature could not be verified.", error);
        }
        return new(entries, qualifiedClosureSha256, qualifiedRuntimeManifestSha256, Sha(manifest));
    }

    // Format is deliberately invariant: fixed-order ASCII lines, explicit version and
    // product identity, lowercase member hashes and a final LF. No arbitrary paths.
    internal static byte[] CanonicalBytes(IReadOnlyDictionary<string, byte[]> entries,
        string closure, string runtimeManifest)
    {
        var text = new StringBuilder("9to1.games.prepared-hud-starter.v2\n")
            .Append("closure=").Append(closure).Append('\n')
            .Append("runtime-manifest=").Append(runtimeManifest).Append('\n');
        foreach (var (path, _) in Members)
            text.Append(Sha(entries[path])).Append(' ').Append(path).Append('\n');
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static bool IsSha(string value) => value.Length == 64
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
