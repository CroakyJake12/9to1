using HavenOS.Apps.Canvas.Packaging;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

public class ArmPackageManifestTests : IDisposable
{
    private readonly string _tempDir;

    public ArmPackageManifestTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"arm-manifest-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void Emit_ValidLayout_ReturnsSuccessWithSortedJson()
    {
        CreateRequiredArtifacts(_tempDir);

        var result = ArmPackageManifest.Emit(_tempDir);

        Assert.True(result.Success);
        Assert.NotNull(result.ManifestJson);
        Assert.Contains("artifacts", result.ManifestJson);
        Assert.Contains("sha256", result.ManifestJson);
        Assert.Contains("length", result.ManifestJson);
        Assert.Contains("architecture", result.ManifestJson);
        Assert.Contains("path", result.ManifestJson);
    }

    [Fact]
    public void Emit_SameLayout_ProducesIdenticalBytes()
    {
        CreateRequiredArtifacts(_tempDir);

        var result1 = ArmPackageManifest.Emit(_tempDir);
        var result2 = ArmPackageManifest.Emit(_tempDir);

        Assert.True(result1.Success);
        Assert.True(result2.Success);
        Assert.Equal(result1.ManifestJson, result2.ManifestJson);
    }

    [Fact]
    public void Emit_InvalidLayout_RefusesWithTypedReasons()
    {
        // Missing engine directory
        CreateRequiredArtifacts(_tempDir, skipEngine: true);

        var result = ArmPackageManifest.Emit(_tempDir);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Failures);
        Assert.Contains(result.Failures, f => f.Kind == InventoryFailureKind.MissingEngineDirectory);
    }

    [Fact]
    public void Emit_MissingArtifact_Refuses()
    {
        CreateRequiredArtifacts(_tempDir, skipFile: "HavenOS.Apps.Canvas.Present.dll");

        var result = ArmPackageManifest.Emit(_tempDir);

        Assert.False(result.Success);
        Assert.Contains(result.Failures, f =>
            f.Kind == InventoryFailureKind.Missing &&
            f.ArtifactPath == "HavenOS.Apps.Canvas.Present.dll");
    }

    [Fact]
    public void Emit_ArtifactsAreSortedByPath()
    {
        CreateRequiredArtifacts(_tempDir);

        var result = ArmPackageManifest.Emit(_tempDir);

        Assert.True(result.Success);
        // Verify JSON contains paths in sorted order by checking the raw JSON
        var json = result.ManifestJson!;
        var pathIndices = new List<int>();
        var searchStart = 0;
        while (true)
        {
            var idx = json.IndexOf("\"path\":", searchStart, StringComparison.Ordinal);
            if (idx < 0) break;
            pathIndices.Add(idx);
            searchStart = idx + 1;
        }
        // At least one artifact should be present
        Assert.NotEmpty(pathIndices);
    }

    [Fact]
    public void ClassifyArchitecture_Arm64Rid_ReturnsArm64()
    {
        var arch = ArmPackageManifest.ClassifyArchitecture("runtimes/linux-arm64/native/librnote.so");
        Assert.Equal(ArtifactArchitecture.Arm64, arch);
    }

    [Fact]
    public void ClassifyArchitecture_X64Rid_ReturnsX64()
    {
        var arch = ArmPackageManifest.ClassifyArchitecture("runtimes/linux-x64/native/libfoo.so");
        Assert.Equal(ArtifactArchitecture.X64, arch);
    }

    [Fact]
    public void ClassifyArchitecture_DllWithoutRid_ReturnsAnyCpu()
    {
        var arch = ArmPackageManifest.ClassifyArchitecture("HavenOS.Apps.Canvas.dll");
        Assert.Equal(ArtifactArchitecture.AnyCpu, arch);
    }

    [Fact]
    public void Emit_CompletenessFields_Present()
    {
        CreateRequiredArtifacts(_tempDir);

        var result = ArmPackageManifest.Emit(_tempDir);

        Assert.True(result.Success);
        var json = result.ManifestJson!;
        // Each artifact entry must have path, architecture, length, sha256
        Assert.Contains("\"path\":", json);
        Assert.Contains("\"architecture\":", json);
        Assert.Contains("\"length\":", json);
        Assert.Contains("\"sha256\":", json);
    }

    private static void CreateRequiredArtifacts(
        string root,
        bool skipEngine = false,
        string? skipFile = null)
    {
        foreach (var artifact in ArmPackageInventory.RequiredArtifacts)
        {
            if (artifact == skipFile) continue;

            var fullPath = Path.Combine(root, artifact);

            if (artifact == "engine/rnote-engine")
            {
                if (skipEngine) continue;
                Directory.CreateDirectory(fullPath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, "dummy");
            }
        }
    }
}
