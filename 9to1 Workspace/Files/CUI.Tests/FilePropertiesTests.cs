using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class FilePropertiesTests
{
    [Fact]
    public async Task FileProperties_ReportCorrectSizeTypeAndTimestamps()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-props-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "props-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            // Create a folder. The local durable drive has no remote sync, so its
            // items must never claim Synced; folders are on this device.
            var folder = await CreateFolder(provider, owner, null, "PropsFolder");
            Assert.Equal(SyncAvailability.AlwaysAvailable, folder.Availability);

            // Create a file with known content
            var content = "Hello, Files properties!";
            var contentBytes = System.Text.Encoding.UTF8.GetBytes(content);
            var file = await CreateFile(provider, owner, folder.Id, "props.txt", content);

            // Read properties through canonical service
            var result = await provider.GetAsync(file.Id, default);
            Assert.True(result.IsSuccess);
            var metadata = result.Value!;

            // Assert size matches content length
            Assert.Equal(contentBytes.Length, metadata.SizeBytes);

            // Assert type/extension classification
            Assert.Equal("text/plain", metadata.ContentType);
            Assert.Equal(HostedItemKind.File, metadata.Kind);

            // Assert timestamps are present and reasonable
            Assert.True(metadata.CreatedAt != default);
            Assert.True(metadata.ModifiedAt != default);
            Assert.True(metadata.CreatedAt <= metadata.ModifiedAt);
            Assert.True((DateTimeOffset.UtcNow - metadata.CreatedAt).TotalMinutes < 5);

            // Verify name and parent
            Assert.Equal("props.txt", metadata.Name);
            Assert.Equal(folder.Id, metadata.ParentId);

            Assert.NotEqual(SyncAvailability.Synced, metadata.Availability);

            // Verify revision and hash
            Assert.NotNull(metadata.CurrentRevisionId);
            Assert.NotNull(metadata.ContentHash);
            Assert.Equal(64, metadata.ContentHash!.Length);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task FileProperties_EmptyFileReportsZeroSize()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-props-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "props-empty-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            var folder = await CreateFolder(provider, owner, null, "EmptyFolder");
            var file = await CreateFile(provider, owner, folder.Id, "empty.txt", "");

            var result = await provider.GetAsync(file.Id, default);
            Assert.True(result.IsSuccess);
            var metadata = result.Value!;

            Assert.Equal(0, metadata.SizeBytes);
            Assert.Equal("text/plain", metadata.ContentType);
            Assert.True(metadata.CreatedAt != default);
            Assert.True(metadata.ModifiedAt != default);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task FileProperties_BinaryFileReportsCorrectSizeAndType()
    {
        var root = Path.Combine(Path.GetTempPath(), "files-props-binary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "files.json");
            var location = new FilesLocationId(Guid.NewGuid());
            var owner = "props-binary-owner";
            var provider = new DurableDriveProvider(path, location, owner);

            var folder = await CreateFolder(provider, owner, null, "BinaryFolder");

            // Create binary content
            var binaryContent = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            var contentBytes = binaryContent;
            var contentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contentBytes)).ToLowerInvariant();

            var fileId = HostedItemId.New();
            var revisionId = new FilesRevisionId(Guid.NewGuid());
            var now = DateTimeOffset.UtcNow;

            var upload = new FilesUploadedContent(
                fileId, folder.Id, "image.png", "image/png", revisionId, null, owner,
                now, contentBytes.Length, contentHash, "content/" + fileId.ToString() + "/" + revisionId.ToString());
            var uploadResult = await provider.CommitUploadedContentAsync(upload, default);
            Assert.True(uploadResult.IsSuccess);

            var result = await provider.GetAsync(fileId, default);
            Assert.True(result.IsSuccess);
            var metadata = result.Value!;

            Assert.Equal(contentBytes.Length, metadata.SizeBytes);
            Assert.Equal("image/png", metadata.ContentType);
            Assert.Equal(HostedItemKind.File, metadata.Kind);
            Assert.True(metadata.CreatedAt != default);
            Assert.True(metadata.ModifiedAt != default);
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
