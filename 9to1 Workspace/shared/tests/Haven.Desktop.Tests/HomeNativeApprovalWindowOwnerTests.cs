using System.Runtime.ExceptionServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HomeObjectReference = HavenOS.Home.PermissionsTrustNotifications.HomeObjectReference;
using HomePermissionTrustService = HavenOS.Home.PermissionsTrustNotifications.HomePermissionTrustService;
using HomePermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;
using HomePermissionRequestState = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState;

namespace Haven.Desktop.Tests;

/// <summary>Actual local Home/native-window controls, not installed IPC or positive target presentation.
/// Every original approval fixture remains unchanged.</summary>
public sealed class HomeNativeApprovalWindowOwnerTests
{
    [Fact]
    public void Approval_access_title_names_the_exact_target_app()
    {
        // Regression: every non-special-cased request fell back to
        // "Allow Build access?", so a Files rename approval named Build.
        Assert.Equal("Allow Files access?", HomeApprovalCuiSurface.AccessTitleFor("files"));
        Assert.Equal("Allow Build access?", HomeApprovalCuiSurface.AccessTitleFor("dev"));
        Assert.Equal("Allow Build access?", HomeApprovalCuiSurface.AccessTitleFor("build"));
        Assert.Equal("Allow Games access?", HomeApprovalCuiSurface.AccessTitleFor("games"));
        Assert.Equal("Allow access?", HomeApprovalCuiSurface.AccessTitleFor(null));
        Assert.Equal("Allow access?", HomeApprovalCuiSurface.AccessTitleFor(""));
    }

