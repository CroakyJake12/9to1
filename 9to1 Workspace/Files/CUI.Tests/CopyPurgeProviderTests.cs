using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class CopyPurgeProviderTests
{
    private static async Task<DurableDriveProvider> NewProvider(string path, FilesLocationId location) =>
        new(path, location, "copy-owner");

    private static async Task<HostedItemMetadata> CreateFolder(DurableDriveProvider provider, HostedItemId? parent, string name)
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new FilesOperation(new(Guid.NewGuid()), "copy-owner", HostedItemId.New(), null, parent,
            "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null);
        var created = await provider.MutateAsync(operation, name, default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        return (await provider.GetAsync(operation.ItemId, default)).Value!;
    }

    private static FilesOperation Operation(string action, HostedItemMetadata item, HostedItemId? destination = null) =>
        new(new(Guid.NewGuid()), "copy-owner", item.Id, item.ParentId, destination, action,
            item.CurrentRevisionId, null, FilesOperationState.Pending, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);

    private static async Task<(DurableDriveProvider Provider, string Path, FilesLocationId Location, string Directory)> NewStoreAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-copy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var location = new FilesLocationId(Guid.NewGuid());
        var path = Path.Combine(directory, "files.json");
        return (await NewProvider(path, location), path, location, directory);
    }

    [Fact]
    public async Task CopyDuplicatesSubtreeWithKeepBothNamesAndIndependentIdentities()
    {
        var (provider, path, location, directory) = await NewStoreAsync();
        try
        {
            var alpha = await CreateFolder(provider, null, "Alpha");
            var beta = await CreateFolder(provider, alpha.Id, "Beta");

            var copy = await provider.MutateAsync(Operation("Copy", alpha), alpha.Name, default);
            Assert.True(copy.IsSuccess, copy.Error?.Message);
            var root = (await provider.ListAsync(null, null, null, default)).Items;
            Assert.Equal(2, root.Count);
            var duplicate = root.Single(item => item.Name == "Alpha (copy)");
            Assert.NotEqual(alpha.Id, duplicate.Id);
            Assert.Equal(alpha.Id, (await provider.GetAsync(alpha.Id, default)).Value!.Id);
            var copiedChildren = (await provider.ListAsync(duplicate.Id, null, null, default)).Items;
            var copiedBeta = Assert.Single(copiedChildren);
            Assert.Equal("Beta", copiedBeta.Name);
            Assert.NotEqual(beta.Id, copiedBeta.Id);

            var second = await provider.MutateAsync(Operation("Copy", alpha), alpha.Name, default);
            Assert.True(second.IsSuccess, second.Error?.Message);
            var names = (await provider.ListAsync(null, null, null, default)).Items.Select(item => item.Name).ToArray();
            Assert.Contains("Alpha (copy 2)", names);

            // A copy of a copy keeps both lineages independent.
            var reopened = await NewProvider(path, location);
            Assert.Equal(3, (await reopened.ListAsync(null, null, null, default)).Items.Count);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task PurgePermanentlyRemovesTrashedSubtreeAndRejectsLiveItems()
    {
        var (provider, _, _, directory) = await NewStoreAsync();
        try
        {
            var folder = await CreateFolder(provider, null, "Disposable");
            var child = await CreateFolder(provider, folder.Id, "Inside");

            var livePurge = await provider.MutateAsync(Operation("Purge", folder), null, default);
            Assert.Equal(FilesErrorCode.InvalidState, livePurge.Error!.Code);

            Assert.True((await provider.MutateAsync(Operation("Delete", folder), null, default)).IsSuccess);
            var trashed = (await provider.GetTrashedAsync(folder.Id)).Value!;
            var purged = await provider.MutateAsync(Operation("Purge", trashed), null, default);
            Assert.True(purged.IsSuccess, purged.Error?.Message);

            Assert.False((await provider.GetAsync(folder.Id, default)).IsSuccess);
            Assert.False((await provider.GetAsync(child.Id, default)).IsSuccess);
            Assert.False((await provider.GetTrashedAsync(folder.Id)).IsSuccess);
            Assert.Empty((await provider.ListAsync(null, null, null, default)).Items);
            Assert.Contains((await provider.GetChangesAsync(null, 100, default)).Items,
                change => change.Kind == "Purge");
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RecursiveSearchFindsDescendantsOnlyWhenRequested()
    {
        var (provider, _, _, directory) = await NewStoreAsync();
        try
        {
            var outer = await CreateFolder(provider, null, "Outer");
            var inner = await CreateFolder(provider, outer.Id, "Inner");
            var needle = await CreateFolder(provider, inner.Id, "NeedleFolder");

            var shallow = await provider.ListAsync(outer.Id,
                new FilesSearchQuery("needle", Limit: 100, Recursive: false), null, default);
            Assert.Empty(shallow.Items);

            var deep = await provider.ListAsync(outer.Id,
                new FilesSearchQuery("needle", Limit: 100, Recursive: true), null, default);
            Assert.Equal(needle.Id, Assert.Single(deep.Items).Id);

            var fromRoot = await provider.ListAsync(null,
                new FilesSearchQuery("needle", Limit: 100, Recursive: true), null, default);
            Assert.Equal(needle.Id, Assert.Single(fromRoot.Items).Id);
        }
        finally { Directory.Delete(directory, true); }
    }
}
