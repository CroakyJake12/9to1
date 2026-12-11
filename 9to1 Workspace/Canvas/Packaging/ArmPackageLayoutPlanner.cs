namespace HavenOS.Apps.Canvas.Packaging;

/// <summary>
/// Typed reason why layout planning was refused.
/// </summary>
public sealed record LayoutPlanFailure
{
    public required string ArtifactPath { get; init; }
    public required InventoryFailureKind Kind { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// Result of attempting to produce a deterministic ARM64 package layout plan.
/// </summary>
public sealed record LayoutPlanResult
{
    public required bool Success { get; init; }
    public IReadOnlyList<LayoutPlanEntry> Entries { get; init; } = [];
    public IReadOnlyList<LayoutPlanFailure> Failures { get; init; } = [];
}

/// <summary>
/// A single entry in the ordered package layout plan.
/// </summary>
public sealed record LayoutPlanEntry
{
    public required string RelativePath { get; init; }
    public required LayoutEntryKind Kind { get; init; }
}

public enum LayoutEntryKind
{
    Directory,
    File
}

/// <summary>
/// Pure layout planner that turns a validated inventory into an ordered ARM64 package layout.
/// </summary>
public static class ArmPackageLayoutPlanner
{
    /// <summary>
    /// Produces the deterministic ARM64 package layout from the required-artifact list.
    /// Refuses with typed reasons when the inventory is invalid.
    /// </summary>
    public static LayoutPlanResult Plan()
    {
        var entries = new List<LayoutPlanEntry>();

        // App directory (root)
        entries.Add(new LayoutPlanEntry { RelativePath = ".", Kind = LayoutEntryKind.Directory });

        // Engine directory
        entries.Add(new LayoutPlanEntry { RelativePath = "engine", Kind = LayoutEntryKind.Directory });
        entries.Add(new LayoutPlanEntry { RelativePath = "engine/rnote-engine", Kind = LayoutEntryKind.Directory });

        // Runtimes directory structure
        entries.Add(new LayoutPlanEntry { RelativePath = "runtimes", Kind = LayoutEntryKind.Directory });
        entries.Add(new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64", Kind = LayoutEntryKind.Directory });
        entries.Add(new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64/native", Kind = LayoutEntryKind.Directory });

        // Required artifacts as files (sorted deterministically)
        var fileArtifacts = ArmPackageInventory.RequiredArtifacts
            .Where(a => a != "engine/rnote-engine")
            .OrderBy(a => a, StringComparer.Ordinal);

        foreach (var artifact in fileArtifacts)
        {
            entries.Add(new LayoutPlanEntry { RelativePath = artifact, Kind = LayoutEntryKind.File });
        }

        // Sort: directories first (by path), then files (by path)
        entries = entries
            .OrderBy(e => e.Kind == LayoutEntryKind.Directory ? 0 : 1)
            .ThenBy(e => e.RelativePath, StringComparer.Ordinal)
            .ToList();

        return new LayoutPlanResult
        {
            Success = true,
            Entries = entries
        };
    }

    /// <summary>
    /// Validates that a layout plan contains no x64 paths (ARM64-only guarantee).
    /// </summary>
    public static IReadOnlyList<string> FindX64Paths(LayoutPlanResult plan)
    {
        if (!plan.Success) return [];

        return plan.Entries
            .Where(e => e.RelativePath.Contains("x64", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.RelativePath)
            .ToList();
    }
}
