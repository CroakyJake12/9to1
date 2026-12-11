namespace HavenOS.Apps.Canvas.Packaging;

/// <summary>
/// Architecture classification for ARM64 package artifacts.
/// </summary>
public enum ArtifactArchitecture
{
    Unknown,
    Arm64,
    X64,
    AnyCpu
}

/// <summary>
/// Typed reason why an artifact failed inventory validation.
/// </summary>
public sealed record InventoryFailureReason
{
    public required string ArtifactPath { get; init; }
    public required InventoryFailureKind Kind { get; init; }
    public required string Message { get; init; }
}

public enum InventoryFailureKind
{
    Missing,
    WrongArchitecture,
    MissingEngineDirectory,
    MissingRuntime
}

/// <summary>
/// Result of validating an ARM64 package layout.
/// </summary>
public sealed record InventoryValidationResult
{
    public required bool IsValid { get; init; }
    public IReadOnlyList<InventoryFailureReason> Failures { get; init; } = [];
}

/// <summary>
/// Pure inventory model that enumerates required ARM64 artifacts and validates package layouts.
/// </summary>
public static class ArmPackageInventory
{
    /// <summary>
    /// Required ARM64 artifact paths relative to package root.
    /// </summary>
    public static readonly IReadOnlyList<string> RequiredArtifacts = new[]
    {
        "HavenOS.Apps.Canvas.dll",
        "HavenOS.Apps.Canvas.Present.dll",
        "HavenOS.Apps.Canvas.Write.dll",
        "HavenOS.Apps.Canvas.Host.dll",
        "engine/rnote-engine",
        "runtimes/linux-arm64/native/librnote.so"
    };

    /// <summary>
    /// Validates that a package directory contains all required ARM64 artifacts.
    /// </summary>
    /// <param name="packageRoot">Root directory of the package to validate.</param>
    /// <param name="architectureResolver">Optional resolver to determine artifact architecture. If null, assumes all present artifacts are ARM64.</param>
    /// <returns>Validation result with typed failure reasons if invalid.</returns>
    public static InventoryValidationResult Validate(
        string packageRoot,
        Func<string, ArtifactArchitecture>? architectureResolver = null)
    {
        if (!Directory.Exists(packageRoot))
        {
            return new InventoryValidationResult
            {
                IsValid = false,
                Failures = [new InventoryFailureReason
                {
                    ArtifactPath = packageRoot,
                    Kind = InventoryFailureKind.Missing,
                    Message = $"Package root directory does not exist: {packageRoot}"
                }]
 };
        }

        var failures = new List<InventoryFailureReason>();

        foreach (var artifact in RequiredArtifacts)
        {
            var fullPath = Path.Combine(packageRoot, artifact);

            // Check if engine directory exists
            if (artifact == "engine/rnote-engine")
            {
                if (!Directory.Exists(fullPath))
                {
                    failures.Add(new InventoryFailureReason
                    {
                        ArtifactPath = artifact,
                        Kind = InventoryFailureKind.MissingEngineDirectory,
                        Message = $"Engine directory missing: {artifact}"
                    });
                }
                continue;
            }

            // Check if file exists
            if (!File.Exists(fullPath))
            {
                failures.Add(new InventoryFailureReason
                {
                    ArtifactPath = artifact,
                    Kind = InventoryFailureKind.Missing,
                    Message = $"Required artifact missing: {artifact}"
                });
                continue;
            }

            // Check architecture if resolver provided
            if (architectureResolver != null)
            {
                var arch = architectureResolver(fullPath);
                if (arch != ArtifactArchitecture.Arm64 && arch != ArtifactArchitecture.AnyCpu)
                {
                    failures.Add(new InventoryFailureReason
                    {
                        ArtifactPath = artifact,
                        Kind = InventoryFailureKind.WrongArchitecture,
                        Message = $"Artifact has wrong architecture: {artifact} (found {arch}, expected Arm64)"
                    });
                }
            }
        }

        return new InventoryValidationResult
        {
            IsValid = failures.Count == 0,
            Failures = failures
        };
    }
}
