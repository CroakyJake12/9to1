using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces;

namespace Haven.Desktop.Tests;

/// <summary>
/// Lifetime acceptance for the CUI-based Spaces Home page. These tests use the real
/// <see cref="SpacesHomePage"/>, the actual authored <c>SpacesHome.cui</c> surface, and an
/// independently owned navigation queue callback so the page never awaits downstream navigation.
/// </summary>
public sealed class SpacesHomePageTests
{
    private static Button FindButton(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static async Task ClickAsync(Window window, Button button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
        Assert.NotNull(point);
        window.MouseMove(point.Value);
        window.MouseDown(point.Value, MouseButton.Left);
        window.MouseUp(point.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        await Task.Yield();
    }

    private static async Task WaitForStatusAsync(SpacesHomeController controller, Func<string, bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(controller.State.StatusMessage)) return;
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(predicate(controller.State.StatusMessage), $"Timed out waiting for status. Current: {controller.State.StatusMessage}");
    }

    [AvaloniaFact]
    public async Task Actual_CUI_Open_action_queues_navigation_and_settles_before_its_own_surface_retirement()
    {
        var registry = new SpaceRegistry(new Settings());
        var target = await registry.CreateAsync("Queue target");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SpacesAction? capturedAction = null;
        Task? capturedSettlement = null;

        Func<SpacesAction, Task, bool> queue = (action, settlement) =>
        {
            capturedAction = action;
            capturedSettlement = settlement;
            entered.TrySetResult();
            release.Task.Wait();
            return true;
        };

        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance, queueNavigation: queue);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var openButton = FindButton((Control)page.OriginalHost.Content!, "open-custom-space");
            await ClickAsync(window, openButton);

            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(capturedAction);
            Assert.Equal(SpacesActionKind.Open, capturedAction!.Kind);
            Assert.Equal(target.Id, capturedAction.Context.Scope.RegisteredSpaceId);
            Assert.NotNull(capturedSettlement);
            Assert.False(capturedSettlement!.IsCompleted, "Settlement must not complete while the originating action is still held.");

            release.SetResult();
            await capturedSettlement.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(capturedSettlement.IsCompletedSuccessfully);

            var close = page.CloseAndDrainAsync();
            Assert.Same(close, page.CloseAndDrainAsync());
            await close;
            Assert.Null(page.Content);
        }
        finally
        {
            release.TrySetResult();
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Rejected_queue_admission_is_observable_through_controller_status()
    {
        var registry = new SpaceRegistry(new Settings());
        var target = await registry.CreateAsync("Refused target");

        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            queueNavigation: (_, _) => false);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            await page.DispatchAsync("spaces.open", target.Id);
            await WaitForStatusAsync(page.Controller, s =>
                s.Contains("Could not open", StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(5));

            Assert.DoesNotContain("Opened", page.Controller.State.StatusMessage);
            Assert.DoesNotContain("Opening", page.Controller.State.StatusMessage);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Retired_page_rejects_open_action_without_calling_queue()
    {
        var registry = new SpaceRegistry(new Settings());
        var target = await registry.CreateAsync("Stale target");

        var called = false;
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            queueNavigation: (_, _) => { called = true; return true; });
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            page.RequestRetirement();
            var error = await Record.ExceptionAsync(() => page.DispatchAsync("spaces.open", target.Id).AsTask());
            Assert.NotNull(error);
            Assert.False(called, "The queue callback must not be invoked after the page is retired.");
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Repeated_close_calls_return_same_task_identity()
    {
        var registry = new SpaceRegistry(new Settings());
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);

            var first = page.CloseAndDrainAsync();
            var second = page.CloseAndDrainAsync();
            Assert.Same(first, second);
            Assert.Same(first, page.OriginalClose);
            await first;
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Close_retains_actual_host_readiness_failure_and_preserves_view()
    {
        var registry = new SpaceRegistry(new Settings());
        var cause = new IOException("Readiness failure");
        var page = new SpacesHomePage(registry, new NoOpActionHost(), new FaultyReadiness(cause));
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            var activateError = await Record.ExceptionAsync(() => page.ActivateAsync(CancellationToken.None));
            Assert.NotNull(activateError);

            // The external drain must retain the actual readiness cause, not replace it with a
            // generic acknowledgement message. The view stays inspectable because cleanup is
            // skipped when the real host close is faulted.
            var close = page.CloseAndDrainAsync();
            var closeError = await Record.ExceptionAsync(() => close);
            Assert.NotNull(closeError);
            Assert.True(ContainsSameCause(closeError!, cause));
            Assert.Same(close, page.OriginalClose);
            Assert.Same(page, window.Content);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Rename_draft_or_editor_operation_vetoes_close()
    {
        var registry = new SpaceRegistry(new Settings());
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);

            // V6 Create opens the Builder, not an inline rename draft. Exercise
            // the actual explicit rename command on an existing custom definition.
            var target = await registry.CreateAsync("Rename target");
            Assert.True(await page.Controller.SelectSpaceAsync(target.Id));
            Assert.Equal(target.Id, page.Controller.State.Selection?.Id);
            // Controller selection completes before its coalesced UI publication.
            // Exercise the actual available native command, not an unpublished snapshot.
            var publication = System.Diagnostics.Stopwatch.StartNew();
            while (page.IsActionAvailable("spaces.rename") != true && publication.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(page.IsActionAvailable("spaces.rename") == true);
            await page.DispatchAsync("spaces.rename", target.Id);
            await page.DispatchAsync("spaces.set-rename-draft", "Unsaved name");
            Assert.Equal(target.Id, page.Controller.State.PendingRenameSpaceId);
            Assert.Equal("Unsaved name", page.Controller.State.RenameDraft);
            Assert.False(await page.TryPrepareToCloseAsync());

            page.Controller.CancelRename();
            Assert.True(await page.TryPrepareToCloseAsync());
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Archived_rail_target_does_not_dispatch_or_replace_mounted_workspace()
    {
        var registry = new SpaceRegistry(new Settings());
        var target = await registry.CreateAsync("Retired route");
        await registry.SetCurrentSpaceIdAsync(SpaceRegistry.ChatSpaceId);
        var queued = 0;
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance,
            queueNavigation: (_, _) => { queued++; return true; });
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            var workspace = new Border { Name = "retained-chat", Width = 200, Height = 100 };
            Assert.True(TryMount(page, workspace));
            await registry.SetArchivedAsync(target.Id, true);
            await page.DispatchAsync("spaces.select", target.Id);
            Assert.Equal(0, queued);
            Assert.Equal(SpaceRegistry.ChatSpaceId, page.Controller.State.Selection?.Id);
            Assert.Equal(SpaceRegistry.ChatSpaceId, await registry.GetCurrentSpaceIdAsync());
            Assert.Same(workspace, MountedContent(page));
            Assert.Contains("unavailable", page.Controller.State.StatusMessage);
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Manager_open_return_preserves_mounted_workspace_and_registry()
    {
        var registry = new SpaceRegistry(new Settings());
        var page = new SpacesHomePage(registry, new NoOpActionHost(), SpacesHomePage.ImmediateReadinessInstance);
        var window = new Window { Width = 1280, Height = 900, Content = page };
        try
        {
            window.Show();
            await page.ActivateAsync(CancellationToken.None);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var workspace = new Border { Name = "mounted-chat", Width = 200, Height = 100 };
            Assert.True(TryMount(page, workspace));
            Assert.Same(workspace, MountedContent(page));

            // Opening the manager is presentation-only: it must not create a Space nor detach the
            // mounted chat/draft, and it reveals the SAME canonical management surface.
            await page.DispatchAsync("spaces.manage", null);
            Assert.True(page.Controller.State.IsManaging);
            Assert.Empty(page.Controller.State.CustomSpaces);
            Assert.Same(workspace, MountedContent(page));

            // Space settings explicitly opens rather than toggles an already-open manager.
            await page.DispatchAsync("spaces.open-manager", null);
            Assert.True(page.Controller.State.IsManaging);
            Assert.Same(workspace, MountedContent(page));

            // Returning restores the SAME mounted workspace instance.
            await page.DispatchAsync("spaces.manage", null);
            Assert.False(page.Controller.State.IsManaging);
            Assert.Same(workspace, MountedContent(page));

            // The existing owner publication callback, not an admitted navigation,
            // dismisses the manager and transient selector as one presentation update.
            await page.DispatchAsync("spaces.open-manager", null);
            page.Controller.SetSelectorPresentation(SpacesSelectorPresentation.Dropdown);
            await page.DispatchAsync("spaces.toggle-space-switcher", null);
            Assert.True(page.Controller.State.IsManaging);
            Assert.True(page.Controller.State.SpaceSwitcherOpen);
            typeof(SpacesHomePage).GetMethod("NotifyNavigationPublished",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null);
            Assert.False(page.Controller.State.IsManaging);
            Assert.False(page.Controller.State.SpaceSwitcherOpen);
            Assert.Same(workspace, MountedContent(page));
        }
        finally
        {
            _ = await Record.ExceptionAsync(page.CloseAndDrainAsync);
            window.Close();
        }
    }

    private static bool TryMount(SpacesHomePage page, Control workspace) =>
        (bool)typeof(SpacesHomePage)
            .GetMethod("TryMountSpaceWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [workspace])!;

    private static Control? MountedContent(SpacesHomePage page) =>
        (Control?)typeof(SpacesHomePage)
            .GetProperty("SpaceWorkspaceContent", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(page);

    private static bool ContainsSameCause(Exception actual, Exception sought) =>
        ReferenceEquals(actual, sought) || actual is AggregateException group &&
        group.InnerExceptions.Any(child => ContainsSameCause(child, sought));

    private sealed class Settings : IVersionedSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];

        public Task<T?> GetAsync<T>(string key, CancellationToken token) where T : class
            => Task.FromResult(_values.TryGetValue(key, out var value) ? value as T : null);

        public Task SetAsync<T>(string key, T value, CancellationToken token) where T : class
        {
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken token)
        {
            _values.Remove(key);
            return Task.CompletedTask;
        }

        public Task<SettingsExportManifest> ExportAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class NoOpActionHost : ISpacesActionHost
    {
        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FaultyReadiness(Exception cause) : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
            => throw cause;
    }
}
