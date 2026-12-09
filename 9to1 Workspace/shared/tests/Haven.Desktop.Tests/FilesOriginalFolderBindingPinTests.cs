using HavenOS.Files;

namespace Haven.Desktop.Tests;

public sealed class FilesOriginalFolderBindingPinTests
{
    [Fact]
    public async Task Exact_live_folder_binding_pin_holds_current_Drive_rows_and_fresh_recovery_does_not_mint_it()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-original-folder-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory, "drive.json");
            var location = new FilesLocationId(Guid.NewGuid());
            const string actor = "exact-fixture-owner";
            var drive = new DurableDriveProvider(path, location, actor);
            var store = (await drive.GetStoreEvidenceAsync(token)).StoreId;
            var parent = NewFolder(null, null);
            Assert.True((await drive.MutateAsync(parent, "destination", token)).IsSuccess);
            var parentRow = (await drive.GetAsync(parent.ItemId, token)).Value!;
            var operation = NewFolder(parentRow.Id, parentRow.CurrentRevisionId);
            var sources = new List<Task>();

            Assert.Equal(OriginalDeveloperFolderInspection.NotObserved, await InspectAsync());
            var actual = drive.CreateOriginalDeveloperFolderAsync(operation, "Project", store,
                [new(parentRow.Id, parentRow.CurrentRevisionId)], new FilesCommitAuthorityGuard(actor, _ => ValueTask.FromResult(true)), token);
            var result = await actual;
            Assert.True(result.IsSuccess);
            var revision = result.Value!.ResultRevisionId!.Value;
            Assert.Equal(OriginalDeveloperFolderInspection.ExactCommitObserved, await InspectAsync());

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => drive.AcquireOriginalFolderBindingPinAsync(
                Task.FromResult(result), result, body => body(), sources.Add, token));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => drive.AcquireOriginalFolderBindingPinAsync(
                actual, result with { }, body => body(), sources.Add, token));
            var pin = await drive.AcquireOriginalFolderBindingPinAsync(actual, result, body => body(), sources.Add, token);
            Task<FilesResult<FilesOperation>>? laterChange = null;
            await using (pin)
            {
                Assert.True(pin.IsHeldFor(drive, actual, result, operation.ItemId, revision));
                Assert.False(pin.IsHeldFor(new DurableDriveProvider(path, location, actor), actual, result, operation.ItemId, revision));
                var before = await File.ReadAllBytesAsync(path, token);
                laterChange = drive.MutateAsync(operation with
                {
                    Id = new(Guid.NewGuid()), Operation = "Rename", DestinationParentId = null, BaseRevisionId = revision
                }, "Changed", token);
                Assert.False(laterChange.IsCompleted);
                Assert.Equal(before, await File.ReadAllBytesAsync(path, token));
            }
            Assert.False(pin.IsHeldFor(drive, actual, result, operation.ItemId, revision));
            Assert.True((await laterChange!).IsSuccess);
            Assert.Equal(OriginalDeveloperFolderInspection.Conflict, await InspectAsync());
            await Assert.ThrowsAsync<InvalidDataException>(() => drive.AcquireOriginalFolderBindingPinAsync(
                actual, result, body => body(), sources.Add, token));
            Assert.Equal("Changed", (await drive.GetAsync(operation.ItemId, token)).Value!.Name);
            Assert.All(sources, source => Assert.True(source.IsCompletedSuccessfully));

            FilesOperation NewFolder(HostedItemId? destination, FilesRevisionId? before)
            {
                var now = DateTimeOffset.UtcNow;
                return new(new(Guid.NewGuid()), actor, HostedItemId.New(), null, destination, "CreateFolder", before, null,
                    FilesOperationState.Pending, now, now, null, null);
            }

            async Task<OriginalDeveloperFolderInspection> InspectAsync()
            {
                var before = await File.ReadAllBytesAsync(path, token);
                var fresh = new DurableDriveProvider(path, location, actor);
                var observed = await fresh.InspectOriginalDeveloperFolderAsync(store, operation.Id, operation.ItemId,
                    parentRow.Id, parentRow.CurrentRevisionId!.Value, actor, "Project", body => body(), sources.Add, token);
                Assert.Equal(before, await File.ReadAllBytesAsync(path, token));
                return observed;
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
