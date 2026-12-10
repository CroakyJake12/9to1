using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HomeObjectReference = HavenOS.Home.PermissionsTrustNotifications.HomeObjectReference;
using HomePermissionRequestState = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState;
using HomePermissionTrustService = HavenOS.Home.PermissionsTrustNotifications.HomePermissionTrustService;

namespace Haven.Desktop.Tests;

/// <summary>Native inline render and actual routed decision clicks over an isolated Home store.
/// Source admission itself is exercised independently by the original broker integration tests.</summary>
public sealed class HomeRegisteredProjectInlineApprovalTests
{
    [AvaloniaFact]
    public async Task Git_link_inline_offers_only_scoped_choices_and_cancel_retires_cleanly()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var path = Directory.CreateTempSubdirectory("home-inline-git-").FullName;
        var store = new HeldFirstGitDisplayAudit(new FileHomeCoreStateStore(Path.Combine(path, "home.json")));
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = (await profiles.GetCurrentAsync(token))!;
        var permissions = new HomePermissionTrustService(store, (app, action) =>
            app == "dev" && action == HomeDeveloperGitEnrollmentReview.ActionId
                ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, true) : null);
        await using var runtime = new HomeCoreRuntime([new HomeCoreStateService(store),
            new HomePermissionsCoreService(permissions, profiles)]);
        var approvals = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
        var window = new Window { Width = 720, Height = 500, Content = new Border() };
        window.Show();
        try
        {
            foreach (var (buttonId, title, state, allowed) in new[]
            {
                ("approval-cancel-git", "Cancel", HomePermissionRequestState.PendingApproval, false),
                ("approval-decline", "Decline", HomePermissionRequestState.Denied, false),
                ("approval-accept", "Connect Git", HomePermissionRequestState.Approved, true)
            })
            {
                // A real Home decision fixture, not an issued Git claim. The Git owner
                // separately tests withdrawing unused approvals and refusing other effects.
                var scope = new Haven.Application.ResourceScope(HomeDeveloperGitEnrollmentReview.ScopeKind,
                    Guid.NewGuid().ToString("N"), new string('a', 64), Haven.Application.ResourceAccess.Write);
                var target = new HomeObjectReference(scope.Kind, scope.Id);
                var request = await permissions.AuthorizeAsync(new(null,
                    new(actor.ActorId, "Build", actor.ProfileId, actor.AuthenticationRevision, true),
                    "git-link-inline-fixture", new("dev", HomeDeveloperGitEnrollmentReview.ActionId, [target]),
                    new([target.ObjectType], 1, [target], false, "Link test project metadata.", null,
                        "git-fixture-argument-digest", new(1, actor, [scope]))), token);
                Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                var review = approvals.PresentOriginalGitEnrollmentAsync(window, request.RequestId, token);
                try
                {
                    Button[] choices;
                    for (;;)
                    {
                        token.ThrowIfCancellationRequested();
                        if (review.IsCompleted) await review;
                        choices = window.GetVisualDescendants().OfType<Button>()
                            .Where(button => button.IsEffectivelyVisible).ToArray();
                        if (choices.Any(button => button.Name == buttonId)) break;
                        await Task.Delay(10, token);
                    }
                    Assert.Equal(new[] { "approval-accept", "approval-cancel-git", "approval-decline" },
                        choices.Select(button => button.Name).Order(StringComparer.Ordinal));
                    Assert.False(review.IsCompleted);
                    if (buttonId == "approval-cancel-git" && !store.Release.Task.IsCompleted)
                    {
                        await store.Captured.Task.WaitAsync(token);
                        Assert.All(choices, value => Assert.False(value.IsEffectivelyEnabled));
                        var earlyEscape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                        window.RaiseEvent(earlyEscape);
                        Assert.True(earlyEscape.Handled);
                        Assert.False(review.IsCompleted);
                        store.Release.TrySetResult();
                    }
                    while (!choices.All(button => button.IsEffectivelyEnabled))
                    {
                        token.ThrowIfCancellationRequested();
                        if (review.IsCompleted) await review;
                        await Task.Delay(10, token);
                    }
                    var mounted = await permissions.GetSnapshotAsync(cancellationToken: token);
                    Assert.Single(mounted.RecentAuditEvents, row => row.RequestId == request.RequestId &&
                        row.ResultCode == "HOME_PROMPT_DISPLAY_ACKNOWLEDGED");
                    Assert.Equal(HomePermissionRequestState.PendingApproval,
                        (await permissions.GetAuthorizationAsync(request.RequestId, token)).State);
                    var button = Assert.Single(choices, value => value.Name == buttonId);
                    Assert.Equal(title, button.Content);
                    Assert.True(button.Focus());
                    Assert.Same(button, window.FocusManager?.GetFocusedElement());
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(allowed, await review.WaitAsync(token));
                    var actual = await permissions.GetAuthorizationAsync(request.RequestId, token);
                    Assert.Equal(state, actual.State);
                    if (allowed) Assert.Equal("HOME_PERMISSION_ACCEPTED", actual.Code);
                    Assert.Empty((await permissions.GetSnapshotAsync(cancellationToken: token)).Grants);
                }
                finally
                {
                    store.Release.TrySetResult();
                    if (!review.IsCompleted) { limit.Cancel(); await Record.ExceptionAsync(() => review); }
                }
            }
        }
        finally
        {
            await approvals.CloseAndDrainAsync();
            Assert.True(approvals.OriginalRetirementCapturedAndSettled);
            window.Close();
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class HeldFirstGitDisplayAudit(IHomeCoreStateStore actual) : IHomeCoreStateStore
    {
        internal TaskCompletionSource Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<HomeStateReadResult> ReadAsync(CancellationToken token = default) => actual.ReadAsync(token);

        public Task<HomeStateWriteResult> WriteGuardedAsync(HomeCoreStateRecord record, long expected,
            Haven.Application.AuthenticatedResourceActor actor, IHomeStateCommitActorGuard guard,
            CancellationToken token = default) => actual.WriteGuardedAsync(record, expected, actor, guard, token);

        public async Task<HomeStateWriteResult> WriteAsync(HomeCoreStateRecord record, long expected,
            CancellationToken token = default)
        {
            if (record.RecordType == "home.permissions-trust" &&
                record.Payload.GetRawText().Contains("HOME_PROMPT_DISPLAY_ACKNOWLEDGED", StringComparison.Ordinal) &&
                Captured.TrySetResult())
                await Release.Task.WaitAsync(token);
            return await actual.WriteAsync(record, expected, token);
        }
    }

    [AvaloniaFact]
    public async Task Registered_read_shows_distinct_choices_and_keeps_other_scopes_prompted()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var path = Path.Combine(Path.GetTempPath(), "home-inline-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        var store = new FileHomeCoreStateStore(Path.Combine(path, "home.json"));
        var profiles = new HomeLocalProfileIdentity(store, new OperatingSystemPrincipalSource());
        var actor = (await profiles.GetCurrentAsync(token))!;
        var policy = new HomeDeveloperProjectReadActionPolicySource();
        var permissions = new HomePermissionTrustService(store, policy.TryGet);
        await using var runtime = new HomeCoreRuntime([new HomeCoreStateService(store),
            new HomePermissionsCoreService(permissions, profiles)]);
        var approvals = new HomeNativeApprovalWindowOwner(runtime, profiles, permissions);
        var window = new Window { Width = 720, Height = 500, Content = new Border() };
        window.Show();
        try
        {
            var first = await Submit('a', registered: true);
            await Click(first, "approval-always-read", registered: true);
            Assert.Equal(HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.AlwaysTrust,
                (await permissions.GetAuthorizationAsync(first, token)).TrustLevel);

            var other = await Submit('b', registered: true);
            await Click(other, "approval-accept-once-read", registered: true);
            Assert.Equal(HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.Session,
                (await permissions.GetAuthorizationAsync(other, token)).TrustLevel);
            Assert.Single((await permissions.GetSnapshotAsync(cancellationToken: token)).Grants);

            var ordinary = await Submit('a', registered: false);
            await Click(ordinary, "approval-accept", registered: false);
            Assert.Equal(HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.Session,
                (await permissions.GetAuthorizationAsync(ordinary, token)).TrustLevel);

            async Task<string> Submit(char scope, bool registered)
            {
                var revision = new string(scope, 64);
                var selection = new Haven.Application.ResourceScope("dev.project.source", "dev-project-source:" + Guid.NewGuid(),
                    revision, Haven.Application.ResourceAccess.Read);
                var target = registered ? new HomeObjectReference("dev.project.registered.source", revision)
                    : new HomeObjectReference(selection.Kind, selection.Id);
                var request = await permissions.AuthorizeAsync(new(null,
                    new(actor.ActorId, "Build", actor.ProfileId, actor.AuthenticationRevision, true),
                    "human-build-inline", new("dev", registered ? HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction :
                        HomeDeveloperProjectReadAdmissionSource.ReadAction, [target]),
                    new([target.ObjectType], 1, [target], false, "/workspace/project", null, "fixture-argument-digest",
                        new(1, actor, [selection]))), token);
                Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                return request.RequestId;
            }

            async Task Click(string request, string name, bool registered)
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { });
                var actual = approvals.PresentInlineOriginalAsync(window, request, token);
                try
                {
                    Button FindVisible(string candidate) => window.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Name == candidate && button.IsEffectivelyVisible);
                    for (;;)
                    {
                        token.ThrowIfCancellationRequested();
                        if (actual.IsCompleted) await actual;
                        if (window.GetVisualDescendants().OfType<Button>()
                            .Any(button => button.Name == name && button.IsEffectivelyVisible)) break;
                        await Task.Delay(10, token);
                    }
                    var choice = FindVisible(name);
                    if (registered)
                    {
                        Assert.Equal("Always allow", FindVisible("approval-always-read").Content);
                        Assert.Equal("Allow once", FindVisible("approval-accept-once-read").Content);
                    }
                    else Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button =>
                        button.Name == "approval-always-read" && button.IsEffectivelyVisible);
                    choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await actual.WaitAsync(token);
                }
                finally
                {
                    if (!actual.IsCompleted) { timeout.Cancel(); await Record.ExceptionAsync(() => actual); }
                }
            }
        }
        finally
        {
            await approvals.CloseAndDrainAsync();
            window.Close();
            Directory.Delete(path, recursive: true);
        }
    }
}
