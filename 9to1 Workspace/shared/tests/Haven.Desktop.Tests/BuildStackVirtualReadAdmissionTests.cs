using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Infrastructure.Native.Linux;
using HavenOS.Apps.Stacks;
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class BuildStackVirtualReadAdmissionTests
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
    public async Task Original_virtual_Stack_file_requires_individual_Home_READ_and_refuses_denied_revoked_or_stale_offers()
    {
        var directory = Directory.CreateTempSubdirectory("9to1-stacks-build-read-").FullName;
        var filesRoot = Directory.CreateDirectory(Path.Combine(directory, "Files")).FullName;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        try
        {
            var home = new FileHomeCoreStateStore(Path.Combine(directory, "Home", "state.json"));
            var profiles = new HomeLocalProfileIdentity(home, new OperatingSystemPrincipalSource());
            var filePolicy = new FilesNativeBrowserActionPolicySource();
            var virtualOwner = new BuildStackVirtualReadOwner();
            var trust = new HomePermissionTrustService(home,
                (app, action) => virtualOwner.TryGet(app, action) ?? filePolicy.TryGet(app, action));
            var services = new ServiceCollection();
            services.AddSingleton<IHomeCoreStateStore>(home);
            services.AddSingleton(profiles);
            services.AddSingleton<IAuthenticatedResourceActorSource>(profiles);
            services.AddSingleton(trust);
            services.AddSingleton<IHomeActionPolicySource>(virtualOwner);
            services.AddSingleton<IHomeLocalStoreEvidenceSource, HomeLocalStoreEvidenceRegistry>();
            services.AddSingleton<HomeLocalStoreOwnership>();
            services.AddSingleton<IResourceStoreOwnershipAuthority, HomeResourceStoreOwnershipAuthority>();
            services.AddSingleton<ResourceAuthorizationService>();
            services.AddSingleton<HomeResourceOperationBroker>();
            services.AddFilesNativeHost();
            services.AddSingleton<ICanonicalResourceAccessResolver>(virtualOwner);
            await using var graph = services.BuildServiceProvider();
            var files = graph.GetRequiredService<NativeFilesWorkspaceService>();
            var authority = graph.GetRequiredService<NativeFilesWorkspaceAuthority>();
            var browser = graph.GetRequiredService<FilesNativeBrowserService>();
            var configured = await files.ConfigureNewAsync(filesRoot, graph.GetRequiredService<HomeLocalStoreOwnership>(), token);
            var workspace = await authority.GetCurrentAsync(configured.Configuration.StoreId, token)
                ?? throw new InvalidOperationException("The actual Files fixture did not initialize.");
            var issuer = new NativeHomeFilesStackReadSource(browser, workspace.Actor);
            var build = new BuildStackVirtualReadAdmission(virtualOwner, home, profiles,
                graph.GetRequiredService<ResourceAuthorizationService>(), trust, graph.GetRequiredService<HomeResourceOperationBroker>());

            var root = workspace.Configuration.AppFolders["stacks"];
            var binding = await workspace.Directories.ResolveProfileAsync(Guid.Parse(workspace.Actor.ProfileId), "stacks", token);
            Assert.True(binding.IsSuccess);
            var originalRoot = Assert.IsType<FilesWorkspaceDirectoryBinding>(binding.Value);
            Assert.Equal(root, originalRoot.FolderId);
            var folder = HostedItemId.New();
            const string projectName = "Private virtual source";
            var now = DateTimeOffset.UtcNow;
            Assert.True((await workspace.Provider.MutateAsync(new(new(Guid.NewGuid()), workspace.Actor.ActorId,
                folder, null, root, "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null),
                projectName, token)).IsSuccess);
            var projectDir = Path.Combine(originalRoot.DirectoryPath, projectName);
            var stack = new StackEngine(new JsonFileStackProjectStore(projectDir));
            var seed = new StackActor(workspace.Actor.ActorId, new HashSet<StackCapability>
                { StackCapability.ViewSource, StackCapability.Contribute, StackCapability.CreateDomain });
            var project = await stack.CreateProjectAsync(new(projectName, StackStorageMode.Files, projectDir), seed, token);
            const string sourcePath = "Source.txt";
            var expected = Encoding.UTF8.GetBytes("Genuine Stacks effective-tree source, not a backing file.");
            await stack.ApplyChangeAsync(project.Id, new(StackMutationKind.Upsert, sourcePath, new(expected)), seed, token);
            const string branchName = "Other branch proof";
            var branch = await stack.CreateDomainAsync(project.Id, branchName, seed, token);
            var branchBytes = Encoding.UTF8.GetBytes("Different bytes at the same path in this other branch.");
            await stack.ApplyChangeAsync(branch.Id, new(StackMutationKind.Upsert, sourcePath, new(branchBytes)), seed, token);
            Assert.False(File.Exists(Path.Combine(projectDir, sourcePath)));
            Assert.True((await workspace.Directories.RegisterProfileAsync(Guid.Parse(workspace.Actor.ProfileId), folder,
                "stacks.project." + folder.Value.ToString("N"), projectDir, token)).IsSuccess);
            var manifestPath = Path.Combine(projectDir, JsonFileStackProjectStore.ManifestRelativePath);
            var rootsPath = Path.Combine(projectDir, JsonFileStackProjectStore.RootsRelativePath);
            var manifest = await File.ReadAllBytesAsync(manifestPath, token);
            var roots = await File.ReadAllBytesAsync(rootsPath, token);

            await using var approvalRuntime = new HomeCoreRuntime([new HomeCoreStateService(home),
                new HomePermissionsCoreService(trust, profiles)]);
            await approvalRuntime.StartAsync(token);
            await using var native = HeadlessUnitTestSession.StartNew(typeof(BuildStackVirtualReadTestApp));
            Assert.True(await native.Dispatch<bool>(async () =>
            {
                async Task<(NativeHomeFilesStackReadSource.ReadLease Lease, Window Window, StackOwnedReadOnlyScene Mount)> OpenAsync(
                    CancellationTokenSource owner)
                {
                    var page = await browser.ListAsync(workspace.Actor, root.Value, token: token,
                        expectedStoreId: workspace.Configuration.StoreId);
                    var selected = Assert.Single(page.Items, item => item.Id == folder);
                    var lease = await issuer.ReadSelectedAsync(page, selected, project.ProjectId,
                        () => !owner.IsCancellationRequested, owner.Token, token);
                    var mount = lease.MountOriginal(new ActualFilesReadiness(authority, workspace), interfaceTheme: null);
                    var window = new Window { Width = 1280, Height = 820, Content = mount.View };
                    window.Show();
                    Assert.Equal(CuiSceneAvailabilityState.Ready, (await mount.OriginalShow).State);
                    var host = Assert.IsType<CuiSceneHost>(Assert.IsType<Border>(mount.View).Child);
                    await ClickAsync(host, mount, "OpenProject", projectName);
                    await ClickAsync(host, mount, "SelectFile", sourcePath + " · added");
                    return (lease, window, mount);
                }

                async Task<BuildStackVirtualReadAdmission.Prepared> PrepareAsync(NativeHomeFilesStackReadSource.ReadLease lease, Guid? selectedDomain = null)
                {
                    var selected = await lease.CaptureSelectedVirtualSourceAsync(token);
                    Assert.Equal(project.ProjectId, selected.StackSelection.Identity.ProjectId);
                    Assert.Equal(selectedDomain ?? project.Id, selected.StackSelection.Identity.DomainId);
                    Assert.Equal(sourcePath, selected.StackSelection.Identity.Path);
                    Assert.Equal(workspace.Actor, selected.Actor);
                    Assert.Equal(folder, selected.BackingFolderId);
                    var prepared = Assert.IsType<BuildStackVirtualReadAdmission.Prepared>(
                        await build.PrepareAsync(selected, Guid.NewGuid().ToString("N"), token));
                    Assert.Equal(HomePermissionRequestState.PendingApproval, prepared.Review.State);
                    return prepared;
                }

                async Task DecideAsync(BuildStackVirtualReadAdmission.Prepared prepared, HomeApprovalChoice choice) =>
                    Assert.True((await trust.DecideAsync(prepared.Review.RequestId, choice, cancellationToken: token)).Succeeded);

                using (var owner = new CancellationTokenSource())
                {
                    var open = await OpenAsync(owner);
                    var approvalOwner = new HomeNativeApprovalWindowOwner(approvalRuntime, profiles, trust);
                    using var reviewTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    reviewTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var deferCalls = 0;
                    async Task<(Task Review, Button Accept)> BeginNativeReviewAsync(BuildStackVirtualReadAdmission.Prepared review)
                    {
                        var overlay = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(open.Window));
                        var actual = approvalOwner.PresentCancellableStacksReadAsync(open.Window, review.Review.RequestId,
                            reviewTimeout.Token, () => null, () => throw new InvalidOperationException("No authored caption in this fixture."),
                            () => deferCalls++);
                        while (true)
                        {
                            if (actual.IsCompleted) await actual;
                            reviewTimeout.Token.ThrowIfCancellationRequested();
                            var surface = overlay.Children.SelectMany(child => child.GetVisualDescendants())
                                .OfType<HomeApprovalCuiSurface>().SingleOrDefault();
                            var accept = surface?.GetVisualDescendants().OfType<Button>()
                                .SingleOrDefault(button => Equals(button.Content, "Accept once"));
                            if (accept is not null) return (actual, accept);
                            await Task.Delay(15, reviewTimeout.Token);
                        }
                    }
                    async Task CancelOriginalReviewAsync(bool escape)
                    {
                        var withdrawn = await PrepareAsync(open.Lease);
                        var shown = await BeginNativeReviewAsync(withdrawn);
                        if (escape)
                            open.Window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                        else
                        {
                            Assert.True(HomeNativeApprovalWindowOwner.TryDeferCloseForPendingStacksRead(open.Window));
                            Assert.True(HomeNativeApprovalWindowOwner.TryDeferCloseForPendingStacksRead(open.Window));
                        }
                        await Assert.ThrowsAsync<HomePendingStacksReadDismissedException>(() => shown.Review);
                        await build.WithdrawUnclaimedAsync(withdrawn);
                        Assert.Equal(HomePermissionRequestState.Cancelled,
                            (await trust.GetAuthorizationAsync(withdrawn.Review.RequestId, token)).State);
                        Assert.False((await trust.DecideAsync(withdrawn.Review.RequestId,
                            HomeApprovalChoice.Accept, cancellationToken: token)).Succeeded);
                        Assert.Null(await build.ReadAfterReviewAsync(withdrawn, token));
                    }

                    try
                    {
                        await CancelOriginalReviewAsync(escape: true);
                        Assert.Equal(0, deferCalls);
                        await CancelOriginalReviewAsync(escape: false);
                        Assert.Equal(1, deferCalls);
                        var accepted = await PrepareAsync(open.Lease);
                        Assert.Null(await build.ReadAfterReviewAsync(accepted, token));
                        var shown = await BeginNativeReviewAsync(accepted);
                        shown.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await shown.Review.WaitAsync(reviewTimeout.Token);
                        Assert.Equal(1, deferCalls);
                        var actual = Assert.IsType<BuildStackVirtualReadAdmission.ReadOnlyDocument>(
                            await build.ReadAfterReviewAsync(accepted, token));
                        Assert.Equal(expected, actual.Source.Content.ToArray());
                        Assert.False(actual.OriginalRevocation.IsCancellationRequested);
                        Assert.Null(await build.ReadAfterReviewAsync(accepted, token));

                        var denied = await PrepareAsync(open.Lease);
                        await DecideAsync(denied, HomeApprovalChoice.Decline);
                        Assert.Null(await build.ReadAfterReviewAsync(denied, token));

                        var revoked = await PrepareAsync(open.Lease);
                        await DecideAsync(revoked, HomeApprovalChoice.Accept);
                        owner.Cancel();
                        Assert.True(actual.OriginalRevocation.IsCancellationRequested);
                        Assert.Null(await build.ReadAfterReviewAsync(revoked, token));
                        Assert.False(open.Mount.View.IsVisible);
                    }
                    finally
                    {
                        try { await approvalOwner.CloseAndDrainAsync(); }
                        finally
                        {
                            try { await open.Lease.DisposeAsync(); }
                            finally { open.Window.Close(); }
                        }
                    }
                }

                using (var owner = new CancellationTokenSource())
                {
                    var open = await OpenAsync(owner);
                    try
                    {
                        var main = await PrepareAsync(open.Lease);
                        await DecideAsync(main, HomeApprovalChoice.Accept);
                        Assert.True(main.Offer.Original.StackSelection.IsStillSelectedForInitialPublication());
                        var host = Assert.IsType<CuiSceneHost>(Assert.IsType<Border>(open.Mount.View).Child);
                        await ClickAsync(host, open.Mount, "SelectDomain", $"Branch · {branchName} ↑");
                        Assert.False(main.Offer.Original.StackSelection.IsStillSelectedForInitialPublication());
                        await build.WithdrawUnclaimedAsync(main);
                        Assert.Equal(HomePermissionRequestState.Cancelled,
                            (await trust.GetAuthorizationAsync(main.Review.RequestId, token)).State);
                        Assert.Null(await build.ReadAfterReviewAsync(main, token));
                        var other = await PrepareAsync(open.Lease, branch.Id);
                        Assert.NotEqual(main.Review.RequestId, other.Review.RequestId);
                        Assert.Null(await build.ReadAfterReviewAsync(other, token));
                        await DecideAsync(other, HomeApprovalChoice.Accept);
                        var branchDocument = Assert.IsType<BuildStackVirtualReadAdmission.ReadOnlyDocument>(
                            await build.ReadAfterReviewAsync(other, token));
                        Assert.Equal(branchBytes, branchDocument.Source.Content.ToArray());
                    }
                    finally { await open.Lease.DisposeAsync(); open.Window.Close(); }
                }

                Assert.Equal(manifest, await File.ReadAllBytesAsync(manifestPath, token));
                Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath, token));

                // Genuine Stacks route selection and Build READ, followed by a distinct
                // Home-rendered WRITE review and the actual original owning branch writer.
                using (var owner = new CancellationTokenSource())
                {
                    var open = await OpenAsync(owner);
                    var approvalOwner = new HomeNativeApprovalWindowOwner(approvalRuntime, profiles, trust);
                    try
                    {
                        var host = Assert.IsType<CuiSceneHost>(Assert.IsType<Border>(open.Mount.View).Child);
                        await ClickAsync(host, open.Mount, "SelectDomain", $"Branch · {branchName} ↑");
                        var read = await PrepareAsync(open.Lease, branch.Id);
                        await DecideAsync(read, HomeApprovalChoice.Accept);
                        var source = Assert.IsType<BuildStackVirtualReadAdmission.ReadOnlyDocument>(await build.ReadAfterReviewAsync(read, token));
                        var page = await browser.ListAsync(workspace.Actor, root.Value, token: token,
                            expectedStoreId: workspace.Configuration.StoreId);
                        var row = Assert.Single(page.Items, item => item.Id == folder);
                        var publisher = new NativeHomeRegisteredStackIdentitySource(browser);
                        var proof = await publisher.ObserveAsync(page, row, workspace.Actor, project.ProjectId,
                            () => !owner.IsCancellationRequested, owner.Token, token);
                        var broker = graph.GetRequiredService<HomeResourceOperationBroker>();
                        var replacement = Encoding.UTF8.GetBytes("Reviewed one-file branch working edit.");
                        async Task PresentWriteAsync(HomePermissionAuthorization approval, CancellationToken ct, bool accept)
                        {
                            var actual = await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
                            {
                                var overlay = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(open.Window));
                                var shown = approvalOwner.PresentInlineOriginalAsync(open.Window, approval.RequestId, ct);
                                var label = accept ? "Accept once" : "Decline";
                                while (true)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    if (shown.IsCompleted) await shown;
                                    var surface = overlay.Children.SelectMany(child => child.GetVisualDescendants())
                                        .OfType<HomeApprovalCuiSurface>().SingleOrDefault();
                                    var button = surface?.GetVisualDescendants().OfType<Button>()
                                        .SingleOrDefault(candidate => Equals(candidate.Content, label));
                                    if (button is not null)
                                    {
                                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                        await shown;
                                        return;
                                    }
                                    await Task.Delay(15, ct);
                                }
                            });
                            await actual.ConfigureAwait(false);
                        }
                        using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        writeTimeout.CancelAfter(TimeSpan.FromSeconds(25));
                        Assert.Null(await publisher.SaveReviewedOriginalBranchAsync(proof, read.Offer.Original, source, replacement,
                            broker, () => !owner.IsCancellationRequested, (a, ct) => PresentWriteAsync(a, ct, accept: false),
                            "refused-original-branch-save", writeTimeout.Token));
                        Assert.Equal(manifest, await File.ReadAllBytesAsync(manifestPath, token));
                        Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath, token));
                        var saved = Assert.IsType<StackVirtualBranchDeltaReview>(await publisher.SaveReviewedOriginalBranchAsync(
                            proof, read.Offer.Original, source, replacement, broker, () => !owner.IsCancellationRequested,
                            (a, ct) => PresentWriteAsync(a, ct, accept: true), "accepted-original-branch-save", writeTimeout.Token));
                        Assert.Equal(branch.Id, saved.BranchId);
                        var cold = new StackEngine(new JsonFileStackProjectStore(projectDir));
                        await cold.OpenProjectAsync(token);
                        var coldBranch = await cold.ObserveBorrowedPersistedSourceAsync(project.ProjectId, branch.Id, seed, token);
                        var coldMain = await cold.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, seed, token);
                        Assert.Equal(replacement, coldBranch.CopyEffectiveFile(sourcePath)?.Content);
                        Assert.Equal(expected, coldMain.CopyEffectiveFile(sourcePath)?.Content);
                        Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath, token));
                        Assert.False(File.Exists(Path.Combine(projectDir, sourcePath)));
                    }
                    finally
                    {
                        try { await approvalOwner.CloseAndDrainAsync(); }
                        finally { await open.Lease.DisposeAsync(); open.Window.Close(); }
                    }
                }
                using (var owner = new CancellationTokenSource())
                {
                    var open = await OpenAsync(owner);
                    try
                    {
                        var stale = await PrepareAsync(open.Lease);
                        await DecideAsync(stale, HomeApprovalChoice.Accept);
                        await stack.OpenProjectAsync(token);
                        await stack.ApplyChangeAsync(project.Id, new(StackMutationKind.Upsert, sourcePath,
                            new(Encoding.UTF8.GetBytes("Replacement bytes must not be returned."))), seed, token);
                        var failure = await Record.ExceptionAsync(async () => Assert.Null(await build.ReadAfterReviewAsync(stale, token)));
                        Assert.True(failure is null or StackFailureException or UnauthorizedAccessException or OperationCanceledException,
                            failure?.ToString());
                        var originalRevocation = stale.Offer.Original.StackSelection.OriginalRevocation;
                        var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        using var observed = originalRevocation.Register(() => withdrawn.TrySetResult());
                        await withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                        Assert.Null(await build.ReadAfterReviewAsync(stale, token));
                    }
                    finally
                    {
                        var close = await Record.ExceptionAsync(() => open.Lease.DisposeAsync().AsTask());
                        Assert.True(close is null || IsExpectedStaleClose(close), close?.ToString());
                        open.Window.Close();
                    }
                }
                return true;
            }, token));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static bool IsExpectedStaleClose(Exception error) => error is AggregateException aggregate
        ? aggregate.InnerExceptions.Any() && aggregate.InnerExceptions.All(IsExpectedStaleClose)
        : error is StackFailureException or UnauthorizedAccessException or OperationCanceledException;

    private static async Task ClickAsync(CuiSceneHost host, StackOwnedReadOnlyScene mount, string action, string label)
    {
        // Await actual rendered bindings/layout; do not substitute a direct Stacks dispatch.
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        Assert.Null(host.LastActionFailure);
        var candidates = host.GetVisualDescendants().OfType<Button>().Where(item => item.IsEffectivelyVisible).ToArray();
        var matchingAction = candidates.Where(item => item.Tag as string == action).ToArray();
        var matchingActionAndLabel = matchingAction.Where(item => Equals(item.Content, label)).ToArray();
        var button = matchingActionAndLabel.Length > 0 ? Assert.Single(matchingActionAndLabel) :
            matchingAction.Length == 1 ? matchingAction[0] :
            Assert.Single(candidates, item => Equals(item.Content, label));
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await host.CaptureOriginalActionSettlement(mount.OriginalShow);
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        Assert.Null(host.LastActionFailure);
    }

    private sealed class ActualFilesReadiness(NativeFilesWorkspaceAuthority authority,
        NativeFilesWorkspace original) : ICuiSceneReadiness
    {
        public async ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            var current = await authority.GetCurrentAsync(original.Configuration.StoreId, token).ConfigureAwait(false);
            return current is not null && current.Actor == original.Actor && ReferenceEquals(current.Provider, original.Provider)
                ? new(CuiSceneAvailabilityState.Ready, "original-files-ready", "Original Files is available.")
                : new(CuiSceneAvailabilityState.Unavailable, "original-files-retired", "Original Files changed.");
        }
    }
}

public sealed class BuildStackVirtualReadTestApp : Avalonia.Application { }
