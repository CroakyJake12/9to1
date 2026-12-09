using Haven.Application;
using System.Security.Cryptography;
using System.Text.Json;

namespace HavenOS.Files.CUI.Tests;

internal static class OriginalRootBindingStageTests
{
    internal static async Task RunAllAsync()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Path.Combine(Path.GetTempPath(), "files-original-root-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var token = CancellationToken.None;
            var profile = Guid.NewGuid();
            var actor = "local-profile:" + profile.ToString("D");
            var drive = new DurableDriveProvider(Path.Combine(directory, "drive.json"), new(Guid.NewGuid()), actor);
            var store = (await drive.GetStoreEvidenceAsync(token)).StoreId;
            var parentRequest = NewFolder(null, null);
            Check.True((await drive.MutateAsync(parentRequest, "Unrelated parent", token)).IsSuccess);
            var parent = (await drive.GetAsync(parentRequest.ItemId, token)).Value!;
            var originalOperation = NewFolder(parent.Id, parent.CurrentRevisionId);
            var guard = new FilesCommitAuthorityGuard(actor, _ => ValueTask.FromResult(true));
            var actual = drive.CreateOriginalDeveloperFolderAsync(originalOperation, "Project", store,
                [new(parent.Id, parent.CurrentRevisionId)], guard, token);
            var result = await actual;
            Check.True(result.IsSuccess);
            var maps = Path.Combine(directory, "bindings.json");
            var resolver = new FilesWorkspaceDirectoryResolver(maps, _ => null, id => id == profile ? drive : null);
            var otherRoot = Directory.CreateDirectory(Path.Combine(directory, "other")).FullName;
            Check.True((await resolver.RegisterProfileAsync(profile, parent.Id, "ordinary-control", otherRoot, token)).IsSuccess);
            var root = Directory.CreateDirectory(Path.Combine(directory, "selected")).FullName;
            var row = new RootOnlyStagedDirectoryBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), profile, store,
                drive.Location.Id, originalOperation.ItemId, result.Value!.ResultRevisionId!.Value,
                originalOperation.Id, root, "linux-statx-birth-v1", new string('b', 64));

            // The two true predicates are this isolated test's storage guard, not
            // actual Home admission or native birth witness evidence. Drive is real.
            var tasks = new List<Task>();
            await using (var pin = await drive.AcquireOriginalFolderBindingPinAsync(actual, result, body => body(), tasks.Add, token))
            {
                var outcome = await resolver.StageOriginalRootBindingAsync(row, drive, pin, guard, () => true,
                    body => body(), tasks.Add, token);
                await resolver.VerifyOriginalRootBindingStageAsync(outcome, body => body(), tasks.Add, token);
                Check.True(tasks.All(task => task.IsCompletedSuccessfully));
                var bytes = await File.ReadAllBytesAsync(maps, token);
                var copy = new FilesWorkspaceDirectoryResolver(maps, _ => null, _ => drive);
                try
                {
                    await copy.VerifyOriginalRootBindingStageAsync(outcome, body => body(), _ => { }, token);
                    throw new InvalidOperationException("Different resolver accepted a copied outcome.");
                }
                catch (UnauthorizedAccessException) { }
                // An owner refusal before the write leaves the exact envelope untouched.
                try
                {
                    await resolver.StageOriginalRootBindingAsync(row with { SetupId = Guid.NewGuid() }, drive, pin,
                        guard, () => false, body => body(), _ => { }, token);
                    throw new InvalidOperationException("A stale root was incorrectly staged.");
                }
                catch (UnauthorizedAccessException) { }
                var retainedBytes = await File.ReadAllBytesAsync(maps, token);
                Check.True(bytes.SequenceEqual(retainedBytes));
            }
            // Staged data neither resolves nor is erased by ordinary metadata updates.
            Check.False((await resolver.ResolveProfileAsync(profile, "dev.project." + row.ProjectId.ToString("N"), token)).IsSuccess);
            Check.False((await resolver.RegisterProfileAsync(profile, row.Folder, "another-app", root, token)).IsSuccess);
            Check.True((await resolver.RegisterProfileAsync(profile, parent.Id, "ordinary-control", otherRoot, token)).IsSuccess);
            var persisted = await new VersionedJsonStateStore<FilesWorkspaceDirectoryResolver.BindingState>(maps, 1,
                () => throw new InvalidOperationException("The mapping owner must not initialize an existing envelope.")).ReadExistingAsync(token);
            Check.Equal(row, persisted.RootOnlyStagedBindings!.Single());
            Check.Equal("ordinary-control", persisted.Bindings.Single().OwningAppId);
            var disposition = new ControlledPublication();
            var cold = new FilesWorkspaceDirectoryResolver(maps, _ => null, id => id == profile ? drive : null,
                () => disposition, store);
            var appId = "dev.project." + row.ProjectId.ToString("N");
            Check.False((await cold.ResolveProfileAsync(profile, appId, token)).IsSuccess);
            Check.False((await cold.ResolveFolderAsync(Guid.Empty, profile, row.Folder, token)).IsSuccess);
            var marker = new DeveloperRootPublication(row.SetupId, Guid.NewGuid(), row.ProjectId, Guid.NewGuid(), row.ProfileId,
                store, row.Folder.Value, row.CanonicalRoot, row.NativeRootSha256, new string('a', 64),
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(row))).ToLowerInvariant(),
                new string('c', 64), new string('d', 64));
            disposition.Marker = marker with { FilesStoreId = Guid.NewGuid() };
            Check.False((await cold.ResolveProfileAsync(profile, appId, token)).IsSuccess);
            disposition.Marker = marker;
            Check.Equal(root, (await cold.ResolveProfileAsync(profile, appId, token)).Value!.DirectoryPath);
            Check.Equal(row.Folder, (await cold.ResolveFolderAsync(Guid.Empty, profile, row.Folder, token)).Value!.FolderId);
            Check.False((await cold.ResolveProfileAsync(Guid.NewGuid(), appId, token)).IsSuccess);

            await resolver.CloseAndDrainOriginalRootBindingUpdatesAsync();

            FilesOperation NewFolder(HostedItemId? destination, FilesRevisionId? expected)
            {
                var now = DateTimeOffset.UtcNow;
                return new(new(Guid.NewGuid()), actor, HostedItemId.New(), null, destination, "CreateFolder", expected, null,
                    FilesOperationState.Pending, now, now, null, null);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    private sealed class ControlledPublication : IDeveloperRootPublicationReader
    {
        internal DeveloperRootPublication? Marker { get; set; }
        public Task<DeveloperRootPublication?> ReadWorkspacePublicationAsync(Guid workspaceId, CancellationToken token)
            => Task.FromResult(Marker?.WorkspaceId == workspaceId ? Marker : null);
        public Task<DeveloperRootPublication?> ReadProjectPublicationAsync(Guid projectId, CancellationToken token)
            => Task.FromResult(Marker?.ProjectId == projectId ? Marker : null);
    }
}
