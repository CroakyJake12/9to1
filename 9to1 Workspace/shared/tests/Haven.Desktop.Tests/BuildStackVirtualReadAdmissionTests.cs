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
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Infrastructure.Native.Linux;
using HavenOS.Apps.Browse;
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
    public Task Original_virtual_Stack_file_requires_individual_Home_READ_and_refuses_denied_revoked_or_stale_offers()
        => ExerciseOriginalFlowAsync(exerciseRoutedSave: false);

    [LinuxFact]
    public Task Actual_owned_branch_source_in_Build_accepts_native_text_and_saves_only_after_separate_Home_review()
        => ExerciseOriginalFlowAsync(exerciseRoutedSave: true);

    private static async Task ExerciseOriginalFlowAsync(bool exerciseRoutedSave)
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
            // Borrow the same real Haven shell/template as the native inline-approval suite.
            // Its data directory is independently isolated by the launcher/TestAppBuilder.
            await using var native = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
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
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal(CuiSceneAvailabilityState.Ready, (await mount.OriginalShow).State);
                    var host = Assert.IsType<CuiSceneHost>(Assert.IsType<CakeOS.Cui.Runtime.CuiMaterialBorder>(mount.View).Child);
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

                if (!exerciseRoutedSave)
                {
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
                            var host = Assert.IsType<CuiSceneHost>(Assert.IsType<CakeOS.Cui.Runtime.CuiMaterialBorder>(open.Mount.View).Child);
                            await ClickAsync(host, open.Mount, "SelectDomain", $"Branch · {branchName} ↑");
                            Assert.False(main.Offer.Original.StackSelection.IsStillSelectedForInitialPublication());
                            await build.WithdrawUnclaimedAsync(main);
                            Assert.Equal(HomePermissionRequestState.Cancelled,
                                (await trust.GetAuthorizationAsync(main.Review.RequestId, token)).State);
                            Assert.Null(await build.ReadAfterReviewAsync(main, token));
                            var branchFile = Assert.Single(host.GetVisualDescendants().OfType<Button>(), button =>
                                button.IsEffectivelyVisible && Equals(button.Tag, "SelectFile") && IsBranchFileLabel(button.Content, sourcePath));
                            await ClickAsync(host, open.Mount, "SelectFile", Assert.IsType<string>(branchFile.Content));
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

                }
                if (exerciseRoutedSave)
                {
                    // Drive the actual Stacks→Build route, native text field and branch Save
                    // button. Only the navigation host is miniature; resource sessions and Home
                    // decisions use the real compiled CUI owner on the disposable Files graph.
                    using (var owner = CancellationTokenSource.CreateLinkedTokenSource(token))
                    using (var routeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    using (var theme = new CuiThemePreferenceContext(new StacksFixtureTheme()))
                    {
                        routeTimeout.CancelAfter(TimeSpan.FromSeconds(35));
                        var current = routeTimeout.Token;
                        var approvals = new HomeNativeApprovalWindowOwner(approvalRuntime, profiles, trust);
                        var shell = new Window { Width = 1280, Height = 820 };
                        shell.Show();
                        shell.UpdateLayout();
                        Dispatcher.UIThread.RunJobs();
                        shell.UpdateLayout();
                        var tickets = new Queue<(BrowseNavigationIntent Intent, Task Original, TaskCompletionSource Complete)>();
                        var originalTasks = new List<Task>();
                        var sessions = new List<IBrowseNativeAppContentSession>();
                        var writeChoice = "Decline";
                        var reviews = 0;
                        async Task PresentAsync(string requestId, string choice, CancellationToken ct, bool write = false)
                        {
                            var pending = await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
                            {
                                var overlay = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(shell));
                                var shown = approvals.PresentInlineOriginalAsync(shell, requestId, ct);
                                Button? decision = null;
                                await WaitForAsync(() =>
                                {
                                    var surface = overlay.Children.SelectMany(child => child.GetVisualDescendants())
                                        .OfType<HomeApprovalCuiSurface>().SingleOrDefault();
                                    decision = surface?.GetVisualDescendants().OfType<Button>()
                                        .SingleOrDefault(button => button.IsEffectivelyVisible && Equals(button.Content, choice));
                                    if (write && decision is not null)
                                    {
                                        var labels = surface!.GetVisualDescendants().OfType<TextBlock>()
                                            .Where(item => item.IsEffectivelyVisible).Select(item => item.Text).ToArray();
                                        Assert.Contains("Save branch edit?", labels);
                                        Assert.Contains("Save this file to its branch", labels);
                                        Assert.Contains($"Save the reviewed working change to {sourcePath} in {branchName}.", labels);
                                        Assert.DoesNotContain("files.stacks.branch-working-edit", labels);
                                    }
                                    return decision is not null;
                                }, ct);
                                Assert.IsType<Button>(decision).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                await shown;
                            });
                            await pending.ConfigureAwait(false);
                        }
                        var stacksContent = new StacksBuildContentBinding(workspace.Actor, new ActualFilesReadiness(authority, workspace),
                            theme, owner.Token, () => !owner.IsCancellationRequested,
                            (intent, settle) =>
                            {
                                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                tickets.Enqueue((intent, settle, completion));
                                return completion.Task;
                            }, originalTasks.Add, build, (id, _, ct) => PresentAsync(id, "Accept once", ct),
                            graph.GetRequiredService<HomeResourceOperationBroker>(), (id, ct) =>
                            {
                                reviews++;
                                return PresentAsync(id, writeChoice, ct, write: true);
                            });
                        var factory = stacksContent.Alongside(new UnexpectedFallback());
                        var filesRequest = new BrowseAppContentRequest(Guid.NewGuid(), AppContentAddress.Parse("9to1://files"),
                            workspace.Actor.ProfileId, BrowserTabPrivacy.Standard);
                        var origin = stacksContent.ForFilesTab(filesRequest, browser, workspace.Actor);
                        var page = await browser.ListAsync(workspace.Actor, root.Value, token: current,
                            expectedStoreId: workspace.Configuration.StoreId);
                        var row = Assert.Single(page.Items, item => item.Id == folder);

                        async Task<(IBrowseNativeAppContentSession Session, Guid TabId)> MountQueuedAsync(Guid originalTab)
                        {
                            await WaitForAsync(() => tickets.Count != 0, current);
                            var ticket = tickets.Dequeue();
                            Assert.Equal(originalTab, ticket.Intent.SourceTabId);
                            Assert.True(ticket.Intent.OpenInNewTab);
                            await ticket.Original.WaitAsync(current);
                            var request = filesRequest with { TabId = Guid.NewGuid(), Address = ticket.Intent.Address };
                            var mounted = Assert.IsAssignableFrom<IBrowseNativeAppContentSession>(factory.CreateSession(request));
                            sessions.Add(mounted);
                            try
                            {
                                await mounted.InitializeAsync(current);
                                shell.Content = mounted.OriginalNativeView;
                                shell.UpdateLayout();
                                ticket.Complete.TrySetResult();
                                return (mounted, request.TabId);
                            }
                            catch (Exception failure) { ticket.Complete.TrySetException(failure); throw; }
                        }

                        async Task<Button> ButtonAsync(string label, string? actionTag = null)
                        {
                            Button? result = null;
                            await WaitForAsync(() =>
                            {
                                shell.UpdateLayout();
                                var matches = shell.GetVisualDescendants().OfType<Button>().Where(button =>
                                    button.IsEffectivelyVisible && Equals(button.Content, label) && button.IsEnabled).ToArray();
                                if (actionTag is not null && matches.Length > 1)
                                    matches = matches.Where(button => Equals(button.Tag, actionTag)).ToArray();
                                result = matches.SingleOrDefault();
                                return result is not null;
                            }, current);
                            return Assert.IsType<Button>(result);
                        }

                        async Task ClickLabelAsync(string label, string? actionTag = null)
                            => (await ButtonAsync(label, actionTag)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                        Exception? routeFailure = null;
                        try
                        {
                            Assert.True(await origin.OpenOriginalAsync(page, row, workspace.Actor, () => true, Task.CompletedTask, current));
                            var stacksTab = await MountQueuedAsync(filesRequest.TabId);
                            async Task SettleStacksClickAsync()
                            {
                                await stacksContent.CaptureOriginalStacksActions(stacksTab.Session).WaitAsync(current);
                                var originalScene = Assert.IsType<CuiSceneHost>(
                                    Assert.IsType<CakeOS.Cui.Runtime.CuiMaterialBorder>(stacksTab.Session.OriginalNativeView).Child);
                                await Dispatcher.UIThread.InvokeAsync(originalScene.UpdateLayout, DispatcherPriority.Background);
                                Assert.Null(originalScene.LastActionFailure);
                            }

                            await ClickLabelAsync(projectName, "OpenProject");
                            await SettleStacksClickAsync();
                            await ClickLabelAsync($"Branch · {branchName} ↑", "SelectDomain");
                            await SettleStacksClickAsync();
                            Button? selectedFile = null;
                            await WaitForAsync(() =>
                            {
                                shell.UpdateLayout();
                                selectedFile = shell.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.IsEffectivelyVisible &&
                                    button.IsEnabled && Equals(button.Tag, "SelectFile") && IsBranchFileLabel(button.Content, sourcePath));
                                return selectedFile is not null;
                            }, current);
                            Assert.IsType<Button>(selectedFile).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await SettleStacksClickAsync();
                            await ClickLabelAsync("Open in Build");
                            var (buildTab, _) = await MountQueuedAsync(stacksTab.TabId);
                            await ClickLabelAsync("Edit branch file");
                            var untouchedBytes = Encoding.UTF8.GetString(branchBytes);
                            TextBox? editor = null;
                            await WaitForAsync(() => (editor = shell.GetVisualDescendants().OfType<TextBox>()
                                .SingleOrDefault(item => item.IsEffectivelyVisible && item.Text == untouchedBytes)) is not null, current);
                            var text = Assert.IsType<TextBox>(editor);
                            Assert.True(text.Focus());
                            text.SelectAll();
                            const string replacement = "Routed one-file Stacks branch working edit.";
                            shell.KeyTextInput(replacement);
                            await WaitForAsync(() => text.Text == replacement, current);
                            Assert.False(await buildTab.TryPrepareToCloseAsync(current));
                            Assert.Equal(manifest, await File.ReadAllBytesAsync(manifestPath, current));

                            await ClickLabelAsync("Save branch edit");
                            await WaitForAsync(() => reviews == 1 && shell.GetVisualDescendants().OfType<TextBlock>()
                                .Any(item => item.IsEffectivelyVisible && item.Text == "Not saved. Your draft is still here."), current);
                            Assert.Equal(replacement, text.Text);
                            Assert.Equal(manifest, await File.ReadAllBytesAsync(manifestPath, current));
                            Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath, current));
                            writeChoice = "Accept once";
                            await ClickLabelAsync("Save branch edit");
                            await WaitForAsync(() => reviews == 2 && shell.GetVisualDescendants().OfType<TextBlock>()
                                .Any(item => item.IsEffectivelyVisible && item.Text == "Saved to this branch. Reopen the project in Stacks to see the new working change."), current);
                            Assert.True(await buildTab.TryPrepareToCloseAsync(current));

                            var cold = new StackEngine(new JsonFileStackProjectStore(projectDir));
                            await cold.OpenProjectAsync(current);
                            var branchRead = await cold.ObserveBorrowedPersistedSourceAsync(project.ProjectId, branch.Id, seed, current);
                            var mainRead = await cold.ObserveBorrowedPersistedSourceAsync(project.ProjectId, project.Id, seed, current);
                            Assert.Equal(Encoding.UTF8.GetBytes(replacement), branchRead.CopyEffectiveFile(sourcePath)?.Content);
                            Assert.Equal(expected, mainRead.CopyEffectiveFile(sourcePath)?.Content);
                            Assert.Equal(roots, await File.ReadAllBytesAsync(rootsPath, current));
                            Assert.False(File.Exists(Path.Combine(projectDir, sourcePath)));
                        }
                        catch (Exception failure)
                        {
                            routeFailure = failure;
                            throw;
                        }
                        finally
                        {
                            try
                            {
                                while (tickets.TryDequeue(out var abandoned)) abandoned.Complete.TrySetResult();
                                var closures = sessions.AsEnumerable().Reverse().Select(session => session.CloseAndDrainAsync()).ToArray();
                                await Task.WhenAll(closures.Append(approvals.CloseAndDrainAsync()).Concat(originalTasks));
                            }
                            catch (Exception cleanupFailure) when (routeFailure is not null)
                            {
                                throw new AggregateException("The native route and its cleanup both failed.", routeFailure, cleanupFailure);
                            }
                            finally { shell.Close(); }
                        }
                    }
                }
                if (!exerciseRoutedSave)
                {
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
                }
                return true;
            }, token));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static bool IsBranchFileLabel(object? content, string sourcePath) =>
        Equals(content, sourcePath + " · added") || Equals(content, sourcePath + " · owned change");

    private static async Task WaitForAsync(Func<bool> ready, CancellationToken token)
    {
        while (!ready()) { token.ThrowIfCancellationRequested(); await Task.Delay(15, token); }
    }

    private sealed class UnexpectedFallback : IBrowseAppContentFactory
    {
        public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request) =>
            throw new InvalidOperationException("The original Stacks/Build navigation unexpectedly used a fallback.");
    }

    private sealed class StacksFixtureTheme : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new("Professional", 1, "private-stacks-fixture", false,
            CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed { add { } remove { } }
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
