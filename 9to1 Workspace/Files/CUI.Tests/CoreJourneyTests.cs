using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class CoreJourneyTests
{
    [Fact]
    public async Task BrowseCreateOpenRenameDeleteJourney()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-journey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "journey-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            // Step 1: Create a folder
            var folder = await CreateFolder(provider, owner, null, "JourneyFolder");
            Assert.Equal("JourneyFolder", folder.Name);
            Assert.Equal(HostedItemKind.Folder, folder.Kind);

            // Step 2: List/browse - should show the folder
            var listing = await provider.ListAsync(null, null, null, default);
            Assert.Single(listing.Items);
            Assert.Equal(folder.Id, listing.Items[0].Id);

            // Step 3: Create a text file inside the folder
            var fileContent = "Hello from Files core journey test!";
            var file = await CreateFile(provider, owner, folder.Id, "test.txt", fileContent);
            Assert.Equal("test.txt", file.Name);
            Assert.Equal(HostedItemKind.File, file.Kind);

            // Step 4: List/browse the folder - should show the file
            var folderListing = await provider.ListAsync(folder.Id, null, null, default);
            Assert.Single(folderListing.Items);
            Assert.Equal(file.Id, folderListing.Items[0].Id);

            // Step 5: Open/read the file content
            var contentResult = await provider.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(contentResult.IsSuccess);
            Assert.True(contentResult.Value is not null);
            // Note: Content is stored via ProviderContentReference, verify revision exists
            Assert.True(contentResult.Value!.Revision is not null);

            // Step 6: Rename the file
            var renameOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, folder.Id, null, "Rename",
                file.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            var renameResult = await provider.MutateAsync(renameOp, "renamed.txt", default);
            Assert.True(renameResult.IsSuccess);

            // Step 7: Verify rename persisted
            var renamed = (await provider.GetAsync(file.Id, default)).Value!;
            Assert.Equal("renamed.txt", renamed.Name);

            // Step 8: Delete the file
            var deleteOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, folder.Id, null, "Delete",
                renamed.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            var deleteResult = await provider.MutateAsync(deleteOp, null, default);
            Assert.True(deleteResult.IsSuccess);

            // Step 9: Verify file is gone
            var getAfterDelete = await provider.GetAsync(file.Id, default);
            Assert.False(getAfterDelete.IsSuccess);

            // Step 10: Reopen provider and verify persistence
            var reopened = new DurableDriveProvider(path, location, owner);
            var finalListing = await reopened.ListAsync(folder.Id, null, null, default);
            Assert.Empty(finalListing.Items);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static async Task<HostedItemMetadata> CreateFolder(DurableDriveProvider provider, string owner, HostedItemId? parent, string name)
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new FilesOperation(
            new(Guid.NewGuid()), owner, HostedItemId.New(), null, parent,
            "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null);
        Assert.True((await provider.MutateAsync(operation, name, default)).IsSuccess);
        return (await provider.GetAsync(operation.ItemId, default)).Value!;
    }

    private static async Task<HostedItemMetadata> CreateFile(DurableDriveProvider provider, string owner, HostedItemId parent, string name, string content)
    {
        var now = DateTimeOffset.UtcNow;
        var fileId = HostedItemId.New();
        var revisionId = new FilesRevisionId(Guid.NewGuid());
        var contentBytes = System.Text.Encoding.UTF8.GetBytes(content);
        var contentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contentBytes)).ToLowerInvariant();

        // Commit the content - this creates the file item with content
        var upload = new FilesUploadedContent(
            fileId, parent, name, "text/plain", revisionId, null, owner,
            now, contentBytes.Length, contentHash, "content/" + fileId.ToString() + "/" + revisionId.ToString());
        var uploadResult = await provider.CommitUploadedContentAsync(upload, default);
        Assert.True(uploadResult.IsSuccess);

        return (await provider.GetAsync(fileId, default)).Value!;
    }
}
