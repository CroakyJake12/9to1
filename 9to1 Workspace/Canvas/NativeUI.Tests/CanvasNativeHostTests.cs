using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HavenOS.Apps.Canvas.NativeUI.Tests;

[Collection("Canvas native UI")]
public sealed class CanvasNativeHostTests
{
    [Fact]
    public async Task Actual_native_host_creates_then_draws_only_after_each_real_Home_approval()
    {
        await RunOriginalHostAsync(async fixture =>
        {
            var ct = CancellationToken.None;
            var window = fixture.Window;
            var workspace = fixture.Workspace;
            var folderId = workspace.Configuration.AppFolders["canvas"];
            var profiles = fixture.Home.Profiles;
            var permissions = fixture.Home.Permissions;
            var resources = fixture.Home.Resources;
            await window.Initialization;
            Click(window, "Create canvas");
            await Until(async () => (await permissions.GetSnapshotAsync(cancellationToken: ct)).PendingRequests.Count == 1);
            Assert.Empty((await workspace.Provider.ListAsync(folderId, new("", Limit: 100), null, ct)).Items);
            await AcceptAndFinishOriginalAsync(window, permissions, ct);
            await Until(() => Task.FromResult(window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>().Any()));
            var surface = Assert.Single(window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>());
            var item = Assert.Single((await workspace.Provider.ListAsync(folderId, new("", Limit: 100), null, ct)).Items);
            var bridge = new CanvasFilesArtifactBridge(profiles, actor => actor == workspace.Actor ? workspace.Provider : null,
                workspace.Directories, resources, () => false);
            var initial = await bridge.OpenAsync(item.Id, workspace.Configuration.StoreId, ct);
            Assert.Empty(initial.Artifact.Pages[0].Strokes);
            Assert.True(Button(surface, "Red").IsEffectivelyVisible);
            Click(surface, "Red");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var viewport = Assert.Single(surface.GetVisualDescendants().OfType<CanvasNativeViewport>());
            Assert.True(viewport.ZoomAt(1.2, new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2)));
            Assert.True(viewport.PanBy(new Vector(12, 8)));
            var priorPresentation = surface.CapturePresentationState();
            Assert.NotNull(priorPresentation);
            var (start, end) = VisibleInkPoints(window, viewport);
            IPointer? pressedPointer = null;
            EventHandler<PointerPressedEventArgs> observePress = (_, args) => pressedPointer = args.Pointer;
            viewport.AddHandler(InputElement.PointerPressedEvent, observePress, RoutingStrategies.Bubble, handledEventsToo: true);
            try
            {
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                Assert.NotNull(pressedPointer);
                Assert.Same(viewport, pressedPointer!.Captured);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Assert.Null(pressedPointer.Captured);
            }
            finally { viewport.RemoveHandler(InputElement.PointerPressedEvent, observePress); }
            await Until(async () => (await permissions.GetSnapshotAsync(cancellationToken: ct)).PendingRequests.Count == 1);
            Assert.Equal(initial.CasRevisionId, (await bridge.OpenAsync(item.Id, workspace.Configuration.StoreId, ct)).CasRevisionId);
            await AcceptAndFinishOriginalAsync(window, permissions, ct);
            await Until(async () => (await bridge.OpenAsync(item.Id, workspace.Configuration.StoreId, ct)).Artifact.Pages[0].Strokes.Count == 1);
            var committed = await bridge.OpenAsync(item.Id, workspace.Configuration.StoreId, ct);
            var stroke = Assert.Single(committed.Artifact.Pages[0].Strokes);
            Assert.Equal("#FFFF0000", stroke.ResolvedBrushProperties.Color);
            Assert.All(stroke.Samples, sample => Assert.Equal(0.5, sample.Pressure));
            Assert.Equal(initial.Artifact.ArtifactId, committed.Artifact.ArtifactId);
            Assert.NotEqual(initial.CasRevisionId, committed.CasRevisionId);
            await Until(() => Task.FromResult(window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>().Any(value => !ReferenceEquals(value, surface))));
            var replacement = Assert.Single(window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>());
            Assert.NotSame(surface, replacement);
            Assert.Equal(priorPresentation, replacement.CapturePresentationState());
            Assert.Contains((await permissions.GetSnapshotAsync(cancellationToken: ct)).RecentAuditEvents,
                audit => audit.ResultCode == "CANVAS_COMMITTED" && audit.AffectedObjects.Any(value => value.ObjectId == item.Id.ToString()));
        });
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_host_retries_only_negative_audit_after_claim_or_admission_storage_failure(bool beginFailure)
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            var ct = CancellationToken.None;
            var root = Path.Combine(Path.GetTempPath(), "canvas-native-host-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var home = new RejectionFaultStore(new FileHomeCoreStateStore(Path.Combine(root, "home.json")));
                var profiles = new HomeLocalProfileIdentity(home, new OperatingSystemPrincipalSource());
                var files = new NativeFilesWorkspaceService(home, profiles);
                var permissions = new HomePermissionTrustService(home, new CanvasNativeActionPolicies().TryGet);
                var ownership = new HomeLocalStoreOwnership(home, profiles, new HomeLocalStoreEvidenceRegistry([files]), permissions);
                var authority = new NativeFilesWorkspaceAuthority(files, profiles, new HomeResourceStoreOwnershipAuthority(ownership, profiles));
                var chosen = Path.Combine(root, "selected-empty-workspace"); Directory.CreateDirectory(chosen);
                await files.ConfigureNewAsync(chosen, ownership, ct);
                var workspace = (await authority.GetCurrentAsync(ct))!;
                var resources = new ResourceAuthorizationService(profiles, [new FilesArtifactResourceResolver(async (actor, token) =>
                { home.CheckClaim(); var current = await authority.GetCurrentAsync(token); return current?.Actor == actor ? current.Provider : null; },
                async (actor, app, token) =>
                { var current = await authority.GetCurrentAsync(token); return current?.Actor == actor && current.Configuration.AppFolders.TryGetValue(app, out var folder) ? folder : null; })]);
                var broker = new HomeResourceOperationBroker(resources, permissions);
                await using var runtime = new HomeCoreRuntime([new HomeCoreStateService(home), new HomePermissionsCoreService(permissions, profiles)]);
                var services = new ServiceCollection();
                services.AddSingleton(runtime); services.AddSingleton(profiles); services.AddSingleton<IAuthenticatedResourceActorSource>(profiles);
                services.AddSingleton(files); services.AddSingleton(authority); services.AddSingleton(resources); services.AddSingleton(broker);
                services.AddSingleton(permissions); services.AddSingleton(ownership);
                await using var provider = services.BuildServiceProvider();
                var folderId = workspace.Configuration.AppFolders["canvas"];
                var window = new CanvasHostWindow(provider); window.Show();
                try
                {
                    await window.Initialization;
                    Click(window, "Create canvas");
                    await Until(async () => (await permissions.GetSnapshotAsync(cancellationToken: ct)).PendingRequests.Count == 1);
                    Assert.Empty((await workspace.Provider.ListAsync(folderId, new("", Limit: 100), null, ct)).Items);
                    await Until(() => Task.FromResult(Button(window, "Accept once").IsEnabled));
                    Click(window, "Accept once");
                    await Until(async () => (await permissions.GetSnapshotAsync(cancellationToken: ct)).PendingRequests.Count == 0);
                    home.Arm(beginFailure);
                    Click(window, "Finish approved request");
                    await Until(() => Task.FromResult(home.RejectionFailures == 2 && Button(window, "Finish approved request").IsEnabled));
                    Assert.Empty((await workspace.Provider.ListAsync(folderId, new("", Limit: 100), null, ct)).Items);
                    Assert.Contains((await permissions.GetSnapshotAsync(cancellationToken: ct)).RecentAuditEvents, audit => audit.ResultCode == "HOME_EXECUTION_STARTED");
                    Click(window, "Finish approved request");
                    await Until(() => Task.FromResult(!Button(window, "Finish approved request").IsEnabled && Button(window, "Create canvas").IsEnabled));
                    Assert.Empty((await workspace.Provider.ListAsync(folderId, new("", Limit: 100), null, ct)).Items);
                    Assert.Contains((await permissions.GetSnapshotAsync(cancellationToken: ct)).RecentAuditEvents,
                        audit => audit.ResultCode == (beginFailure ? "HOME_RESOURCE_BEGIN_REJECTED" : "HOME_RESOURCE_CLAIM_REJECTED") && audit.RequestState == HomePermissionRequestState.Failed);
                    Assert.Equal(1, home.Admissions);
                    Assert.Equal(beginFailure ? 0 : 1, home.ClaimFailures);
                }
                finally { window.Close(); }
            }
            finally { Directory.Delete(root, true); }
            return true;
        }, CancellationToken.None);
    }

    private static async Task RunOriginalHostAsync(Func<OriginalFixture, Task> body)
    {
        var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        try
        {
            await native.Dispatch<bool>(async () =>
            {
                var fixture = await OriginalFixture.CreateAsync();
                try { await body(fixture); }
                catch (Exception original)
                {
                    try { await fixture.DisposeAsync(); }
                    catch (Exception cleanup)
                    { throw new AggregateException("The original Canvas host test and its owners both failed.", original, cleanup); }
                    throw;
                }
                await fixture.DisposeAsync(); return true;
            }, CancellationToken.None);
        }
        catch (Exception original)
        {
            try { await native.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("The original Canvas host test and its dispatcher cleanup both failed.", original, cleanup); }
            throw;
        }
        await native.DisposeAsync();
    }

    private static async Task AcceptAndFinishOriginalAsync(CanvasHostWindow window,
        HomePermissionTrustService permissions, CancellationToken token)
    {
        var previous = window.LatestOriginalCommand;
        await AcceptAndFinish(window, permissions, token);
        await Until(() => Task.FromResult(window.LatestOriginalCommand is not null &&
            !ReferenceEquals(previous, window.LatestOriginalCommand)));
        // A surface can already be retained while the authored Finish action is still
        // publishing its ShowWorkspace result. Join the actual owner before input.
        var actual = window.LatestOriginalCommand!;
        await actual;
        Assert.True(actual.IsCompletedSuccessfully);
        await Until(() =>
        {
            window.UpdateLayout();
            return Task.FromResult(CanvasHostLaunchTests.Find(window, "canvas-active-workspace").IsEffectivelyVisible &&
                !CanvasHostLaunchTests.Find(window, "canvas-launch").IsEffectivelyVisible);
        });
    }

    private static (Point Start, Point End) VisibleInkPoints(CanvasHostWindow window, CanvasNativeViewport viewport)
    {
        Assert.True(viewport.IsEffectivelyVisible);
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var client = new Rect(window.ClientSize);
        // The authored tool/options surface overlays the drawing. A geometric midpoint
        // is not a native input target. Select only a currently mapped, unobstructed
        // short segment; no control is hidden, moved or made artificially interactive.
        double[] fractions = [0.5, 0.25, 0.75, 0.125, 0.875];
        foreach (var y in fractions)
        foreach (var x in fractions)
        {
            var localStart = new Point(viewport.Bounds.Width * x, viewport.Bounds.Height * y);
            var localEnd = localStart + new Vector(15, 15);
            var localMiddle = localStart + new Vector(7.5, 7.5);
            if (viewport.ToDocumentPoint(localStart) is null || viewport.ToDocumentPoint(localMiddle) is null ||
                viewport.ToDocumentPoint(localEnd) is null) continue;
            if (viewport.TranslatePoint(localStart, window) is not { } start ||
                viewport.TranslatePoint(localMiddle, window) is not { } middle ||
                viewport.TranslatePoint(localEnd, window) is not { } end ||
                !client.Contains(start) || !client.Contains(middle) || !client.Contains(end)) continue;
            if (HitsViewport(start) && HitsViewport(middle) && HitsViewport(end)) return (start, end);
        }
        var center = viewport.TranslatePoint(new(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), window);
        var covering = center is { } point ? window.InputHitTest(point)?.GetType().Name : "detached";
        throw new InvalidOperationException($"The actual Canvas has no mapped, unobstructed native ink segment. Viewport={viewport.Bounds}; client={client}; center hit={covering}.");

        bool HitsViewport(Point point)
        {
            var hit = window.InputHitTest(point) as Visual;
            return ReferenceEquals(hit, viewport) || hit?.GetVisualAncestors().Contains(viewport) == true;
        }
    }

    private sealed class OriginalFixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "canvas-original-native-host-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _process = new();
        internal HomeNativeWindowsComposition Home = null!;
        internal NativeFilesWorkspaceService Files = null!;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal CanvasHostWindow Window = null!;

        internal static async Task<OriginalFixture> CreateAsync()
        {
            var fixture = new OriginalFixture();
            try
            {
                fixture.Home = new(new FileHomeCoreStateStore(Path.Combine(fixture._root, "Home", "home.json")),
                    new OperatingSystemPrincipalSource(), new Paths(fixture._root),
                    new("canvas.native.host." + Guid.NewGuid().ToString("N")), originalActionPolicies: [new CanvasNativeActionPolicies()],
                    configureOriginalStores: identity =>
                    {
                        fixture.Files = new(identity.StateStore, identity.Profiles);
                        return new([fixture.Files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = fixture.Files });
                    },
                    configureOriginalResolvers: ownership =>
                    {
                        fixture.Authority = new(fixture.Files, ownership.Identity.Profiles, ownership.Ownership);
                        return new([new FilesArtifactResourceResolver(fixture.Authority)],
                            new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceAuthority)] = fixture.Authority });
                    });
                await fixture.Home.StartOriginalAsync();
                var selected = Path.Combine(fixture._root, "selected-empty-workspace"); Directory.CreateDirectory(selected);
                await fixture.Files.ConfigureNewAsync(selected, fixture.Home.LocalStoreOwnership, fixture._process.Token);
                fixture.Workspace = await fixture.Authority.GetCurrentAsync(fixture._process.Token)
                    ?? throw new InvalidOperationException("The original Files workspace was not bound.");
                var factory = new CanvasHomeWindowFactory(fixture.Home, fixture.Files, fixture.Authority, fixture._process.Token);
                fixture.Window = factory.CreateOriginalWindow();
                fixture.Window.Show(); await fixture.Window.Initialization;
                fixture.Window.UpdateLayout();
                return fixture;
            }
            catch (Exception original)
            {
                try { await fixture.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("The original Canvas host fixture and its cleanup both failed.", original, cleanup); }
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            if (Window is not null)
            {
                Task? close = null;
                try { close = Window.CloseAndDrainAsync(); await close; }
                catch (Exception error) { errors.Add((Exception?)close?.Exception ?? error); }
                try
                {
                    Window.Close(); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    if (Window.IsVisible)
                    {
                        errors.Add(new InvalidOperationException("The original Canvas host refused normal close."));
                        // Release a failed test's native window only after its actual drain is terminal.
                        // The retained close error still fails this fixture; this is not a close receipt.
                        if (close is { IsCompleted: true }) Window.PlatformImpl?.Dispose();
                    }
                }
                catch (Exception error) { errors.Add(error); }
            }
            try { _process.Cancel(); } catch (Exception error) { errors.Add(error); }
            Task? homeClose = null;
            try { if (Home is not null) { homeClose = Home.CloseAndDrainAsync(); await homeClose; } }
            catch (Exception error) { errors.Add((Exception?)homeClose?.Exception ?? error); }
            try { _process.Dispose(); } catch (Exception error) { errors.Add(error); }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException("The original Canvas host fixture owners did not drain.", errors);
        }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root; public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser"); public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs"); public string LegacyStatePath => Path.Combine(root, "legacy");
    }

    private sealed class RejectionFaultStore(FileHomeCoreStateStore inner) : IHomeCoreStateStore
    {
        private bool _armed, _beginFailure, _claimPending;
        public int Admissions { get; private set; }
        public int ClaimFailures { get; private set; }
        public int RejectionFailures { get; private set; }
        public void Arm(bool beginFailure) { _armed = true; _beginFailure = beginFailure; }
        public void CheckClaim()
        {
            if (!_claimPending) return;
            _claimPending = false; ClaimFailures++;
            throw new IOException("Actual claim authority resolver fault.");
        }
        public Task<HomeStateReadResult> ReadAsync(CancellationToken ct = default) => inner.ReadAsync(ct);
        public async Task<HomeStateWriteResult> WriteAsync(HomeCoreStateRecord record, long revision, CancellationToken ct = default)
        {
            var payload = _armed && record.RecordType == "home.permissions-trust"
                ? record.Payload.GetProperty("Requests").EnumerateArray().Last().GetProperty("ResultCode").GetString() ?? ""
                : "";
            if (_armed && record.RecordType == "home.permissions-trust")
            {
                if (payload.Contains("HOME_RESOURCE_BEGIN_REJECTED") || payload.Contains("HOME_RESOURCE_CLAIM_REJECTED"))
                {
                    if (RejectionFailures < 2) { RejectionFailures++; throw new IOException("Actual negative audit persistence fault."); }
                }
                else if (Admissions == 0 && payload.Contains("HOME_EXECUTION_STARTED"))
                {
                    var result = await inner.WriteAsync(record, revision, ct); Admissions++;
                    if (_beginFailure) throw new IOException("Actual admission publication followed by storage fault.");
                    _claimPending = true; return result;
                }
            }
            return await inner.WriteAsync(record, revision, ct);
        }
        public Task<HomeStateWriteResult> WriteGuardedAsync(HomeCoreStateRecord record, long revision,
            AuthenticatedResourceActor actor, IHomeStateCommitActorGuard guard, CancellationToken ct = default) =>
            inner.WriteGuardedAsync(record, revision, actor, guard, ct);
    }

    private static Button Button(Control root, string text) => Assert.Single(root.GetVisualDescendants().OfType<Button>(), value => Equals(value.Content, text));
    private static void Click(Control root, string text)
    { root.UpdateLayout(); var button = Button(root, text); Assert.True(button.IsEnabled); button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); }
    private static async Task Until(Func<Task<bool>> predicate)
    { for (var i = 0; i < 400; i++) { if (await predicate()) return; await Task.Delay(10); } Assert.True(await predicate()); }
    private static async Task AcceptAndFinish(Control root, HomePermissionTrustService permissions, CancellationToken ct)
    {
        await Until(() => Task.FromResult(root.GetVisualDescendants().OfType<Button>().Any(value => Equals(value.Content, "Accept once") && value.IsEnabled)));
        Click(root, "Accept once");
        await Until(async () => (await permissions.GetSnapshotAsync(cancellationToken: ct)).PendingRequests.Count == 0);
        await Until(() => Task.FromResult(Button(root, "Finish approved request").IsEnabled));
        Click(root, "Finish approved request");
    }
}