    [AvaloniaFact]
    public async Task Inline_Home_review_uses_the_Haven_window_and_accepts_only_the_exact_request()
    {
        var root = Path.Combine(Path.GetTempPath(), "haven-inline-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var token = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var store = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = Assert.IsType<AuthenticatedResourceActor>(await profiles.GetCurrentAsync(token));
        var permissions = Permissions(store);
        var exact = new HomeObjectReference("files.item", Guid.NewGuid().ToString("N"));
        const string preview = "Save the exact reviewed source file";
        var request = await permissions.AuthorizeAsync(new(null,
            new(actor.ActorId, "Local Build test", actor.ProfileId, actor.AuthenticationRevision, true),
            "inline-exact", new("write", "write.file.save", [exact]),
            new(["files.item"], 1, [exact], false, preview,
                ResourceBinding: new(1, actor, [new("files.item", exact.ObjectId, "1", ResourceAccess.Write)]))), token);
        Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
        await using var runtime = new HomeCoreRuntime([new HomeCoreStateService(store), new HomePermissionsCoreService(permissions, profiles)]);
        await runtime.StartAsync(token);
        var owner = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
        var window = new Window { Width = 900, Height = 700, Content = new Grid() };
        Task? present = null;
        try
        {
            window.Show(); window.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var overlay = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(window));
            present = owner.PresentInlineOriginalAsync(window, request.RequestId, deadline.Token);
            HomeApprovalCuiSurface? inline;
            do
            {
                if (present.IsCompleted) await present;
                deadline.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                inline = overlay.Children.SelectMany(child => child.GetVisualDescendants())
                    .OfType<HomeApprovalCuiSurface>().SingleOrDefault();
                if (inline is not null && inline.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Accept once")))
                    break;
                await Task.Delay(15, deadline.Token);
            } while (true);
            Assert.Null(owner.OriginalWindow);
            Assert.Same(window, TopLevel.GetTopLevel(inline));
            Assert.Contains(inline.GetVisualDescendants().OfType<TextBlock>(), element => element.Text == preview);
            Assert.DoesNotContain(inline.GetVisualDescendants().OfType<Button>(),
                button => (button.Content as string)?.Contains("trust", StringComparison.OrdinalIgnoreCase) == true);
            var accept = Assert.Single(inline.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Accept once"));
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await present.WaitAsync(deadline.Token);
            Assert.Empty(overlay.Children.SelectMany(child => child.GetVisualDescendants()).OfType<HomeApprovalCuiSurface>());
            Assert.True((await permissions.GetAuthorizationAsync(request.RequestId, token)).IsAllowed);
            Assert.Empty((await permissions.GetSnapshotAsync(cancellationToken: token)).Grants);
        }
        finally
        {
            deadline.Cancel();
            try { await owner.CloseAndDrainAsync(); }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task Exact_canonical_request_opens_original_review_and_accept_once_adds_no_extra_trust()
    {
        var root = Path.Combine(Path.GetTempPath(), "astra-home-frontdoor-once-" + Guid.NewGuid().ToString("N"));
        var errors = new List<Exception>();
        HomeCoreRuntime? runtime = null;
        HomeNativeApprovalWindowOwner? owner = null;
        Task? start = null, open = null, refocus = null, close = null, coreClose = null;
        var created = false;
        try
        {
            Directory.CreateDirectory(root); created = true;
            var ct = TestContext.Current.CancellationToken;
            var store = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
            var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
            var actor = await profiles.GetCurrentAsync(ct);
            Assert.NotNull(actor);
            var permissions = Permissions(store);
            var target = new HomeObjectReference("files.item", Guid.NewGuid().ToString("N"));
            var request = await permissions.AuthorizeAsync(new(null,
                new(actor.ActorId, "Local frontdoor writer", actor.ProfileId, actor.AuthenticationRevision, true),
                "frontdoor-once", new("write", "write.file.save", [target]),
                new(["files.item"], 1, [target], false, "Save the exact reviewed document",
                    ResourceBinding: new(1, actor, [new("files.item", target.ObjectId, "1", ResourceAccess.Write)]))), ct);
            Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
            runtime = new HomeCoreRuntime([new HomeCoreStateService(store), new HomePermissionsCoreService(permissions, profiles)]);
            start = runtime.StartAsync(ct); await start;
            owner = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
            open = owner.OpenOriginalAsync(request.RequestId, ct, expectedActor: actor); await open;
            var window = Assert.IsType<Window>(owner.OriginalWindow);
            var surface = Assert.IsType<HomeApprovalCuiSurface>(owner.OriginalSurface);
            Assert.Same(surface, window.Content);
            Assert.True(window.IsVisible);
            Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
            Assert.Single(surface.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Close"));
            Assert.Null(surface.OriginalWarningPresentationSource);
            var accept = Assert.Single(surface.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Accept once"));
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            // Poll canonical authorization only; this is no delay or render/presentation witness.
            while (!(await permissions.GetAuthorizationAsync(request.RequestId, deadline.Token)).IsAllowed)
                await Task.Yield();
            var snapshot = await permissions.GetSnapshotAsync(cancellationToken: ct);
            Assert.Empty(snapshot.Grants);
            Assert.DoesNotContain(snapshot.PendingRequests, item => item.RequestId == request.RequestId);
            var actualExecution = await permissions.BeginExecutionAsync(request.RequestId, ct);
            Assert.True(actualExecution.IsAllowed);
            Assert.False((await permissions.BeginExecutionAsync(request.RequestId, ct)).IsAllowed);
            var declinedTarget = new HomeObjectReference("files.item", Guid.NewGuid().ToString("N"));
            var declined = await permissions.AuthorizeAsync(new(null,
                new(actor.ActorId, "Local frontdoor writer", actor.ProfileId, actor.AuthenticationRevision, true),
                "frontdoor-decline", new("write", "write.file.save", [declinedTarget]),
                new(["files.item"], 1, [declinedTarget], false, "Save the second exact reviewed document")), ct);
            Assert.Equal(HomePermissionRequestState.PendingApproval, declined.State);
            refocus = owner.OpenOriginalAsync(declined.RequestId, ct); await refocus;
            Assert.Same(window, owner.OriginalWindow);
            Assert.Same(surface, owner.OriginalSurface);
            var decline = Assert.Single(surface.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Decline"));
            decline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while ((await permissions.GetAuthorizationAsync(declined.RequestId, deadline.Token)).State ==
                HomePermissionRequestState.PendingApproval) await Task.Yield();
            Assert.Equal(HomePermissionRequestState.Denied,
                (await permissions.GetAuthorizationAsync(declined.RequestId, ct)).State);
            Assert.False((await permissions.BeginExecutionAsync(declined.RequestId, ct)).IsAllowed);
            Assert.Empty((await permissions.GetSnapshotAsync(cancellationToken: ct)).Grants);
            window.Close(); // Ordinary review retirement, not Core/process shutdown.
            close = owner.CloseAndDrainAsync();
            Assert.Same(close, owner.CloseAndDrainAsync());
            await close;
            Assert.True(owner.OriginalRetirementCapturedAndSettled);
            Assert.Null(owner.OriginalWindow);
            Assert.Contains(runtime.Current.Services, service => service.IsAvailable);
        }
        catch (Exception error) { Add(errors, error); }
        finally
        {
            if (owner is not null)
                try { close ??= owner.CloseAndDrainAsync(); } catch (Exception error) { Add(errors, error); }
            if (start is not null) await Collect(start, errors);
            if (open is not null) await Collect(open, errors);
            if (refocus is not null) await Collect(refocus, errors);
            if (close is not null) await Collect(close, errors);
            if (runtime is not null)
            {
                try { coreClose = runtime.DisposeAsync().AsTask(); } catch (Exception error) { Add(errors, error); }
                if (coreClose is not null) await Collect(coreClose, errors);
            }
            try { if (created) Directory.Delete(root, true); } catch (Exception error) { Add(errors, error); }
        }
        Throw(errors);
    }

    [AvaloniaFact]
    public async Task Held_actual_principal_read_keeps_original_review_close_pending_and_denies_new_acquisition()
    {
        var root = Path.Combine(Path.GetTempPath(), "astra-home-frontdoor-held-" + Guid.NewGuid().ToString("N"));
        var errors = new List<Exception>();
        var principals = new HoldingPrincipal(new OperatingSystemPrincipalSource());
        HomeCoreRuntime? runtime = null;
        HomeNativeApprovalWindowOwner? owner = null;
        Task? start = null, open = null, close = null, coreClose = null;
        Exception? expectedOpen = null, expectedClose = null;
        var created = false;
        try
        {
            Directory.CreateDirectory(root); created = true;
            var ct = TestContext.Current.CancellationToken;
            var store = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
            var profiles = new HomeLocalProfileIdentity(store, principals);
            Assert.NotNull(await profiles.GetCurrentAsync(ct));
            var permissions = Permissions(store);
            runtime = new HomeCoreRuntime([new HomeCoreStateService(store), new HomePermissionsCoreService(permissions, profiles)]);
            start = runtime.StartAsync(ct); await start;
            owner = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
            principals.ArmOriginal();
            open = owner.OpenOriginalAsync(cancellationToken: ct);
            await principals.Entered.Task.WaitAsync(ct);
            Assert.False(open.IsCompleted);
            close = owner.CloseAndDrainAsync();
            Assert.Same(close, owner.CloseAndDrainAsync());
            Assert.False(close.IsCompleted);
            Assert.False(owner.OriginalRetirementCapturedAndSettled);
            Assert.Throws<ObjectDisposedException>(() => { _ = owner.OpenOriginalAsync(); });
            principals.Release.TrySetResult();
            expectedOpen = await Record.ExceptionAsync(() => open);
            Assert.NotNull(expectedOpen);
            expectedClose = await Record.ExceptionAsync(() => close);
            Assert.NotNull(expectedClose);
            Assert.Contains(LeafCauses(expectedClose!), cause => LeafCauses(expectedOpen!).Any(
                original => ReferenceEquals(original, cause)));
            Assert.True(open.IsCompleted);
            Assert.True(close.IsCompleted);
            Assert.True(owner.OriginalRetirementCapturedAndSettled);
            Assert.Null(owner.OriginalWindow);
            Assert.Contains(runtime.Current.Services, service => service.IsAvailable);
        }
        catch (Exception error) { Add(errors, error); }
        finally
        {
            principals.Release.TrySetResult();
            if (owner is not null)
                try { close ??= owner.CloseAndDrainAsync(); } catch (Exception error) { Add(errors, error); }
            if (start is not null) await Collect(start, errors);
            if (open is not null) await Collect(open, errors, expectedOpen);
            if (close is not null) await Collect(close, errors, expectedClose);
            if (runtime is not null)
            {
                try { coreClose = runtime.DisposeAsync().AsTask(); } catch (Exception error) { Add(errors, error); }
                if (coreClose is not null) await Collect(coreClose, errors);
            }
            try { if (created) Directory.Delete(root, true); } catch (Exception error) { Add(errors, error); }
        }
        Throw(errors);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actor_bound_review_refuses_a_different_profile_after_initialization_or_before_refocus(bool reuseWindow)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "astra-home-frontdoor-actor-" + Guid.NewGuid().ToString("N"));
        var errors = new List<Exception>();
        var principals = new HoldingPrincipal(new OperatingSystemPrincipalSource());
        HomeCoreRuntime? runtime = null;
        HomeNativeApprovalWindowOwner? owner = null;
        Task? start = null, first = null, rejected = null, close = null, coreClose = null;
        Exception? expectedOpen = null, expectedClose = null;
        try
        {
            Directory.CreateDirectory(root);
            var store = new FileHomeCoreStateStore(Path.Combine(root, "home.json"));
            var profiles = new HomeLocalProfileIdentity(store, principals);
            var actor = await profiles.GetCurrentAsync(ct); Assert.NotNull(actor);
            var permissions = Permissions(store);
            var target = new HomeObjectReference("files.item", Guid.NewGuid().ToString("N"));
            var request = await permissions.AuthorizeAsync(new(null,
                new(actor.ActorId, "Original writer", actor.ProfileId, actor.AuthenticationRevision, true),
                "frontdoor-actor", new("write", "write.file.save", [target]),
                new(["files.item"], 1, [target], false,
                    ResourceBinding: new(1, actor, [new("files.item", target.ObjectId, "1", ResourceAccess.Write)]))), ct);
            runtime = new HomeCoreRuntime([new HomeCoreStateService(store), new HomePermissionsCoreService(permissions, profiles)]);
            start = runtime.StartAsync(ct); await start;
            owner = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
            if (reuseWindow)
            {
                first = owner.OpenOriginalAsync(request.RequestId, ct, expectedActor: actor); await first;
                Assert.True(owner.OriginalWindow!.IsVisible);
            }
            else principals.ArmOriginal();
            rejected = owner.OpenOriginalAsync(request.RequestId, ct,
                expectedActor: actor with { AuthenticationRevision = "another-authentication" });
            if (!reuseWindow)
            {
                await principals.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Assert.False(rejected.IsCompleted);
                Assert.False(owner.OriginalWindow?.IsVisible ?? false);
                principals.Release.TrySetResult();
            }
            expectedOpen = await Record.ExceptionAsync(() => rejected);
            Assert.NotNull(expectedOpen);
            Assert.Contains(LeafCauses(expectedOpen!), cause => cause is InvalidOperationException &&
                cause.Message.Contains("exact canonical Home request", StringComparison.Ordinal));
            var snapshot = await permissions.GetSnapshotAsync(cancellationToken: ct);
            Assert.Equal(request.RequestId, Assert.Single(snapshot.PendingRequests).RequestId);
            Assert.Empty(snapshot.Grants);
            close = owner.CloseAndDrainAsync();
            expectedClose = await Record.ExceptionAsync(() => close);
            Assert.NotNull(expectedClose);
            Assert.Contains(LeafCauses(expectedClose!), cause => LeafCauses(expectedOpen!).Any(original => ReferenceEquals(original, cause)));
            Assert.True(owner.OriginalRetirementCapturedAndSettled);
        }
        catch (Exception error) { Add(errors, error); }
        finally
        {
            principals.Release.TrySetResult();
            if (owner is not null)
                try { close ??= owner.CloseAndDrainAsync(); } catch (Exception error) { Add(errors, error); }
            if (start is not null) await Collect(start, errors);
            if (first is not null) await Collect(first, errors);
            if (rejected is not null) await Collect(rejected, errors, expectedOpen);
            if (close is not null) await Collect(close, errors, expectedClose);
            if (runtime is not null)
            {
                try { coreClose = runtime.DisposeAsync().AsTask(); } catch (Exception error) { Add(errors, error); }
                if (coreClose is not null) await Collect(coreClose, errors);
            }
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception error) { Add(errors, error); }
        }
        Throw(errors);
    }

    private static HomePermissionTrustService Permissions(FileHomeCoreStateStore store) =>
        new(store, (app, action) => app == "write" && action == "write.file.save"
            ? new(HomePermissionRisk.Elevated, true, false, true) : null);

    private sealed class HoldingPrincipal(ITrustedHostPrincipalSource original) : ITrustedHostPrincipalSource
    {
        private int _armed;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ArmOriginal() => Interlocked.Exchange(ref _armed, 1);
        public async ValueTask<string?> GetPrincipalAsync(CancellationToken cancellationToken)
        {
            var principal = await original.GetPrincipalAsync(cancellationToken);
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Entered.TrySetResult();
                try { return principal; }
                finally { await Release.Task.ConfigureAwait(false); } // Hold only after the real owning observation.
            }
            return principal;
        }
    }

    private static IEnumerable<Exception> LeafCauses(Exception error)
    {
        if (error is AggregateException aggregate && aggregate.InnerExceptions.Count != 0)
            foreach (var inner in aggregate.InnerExceptions)
                foreach (var cause in LeafCauses(inner)) yield return cause;
        else yield return error; // Empty compounds remain actual unknown errors.
    }

    private static async Task Collect(Task original, List<Exception> errors, Exception? asserted = null)
    {
        try { await original; }
        catch (Exception observed)
        {
            if (ReferenceEquals(observed, asserted)) return;
            var faults = original.Exception;
            if (faults is null) Add(errors, observed);
            else foreach (var error in faults.InnerExceptions) Add(errors, error);
        }
    }
    private static void Add(List<Exception> errors, Exception error)
    {
        if (!errors.Any(original => ReferenceEquals(original, error))) errors.Add(error);
    }
    private static void Throw(List<Exception> errors)
    {
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException("Actual Home frontdoor fixture and independent cleanup failed.", errors);
    }
}
