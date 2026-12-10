using Haven.Infrastructure;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class DeveloperRootWorkspaceNativeStageTests
{
    [Fact]
    public async Task Held_parent_create_only_readback_refuses_replay_and_parent_replacement()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("9to1-root-workspace-native-fixture-").FullName;
        try
        {
            var store = Directory.CreateDirectory(Path.Combine(root, "dev-store")).FullName;
            var owned = Guid.NewGuid();
            var bytes = System.Text.Encoding.UTF8.GetBytes("{\"test\":\"exact physical stage bytes\"}");
            var hidden = Path.Combine(store, "." + owned.ToString("N") + ".root-pending");
            var actual = await WorkspaceToolService.StageOriginalRootWorkspaceLinuxAsync(root, store, owned,
                bytes, _ => Task.CompletedTask, default);
            Assert.Equal(owned, actual.WorkspaceId);
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(), actual.DocumentSha256);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(hidden));
            Assert.Empty(Directory.GetFiles(store, "*.json"));
            await Assert.ThrowsAsync<IOException>(() => WorkspaceToolService.StageOriginalRootWorkspaceLinuxAsync(
                root, store, owned, new byte[] { 7 }, _ => Task.CompletedTask, default));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(hidden));

            var changed = Guid.NewGuid();
            var retired = Path.Combine(root, "retired-store");
            var checks = 0;
            var error = await Record.ExceptionAsync(() => WorkspaceToolService.StageOriginalRootWorkspaceLinuxAsync(
                root, store, changed, bytes, _ =>
                {
                    if (++checks == 2)
                    {
                        Directory.Move(store, retired);
                        Directory.CreateDirectory(store);
                    }
                    return Task.CompletedTask;
                }, default));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(2, checks);
            var replacedLeaf = "." + changed.ToString("N") + ".root-pending";
            Assert.False(File.Exists(Path.Combine(store, replacedLeaf)));
            Assert.False(File.Exists(Path.Combine(retired, replacedLeaf)));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(retired, Path.GetFileName(hidden))));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [Fact]
    public async Task Late_guard_failure_preserves_uncertain_hidden_stage_and_replaced_inode_is_not_readback()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("9to1-root-workspace-native-late-").FullName;
        try
        {
            var store = Directory.CreateDirectory(Path.Combine(root, "dev-store")).FullName;
            var pending = Guid.NewGuid();
            var exact = new byte[] { 1, 2, 3 };
            var called = 0;
            var late = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                WorkspaceToolService.StageOriginalRootWorkspaceLinuxAsync(root, store, pending, exact, _ =>
                    ++called == 3 ? Task.FromException(new UnauthorizedAccessException("Exact late fixture refusal.")) :
                    Task.CompletedTask, default));
            Assert.Equal("Exact late fixture refusal.", late.Message);
            Assert.Equal(exact, await File.ReadAllBytesAsync(Path.Combine(store, "." + pending.ToString("N") + ".root-pending")));

            var owned = Guid.NewGuid();
            var original = await WorkspaceToolService.StageOriginalRootWorkspaceLinuxAsync(root, store, owned,
                exact, _ => Task.CompletedTask, default);
            await original.VerifyFreshAsync(default);
            var path = Path.Combine(store, "." + owned.ToString("N") + ".root-pending");
            File.Move(path, path + ".retired-control");
            await File.WriteAllBytesAsync(path, exact); // same bytes, genuinely different inode
            await Assert.ThrowsAsync<IOException>(() => original.VerifyFreshAsync(default));
            Assert.Empty(Directory.GetFiles(store, "*.json"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
