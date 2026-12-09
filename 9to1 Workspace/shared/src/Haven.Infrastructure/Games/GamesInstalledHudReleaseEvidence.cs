using System.Security.Cryptography;
using System.Text;

namespace Haven.Infrastructure.Games;

/// <summary>
/// Release-owner provenance boundary for the eventual normal Games installer.
/// An unsigned native canary cannot satisfy this contract. This type receives
/// the pinned trust root only from the future app distribution graph; it has
/// no UI, environment flag, project path, write authority or key generation.
/// </summary>
internal sealed class GamesInstalledHudReleaseEvidence
{
    internal const string ClosureSha = "50f83836b5e2b003e063bba3c972e4e67e882903dd454c14bce4913eb35ad125";
    internal const string RuntimeManifestSha = "2a2624e39422f3d2defdf152335466e25cca42041f6d062810778aea2db162cc";
    internal const string RuntimeSource = "3e3c9b6bf433eddc4b11a1af69e3672e7eab2306";
    internal const string MicroComSource = "28850f85fb586488828ab7267ed4a87e8c970b51";
    internal const string MicroComBinary = "08b8d1fd8c3d1aa780cdc4ba431412e4cbb4219d3efe5da4cff2e44345e8f4e6";
    internal const string MicroComReceipt = "4e3e8a7a98c9d4141e05b9187fbdae4f6bb80ae3d450a41460e4532c12b9c536";
    private const string PrivateCanaryPackageSha = "633487323716611f12cd99fc0ebeb4036186c23196ba58a0f1864166ce8f1689";
    internal string PackageSha { get; }
    internal string SignerSha { get; }
    internal string SignatureSha { get; }

    private GamesInstalledHudReleaseEvidence(string package, string signer, string signature)
    { PackageSha = package; SignerSha = signer; SignatureSha = signature; }

    /// <summary>The exact bytes must come from the configured installed app
    /// package reader. The configured signer is external to all project data.
    /// This does not grant the existing Files action or stand in for a native
    /// published-member scanner, versioned release admission or Home approval.</summary>
    internal static GamesInstalledHudReleaseEvidence Verify(byte[] appOwnedInstalledPackage,
        byte[] appOwnedRuntimeManifest, byte[] appDistributionPublicKey, byte[] releaseSignature)
    {
        if (appOwnedInstalledPackage.Length is < 1 or > 48 * 1024 * 1024
            || appOwnedRuntimeManifest.Length is < 1 or > 8 * 1024
            || appDistributionPublicKey.Length is < 64 or > 1024
            || releaseSignature.Length is < 256 or > 512)
            throw new InvalidDataException("The installed Games HUD release evidence is unavailable.");
        var package = Sha(appOwnedInstalledPackage);
        if (package == PrivateCanaryPackageSha || Sha(appOwnedRuntimeManifest) != RuntimeManifestSha)
            throw new InvalidDataException("A private test package or unqualified runtime is not an installed release.");
        try
        {
            using var verifier = RSA.Create();
            verifier.ImportSubjectPublicKeyInfo(appDistributionPublicKey, out var consumed);
            if (consumed != appDistributionPublicKey.Length || verifier.KeySize is < 2048 or > 4096
                || releaseSignature.Length != verifier.KeySize / 8
                || !verifier.VerifyData(SignatureMessage(package), releaseSignature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("The installed Games HUD release signature did not verify.");
        }
        catch (CryptographicException error)
        {
            throw new InvalidDataException("The installed Games HUD release signature did not verify.", error);
        }
        return new(package, Sha(appDistributionPublicKey), Sha(releaseSignature));
    }

    internal static byte[] SignatureMessage(string package) => Encoding.ASCII.GetBytes(
        "9to1.games.hud.installed-runtime.v1\nlinux-x64\nnet10.0\n" +
        $"package={package}\nclosure={ClosureSha}\nruntime-manifest={RuntimeManifestSha}\n" +
        $"runtime-source={RuntimeSource}\n" +
        $"microcom-origin=locally-rebuilt\nmicrocom-source={MicroComSource}\n" +
        $"microcom-binary={MicroComBinary}\nmicrocom-reproduction={MicroComReceipt}\n");

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
