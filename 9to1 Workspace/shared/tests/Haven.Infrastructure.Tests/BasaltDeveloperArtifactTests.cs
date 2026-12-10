using System.Text.Json;
using Dulche.Runtime;
using Xunit;

namespace Haven.Infrastructure.Tests;

/// <summary>Basalt developer-artifact selection capture + qualified candidate profile.
/// Pure tuple/governance checks only: no Home approval, Task admission, artifact bytes
/// or GPU are synthesized.</summary>
public sealed class BasaltDeveloperArtifactTests
{
    private static readonly string Hex64 = new('a', 64);
    private static readonly ModelIdentity Model = new("local-engine", "Qwen4-35B-A3B", "rev-qual");

    private static BasaltDeveloperArtifactSelection ValidSelection() => new(Model,
        "/opt/basalt/server", new StrataInstalledFile("basalt", 191543336, Hex64),
        "/opt/basalt/packs", new StrataInstalledFile("Qwen4-35B-A3B-NVFP4.basalt", 34384266513, Hex64),
        new StrataDeveloperRequirements(Hex64, "Qwen4-35B-A3B", "qwen", "NVFP4", [], 1, 1, 65536, "qwen4exp"),
        [0], "http://127.0.0.1:18762", KvBytesPerToken: 12902,
        ServePythonPath: "/opt/basalt/site-packages");

    private static string Json(BasaltDeveloperArtifactSelection selection) =>
        JsonSerializer.Serialize(selection, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Fact]
    public void Capture_accepts_well_formed_tuple_and_forces_basalt_format()
    {
        var capture = BasaltDeveloperArtifactCapture.Capture(Json(ValidSelection()));
        Assert.Equal("Basalt", capture.Requirements.WeightFormat);
        Assert.Equal("centralized", capture.Requirements.Topology);
        Assert.Equal(65536, capture.Requirements.ContextTokens);
        Assert.Equal(12902, capture.KvBytesPerToken);
        Assert.Equal(18762, capture.LoopbackBaseAddress.Port);
        Assert.False(string.IsNullOrWhiteSpace(capture.Digest));
    }

    [Fact]
    public void Capture_refuses_non_loopback_and_bad_tuples()
    {
        Assert.Throws<InvalidDataException>(() => BasaltDeveloperArtifactCapture.Capture(
            Json(ValidSelection() with { LoopbackBaseAddress = "http://192.0.2.10:18762" })));
        Assert.Throws<InvalidDataException>(() => BasaltDeveloperArtifactCapture.Capture(
            Json(ValidSelection() with { PackRoot = "/opt/basalt/server" })));
        Assert.Throws<InvalidDataException>(() => BasaltDeveloperArtifactCapture.Capture(
            Json(ValidSelection() with { PackFile = new StrataInstalledFile("pack.gguf", 10, Hex64) })));
        Assert.Throws<InvalidDataException>(() => BasaltDeveloperArtifactCapture.Capture(
            Json(ValidSelection() with { KvBytesPerToken = 0 })));
        Assert.Throws<InvalidDataException>(() => BasaltDeveloperArtifactCapture.Capture(
            Json(ValidSelection() with { CudaDeviceIndices = [0, 0] })));
    }

    [Fact]
    public void Capture_refuses_duplicate_json_properties()
    {
        var json = Json(ValidSelection());
        var duplicated = json.Replace("\"model\"", "\"model\",\"model\"", StringComparison.Ordinal);
        Assert.ThrowsAny<Exception>(() => BasaltDeveloperArtifactCapture.Capture(duplicated));
    }

    [Fact]
    public void Qualified_candidate_profile_pins_floor_and_caps()
    {
        var profile = BasaltDeveloperArtifactRegistration.QualifiedCandidateProfile;
        Assert.Null(profile.Refusal(Model));
        Assert.Equal(8, profile.MaxRunningCap);
        Assert.Equal(12902, profile.KvBytesPerToken);
        Assert.NotNull(profile.ConcurrencyPolicy);
        Assert.Equal(65536, profile.ConcurrencyPolicy!.MinimumWorkerContextTokens);
        Assert.Equal(65536, profile.ConcurrencyPolicy.EffectiveContextTokensPerWorker);
        Assert.Equal(8, profile.RequestsPerEndpointCap);
        Assert.NotNull(BasaltCandidateProfile.Inactive.Refusal(Model));
    }
}
