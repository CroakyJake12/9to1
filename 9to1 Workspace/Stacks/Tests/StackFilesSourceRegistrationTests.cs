using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackFilesSourceRegistrationTests
{
    private static readonly StackActor Author = new("publisher", new HashSet<StackCapability>
    {
        StackCapability.ViewSource, StackCapability.Contribute,
    });
    private static readonly StackActor Viewer = new("viewer", new HashSet<StackCapability>
    {
        StackCapability.ViewSource,
    });

    [Fact]
    public async Task Register_is_idempotent_and_conflicting_registrations_fail_closed()
    {
        string directory = NewDirectory();
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            var created = await engine.CreateProjectAsync(
                new("Registered", StackStorageMode.Files, directory), Author);
            var link = new StackFilesSourceRegistration(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Build Source", "Write/Build Source");

            Assert.Equal(link, await engine.RegisterFilesSourceAsync(link, Author));
            string afterFirst = await File.ReadAllTextAsync(ManifestPath(directory));
            Assert.Equal(link, await engine.RegisterFilesSourceAsync(link, Author));
            Assert.Equal(afterFirst, await File.ReadAllTextAsync(ManifestPath(directory)));

            var conflictingBacking = link with { SourceFolderId = Guid.NewGuid() };
            var conflict = await Assert.ThrowsAsync<StackFailureException>(
                () => engine.RegisterFilesSourceAsync(conflictingBacking, Author));
            Assert.Equal(StackFailureCode.RevisionConflict, conflict.Code);

            var conflictingSource = link with { BackingFolderId = Guid.NewGuid() };
            Assert.Equal(StackFailureCode.RevisionConflict,
                (await Assert.ThrowsAsync<StackFailureException>(
                    () => engine.RegisterFilesSourceAsync(conflictingSource, Author))).Code);
            Assert.Equal(afterFirst, await File.ReadAllTextAsync(ManifestPath(directory)));

            // A viewer without Contribute cannot register, and a revoked owned-write
            // currentness callback refuses before any byte is published.
            Assert.Equal(StackFailureCode.PermissionDenied,
                (await Assert.ThrowsAsync<StackFailureException>(
                    () => engine.RegisterFilesSourceAsync(link with { BackingFolderId = Guid.NewGuid() }, Viewer))).Code);
            var other = link with { BackingFolderId = Guid.NewGuid(), SourceFolderId = Guid.NewGuid() };
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                engine.RegisterFilesSourceAsync(other, Author, _ => ValueTask.FromResult(false)));
            Assert.Equal(afterFirst, await File.ReadAllTextAsync(ManifestPath(directory)));

            // Reopen from disk: the exact registration survives with the project identity.
            var reopened = new StackEngine(new JsonFileStackProjectStore(directory));
            var opened = await reopened.OpenProjectAsync();
            Assert.Equal(created.ProjectId, opened.ProjectId);
            var loaded = await new JsonFileStackProjectStore(directory).LoadOriginalAsync();
            Assert.Equal([link], loaded.Manifest.FilesSourceRegistrations);
            Assert.Equal(created.ProjectId, loaded.Manifest.ProjectId);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Invalid_registrations_are_refused_and_corrupt_manifests_fail_to_load()
    {
        string directory = NewDirectory();
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            await engine.CreateProjectAsync(new("Registered", StackStorageMode.Files, directory), Author);
            var valid = new StackFilesSourceRegistration(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Build Source", "Write/Build Source");

            foreach (var invalid in new[]
            {
                valid with { SourceFolderName = "a/b" },
                valid with { SourceFolderName = ".." },
                valid with { SourceRootRelativePath = "../escape" },
                valid with { SourceRootRelativePath = "/absolute" },
                valid with { SourceRootRelativePath = "a\\b" },
                valid with { BackingFolderId = Guid.Empty },
                valid with { FilesStoreId = Guid.Empty },
            })
            {
                await Assert.ThrowsAnyAsync<Exception>(() => engine.RegisterFilesSourceAsync(invalid, Author));
            }
            var loaded = await new JsonFileStackProjectStore(directory).LoadOriginalAsync();
            Assert.True(loaded.Manifest.FilesSourceRegistrations is null or { Count: 0 });

            // A manifest carrying a duplicate backing folder is corrupt on load, not repaired.
            string duplicate = (await File.ReadAllTextAsync(ManifestPath(directory)))
                .Replace("\"managedDependencyCommitId\": null",
                    "\"managedDependencyCommitId\": null, \"filesSourceRegistrations\": [" +
                    $"{{\"filesStoreId\":\"{Guid.NewGuid()}\",\"backingFolderId\":\"{valid.BackingFolderId}\",\"sourceFolderId\":\"{Guid.NewGuid()}\",\"sourceProjectId\":\"{Guid.NewGuid()}\",\"sourceFolderName\":\"One\",\"sourceRootRelativePath\":\"Write/One\"}}," +
                    $"{{\"filesStoreId\":\"{Guid.NewGuid()}\",\"backingFolderId\":\"{valid.BackingFolderId}\",\"sourceFolderId\":\"{Guid.NewGuid()}\",\"sourceProjectId\":\"{Guid.NewGuid()}\",\"sourceFolderName\":\"Two\",\"sourceRootRelativePath\":\"Write/Two\"}}]");
            Assert.NotEqual(await File.ReadAllTextAsync(ManifestPath(directory)), duplicate);
            await File.WriteAllTextAsync(ManifestPath(directory), duplicate);
            var corrupt = await Assert.ThrowsAsync<StackFailureException>(
                () => new JsonFileStackProjectStore(directory).LoadOriginalAsync());
            Assert.Equal(StackFailureCode.SourceCorrupt, corrupt.Code);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static string ManifestPath(string directory) =>
        Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);

    private static string NewDirectory() =>
        Path.Combine(Path.GetTempPath(), "9to1-stacks-registration-" + Guid.NewGuid().ToString("N"));
}
