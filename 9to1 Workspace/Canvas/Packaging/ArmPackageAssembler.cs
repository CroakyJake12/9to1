namespace HavenOS.Apps.Canvas.Packaging;

/// <summary>
/// Typed reason why package assembly was refused.
/// </summary>
public sealed record AssemblyFailure
{
    public required string ArtifactPath { get; init; }
    public required InventoryFailureKind Kind { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// Result of attempting to assemble an ARM64 package.
/// </summary>
public sealed record AssemblyResult
{
    public required bool Success { get; init; }
    public string? PackageRoot { get; init; }
    public IReadOnlyList<AssemblyFailure> Failures { get; init; } = [];
}

/// <summary>
/// Assembles a valid ARM64 package layout from a layout plan and source artifacts.
/// </summary>
public static class ArmPackageAssembler
{
    /// <summary>
    /// Materializes the planned ARM64 layout into a target directory by copying source artifacts.
    /// Validates the result and emits a manifest. Cleans up on failure.
    /// </summary>
    /// <param name="plan">The layout plan to materialize.</param>
    /// <param name="sourceArtifactDir">Directory containing source artifacts to copy.</param>
    /// <param name="targetRoot">Target directory for the assembled package.</param>
    /// <returns>Assembly result with package root on success, or typed failures.</returns>
    public static AssemblyResult Assemble(
        LayoutPlanResult plan,
        string sourceArtifactDir,
        string targetRoot,
        Func<string, ArtifactArchitecture>? architectureResolver = null)
    {
        if (!plan.Success)
        {
            var failures = plan.Failures.Select(f => new AssemblyFailure
            {
                ArtifactPath = f.ArtifactPath,
                Kind = f.Kind,
                Message = f.Message
            }).ToList();
            return new AssemblyResult { Success = false, Failures = failures };
        }

        if (!Directory.Exists(sourceArtifactDir))
        {
            return new AssemblyResult
            {
                Success = false,
                Failures = [new AssemblyFailure
                {
                    ArtifactPath = sourceArtifactDir,
                    Kind = InventoryFailureKind.Missing,
                    Message = $"Source artifact directory does not exist: {sourceArtifactDir}"
                }]
            };
        }

        try
        {
            Directory.CreateDirectory(targetRoot);

            foreach (var entry in plan.Entries)
            {
                var targetPath = Path.Combine(targetRoot, entry.RelativePath);

                if (entry.Kind == LayoutEntryKind.Directory)
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                var sourcePath = Path.Combine(sourceArtifactDir, entry.RelativePath);
                if (!File.Exists(sourcePath))
                {
                    CleanupPartial(targetRoot);
                    return new AssemblyResult
                    {
                        Success = false,
                        Failures = [new AssemblyFailure
                        {
                            ArtifactPath = entry.RelativePath,
                            Kind = InventoryFailureKind.Missing,
                            Message = $"Source artifact missing: {entry.RelativePath}"
                        }]
                    };
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                File.Copy(sourcePath, targetPath, overwrite: true);
            }

            var validation = ArmPackageInventory.Validate(targetRoot, architectureResolver);
            if (!validation.IsValid)
            {
                CleanupPartial(targetRoot);
                var failures = validation.Failures.Select(f => new AssemblyFailure
                {
                    ArtifactPath = f.ArtifactPath,
                    Kind = f.Kind,
                    Message = f.Message
                }).ToList();
                return new AssemblyResult { Success = false, Failures = failures };
            }

            var manifestResult = ArmPackageManifest.Emit(targetRoot);
            if (!manifestResult.Success)
            {
                CleanupPartial(targetRoot);
                var failures = manifestResult.Failures.Select(f => new AssemblyFailure
                {
                    ArtifactPath = f.ArtifactPath,
                    Kind = f.Kind,
                    Message = f.Message
                }).ToList();
                return new AssemblyResult { Success = false, Failures = failures };
            }

            return new AssemblyResult { Success = true, PackageRoot = targetRoot };
        }
        catch (Exception ex)
        {
            CleanupPartial(targetRoot);
            return new AssemblyResult
            {
                Success = false,
                Failures = [new AssemblyFailure
                {
                    ArtifactPath = targetRoot,
                    Kind = InventoryFailureKind.Missing,
                    Message = $"Assembly failed: {ex.Message}"
                }]
            };
        }
    }

    private static void CleanupPartial(string targetRoot)
    {
        try
        {
            if (Directory.Exists(targetRoot))
                Directory.Delete(targetRoot, true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
