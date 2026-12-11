using HavenOS.Apps.Canvas.Packaging;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

public class ArmPackageLayoutPlannerTests
{
    [Fact]
    public void Plan_ReturnsSuccessWithAllRequiredEntries()
    {
        var result = ArmPackageLayoutPlanner.Plan();

        Assert.True(result.Success);
        Assert.NotEmpty(result.Entries);

        // Verify engine directory present
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "engine/rnote-engine" && e.Kind == LayoutEntryKind.Directory);

        // Verify runtimes/linux-arm64/native directory present
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "runtimes/linux-arm64/native" && e.Kind == LayoutEntryKind.Directory);

        // Verify librnote.so present
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "runtimes/linux-arm64/native/librnote.so" && e.Kind == LayoutEntryKind.File);

        // Verify Present/Write/Canvas assemblies present
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "HavenOS.Apps.Canvas.dll" && e.Kind == LayoutEntryKind.File);
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "HavenOS.Apps.Canvas.Present.dll" && e.Kind == LayoutEntryKind.File);
        Assert.Contains(result.Entries, e =>
            e.RelativePath == "HavenOS.Apps.Canvas.Write.dll" && e.Kind == LayoutEntryKind.File);
    }

    [Fact]
    public void Plan_NoX64PathsInArm64Plan()
    {
        var result = ArmPackageLayoutPlanner.Plan();

        Assert.True(result.Success);
        var x64Paths = ArmPackageLayoutPlanner.FindX64Paths(result);

        Assert.Empty(x64Paths);
    }

    [Fact]
    public void Plan_DirectoriesBeforeFiles()
    {
        var result = ArmPackageLayoutPlanner.Plan();

        Assert.True(result.Success);

        // Find first file entry index
        var firstFileIndex = -1;
        for (int i = 0; i < result.Entries.Count; i++)
        {
            if (result.Entries[i].Kind == LayoutEntryKind.File)
            {
                firstFileIndex = i;
                break;
            }
        }

        Assert.True(firstFileIndex > 0, "Should have at least one directory before files");

        // All entries before firstFileIndex should be directories
        for (int i = 0; i < firstFileIndex; i++)
        {
            Assert.Equal(LayoutEntryKind.Directory, result.Entries[i].Kind);
        }
    }

    [Fact]
    public void Plan_EntriesAreSortedDeterministically()
    {
        var result1 = ArmPackageLayoutPlanner.Plan();
        var result2 = ArmPackageLayoutPlanner.Plan();

        Assert.True(result1.Success);
        Assert.True(result2.Success);
        Assert.Equal(result1.Entries.Count, result2.Entries.Count);

        for (int i = 0; i < result1.Entries.Count; i++)
        {
            Assert.Equal(result1.Entries[i].RelativePath, result2.Entries[i].RelativePath);
            Assert.Equal(result1.Entries[i].Kind, result2.Entries[i].Kind);
        }
    }

    [Fact]
    public void Plan_ContainsAllRequiredArtifacts()
    {
        var result = ArmPackageLayoutPlanner.Plan();

        Assert.True(result.Success);

        foreach (var artifact in ArmPackageInventory.RequiredArtifacts)
        {
            if (artifact == "engine/rnote-engine")
            {
                // Engine directory should be present as a directory entry
                Assert.Contains(result.Entries, e =>
                    e.RelativePath == "engine/rnote-engine" && e.Kind == LayoutEntryKind.Directory);
            }
            else
            {
                // Other artifacts should be present as file entries
                Assert.Contains(result.Entries, e =>
                    e.RelativePath == artifact && e.Kind == LayoutEntryKind.File);
            }
        }
    }

    [Fact]
    public void FindX64Paths_DetectsX64InPath()
    {
        var plan = new LayoutPlanResult
        {
            Success = true,
            Entries =
            [
                new LayoutPlanEntry { RelativePath = "runtimes/linux-x64/native/libfoo.so", Kind = LayoutEntryKind.File },
                new LayoutPlanEntry { RelativePath = "runtimes/linux-arm64/native/librnote.so", Kind = LayoutEntryKind.File }
            ]
        };

        var x64Paths = ArmPackageLayoutPlanner.FindX64Paths(plan);

        Assert.Single(x64Paths);
        Assert.Contains("x64", x64Paths[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FindX64Paths_EmptyForCleanPlan()
    {
        var result = ArmPackageLayoutPlanner.Plan();

        Assert.True(result.Success);
        var x64Paths = ArmPackageLayoutPlanner.FindX64Paths(result);

        Assert.Empty(x64Paths);
    }
}
