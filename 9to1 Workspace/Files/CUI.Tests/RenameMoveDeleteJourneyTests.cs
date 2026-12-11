using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class RenameMoveDeleteJourneyTests
{
    [Fact]
    public async Task CreateRenameMoveDeleteRoundTrip_VerifiesContentPreservedAndAbsentAfterDelete()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-mutate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "mutate-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            // Step 1: Create source and destination folders
            var sourceFolder = await CreateFolder(provider, owner, null, "SourceFolder");
            var destFolder = await CreateFolder(provider, owner, null, "DestFolder");

            // Step 2: Create a file with content in source folder
            var fileContent = "Test content for rename/move/delete journey";
            var file = await CreateFile(provider, owner, sourceFolder.Id, "testfile.txt", fileContent);
            Assert.Equal("testfile.txt", file.Name);
            Assert.Equal(sourceFolder.Id, file.ParentId);

            // Step 3: Verify file exists and content is accessible
            var contentBefore = await provider.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(contentBefore.IsSuccess);

            // Step 4: Rename the file
            var renameOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, sourceFolder.Id, null, "Rename",
                file.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            var renameResult = await provider.MutateAsync(renameOp, "renamed.txt", default);
            Assert.True(renameResult.IsSuccess);

            // Step 5: Verify rename persisted - name changed, content preserved
            var renamed = (await provider.GetAsync(file.Id, default)).Value!;
            Assert.Equal("renamed.txt", renamed.Name);
            Assert.Equal(sourceFolder.Id, renamed.ParentId);

            // Verify content still accessible after rename
            var contentAfterRename = await provider.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(contentAfterRename.IsSuccess);

            // Step 6: Move the file to destination folder
            var moveOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, sourceFolder.Id, destFolder.Id, "Move",
                renamed.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            var moveResult = await provider.MutateAsync(moveOp, null, default);
            Assert.True(moveResult.IsSuccess);

            // Step 7: Verify move persisted - parent changed, name and content preserved
            var moved = (await provider.GetAsync(file.Id, default)).Value!;
            Assert.Equal("renamed.txt", moved.Name);
            Assert.Equal(destFolder.Id, moved.ParentId);

            // Verify content still accessible after move
            var contentAfterMove = await provider.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(contentAfterMove.IsSuccess);

            // Step 8: Verify file is no longer in source folder
            var sourceListing = await provider.ListAsync(sourceFolder.Id, null, null, default);
            Assert.Empty(sourceListing.Items);

            // Step 9: Verify file is in destination folder
            var destListing = await provider.ListAsync(destFolder.Id, null, null, default);
            Assert.Single(destListing.Items);
            Assert.Equal(file.Id, destListing.Items[0].Id);

            // Step 10: Delete the file
            var deleteOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, destFolder.Id, null, "Delete",
                moved.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            var deleteResult = await provider.MutateAsync(deleteOp, null, default);
            Assert.True(deleteResult.IsSuccess);

            // Step 11: Verify file is gone
            var getAfterDelete = await provider.GetAsync(file.Id, default);
            Assert.False(getAfterDelete.IsSuccess);

            // Step 12: Verify destination folder is now empty
            var finalDestListing = await provider.ListAsync(destFolder.Id, null, null, default);
            Assert.Empty(finalDestListing.Items);

            // Step 13: Reopen provider and verify persistence
            var reopened = new DurableDriveProvider(path, location, owner);
            var finalGet = await reopened.GetAsync(file.Id, default);
            Assert.False(finalGet.IsSuccess);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RenamePreservesContentAcrossProviderRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "rename-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            var folder = await CreateFolder(provider, owner, null, "TestFolder");
            var file = await CreateFile(provider, owner, folder.Id, "original.txt", "Original content");

            // Rename
            var renameOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, folder.Id, null, "Rename",
                file.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            await provider.MutateAsync(renameOp, "renamed.txt", default);

            // Restart provider
            var reopened = new DurableDriveProvider(path, location, owner);
            var renamed = (await reopened.GetAsync(file.Id, default)).Value!;
            Assert.Equal("renamed.txt", renamed.Name);

            // Verify content preserved
            var content = await reopened.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(content.IsSuccess);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task MovePreservesContentAcrossProviderRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-move-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "move-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            var sourceFolder = await CreateFolder(provider, owner, null, "Source");
            var destFolder = await CreateFolder(provider, owner, null, "Destination");
            var file = await CreateFile(provider, owner, sourceFolder.Id, "movable.txt", "Movable content");

            // Move
            var moveOp = new FilesOperation(
                new(Guid.NewGuid()), owner, file.Id, sourceFolder.Id, destFolder.Id, "Move",
                file.CurrentRevisionId, null, FilesOperationState.Pending,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
            await provider.MutateAsync(moveOp, null, default);

            // Restart provider
            var reopened = new DurableDriveProvider(path, location, owner);
            var moved = (await reopened.GetAsync(file.Id, default)).Value!;
            Assert.Equal(destFolder.Id, moved.ParentId);

            // Verify content preserved
            var content = await reopened.GetCurrentArtifactContentAsync(file.Id, default);
            Assert.True(content.IsSuccess);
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

        var upload = new FilesUploadedContent(
            fileId, parent, name, "text/plain", revisionId, null, owner,
            now, contentBytes.Length, contentHash, "content/" + fileId.ToString() + "/" + revisionId.ToString());
        var uploadResult = await provider.CommitUploadedContentAsync(upload, default);
        Assert.True(uploadResult.IsSuccess);

        return (await provider.GetAsync(fileId, default)).Value!;
    }
}
