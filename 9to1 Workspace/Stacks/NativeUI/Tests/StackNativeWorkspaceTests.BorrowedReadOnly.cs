using Xunit;

namespace HavenOS.Apps.Stacks.NativeUI.Tests;

public sealed partial class StackNativeWorkspaceTests
{
    [Fact]
    public async Task Borrowed_read_checks_exact_project_and_revocation_without_mutating_files()
    {
        var (engine, directory) = await ProjectAsync();
        var original = await engine.OpenProjectAsync();
        var child = await engine.CreateDomainAsync(original.Id, "Read-only canary", Actor);
        string manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
        string roots = Path.Combine(directory, JsonFileStackProjectStore.RootsRelativePath);
        byte[] beforeManifest = await File.ReadAllBytesAsync(manifest), beforeRoots = await File.ReadAllBytesAsync(roots);

        using var owner = new CancellationTokenSource();
        await using var workspace = StackCuiWorkspace.FromBorrowedReadOnly(new(engine, Actor), original.ProjectId, owner.Token);
        await workspace.OriginalInitialization;
        await OpenAsync(workspace);
        Assert.Equal(original.ProjectId, workspace.ProjectId);
        var childRow = Assert.Single(Rows(workspace, "Domains"), row => row.Key == child.Id.ToString("D"));
        await workspace.DispatchAsync("9to1.Stacks.SelectDomain", childRow.Target);
        Assert.Equal(child.Id, workspace.DomainId);
        Assert.NotEqual(workspace.ActiveDomainId, workspace.DomainId);
        // SetActive normally only needs ViewSource, so the explicit read-only command fence matters.
        Assert.False(workspace.IsActionAvailable("9to1.Stacks.SetActive"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.DispatchAsync("9to1.Stacks.SetActive", null).AsTask());
        Assert.False(workspace.TrySetValue("DomainName", "Must not be edited"));
        var row = Assert.Single(Rows(workspace, "Domains"), entry => entry.Key == child.Id.ToString("D"));

        owner.Cancel();
        Assert.Null(workspace.ProjectId);
        Assert.Null(Value(workspace, "Domains"));
        Assert.True(workspace.TryGetItemValue(row, "Label", out var label));
        Assert.Null(label);
        Assert.False(workspace.IsActionAvailable("9to1.Stacks.Refresh"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.DispatchAsync("9to1.Stacks.SelectDomain", row.Target).AsTask());
        Assert.Equal(beforeManifest, await File.ReadAllBytesAsync(manifest));
        Assert.Equal(beforeRoots, await File.ReadAllBytesAsync(roots));
    }

    [Fact]
    public async Task Borrowed_read_refuses_unbound_expired_and_foreign_sources()
    {
        var (engine, _) = await ProjectAsync();
        var actual = await engine.OpenProjectAsync();
        Assert.Throws<ArgumentException>(() => StackCuiWorkspace.FromBorrowedReadOnly(new(engine, Actor), actual.ProjectId, default));
        using var owner = new CancellationTokenSource();
        var mismatch = StackCuiWorkspace.FromBorrowedReadOnly(new(engine, Actor), Guid.NewGuid(), owner.Token);
        await Assert.ThrowsAsync<StackFailureException>(() => mismatch.OriginalInitialization);
        Assert.False(mismatch.IsActionAvailable("9to1.Stacks.OpenProject"));
        await Assert.ThrowsAsync<AggregateException>(() => mismatch.CloseOriginalAsync());
        owner.Cancel();
        Assert.Throws<OperationCanceledException>(() => StackCuiWorkspace.FromBorrowedReadOnly(new(engine, Actor), actual.ProjectId, owner.Token));
    }
}
