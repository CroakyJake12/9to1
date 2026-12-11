using HavenOS.Apps.Canvas.Packaging;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

public class ArmPackageAssemblerTests : IDisposable
{
    private readonly string _sourceDir;
    private readonly string _targetDir;

    public ArmPackageAssemblerTests()
    {
        _sourceDir = Path.Combine(Path.GetTempPath(), $"arm-assembler-src-{Guid.NewGuid()}");
        _targetDir = Path.Combine(Path.GetTempPath(), $"arm-assembler-tgt-{Guid.NewGuid()}");
        Directory.CreateDirectory(_sourceDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sourceDir))
            Directory.Delete(_sourceDir, true);
        if (Directory.Exists(_targetDir))
            Directory.Delete(_targetDir, true);
    }

    [Fact]
    public void Assemble_CompleteSource_ProducesValidPackage()
    {
        // Arrange: create source artifacts matching required inventory
        CreateSourceArtifacts(_sourceDir);
        var plan = ArmPackageLayoutPlanner.Plan();

        // Act
        var result = ArmPackageAssembler.Assemble(plan, _sourceDir, _targetDir);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.PackageRoot);
        Assert.Equal(_targetDir, result.PackageRoot);

        // Verify assembled package passes inventory validation
        var validation = ArmPackageInventory.Validate(_targetDir);
        Assert.True(validation.IsValid);
        Assert.Empty(validation.Failures);

        // Verify manifest emission succeeds
        var manifest = ArmPackageManifest.Emit(_targetDir);
        Assert.True(manifest.Success);
        Assert.NotNull(manifest.ManifestJson);
    }

    [Fact]
    public void Assemble_MissingSourceArtifact_AbortsWithTypedReason()
    {
        // Arrange: create source but skip one required file
        CreateSourceArtifacts(_sourceDir, skipFile: "HavenOS.Apps.Canvas.Present.dll");
        var plan = ArmPackageLayoutPlanner.Plan();

        // Act
        var result = ArmPackageAssembler.Assemble(plan, _sourceDir, _targetDir);

        // Assert
        Assert.False(result.Success);
        Assert.Contains(result.Failures, f =>
            f.Kind == InventoryFailureKind.Missing &&
            f.ArtifactPath == "HavenOS.Apps.Canvas.Present.dll");

        // Verify no partial package left behind
        Assert.False(Directory.Exists(_targetDir));
    }

    [Fact]
    public void Assemble_MissingSourceDirectory_AbortsWithTypedReason()
    {
        // Arrange
        var plan = ArmPackageLayoutPlanner.Plan();
        var nonExistentSource = Path.Combine(_sourceDir, "does-not-exist");

        // Act
        var result = ArmPackageAssembler.Assemble(plan, nonExistentSource, _targetDir);

        // Assert
        Assert.False(result.Success);
        Assert.Contains(result.Failures, f =>
            f.Kind == InventoryFailureKind.Missing &&
            f.Message.Contains("Source artifact directory does not exist"));
    }

    [Fact]
    public void Assemble_FailedPlan_ReturnsPlanFailures()
    {
        // Arrange: create a failed plan result
        var failedPlan = new LayoutPlanResult
        {
            Success = false,
            Failures = [new LayoutPlanFailure
            {
                ArtifactPath = "test.dll",
                Kind = InventoryFailureKind.Missing,
                Message = "Test failure"
            }]
        };

        // Act
        var result = ArmPackageAssembler.Assemble(failedPlan, _sourceDir, _targetDir);

        // Assert
        Assert.False(result.Success);
        Assert.Contains(result.Failures, f => f.Message == "Test failure");
    }

    [Fact]
    public void Assemble_CreatesAllDirectoriesFromPlan()
    {
        // Arrange
        CreateSourceArtifacts(_sourceDir);
        var plan = ArmPackageLayoutPlanner.Plan();

        // Act
        var result = ArmPackageAssembler.Assemble(plan, _sourceDir, _targetDir);

        // Assert
        Assert.True(result.Success);
        Assert.True(Directory.Exists(Path.Combine(_targetDir, "engine")));
        Assert.True(Directory.Exists(Path.Combine(_targetDir, "engine", "rnote-engine")));
        Assert.True(Directory.Exists(Path.Combine(_targetDir, "runtimes", "linux-arm64", "native")));
    }

    [Fact]
    public void Assemble_X64SourceArtifacts_RefusedWithWrongArchitecture()
    {
        // Arrange: create source artifacts but resolver reports x64 for DLLs
        CreateSourceArtifacts(_sourceDir);
        var plan = ArmPackageLayoutPlanner.Plan();

        // Act: pass architecture resolver that reports x64 for .dll files
        var result = ArmPackageAssembler.Assemble(plan, _sourceDir, _targetDir,
            path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? ArtifactArchitecture.X64
                : ArtifactArchitecture.Arm64);

        // Assert: refused with typed WrongArchitecture
        Assert.False(result.Success);
        Assert.Contains(result.Failures, f =>
            f.Kind == InventoryFailureKind.WrongArchitecture);

        // Verify no partial package left behind
        Assert.False(Directory.Exists(_targetDir));
    }

    [Fact]
    public void Assemble_MissingEngineDirectoryInSource_Refused()
    {
        // Arrange: create source with engine dir, but use a custom plan that
        // does NOT include the engine directory entry, so the assembler
        // won't create it. Then validation should refuse.
        CreateSourceArtifacts(_sourceDir);
        var plan = new LayoutPlanResult
        {
            Success = true,
            Entries =
            [
                new LayoutPlanEntry { RelativePath = ".", Kind = LayoutEntryKind.Directory },
                new LayoutPlanEntry { RelativePath = "runtimes", Kind = LayoutEntryKind.Directory },
                new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64", Kind = LayoutEntryKind.Directory },
                new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64/native", Kind = LayoutEntryKind.Directory },
                new LayoutPlanEntry { RelativePath = "HavenOS.Apps.Canvas.dll", Kind = LayoutEntryKind.File },
                new LayoutPlanEntry { RelativePath = "HavenOS.Apps.Canvas.Present.dll", Kind = LayoutEntryKind.File },
                new LayoutPlanEntry { RelativePath = "HavenOS.Apps.Canvas.Write.dll", Kind = LayoutEntryKind.File },
                new LayoutPlanEntry { RelativePath = "HavenOS.Apps.Canvas.Host.dll", Kind = LayoutEntryKind.File },
                new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64/native/librnote.so", Kind = LayoutEntryKind.File },
            ]
        };

        // Act
        var result = ArmPackageAssembler.Assemble(plan, _sourceDir, _targetDir);

        // Assert: refused with MissingEngineDirectory
        Assert.False(result.Success);
        Assert.Contains(result.Failures, f =>
            f.Kind == InventoryFailureKind.MissingEngineDirectory);

        // Verify no partial package left behind
        Assert.False(Directory.Exists(_targetDir));
    }

    private static void CreateSourceArtifacts(string root, string? skipFile = null, bool skipEngine = false)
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
                File.WriteAllText(fullPath, "dummy-content");
            }
        }
    }
}
