using Xunit;
using HavenOS.Files;

namespace HavenOS.Files.CUI.Tests;

/// <summary>
/// Focused test proving the Files route/destination resolves to the current Files CUI workspace owner
/// through its real registration/ownership path (not legacy/fallback).
/// </summary>
public class FilesRegistrationOwnershipTests
{
    private static readonly FilesLocation TestLocation = new(
        new FilesLocationId(Guid.NewGuid()),
        "TestDrive",
        FilesLocationKind.Drive,
        FilesProviderCapabilities.Read | FilesProviderCapabilities.Write,
        "test-provider");

    [Fact]
    public async Task FilesRoute_ResolvesToCurrentCUIWorkspaceOwner_NotLegacyFallback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempDir);
        var statePath = Path.Combine(tempDir, "files-bindings.json");

        try
        {
            var accountId = Guid.NewGuid();
            var folderId = new HostedItemId(Guid.NewGuid());
            var owningAppId = "haven-files-cui";
            var directoryPath = Path.Combine(tempDir, "workspace");
            Directory.CreateDirectory(directoryPath);

            var provider = new TestFilesProvider(TestLocation, accountId, folderId);
            var resolver = new FilesWorkspaceDirectoryResolver(statePath, _ => provider);

            // Register through the real registration path
            var registerResult = await resolver.RegisterAsync(accountId, folderId, owningAppId, directoryPath);
            Assert.True(registerResult.IsSuccess, $"Registration failed: {registerResult.Error?.Message}");

            // Resolve and verify it returns the registered owner, not a legacy/fallback
            var resolveResult = await resolver.ResolveAsync(accountId, owningAppId);
            Assert.True(resolveResult.IsSuccess, $"Resolve failed: {resolveResult.Error?.Message}");
            Assert.Equal(directoryPath, resolveResult.Value!.DirectoryPath);
            Assert.Equal(owningAppId, resolveResult.Value!.OwningAppId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task FilesRoute_ResolveReturnsCorrectOwnerAfterRegistration()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempDir);
        var statePath = Path.Combine(tempDir, "files-bindings.json");

        try
        {
            var accountId = Guid.NewGuid();
            var folderId = new HostedItemId(Guid.NewGuid());
            var owningAppId = "haven-files-cui";
            var directoryPath = Path.Combine(tempDir, "workspace");
            Directory.CreateDirectory(directoryPath);

            var provider = new TestFilesProvider(TestLocation, accountId, folderId);
            var resolver = new FilesWorkspaceDirectoryResolver(statePath, _ => provider);

            // Register
            var registerResult = await resolver.RegisterAsync(accountId, folderId, owningAppId, directoryPath);
            Assert.True(registerResult.IsSuccess);

            // Resolve - should return the exact registered binding
            var resolveResult = await resolver.ResolveAsync(accountId, owningAppId);
            Assert.True(resolveResult.IsSuccess);
            Assert.Equal(directoryPath, resolveResult.Value!.DirectoryPath);
            Assert.Equal(owningAppId, resolveResult.Value!.OwningAppId);
            Assert.Equal(folderId, resolveResult.Value!.FolderId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task FilesRoute_UnregisteredAccountFailsWithDestinationUnavailable()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempDir);
        var statePath = Path.Combine(tempDir, "files-bindings.json");

        try
        {
            var accountId = Guid.NewGuid();
            var owningAppId = "haven-files-cui";

            var resolver = new FilesWorkspaceDirectoryResolver(statePath, _ => null);

            // Attempt to resolve without registration
            var result = await resolver.ResolveAsync(accountId, owningAppId);

            // Should fail with DestinationUnavailable because no binding exists
            Assert.False(result.IsSuccess);
            Assert.Equal(FilesErrorCode.DestinationUnavailable, result.Error!.Code);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    private sealed class TestFilesProvider : IFilesProvider
    {
        private readonly Guid _accountId;
        private readonly HostedItemId _folderId;

        public TestFilesProvider(FilesLocation location, Guid accountId, HostedItemId folderId)
        {
            Location = location;
            _accountId = accountId;
            _folderId = folderId;
        }

        public FilesLocation Location { get; }

        public Task<FilesPage<HostedItemMetadata>> ListAsync(HostedItemId? parentId, FilesSearchQuery? query, string? pageToken, CancellationToken cancellationToken) =>
            Task.FromResult(new FilesPage<HostedItemMetadata>(Array.Empty<HostedItemMetadata>(), null));

        public Task<FilesResult<HostedItemMetadata>> GetAsync(HostedItemId itemId, CancellationToken cancellationToken)
        {
            if (itemId == _folderId)
            {
                var metadata = new HostedItemMetadata(
                    _folderId,
                    Location.Id,
                    null,
                    "TestFolder",
                    HostedItemKind.Folder,
                    null,
                    _accountId.ToString("N"),
                    "test-scope",
                    null,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    null,
                    SyncAvailability.Synced,
                    false,
                    null);
                return Task.FromResult(FilesResult<HostedItemMetadata>.Success(metadata));
            }
            return Task.FromResult(FilesResult<HostedItemMetadata>.Failure(
                new FilesError(FilesErrorCode.ItemNotFound, "Not found", "Test.Get", itemId.ToString(), false, false)));
        }

        public Task<FilesResult<FilesOperation>> MutateAsync(FilesOperation operation, string? newName, CancellationToken cancellationToken) =>
            Task.FromResult(FilesResult<FilesOperation>.Failure(
                new FilesError(FilesErrorCode.ProviderCapabilityUnsupported, "Unsupported", "Test.Mutate", operation.Id.ToString(), false, false)));

        public IAsyncEnumerable<FilesChangeEvent> SubscribeAsync(FilesChangeCursor? after, CancellationToken cancellationToken) =>
            EmptyChanges();

        public Task<FilesPage<FilesChangeEvent>> GetChangesAsync(FilesChangeCursor? after, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(new FilesPage<FilesChangeEvent>(Array.Empty<FilesChangeEvent>(), null));

        private static async IAsyncEnumerable<FilesChangeEvent> EmptyChanges()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
