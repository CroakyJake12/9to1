using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Stacks;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class NativeHomeRegisteredStackIdentitySourceTests
{
    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            : base(file, line)
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                Skip = "The original borrowed Stacks fence requires Linux x64.";
        }
    }

    [LinuxFact]
    public async Task Real_local_Home_and_Files_owner_proves_only_the_same_registered_Stacks_project_pair()
    {
        var directory = Directory.CreateTempSubdirectory("9to1-stacks-registered-owner-").FullName;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            using var ownerWindow = new CancellationTokenSource();
            var token = deadline.Token;
            var home = new FileHomeCoreStateStore(Path.Combine(directory, "Home", "state.json"));
            var profiles = new HomeLocalProfileIdentity(home, new OperatingSystemPrincipalSource());
            var filePolicy = new FilesNativeBrowserActionPolicySource();
            var trust = new HomePermissionTrustService(home, filePolicy.TryGet);
            var services = new ServiceCollection();
            services.AddSingleton<IHomeCoreStateStore>(home);
            services.AddSingleton(profiles);
            services.AddSingleton<IAuthenticatedResourceActorSource>(profiles);
            services.AddSingleton(trust);
            services.AddSingleton<IHomeLocalStoreEvidenceSource, HomeLocalStoreEvidenceRegistry>();
            services.AddSingleton<HomeLocalStoreOwnership>();
            services.AddSingleton<IResourceStoreOwnershipAuthority, HomeResourceStoreOwnershipAuthority>();
            services.AddSingleton<ResourceAuthorizationService>();
            services.AddSingleton<HomeResourceOperationBroker>();
            services.AddFilesNativeHost();
            await using var graph = services.BuildServiceProvider();
            var files = graph.GetRequiredService<NativeFilesWorkspaceService>();
            var browser = graph.GetRequiredService<FilesNativeBrowserService>();
            var configuration = await files.ConfigureNewAsync(Directory.CreateDirectory(Path.Combine(directory, "Files")).FullName,
                graph.GetRequiredService<HomeLocalStoreOwnership>(), token);
            var workspace = await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(
                configuration.Configuration.StoreId, token) ?? throw new InvalidOperationException("Original Files startup failed.");
            var actor = workspace.Actor;
            var root = workspace.Configuration.AppFolders["stacks"];
            var binding = await workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId), "stacks", token);
            var rootBinding = Assert.IsType<FilesWorkspaceDirectoryBinding>(binding.Value);
            Assert.Equal(root, rootBinding.FolderId);
            const string projectName = "Registered project canary";
            var projectDirectory = Path.Combine(rootBinding.DirectoryPath, projectName);
            var folder = HostedItemId.New();
            var now = DateTimeOffset.UtcNow;
            Assert.True((await workspace.Provider.MutateAsync(new(new(Guid.NewGuid()), actor.ActorId,
                folder, null, root, "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null),
                projectName, token)).IsSuccess);
            // Fixture bootstrap writes only under the real disposable Files provider's configured root.
            // The issuer under test below can neither call these operations nor receive their writer.
            var stack = new StackEngine(new JsonFileStackProjectStore(projectDirectory));
            var fixtureAuthor = new StackActor(actor.ActorId,
                new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute });
            var project = await stack.CreateProjectAsync(new(projectName, StackStorageMode.Files, projectDirectory), fixtureAuthor, token);
            Assert.True((await workspace.Directories.RegisterProfileAsync(Guid.Parse(actor.ProfileId), folder,
                "stacks.project." + folder.Value.ToString("N"), projectDirectory, token)).IsSuccess);

            var sourceManifest = Path.Combine(projectDirectory, JsonFileStackProjectStore.ManifestRelativePath);
            var sourceRoots = Path.Combine(projectDirectory, JsonFileStackProjectStore.RootsRelativePath);
            var manifest = await File.ReadAllBytesAsync(sourceManifest, token);
            var roots = await File.ReadAllBytesAsync(sourceRoots, token);
            var page = await browser.ListAsync(actor, root.Value, token: token, expectedStoreId: workspace.Configuration.StoreId);
            var row = Assert.Single(page.Items, item => item.Id == folder);
            var issuer = new NativeHomeRegisteredStackIdentitySource(browser);
            var issued = await issuer.ObserveAsync(page, row, actor, project.ProjectId, () => true, ownerWindow.Token, token);
            Assert.Equal(actor.ProfileId, issued.ProfileId);
            Assert.Equal(actor.ActorId, issued.ActorId);
            Assert.Equal(page.StoreID, issued.StoreId);
            Assert.Equal(root.Value, issued.RegisteredRootId);
            Assert.Equal(folder.Value, issued.BackingFolderId);
            Assert.Equal(project.ProjectId, issued.ProjectId);
            await issuer.RevalidateAsync(issued, token);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new NativeHomeRegisteredStackIdentitySource(browser)
                .RevalidateAsync(issued, token));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => issuer.ObserveAsync(page with { }, row,
                actor, project.ProjectId, () => true, ownerWindow.Token, token));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => issuer.ObserveAsync(page, row,
                actor, Guid.NewGuid(), () => true, ownerWindow.Token, token));
            Assert.Equal(manifest, await File.ReadAllBytesAsync(sourceManifest, token));
            Assert.Equal(roots, await File.ReadAllBytesAsync(sourceRoots, token));

            // Actual Files ownership and Home per-action policy, not a generic WRITE accepted
            // from a matching ID. The request remains pending and writes no source data.
            var resources = graph.GetRequiredService<ResourceAuthorizationService>();
            var broker = graph.GetRequiredService<HomeResourceOperationBroker>();
            var write = await browser.CaptureOriginalStacksBranchWriteAsync(page, row, actor,
                () => !ownerWindow.IsCancellationRequested, token);
            var action = FilesNativeBrowserService.StacksBranchWriteAction;
            Assert.True(resources.IsOriginalWriteContextForActor(actor, write, action, [write.OriginalScope]));
            Assert.False(resources.IsOriginalWriteContextForActor(actor, write, "files.board.write", [write.OriginalScope]));
            Assert.False(resources.IsOriginalWriteContextForActor(actor, write, action,
                [write.OriginalScope with { Id = root.ToString() }]));
            Assert.False((await graph.GetRequiredService<FilesArtifactResourceResolver>()
                .EvaluateAsync(actor, action, write.OriginalScope, token)).Allowed);
            var intent = JsonSerializer.SerializeToElement(new { project = project.ProjectId, operation = "test-selected-branch-write" });
            var approval = await broker.AuthorizeOriginalWriteForActorAsync(actor, write, "files", action,
                [write.OriginalScope], intent,
                "Review a single working change within the original Stacks branch.", null, "private-stacks-branch-fixture", token);
            Assert.Equal(HomePermissionRequestState.PendingApproval, approval.State);
            Assert.False(approval.IsAllowed);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.WithdrawOriginalStacksBranchWriteAsync(
                approval.RequestId, actor, write.OriginalScope, JsonSerializer.SerializeToElement(new { project = Guid.NewGuid() })));
            Assert.Equal(HomePermissionRequestState.PendingApproval, (await broker.GetAuthorizationAsync(approval.RequestId, token)).State);
            await broker.WithdrawOriginalStacksBranchWriteAsync(approval.RequestId, actor, write.OriginalScope, intent);
            Assert.Equal(HomePermissionRequestState.Cancelled, (await broker.GetAuthorizationAsync(approval.RequestId, token)).State);
            Assert.Null(await broker.BeginExecutionCapabilityAsync(approval.RequestId, intent, token));
            Assert.Equal(manifest, await File.ReadAllBytesAsync(sourceManifest, token));
            Assert.Equal(roots, await File.ReadAllBytesAsync(sourceRoots, token));

            await stack.ApplyChangeAsync(project.Id, new(StackMutationKind.Upsert, "Source.txt",
                new(Encoding.UTF8.GetBytes("Competing genuine accepted source change."))), fixtureAuthor, token);
            var stale = await Assert.ThrowsAsync<StackFailureException>(() => issuer.RevalidateAsync(issued, token));
            Assert.Equal(StackFailureCode.RevisionConflict, stale.Code);
            var newIdentity = await issuer.ObserveAsync(page, row, actor, project.ProjectId, () => true, ownerWindow.Token, token);
            await issuer.RevalidateAsync(newIdentity, token);
            ownerWindow.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => issuer.RevalidateAsync(newIdentity, token));
            Assert.False(File.Exists(Path.Combine(projectDirectory, "Source.txt")));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
