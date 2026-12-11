using HavenOS.Apps.Canvas.Packaging;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

public class ArmPackageInventoryTests : IDisposable
{
    private readonly string _tempDir;

    public ArmPackageInventoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"arm-inventory-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void CompletePackage_PassesValidation()
    {
        // Arrange: create complete ARM64 package layout
        CreateRequiredArtifacts(_tempDir);

        // Act
        var result = ArmPackageInventory.Validate(_tempDir);

        // Assert
        Assert.True(result.IsValid);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void MissingEngineDirectory_Refused()
    {
        // Arrange: create all artifacts except engine directory
        CreateRequiredArtifacts(_tempDir, skipEngine: true);

        // Act
        var result = ArmPackageInventory.Validate(_tempDir);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Failures, f => f.Kind == InventoryFailureKind.MissingEngineDirectory);
    }

    [Fact]
    public void WrongArchitecture_Refused()
    {
        // Arrange: create complete layout but mark assemblies as x64
        CreateRequiredArtifacts(_tempDir);

        // Act: validate with resolver that reports x64 for DLLs
        var result = ArmPackageInventory.Validate(_tempDir, path =>
            path.EndsWith(".dll") ? ArtifactArchitecture.X64 : ArtifactArchitecture.Arm64);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Failures, f => f.Kind == InventoryFailureKind.WrongArchitecture);
    }

    [Fact]
    public void MissingArtifact_Refused()
    {
        // Arrange: create layout but skip one required file
        CreateRequiredArtifacts(_tempDir, skipFile: "HavenOS.Apps.Canvas.Present.dll");

        // Act
        var result = ArmPackageInventory.Validate(_tempDir);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Failures, f => 
            f.Kind == InventoryFailureKind.Missing && 
            f.ArtifactPath == "HavenOS.Apps.Canvas.Present.dll");
    }

    [Fact]
    public void NonExistentRoot_Refused()
    {
        // Arrange
        var nonExistent = Path.Combine(_tempDir, "does-not-exist");

        // Act
        var result = ArmPackageInventory.Validate(nonExistent);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Failures, f => f.Kind == InventoryFailureKind.Missing);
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
