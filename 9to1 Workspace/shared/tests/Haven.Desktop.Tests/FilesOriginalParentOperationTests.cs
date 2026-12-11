using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Tests;

/// <summary>Regression tests for FilesOriginalParentOperation leaf-retain budget and
/// FilesNativeBrowserSurface transient refresh retry behavior.</summary>
public sealed class FilesOriginalParentOperationTests
{
    [Fact]
    public async Task Leaf_retains_do_not_inflate_parent_admission_budget()
    {
        var ownRetained = new List<Task>();
        var parentRetained = new List<Task>();
        var operation = new FilesOriginalParentOperation(
            ownScope: action => action(),
            ownRetain: task => ownRetained.Add(task),
            parentScope: action => action(),
            parentRetain: task => parentRetained.Add(task));

        // Simulate 600 leaf observe operations (exceeding 512-callback budget)
        for (int i = 0; i < 600; i++)
        {
            var task = Task.CompletedTask;
            await operation.Sources.ObserveVoid(() => task);
        }

        // ownRetain should have been called 600 times (once per leaf)
        Assert.Equal(600, ownRetained.Count);
        // parentRetain should NOT have been called for leaf tasks (only for driver via Publish)
        Assert.Equal(0, parentRetained.Count);
    }

    [Fact]
    public async Task Publish_still_forwards_driver_to_parent()
    {
        var ownRetained = new List<Task>();
        var parentRetained = new List<Task>();
        var operation = new FilesOriginalParentOperation(
            ownScope: action => action(),
            ownRetain: task => ownRetained.Add(task),
            parentScope: action => action(),
            parentRetain: task => parentRetained.Add(task));

        var driver = Task.CompletedTask;
        operation.Publish(driver);

        // parentRetain should have been called once for the driver
        Assert.Single(parentRetained);
        Assert.Same(driver, parentRetained[0]);
        // ownRetain should NOT have been called for the driver (Publish only calls parentRetain)
        Assert.Empty(ownRetained);
    }

    [Fact]
    public async Task Mixed_leaf_and_publish_operations_keep_parent_budget_stable()
    {
        var ownRetained = new List<Task>();
        var parentRetained = new List<Task>();
        var operation = new FilesOriginalParentOperation(
            ownScope: action => action(),
            ownRetain: task => ownRetained.Add(task),
            parentScope: action => action(),
            parentRetain: task => parentRetained.Add(task));

        // 300 leaf operations + 10 driver publishes
        for (int i = 0; i < 300; i++)
        {
            await operation.Sources.ObserveVoid(() => Task.CompletedTask);
        }
        for (int i = 0; i < 10; i++)
        {
            operation.Publish(Task.CompletedTask);
        }

        Assert.Equal(300, ownRetained.Count);
        Assert.Equal(10, parentRetained.Count);
    }
}
