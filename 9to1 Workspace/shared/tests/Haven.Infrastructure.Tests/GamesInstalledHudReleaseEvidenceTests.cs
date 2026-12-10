using System.Security.Cryptography;
using System.Text;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class GamesInstalledHudReleaseEvidenceTests
{
    [Fact]
    public void ExactOwnerEnvelopeBindsPackageClosureAndRebuiltDonor()
    {
        // This is a signature-format fixture, not an installed runtime. The
        // actual owner feed additionally checks its exact pinned package bytes
        // and exact emitted 33-member manifest before gameplay.
        const string package = "25a112d198c61b794acd07e8aba4667e586433ea27df5e0f5326df5069657f47";
        var body = GamesInstalledHudReleaseEvidence.SignatureMessage(package);
        Assert.Equal("e1839cb688a0fda3030ba3a12fcffaa5ac8e87415a3c7ee048bb2058b1792171",
            Convert.ToHexStringLower(SHA256.HashData(body)));
        Assert.Contains("microcom-origin=locally-rebuilt\n", Encoding.ASCII.GetString(body));
        using var owner = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var signature = owner.SignData(body, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        Assert.True(owner.VerifyData(body, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        Assert.False(other.VerifyData(body, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        Assert.False(owner.VerifyData(GamesInstalledHudReleaseEvidence.SignatureMessage(new('0', 64)),
            signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    [Fact]
    public void MissingManifestOrSignatureCannotBecomeReleaseEvidence()
    {
        using var owner = RSA.Create(2048);
        Assert.Throws<InvalidDataException>(() => GamesInstalledHudReleaseEvidence.Verify([1], [2],
            owner.ExportSubjectPublicKeyInfo(), new byte[256]));
        Assert.Throws<InvalidDataException>(() => GamesInstalledHudReleaseEvidence.Verify([1], [2],
            owner.ExportSubjectPublicKeyInfo(), []));
    }
}
