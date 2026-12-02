using System.Security.Cryptography;
using System.Text.Json;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

public sealed class HomePackagedModelDiscoveryTests
{
    [Fact]
    public async Task FirstUseSkipsMalformedManifestAndFindsLaterVerifiedModel()
    {
        var root = Path.Combine(Path.GetTempPath(), "model-discovery-" + Guid.NewGuid().ToString("N"));
        var manifests = Directory.CreateDirectory(Path.Combine(root, "manifests"));
        try
        {
            File.WriteAllText(Path.Combine(manifests.FullName, "a-broken.json"), "{\"id\":123}");
            var bytes = new byte[] { 71, 71, 85, 70, 1, 2, 3, 4 };
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var dir = Directory.CreateDirectory(Path.Combine(root, "blobs", "sha256", sha[..2]));
            File.WriteAllBytes(Path.Combine(dir.FullName, sha + ".gguf"), bytes);
            var blob = sha[..2] + "/" + sha + ".gguf";
            File.WriteAllText(Path.Combine(manifests.FullName, "b-broken-size.json"), JsonSerializer.Serialize(new
            { id = "bad-size", displayName = "Bad size", sha256 = sha, blob, size = "8" }));
            File.WriteAllText(Path.Combine(manifests.FullName, "z-valid.json"), JsonSerializer.Serialize(new
            { id = "verified-model", displayName = "Verified model", sha256 = sha, blob, size = bytes.Length }));
            var source = new HomeDulchePackagedModelEvidenceSource(root);
            var found = await source.FindEligibleAsync(CancellationToken.None);
            Assert.NotNull(found);
            Assert.Equal("verified-model", found!.ModelId);
            Assert.True(found.IsVerifiedArtifact);
        }
        finally { Directory.Delete(root, true); }
    }
}
