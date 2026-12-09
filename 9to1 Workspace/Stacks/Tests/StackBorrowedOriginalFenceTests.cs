using System.Runtime.InteropServices;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackBorrowedOriginalFenceTests
{
    private static readonly StackActor Reader = new("reader", new HashSet<StackCapability> { StackCapability.ViewSource });

    [Fact]
    public async Task Borrow_does_not_create_a_missing_fence_or_touch_original_source()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        await WithOwnedProjectAsync(async (directory, project, _) =>
        {
            var fence = Path.Combine(directory, JsonFileStackProjectStore.OriginalFenceRelativePath);
            Assert.True(File.Exists(fence));
            File.Delete(fence);
            var before = Snapshot(directory);
            var borrower = new StackEngine(new JsonFileStackProjectStore(directory));
            await Assert.ThrowsAsync<StackFailureException>(() => borrower.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, Reader));
            Assert.False(File.Exists(fence));
            Assert.Equal(before, Snapshot(directory));
        });
    }

    [Fact]
    public async Task Borrow_conflicts_with_real_dotnet_writer_fence_then_uses_unchanged_existing_inode()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        await WithOwnedProjectAsync(async (directory, project, _) =>
        {
            var before = Snapshot(directory);
            var fence = Path.Combine(directory, JsonFileStackProjectStore.OriginalFenceRelativePath);
            var borrower = new StackEngine(new JsonFileStackProjectStore(directory));
            using (var writer = new FileStream(fence, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough))
            {
                var error = await Assert.ThrowsAsync<StackFailureException>(
                    () => borrower.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, Reader));
                Assert.Equal(StackFailureCode.RevisionConflict, error.Code);
                Assert.Contains("reserved without waiting", error.Message);
            }
            var source = await borrower.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, Reader);
            await borrower.RevalidatePersistedSourceAsync(source, Reader);
            Assert.Equal(project.ProjectId, source.ProjectId);
            Assert.Equal(before, Snapshot(directory));
        });
    }

    [Fact]
    public async Task Borrow_rejects_replaced_fence_and_rejects_symlink_without_issuing_receipt()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        await WithOwnedProjectAsync(async (directory, project, _) =>
        {
            var fence = Path.Combine(directory, JsonFileStackProjectStore.OriginalFenceRelativePath);
            var relocated = fence + ".retained";
            var borrower = new StackEngine(new JsonFileStackProjectStore(directory));
            var source = await borrower.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, Reader);
            File.Move(fence, relocated);
            using (File.Create(fence)) { }
            await Assert.ThrowsAsync<StackFailureException>(() => borrower.RevalidatePersistedSourceAsync(source, Reader));
            File.Delete(fence);
            File.CreateSymbolicLink(fence, relocated);
            await Assert.ThrowsAsync<StackFailureException>(() => borrower.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, Reader));
            Assert.Equal(relocated, new FileInfo(fence).LinkTarget);
            Assert.Equal(0L, new FileInfo(relocated).Length);
        });
    }

    [Fact]
    public async Task Borrowed_receipt_is_never_used_to_write_or_satisfy_paired_mutation_validation()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        await WithOwnedProjectAsync(async (directory, _, store) =>
        {
            var before = Snapshot(directory);
            var author = await store.LoadOriginalAsync();
            var borrowed = await store.LoadBorrowedOriginalAsync();
            await Assert.ThrowsAsync<StackFailureException>(() => store.ValidateOriginalRevisionPairAsync(author.Revision, borrowed.Revision));
            await Assert.ThrowsAsync<StackFailureException>(() => store.SaveOriginalAsync(borrowed.Manifest, borrowed.Revision));
            Assert.Equal(before, Snapshot(directory));
        });
    }

    private static async Task WithOwnedProjectAsync(Func<string, StackDomainSnapshot, JsonFileStackProjectStore, Task> test)
    {
        // The production candidate currently supports local ext filesystems only. Use a test work directory
        // on that filesystem; CI must explicitly supply one if its system temp is another filesystem.
        var root = Environment.GetEnvironmentVariable("STACKS_BORROWED_TEST_ROOT") ?? Path.GetTempPath();
        var directory = Path.Combine(root, "9to1-stack-borrowed-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStackProjectStore(directory);
            var engine = new StackEngine(store);
            var project = await engine.CreateProjectAsync(new("Borrowed observation", StackStorageMode.Files, directory), Reader);
            await test(directory, project, store);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static string[] Snapshot(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.Ordinal).Select(path =>
            Path.GetRelativePath(directory, path) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
}
