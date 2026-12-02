using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;

namespace HavenOS.Apps.Canvas.NativeUI.Tests;

/// <summary>Actual native CUI host/catalogue controls with the registered Home and Files owners.
/// These checks do not claim drawing interoperability, installed-app or target-ARM acceptance.</summary>
[Collection("Canvas native UI")]
public sealed class CanvasHostLaunchTests
{
    [Fact]
    public async Task Empty_start_has_real_create_search_and_no_active_editor_or_sample_cards()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var window = await fixture.ShowAsync();
            Assert.True(Find(window, "canvas-launch").IsEffectivelyVisible);
            Assert.False(Find(window, "canvas-active-workspace").IsEffectivelyVisible);
            Assert.Empty(Cards(window));
            Assert.True(Find(window, "canvas-create").IsEffectivelyVisible);
            Assert.True(Find(window, "canvas-search-query").IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CanvasNativeViewport>(), control => control.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), control =>
                control.IsEffectivelyVisible && control.Content is string text && text == "Finish approved request");
            Assert.Empty((await fixture.Workspace.Provider.ListAsync(fixture.Folder, new("", Limit: 100), null, default)).Items);
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Search_uses_persisted_Files_items_and_failed_entry_preserves_the_start_and_revision()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            // Deterministic canonical catalogue fixtures deliberately lack a
            // donor engine payload: opening must fail honestly, never invent one.
            var maths = await fixture.SeedCatalogueArtifactAsync("Maths revision");
            await fixture.SeedCatalogueArtifactAsync("Physics diagrams");
            var before = await fixture.Bridge.OpenAsync(maths);
            var window = await fixture.ShowAsync();
            Assert.Equal(2, Cards(window).Length);
            var retainedActions = CardActions(window);
            Assert.Equal(4, retainedActions.Length);
            Assert.Equal(retainedActions.Length, retainedActions.Distinct<Button>(ReferenceEqualityComparer.Instance).Count());
            var hiddenChoices = retainedActions.Where(button => Equals(button.Content, "Select this Canvas")).ToArray();
            Assert.Equal(2, hiddenChoices.Length);
            Assert.All(hiddenChoices, button => Assert.False(button.IsEffectivelyVisible));
            var search = Assert.IsType<TextBox>(Find(window, "canvas-search-query"));
            search.Text = "Maths";
            Click(Assert.IsType<Button>(Find(window, "canvas-search")));
            await UntilAsync(() =>
            {
                var cards = Cards(window);
                if (cards.Length != 1) return false;
                var name = Assert.IsType<string>(AutomationProperties.GetName(cards[0]));
                return name.Contains("Maths", StringComparison.Ordinal);
            });
            Click(Assert.Single(Cards(window)));
            await UntilAsync(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.Text?.Contains("no Rnote engine state", StringComparison.Ordinal) == true));
            var failure = await fixture.ExpectSingleCommandFailureAsync();
            Assert.Contains("no Rnote engine state", failure.Message, StringComparison.Ordinal);
            Assert.True(Find(window, "canvas-launch").IsEffectivelyVisible);
            Assert.False(Find(window, "canvas-active-workspace").IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CanvasNativeViewport>(), control => control.IsEffectivelyVisible);
            var after = await fixture.Bridge.OpenAsync(maths);
            Assert.Equal(before.CasRevisionId, after.CasRevisionId);
            Assert.Equal(before.Artifact.ArtifactId, after.Artifact.ArtifactId);
            Assert.Equal(CanvasArtifactCodec.Serialize(before.Artifact), CanvasArtifactCodec.Serialize(after.Artifact));
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Invalid_search_keeps_the_previous_real_catalogue_without_mutating_artifacts()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var id = await fixture.SeedCatalogueArtifactAsync("Revision map");
            var before = await fixture.Bridge.OpenAsync(id);
            var window = await fixture.ShowAsync();
            Assert.Single(Cards(window));
            Assert.IsType<TextBox>(Find(window, "canvas-search-query")).Text = new string('x', 257);
            Click(Assert.IsType<Button>(Find(window, "canvas-search")));
            await UntilAsync(() => window.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.Text?.Contains("at most 256 characters", StringComparison.Ordinal) == true));
            var failure = await fixture.ExpectSingleCommandFailureAsync();
            Assert.IsType<ArgumentException>(failure);
            Assert.Single(Cards(window));
            Assert.True(Find(window, "canvas-launch").IsEffectivelyVisible);
            Assert.Equal(before.CasRevisionId, (await fixture.Bridge.OpenAsync(id)).CasRevisionId);
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Embedded_choice_uses_the_current_Canvas_row_and_separates_select_from_create()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var fileId = await fixture.SeedCatalogueArtifactAsync("Board canvas");
            var current = await fixture.Workspace.Provider.GetForOriginalStoreAsync(
                fixture.Workspace.Configuration.StoreId, fileId, default);
            Assert.True(current.IsSuccess);
            var artifact = await fixture.Workspace.Provider.GetArtifactAsync(fileId);
            Assert.True(artifact.IsSuccess);

            using var process = new CancellationTokenSource();
            var owner = fixture.CreateSurface(process.Token);
            Window? window = null;
            try
            {
                var selection = await CanvasEmbeddedArtifactChoiceSession.OpenAsync(
                    owner, CanvasEmbeddedArtifactChoiceMode.SelectExisting, process.Token);
                var shownWindow = new Window { Content = selection.View, Width = 1200, Height = 800 };
                window = shownWindow;
                shownWindow.Show();
                await UntilAsync(() => Find(shownWindow, "canvas-launch").IsEffectivelyVisible);
                Assert.False(Find(shownWindow, "canvas-create").IsEffectivelyVisible);
                var choose = Assert.Single(Cards(shownWindow), button => button.Content is string text && text == "Select this Canvas");
                var retainedActions = CardActions(shownWindow);
                Assert.Equal(2, retainedActions.Length);
                Assert.NotSame(retainedActions[0], retainedActions[1]);
                var hiddenOpen = Assert.Single(retainedActions, button => !Equals(button.Content, "Select this Canvas"));
                Assert.False(hiddenOpen.IsEffectivelyVisible);
                Assert.True(choose.IsEffectivelyVisible);
                Click(choose);
                var target = await selection.Choice;
                var selectedTarget = Assert.IsType<CanvasEmbeddedArtifactTarget>(target);
                Assert.Equal(Guid.Parse(artifact.Value!.ArtifactId), selectedTarget.ArtifactId);
                await owner.LatestOriginalCommand!;
                await selection.RevalidateAsync(selectedTarget);
                await Assert.ThrowsAsync<InvalidOperationException>(() => selection.RevalidateAsync(
                    new(selectedTarget.ArtifactId, Guid.NewGuid())));
            }
            finally
            {
                await owner.CloseAndDrainAsync();
                window?.Close();
            }

            // Genuine prior permission activity reproduces the long Home review history.
            for (var i = 0; i < 6; i++)
                await fixture.SeedCatalogueArtifactAsync("Prior permission " + i);
            var createOwner = fixture.CreateSurface(process.Token);
            Window? createWindow = null;
            try
            {
                var create = await CanvasEmbeddedArtifactChoiceSession.OpenAsync(
                    createOwner, CanvasEmbeddedArtifactChoiceMode.CreateNew, process.Token);
                var shownCreateWindow = new Window { Content = create.View, Width = 1200, Height = 800 };
                createWindow = shownCreateWindow;
                shownCreateWindow.Show();
                await UntilAsync(() => Find(shownCreateWindow, "canvas-launch").IsEffectivelyVisible);
                Assert.True(Find(shownCreateWindow, "canvas-create").IsEffectivelyVisible);
                Assert.False(Find(shownCreateWindow, "canvas-launch-cards").IsEffectivelyVisible);
                Assert.IsType<TextBox>(Find(shownCreateWindow, "canvas-host-new-name")).Text = "Board-created Canvas";
                Click(Assert.IsType<Button>(Find(shownCreateWindow, "canvas-create")));
                await UntilAsync(async () => (await fixture.Permissions.GetSnapshotAsync(cancellationToken: process.Token))
                    .PendingRequests.Count == 1);
                Assert.False(create.Choice.IsCompleted);
                await AcceptAndFinishAsync(shownCreateWindow, fixture.Permissions, process.Token);
                var createdTarget = Assert.IsType<CanvasEmbeddedArtifactTarget>(await create.Choice);
                await createOwner.LatestOriginalCommand!;
                await create.RevalidateAsync(createdTarget, process.Token);
                var registered = await fixture.Workspace.Provider.GetArtifactByOwnerIdentityAsync(
                    "canvas", createdTarget.ArtifactId.ToString("N"), process.Token);
                Assert.True(registered.IsSuccess);
                var currentCreatedItem = await fixture.Workspace.Provider.GetAsync(registered.Value!.FileId, process.Token);
                Assert.True(currentCreatedItem.IsSuccess);
                var createdContent = await fixture.Workspace.Provider.GetCurrentArtifactContentForOriginalStoreAsync(
                    fixture.Workspace.Configuration.StoreId, registered.Value.FileId,
                    currentCreatedItem.Value!.CurrentRevisionId, process.Token);
                Assert.True(createdContent.IsSuccess);
                Assert.Equal(createdTarget.ExpectedRevisionId.ToString("N"), createdContent.Value!.Revision.OwningAppRevisionId);
            }
            finally
            {
                await createOwner.CloseAndDrainAsync();
                createWindow?.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Actual_authored_scene_changes_view_only_on_reported_publication_and_keeps_pending_or_failed_entry_at_start()
    {
        // This exercises the real embedded scene and native controls through a scripted typed
        // result port. It verifies CUI transitions, not Rnote availability or app acceptance.
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            using var stream = typeof(CanvasHostWindow).Assembly.GetManifestResourceStream("HavenOS.Apps.Canvas.UI.CanvasHost.cui")!;
            using var reader = new StreamReader(stream);
            var model = new CuiViewModel();
            foreach (var key in new[] { "CanResume", "CanReturnStart", "CanOpen", "CanWrite", "CanCreate", "CanBrowse", "CanSelect", "CanSearch", "CanNavigate", "HasRetainedCanvas", "HasNoDocuments", "IsStandalone" })
                model.Set(key, true);
            foreach (var key in new[] { "HasNoRetainedCanvas", "HasPendingRequest", "HasMoreDocuments", "CanPage", "CanFinish", "CanSetup", "CanReviewWorkspace", "IsEmbeddedChooser" })
                model.Set(key, false);
            model.Set("Canvases", Array.Empty<object>());
            model.Set("OpenedName", "Revision canvas");
            model.Set("NewName", "Untitled canvas");
            model.Set("SearchQuery", "");
            model.Set("Status", "");
            var outcomes = new SceneOutcomes();
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(model);
            loader.SetActionDispatcher(outcomes);
            loader.SetSurface("Canvas");
            var (root, diagnostics) = loader.LoadMarkup(await reader.ReadToEndAsync(), "CanvasHost.cui");
            Assert.Empty(diagnostics);
            Assert.NotNull(root);
            var window = new Window { Content = root, Width = 1200, Height = 800 };
            loader.WireBindings(root!);
            window.Show();
            try
            {
                foreach (var outcome in new[]
                {
                    new CuiCommandOutcome(false, false, "PendingHomeApproval", null, null),
                    new CuiCommandOutcome(false, false, "NoCanvasSessionPublished", null, null)
                })
                {
                    outcomes.Next = outcome;
                    Click(Assert.IsAssignableFrom<Button>(Find(root!, "canvas-resume")));
                    await loader.WhenActionsIdleAsync();
                    Assert.True(Find(root!, "canvas-launch").IsVisible);
                    Assert.False(Find(root!, "canvas-active-workspace").IsVisible);
                }
                outcomes.Next = new(true, false, "CanvasSessionPublished", null, null);
                Click(Assert.IsAssignableFrom<Button>(Find(root!, "canvas-resume")));
                await loader.WhenActionsIdleAsync();
                Assert.False(Find(root!, "canvas-launch").IsVisible);
                Assert.True(Find(root!, "canvas-active-workspace").IsVisible);
                outcomes.Next = new(true, false, "Completed", null, null);
                Click(Assert.IsAssignableFrom<Button>(Find(root!, "canvas-return-start")));
                await loader.WhenActionsIdleAsync();
                Assert.True(Find(root!, "canvas-launch").IsVisible);
                Assert.False(Find(root!, "canvas-active-workspace").IsVisible);
                Assert.Equal(new[] { "canvas.host.resume", "canvas.host.resume", "canvas.host.resume", "canvas.host.start" }, outcomes.Commands);
            }
            finally
            {
                window.Close();
                loader.Dispose();
                await loader.WhenActionsIdleAsync();
            }
            return true;
        }, CancellationToken.None);
    }

    private sealed class SceneOutcomes : ICuiResultReportingDispatcher
    {
        internal CuiCommandOutcome? Next { get; set; }
        internal List<string> Commands { get; } = [];
        public ValueTask<CuiCommandOutcome> DispatchWithOutcomeAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commands.Add(command);
            var result = Next ?? throw new InvalidOperationException("No typed test outcome was supplied.");
            Next = null;
            return ValueTask.FromResult(result);
        }
        public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        { _ = await DispatchWithOutcomeAsync(command, parameter, cancellationToken); }
    }

    internal static Control Find(Control root, string authoredId) => Assert.Single(AuthoredTree(root),
        control => CuiRuntimeIdentity.GetStableId(control) == "id:" + authoredId);
    private static IEnumerable<Control> AuthoredTree(Control root)
    {
        yield return root;
        var children = root is CuiContainerControl container ? container.AuthoredChildren : root.GetVisualChildren().OfType<Control>();
        foreach (var child in children)
            foreach (var descendant in AuthoredTree(child)) yield return descendant;
    }
    // Repeat retains separate Open and Select actions in each row's native Panel.
    // Active=false hides the counterpart but does not remove it from visual traversal.
    internal static Button[] Cards(Control root) => CardActions(root)
        .Where(button => button.IsEffectivelyVisible).ToArray();
    private static Button[] CardActions(Control root) => Find(root, "canvas-launch-cards")
        .GetVisualDescendants().OfType<Button>().ToArray();
    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Click(Control root, string content) => Click(Assert.Single(root.GetVisualDescendants().OfType<Button>(),
        button => Equals(button.Content, content)));
    internal static async Task UntilAsync(Func<bool> predicate)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            if (predicate()) return;
            await Task.Delay(10);
        }
        Assert.True(predicate());
    }
    private static async Task UntilAsync(Func<Task<bool>> predicate)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            if (await predicate()) return;
            await Task.Delay(10);
        }
        Assert.True(await predicate());
    }
    private static async Task AcceptAndFinishAsync(Window root, HomePermissionTrustService permissions, CancellationToken token)
    {
        await UntilAsync(() => root.GetVisualDescendants().OfType<Button>().Any(button =>
            Equals(button.Content, "Accept once") && button.IsEnabled));
        Click(root, "Accept once");
        for (var attempt = 0; attempt < 300; attempt++)
        {
            if ((await permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests.Count == 0) break;
            await Task.Delay(10);
        }
        await UntilAsync(() => root.GetVisualDescendants().OfType<Button>().Any(button =>
            Equals(button.Content, "Finish approved request") && button.IsEnabled));
        var finish = Assert.IsAssignableFrom<Button>(Find(root, "canvas-finish-request"));
        var review = Find(root, "canvas-home-approvals");
        foreach (var height in new[] { 875d, 550d })
        {
            root.Height = height;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            root.UpdateLayout();
            Assert.True(finish.IsEffectivelyVisible);
            var top = finish.TranslatePoint(default, root)!.Value;
            var bottom = finish.TranslatePoint(new(finish.Bounds.Width, finish.Bounds.Height), root)!.Value;
            Assert.True(top.Y >= 0 && bottom.Y <= root.Bounds.Height + 1);
            Assert.True(top.X >= 0 && bottom.X <= root.Bounds.Width + 1);
            Assert.True(finish.Bounds.Height >= 44);
            var reviewBottom = review.TranslatePoint(new(0, review.Bounds.Height), root)!.Value;
            Assert.True(reviewBottom.Y <= top.Y + 1);
        }
        Assert.Contains(review.GetVisualDescendants().OfType<ScrollViewer>(),
            scroll => scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height);
        Assert.True(finish.Focus());
        root.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        root.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "canvas-launch-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _process = new();
        private HomeNativeWindowsComposition _home = null!;
        private NativeFilesWorkspaceService _files = null!;
        private CanvasHomeWindowFactory _factory = null!;
        internal IServiceProvider Services => _home.Services;
        private CanvasHostWindow? _window;
        private readonly List<Exception> _expectedFailures = [];
        private bool _expectedCloseRefusal;
        internal string HomeStatePath => Path.Combine(_root, "home.json");
        internal void ExpectNormalCloseRefusal(Exception actualFailure)
        {
            var actual = _window?.OriginalCloseTask ?? throw new InvalidOperationException("No original close was issued.");
            Assert.True(actual.IsFaulted);
            Assert.Contains(actual.Exception!.InnerExceptions, cause => ReferenceEquals(cause, actualFailure));
            // The negative test already asserted actual user-close refusal. Attest its same
            // failed receipt ONLY for teardown; never convert it into a successful close.
            _expectedFailures.Add(actualFailure); _expectedCloseRefusal = true;
        }
        internal void ExpectExactFailure(Exception cause) => _expectedFailures.Add(cause);
        internal NativeFilesWorkspace Workspace = null!;
        internal CanvasFilesArtifactBridge Bridge = null!;
        internal HomePermissionTrustService Permissions => _home.Permissions;
        internal HomeResourceOperationBroker Broker => _home.Broker;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal HostedItemId Folder => Workspace.Configuration.AppFolders["canvas"];
        internal CanvasHostSurface CreateSurface(CancellationToken lifetime)
            => _factory.CreateOriginalSurface(lifetime, source => source());
        internal static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            Directory.CreateDirectory(fixture._root);
            try
            {
                fixture._home = new(new FileHomeCoreStateStore(fixture.HomeStatePath),
                    new OperatingSystemPrincipalSource(), new Paths(fixture._root),
                    new("canvas.native.launch." + Guid.NewGuid().ToString("N")), originalActionPolicies: [new CanvasNativeActionPolicies()],
                    configureOriginalStores: identity =>
                    {
                        fixture._files = new(identity.StateStore, identity.Profiles);
                        return new([fixture._files], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceService)] = fixture._files });
                    },
                    configureOriginalResolvers: ownership =>
                    {
                        fixture.Authority = new(fixture._files, ownership.Identity.Profiles, ownership.Ownership);
                        return new([new FilesArtifactResourceResolver(fixture.Authority)], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceAuthority)] = fixture.Authority });
                    });
                await fixture._home.StartOriginalAsync();
                var selected = Path.Combine(fixture._root, "selected-empty-workspace"); Directory.CreateDirectory(selected);
                await fixture._files.ConfigureNewAsync(selected, fixture._home.LocalStoreOwnership, fixture._process.Token);
                fixture.Workspace = await fixture.Authority.GetCurrentAsync(fixture._process.Token)
                    ?? throw new InvalidOperationException("The original Files workspace was not bound.");
                fixture.Bridge = new(fixture._home.Profiles, actor => actor == fixture.Workspace.Actor ? fixture.Workspace.Provider : null,
                    fixture.Workspace.Directories, fixture._home.Resources, () => !fixture._process.IsCancellationRequested,
                    captureOriginalHomeFence: (actor, provider, capability, token) =>
                    {
                        if (actor != fixture.Workspace.Actor || !ReferenceEquals(provider, fixture.Workspace.Provider))
                            throw new UnauthorizedAccessException("The original Canvas catalogue fixture owner changed.");
                        return fixture.Authority.CaptureOriginalCanvasCommitFenceAsync(fixture.Workspace, fixture.Broker, capability,
                            () => !fixture._process.IsCancellationRequested, token);
                    }, originalFilesRoot: fixture.Workspace.Configuration.RootDirectory);
                fixture._factory = new(fixture._home, fixture._files, fixture.Authority, fixture._process.Token);
                return fixture;
            }
            catch (Exception original)
            {
                try { await fixture.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("The original Canvas launch fixture and its cleanup both failed.", original, cleanup); }
                throw;
            }
        }
        internal async Task<HostedItemId> SeedCatalogueArtifactAsync(string name)
        {
            var token = _process.Token;
            var folder = await Workspace.Provider.GetForOriginalStoreAsync(Workspace.Configuration.StoreId, Folder, token);
            Assert.True(folder.IsSuccess);
            var intent = CanvasCreateIntent.Capture(CanvasArtifact.Create(name),
                new(Folder, folder.Value!.CurrentRevisionId) { ExpectedStoreId = Workspace.Configuration.StoreId });
            var request = await Broker.AuthorizeAsync(CanvasCreateIntent.TargetAppId, CanvasCreateIntent.ActionId,
                intent.Scopes, intent.Arguments, "Create disposable Canvas catalogue fixture", null,
                "canvas-native-launch-fixture", token);
            Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
            Assert.True((await Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept, cancellationToken: token)).Succeeded);
            var capability = Assert.IsType<HomeResourceExecutionCapability>(
                await Broker.BeginExecutionCapabilityAsync(request.RequestId, intent.Arguments, token));
            var committed = await new CanvasHomeCreateOperation(Bridge, Broker, _home.Profiles).ExecuteAsync(intent, capability, token);
            Assert.True(Bridge.TryGetOriginalCommit(capability, out var acknowledged));
            Assert.Equal(committed.FileId, acknowledged!.FileId);
            Assert.Equal(committed.FilesRevision.Id, acknowledged.Revision.Id);
            Assert.True((await Broker.CompleteExecutionAsync(capability, new(HomePermissionRequestState.Succeeded,
                "CANVAS_CATALOGUE_FIXTURE_CREATED", "Disposable Canvas catalogue fixture committed.",
                [new("files.item", committed.FileId.ToString())]), token)).Succeeded);
            var reopened = await Bridge.OpenAsync(committed.FileId, Workspace.Configuration.StoreId, token);
            Assert.Equal(committed.FilesRevision.Id, reopened.CasRevisionId);
            Assert.Equal(CanvasArtifactCodec.Serialize(committed.Artifact), CanvasArtifactCodec.Serialize(reopened.Artifact));
            return committed.FileId;
        }
        internal async Task<CanvasHostWindow> ShowAsync()
        {
            _window = _factory.CreateOriginalWindow();
            _window.Show(); await _window.Initialization;
            _window.UpdateLayout();
            return _window;
        }
        internal async Task<Exception> ExpectSingleCommandFailureAsync()
        {
            var actual = _window?.LatestOriginalCommand ?? throw new InvalidOperationException("No actual command task was issued.");
            Assert.NotNull(await Record.ExceptionAsync(() => actual)); Assert.True(actual.IsFaulted);
            var cause = Assert.Single(ActualLeaves(actual, _window!.ObserveOwnedFailureCauses));
            _expectedFailures.Add(cause); return cause;
        }
        internal static IReadOnlyList<Exception> ActualLeaves(Task actual,
            Func<Exception, IReadOnlyList<Exception>?> ownedCauses)
        {
            var wrapper = actual.Exception ?? throw new InvalidOperationException("No actual fault wrapper was retained.");
            var pending = new Stack<Exception>(wrapper.InnerExceptions);
            var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            var leaves = new List<Exception>();
            while (pending.Count != 0)
            {
                var current = pending.Pop(); if (!seen.Add(current)) continue;
                if (seen.Count > 4096) throw new InvalidOperationException("Canvas test receipt exceeded bounded inspection.");
                if (ownedCauses(current) is { Count: > 0 } direct)
                    foreach (var child in direct) pending.Push(child);
                else leaves.Add(current); // every unknown/foreign aggregate remains opaque
            }
            return leaves;
        }
        internal static bool ContainsOnlyAttestedCauses(Task actual, IReadOnlyList<Exception> expected,
            Func<Exception, IReadOnlyList<Exception>?> ownedCauses)
        {
            var wrapper = actual.Exception;
            if (!actual.IsFaulted || wrapper is null || wrapper.InnerExceptions.Count == 0) return false;
            var pending = new Stack<Exception>(wrapper.InnerExceptions);
            var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            while (pending.Count != 0)
            {
                var current = pending.Pop(); if (!seen.Add(current)) continue;
                if (seen.Count > 4096) return false;
                if (expected.Any(cause => ReferenceEquals(cause, current))) continue;
                if (ownedCauses(current) is not { Count: > 0 } direct) return false;
                foreach (var child in direct) pending.Push(child);
            }
            return seen.Count != 0;
        }
        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            if (_window is not null)
            {
                var actual = _window.CloseAndDrainAsync();
                try { await actual; }
                catch (Exception error)
                {
                    if (!ContainsOnlyAttestedCauses(actual, _expectedFailures, _window.ObserveOwnedFailureCauses))
                        failures.Add((Exception?)actual.Exception ?? error);
                }
                try
                {
                    if (_window.IsVisible) _window.Close();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                }
                catch (Exception error) { failures.Add(error); }
                if (_window.IsVisible)
                {
                    if (!_expectedCloseRefusal) failures.Add(new InvalidOperationException("Canvas normal close was unexpectedly refused."));
                    // Negative-test/resource teardown ONLY, after the actual original drain is
                    // terminal and the test has asserted refusal. Never a normal-close witness.
                    try { _window.PlatformImpl?.Dispose(); }
                    catch (Exception error) { failures.Add(error); }
                }
            }
            try { _process.Cancel(); }
            catch (Exception error) { failures.Add(error); }
            Task? homeClose = null;
            try { if (_home is not null) { homeClose = _home.CloseAndDrainAsync(); await homeClose; } }
            catch (Exception error) { failures.Add((Exception?)homeClose?.Exception ?? error); }
            try { _process.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException("Canvas test and independent teardown failures.", failures);
        }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root; public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser"); public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs"); public string LegacyStatePath => Path.Combine(root, "legacy");
    }
}
