using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Files.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Tests;

public sealed partial class FilesNativeBrowserMutationTests
{
    [AvaloniaTheory]
    [InlineData("Folder")]
    [InlineData("Pipeline")]
    public async Task Nested_create_uses_the_current_folder_and_Home_review(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var approvals = 0;
        var device = (await h.Workspace.Directories.ResolveProfileAsync(
            Guid.Parse(h.Workspace.Actor.ProfileId), "write", token)).Value!;
        await using var view = new FilesNativeBrowserSurface(h.Browser, null, h.Workspace.Actor,
            new Readiness(), CancellationToken.None, presentCreateFolderReview: async (requestId, cancellation) =>
            {
                approvals++;
                Assert.True((await h.Permissions.DecideAsync(requestId,
                    HomeApprovalChoice.Accept, cancellationToken: cancellation)).Succeeded);
            });
        var window = new Window { Content = view, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            await view.InitializeAsync(token);
            window.UpdateLayout();
            var list = Assert.Single(view.GetVisualDescendants().OfType<ListBox>());
            list.SelectedItem = list.Items.Cast<HostedItemMetadata>().Single(item => item.Id == h.Parent);
            await view.DispatchAsync("9to1.Files.Open", null, token);

            async Task<HostedItemMetadata> CreateAsync(string type, string name)
            {
                await view.DispatchAsync("9to1.Files.New." + type, null, token);
                window.UpdateLayout();
                var editor = FilesPresentationControl<TextBox>(view, "files-name-input");
                Assert.True(editor.IsEffectivelyVisible);
                editor.Text = name;
                Assert.True(view.IsActionAvailable("9to1.Files.Name.Create"));
                await view.DispatchAsync("9to1.Files.Name.Create", null, token);
                window.UpdateLayout();
                var row = Assert.Single(list.Items.Cast<HostedItemMetadata>());
                Assert.Equal(name, row.Name);
                return row;
            }

            var parent = await CreateAsync(kind, "Parent");
            list.SelectedItem = parent;
            await view.DispatchAsync("9to1.Files.Open", null, token);
            var child = await CreateAsync("Folder", "Child");
            Assert.Equal(parent.Id, (await h.Workspace.Provider.GetAsync(child.Id, token)).Value!.ParentId);
            Assert.True(Directory.Exists(Path.Combine(device.DirectoryPath, "Parent", "Child")));
            Assert.Equal(2, approvals);
        }
        finally { await view.CloseAndDrainAsync(); window.Close(); }
    }

    [Fact]
    public async Task Nested_create_requires_a_safe_unused_device_name_and_the_exact_Home_grant()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var actor = h.Workspace.Actor;
        var device = (await h.Workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId), "write", token)).Value!;
        var page = await h.Browser.ListAsync(actor, h.Parent.Value, token: token);
        var path = Path.Combine(device.DirectoryPath, "Pipeline");
        Task<FilesNativeBrowserService.PreparedMutation> PrepareAsync(string name) =>
            h.Browser.PrepareNativeMutationAsync(page, null, actor, "CreatePipeline", name, () => true, "files-typed-review", token);
        foreach (var invalid in new[] { ".hidden", "trailing.", "unsafe ", "..", "a/b" })
            await Assert.ThrowsAsync<FilesNameException>(() => PrepareAsync(invalid));

        var request = await PrepareAsync("Pipeline");
        Assert.False(Directory.Exists(path));
        Assert.True((await h.Permissions.DecideAsync(request.Approval.RequestId,
            HomeApprovalChoice.Decline, cancellationToken: token)).Succeeded);
        Assert.True((await h.Browser.ApplyNativeMutationAsync(request, token)).AwaitingHomeReview);
        Assert.False(Directory.Exists(path));
        Assert.Empty((await h.Browser.ListAsync(actor, h.Parent.Value, token: token)).Items);

        Directory.CreateDirectory(path);
        await Assert.ThrowsAsync<FilesNameException>(() => PrepareAsync("Pipeline"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_create_publishes_once_and_never_adopts_a_device_collision(bool collision)
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var actor = h.Workspace.Actor;
        var device = (await h.Workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId), "write", token)).Value!;
        var page = await h.Browser.ListAsync(actor, h.Parent.Value, token: token);
        var request = await h.Browser.PrepareNativeMutationAsync(page, null, actor,
            "CreateTree", "Tree", () => true, "files-typed-race", token);
        Assert.True((await h.Permissions.DecideAsync(request.Approval.RequestId,
            HomeApprovalChoice.Accept, cancellationToken: token)).Succeeded);
        var path = Path.Combine(device.DirectoryPath, "Tree");
        Assert.False(Directory.Exists(path));
        var existing = Path.Combine(path, "keep.txt");
        if (collision)
        {
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(existing, "Existing contents", token);
        }
        var before = (await h.Workspace.Provider.GetChangesAsync(null, 100, token)).Items.Count;
        var apply = h.Browser.ApplyNativeMutationAsync(request, token);
        Assert.Same(apply, h.Browser.ApplyNativeMutationAsync(request, token));
        var result = await apply;
        Assert.Same(apply, h.Browser.ApplyNativeMutationAsync(request, token));
        Assert.True(result.AuditRecorded);
        Assert.Equal(!collision, result.Operation!.IsSuccess);
        Assert.True(Directory.Exists(path));
        var changes = (await h.Workspace.Provider.GetChangesAsync(null, 100, token)).Items.Count;
        if (collision)
        {
            Assert.Equal(FilesErrorCode.NameConflict, result.Operation.Error!.Code);
            Assert.Equal(before, changes);
            Assert.Equal("Existing contents", await File.ReadAllTextAsync(existing, token));
        }
        else
        {
            Assert.Equal(before + 1, changes);
            Assert.Empty(Directory.EnumerateFileSystemEntries(path));
            var child = await h.Browser.ListAsync(actor, result.Operation.Value!.ItemId.Value, token: token);
            Assert.Equal(FilesOrganisation.TreeType, child.Organisation!.Type);
        }
    }

    [Fact]
    public async Task Nested_create_rejects_an_approval_after_the_folder_has_changed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var h = await Harness.CreateAsync(token);
        var actor = h.Workspace.Actor;
        var device = (await h.Workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId), "write", token)).Value!;
        var page = await h.Browser.ListAsync(actor, h.Parent.Value, token: token);
        var stale = await h.Browser.PrepareNativeMutationAsync(page, null, actor,
            "CreateProject", "Project", () => true, "files-typed-stale", token);
        Assert.True((await h.Permissions.DecideAsync(stale.Approval.RequestId,
            HomeApprovalChoice.Accept, cancellationToken: token)).Succeeded);
        await CreateReviewedFolder(h, h.Parent.Value, "Other", token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Browser.ApplyNativeMutationAsync(stale, token));
        Assert.False(Directory.Exists(Path.Combine(device.DirectoryPath, "Project")));
        var current = await h.Browser.ListAsync(actor, h.Parent.Value, token: token);
        Assert.Equal("Other", Assert.Single(current.Items).Name);
    }
}
