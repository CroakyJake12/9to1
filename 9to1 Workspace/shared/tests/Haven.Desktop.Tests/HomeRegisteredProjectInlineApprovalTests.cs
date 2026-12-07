using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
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
