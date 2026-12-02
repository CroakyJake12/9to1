using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Chat;
using Haven.UI;
using HavenContainer = Haven.UI.Components.Container;

namespace Haven.Desktop.Tests;

public sealed class ChatConversationToolsTests
{
    [Fact]
    public Task Action_graph_renders_recorded_nonadjacent_parent_arrows_and_full_native_text() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 900, 1, token);
        var task = RecordedTask(Guid.NewGuid(), 5);
        var ids = task.Plan.Select(node => node.ActionId).ToArray();
        const string fullTitle = "Keep this complete recorded description, including details that are too long for a compact graph label.";
        task = task with
        {
            Plan =
            [
                task.Plan[0] with { ParentActionId = null, State = TaskPlanNodeState.Completed },
                task.Plan[1] with { ParentActionId = ids[3], State = TaskPlanNodeState.WaitingSafeBoundary },
                task.Plan[2] with { ParentActionId = ids[0], Summary = fullTitle, State = TaskPlanNodeState.Running },
                task.Plan[3] with { ParentActionId = null, State = TaskPlanNodeState.Failed },
                task.Plan[4] with { ParentActionId = ids[0], State = TaskPlanNodeState.Pending }
            ]
        };
        rig.Scene.BindScopedTaskSummary(() => task);
        var before = rig.State();
        await rig.OpenAsync("advanced");
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        await rig.ClickToolsAsync(Find<Button>(panel, "chat-conversation-graph"));
        var image = Find<Image>(panel, "chat-action-graph-image");
        var graph = Assert.IsType<ChatActionGraphImage>(image.Source);
        Assert.True(image.IsEffectivelyVisible && image.Bounds.Width > 0 && image.Bounds.Height > 0);
        Assert.Equal(task.TaskId, graph.Projection.TaskId);
        Assert.Equal(ids, graph.Projection.Steps.Select(step => step.ActionId));
        Assert.Equal(new[] { (ids[3], ids[1]), (ids[0], ids[2]), (ids[0], ids[4]) },
            graph.Projection.Links.Select(link => (link.ParentId, link.ChildId)));
        Assert.Equal(new[] { "Completed", "Waiting", "Recorded: running", "Failed", "Pending" },
            graph.Projection.Steps.Select(step => step.State));
        Assert.DoesNotContain(graph.Projection.Steps, step => step.Diagnostic.Length > 0);
        Assert.NotEmpty(Assert.IsType<DrawingGroup>(graph.Drawing).Children);
        Assert.Contains("5 steps and 3 links", AutomationProperties.GetName(image));
        foreach (var step in graph.Projection.Steps)
        {
            var label = Assert.Single(VisibleGraphText(panel), text => text.Text == step.Label);
            Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
            Assert.Contains(AuthoredCuiControls.Enumerate(panel), control =>
                control.IsEffectivelyVisible && AutomationProperties.GetName(control) == step.AccessibleName);
        }
        Assert.Contains(VisibleGraphText(panel), text => text.Text == "Recorded parent: step 4 → step 2.");
        Assert.Same(popup, rig.CurrentPopup());
        rig.AssertOnlyPopup(popup); rig.AssertPanelFits(panel);
        Assert.Equal(before, rig.State());
        CaptureGraph(rig, "action-graph-parent-links");

        // The text equivalent is part of the actual scrolling card, not just a
        // projection or a tooltip that truncates the recorded description.
        var fullLabel = Assert.Single(VisibleGraphText(panel), text => text.Text == "3. " + fullTitle);
        fullLabel.BringIntoView();
        await rig.SettleAsync();
        var scroll = Assert.Single(panel.GetVisualDescendants().OfType<ScrollViewer>(),
            item => item.IsEffectivelyVisible);
        Assert.True(scroll.Offset.Y > 0);
        CaptureGraph(rig, "action-graph-recorded-text");
        var back = Find<Button>(panel, "chat-tools-back");
        back.BringIntoView();
        await rig.SettleAsync();
        var backBounds = rig.RectInWindow(back);
        AssertInside(backBounds, rig.RectInWindow(scroll), "reachable Back button");
        rig.Window.MouseMove(backBounds.Center);
        rig.Window.MouseDown(backBounds.Center, MouseButton.Left);
        rig.Window.MouseUp(backBounds.Center, MouseButton.Left);
        await rig.Scene.ToolsView.CaptureOriginalActionSettlement().WaitAsync(TimeSpan.FromSeconds(10), token);
        await rig.SettleAsync();
        Assert.Same(popup, rig.CurrentPopup());
        // A hidden CUI cell is detached from native layout. Avalonia resets each
        // detached descendant's effective visibility from its own IsVisible, so
        // the retained Image flag alone cannot prove what the user can still see.
        Assert.False(Find<Control>(panel, "conversation-tools-container-065").IsVisible);
        Assert.DoesNotContain(image, panel.GetVisualDescendants());
        Assert.Null(TopLevel.GetTopLevel(image));
        Assert.Same(ChatActionGraphImage.Empty, image.Source);
        Assert.Equal("Advanced Options", Find<TextBlock>(panel, "conversation-tools-text-005").Text);
        var graphButton = Find<Button>(panel, "chat-conversation-graph");
        Assert.True(graphButton.IsEffectivelyVisible);
        Assert.Same(TopLevel.GetTopLevel(panel), TopLevel.GetTopLevel(graphButton));
        CaptureGraph(rig, "action-graph-back-to-advanced");
        await rig.ClickToolsAsync(Find<Button>(panel, "chat-tools-close"));
        Assert.False(popup.IsOpen);
        Assert.True(rig.Bubble("advanced").IsFocused);
        Assert.Equal(before, rig.State());
    });

    [Fact]
    public Task Action_graph_updates_in_place_and_clears_unlinked_and_empty_recorded_scopes() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 900, 1, token);
        TaskExecutionSnapshot? observed = RecordedTask(Guid.NewGuid(), 3);
        rig.Scene.BindScopedTaskSummary(() => observed);
        var before = rig.State();
        await rig.OpenAsync("advanced");
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        await rig.ClickToolsAsync(Find<Button>(panel, "chat-conversation-graph"));
        var image = Find<Image>(panel, "chat-action-graph-image");
        var originalImage = Assert.IsType<ChatActionGraphImage>(image.Source);
        var back = Find<Button>(panel, "chat-tools-back");
        Assert.True(back.Focus());
        var previous = Assert.IsType<TaskExecutionSnapshot>(observed);
        observed = previous with
        {
            PersistenceRevision = previous.PersistenceRevision + 1,
            State = TaskExecutionLifecycle.Completed,
            Plan = previous.Plan.Select(node => node with { State = TaskPlanNodeState.Completed }).ToArray()
        };
        rig.Scene.BindScopedTaskSummary(() => observed);
        await rig.SettleAsync();
        var updated = Assert.IsType<ChatActionGraphImage>(image.Source);
        Assert.NotSame(originalImage, updated);
        Assert.All(updated.Projection.Steps, step => Assert.Equal("Completed", step.State));
        Assert.Same(popup, rig.CurrentPopup());
        Assert.Same(image, Find<Image>(panel, "chat-action-graph-image"));
        Assert.True(back.IsFocused, "A recorded progress update must preserve the current focus owner.");
        Assert.Equal(before, rig.State());

        observed = null; // The page's existing scope boundary supplies null for foreign/unlinked work.
        rig.Scene.BindScopedTaskSummary(() => observed);
        await rig.SettleAsync();
        Assert.False(image.IsEffectivelyVisible);
        Assert.Same(ChatActionGraphImage.Empty, image.Source);
        Assert.Contains(VisibleGraphText(panel), text => text.Text ==
            "No task is linked to this conversation. No action graph is recorded here.");
        Assert.DoesNotContain(VisibleGraphText(panel), text => text.Text?.StartsWith("1. Recorded step", StringComparison.Ordinal) == true);
        Assert.Same(popup, rig.CurrentPopup());
        Assert.True(back.IsFocused);

        observed = previous with { Plan = [], PersistenceRevision = previous.PersistenceRevision + 2 };
        rig.Scene.BindScopedTaskSummary(() => observed);
        await rig.SettleAsync();
        Assert.False(image.IsEffectivelyVisible);
        Assert.Contains(VisibleGraphText(panel), text => text.Text ==
            "This task has no recorded plan steps or parent links yet.");
        Assert.True(back.IsFocused);
        Assert.Equal(before, rig.State());
    });

    [Fact]
    public Task Action_graph_keeps_invalid_records_inspectable_without_inventing_links_or_breaking_pinned_rows() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 900, 1, token);
        var task = RecordedTask(Guid.NewGuid(), 11);
        var ids = task.Plan.Select(node => node.ActionId).ToArray();
        task = task with
        {
            Plan =
            [
                task.Plan[0] with { ParentActionId = null },
                task.Plan[1] with { ParentActionId = ids[0] },
                task.Plan[2] with { ParentActionId = Guid.NewGuid() },
                task.Plan[3] with { ParentActionId = ids[3] },
                task.Plan[4] with { ParentActionId = ids[5] },
                task.Plan[5] with { ParentActionId = ids[4] },
                task.Plan[6] with { ParentActionId = null },
                task.Plan[7] with { ActionId = ids[6], ParentActionId = ids[0] },
                task.Plan[8] with { ParentActionId = ids[6] },
                task.Plan[9] with { ActionId = Guid.Empty, ParentActionId = ids[0] },
                task.Plan[10] with { ParentActionId = Guid.Empty }
            ]
        };
        rig.Scene.BindScopedTaskSummary(() => task);
        var before = rig.State();
        await rig.OpenAsync("advanced");
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        await rig.ClickToolsAsync(Find<Button>(panel, "chat-conversation-graph"));
        var graph = Assert.IsType<ChatActionGraphImage>(Find<Image>(panel, "chat-action-graph-image").Source);
        Assert.Equal(11, graph.Projection.Steps.Count);
        Assert.Equal(11, graph.Projection.Steps.Select(step => step.Key).Distinct().Count());
        var link = Assert.Single(graph.Projection.Links);
        Assert.Equal((ids[0], ids[1]), (link.ParentId, link.ChildId));
        Assert.Equal(9, graph.Projection.ProblemCount);
        Assert.Contains("outside this plan", graph.Projection.Steps[2].Diagnostic);
        Assert.Contains("same step", graph.Projection.Steps[3].Diagnostic);
        Assert.All(graph.Projection.Steps.Skip(4).Take(2), step => Assert.Contains("cycle", step.Diagnostic));
        Assert.All(graph.Projection.Steps.Skip(6).Take(2), step => Assert.Contains("more than once", step.Diagnostic));
        Assert.Contains("duplicated", graph.Projection.Steps[8].Diagnostic);
        Assert.Contains("identity is missing", graph.Projection.Steps[9].Diagnostic);
        Assert.Contains("parent identity is missing", graph.Projection.Steps[10].Diagnostic);
        foreach (var step in graph.Projection.Steps)
            Assert.Contains(VisibleGraphText(panel), text => text.Text == step.Label);
        Assert.Equal(9, VisibleGraphText(panel).Count(text =>
            graph.Projection.Steps.Any(step => step.Diagnostic.Length > 0 && text.Text == step.Diagnostic)));
        Assert.True(Find<TextBlock>(panel, "chat-action-graph-problems").IsEffectivelyVisible);

        // Both live Repeat trees receive the same malformed input. Opening Pinned
        // Summary verifies duplicate canonical IDs still create separate native rows.
        await rig.OpenAsync("pinned");
        Assert.Same(popup, rig.CurrentPopup());
        foreach (var node in task.Plan)
            Assert.Single(VisibleGraphText(panel), text => text.Text == node.Summary);
        rig.AssertOnlyPopup(popup); rig.AssertPanelFits(panel);
        Assert.Equal(before, rig.State());
    });

    [Theory]
    [InlineData(400, 1d)]
    [InlineData(720, 1.75d)]
    public Task Action_graph_uses_owner_brushes_and_reflows_on_live_scale_without_replacing_the_popup(int width, double scale) =>
        WithRealRenderer(async token =>
        {
            await using var rig = await ToolsRig.CreateAsync(width, 1100, scale, token);
            var task = RecordedTask(Guid.NewGuid(), 2);
            rig.Scene.BindScopedTaskSummary(() => task);
            await rig.OpenAsync("advanced");
            var popup = rig.CurrentPopup();
            var panel = Assert.IsAssignableFrom<Control>(popup.Child);
            await rig.ClickToolsAsync(Find<Button>(panel, "chat-conversation-graph"));
            var image = Find<Image>(panel, "chat-action-graph-image");
            var host = Assert.IsType<CuiSceneHost>(rig.Scene.ToolsView.Content);
            var draft = rig.Scene.Input.Text;
            var selection = (rig.Scene.Input.SelectionStart, rig.Scene.Input.SelectionLength);
            var close = Find<Button>(panel, "chat-tools-close");
            Assert.True(close.IsFocused);
            var first = Assert.IsType<ChatActionGraphImage>(image.Source);
            Assert.Equal(scale, first.InterfaceScale);
            Assert.InRange(Math.Abs(image.Bounds.Width - first.Size.Width), 0, .1);
            CaptureGraph(rig, $"action-graph-dark-{width}");

            var ownText = new SolidColorBrush(Colors.Yellow);
            var ownLink = new SolidColorBrush(Colors.Cyan);
            host.Resources["CuiTextBrush"] = ownText;
            host.Resources["CuiAccentBrush"] = ownLink;
            await rig.SettleAsync();
            var owned = Assert.IsType<ChatActionGraphImage>(image.Source);
            Assert.Same(ownText, owned.Palette.Text);
            Assert.Same(ownLink, owned.Palette.Link);
            Assert.NotSame(first, owned);

            var newScale = scale + .25;
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
                accessibility: new() { DisplayScale = newScale }, appearanceOverride: CuiAppearance.Bright);
            await rig.SettleAsync();
            var scaled = Assert.IsType<ChatActionGraphImage>(image.Source);
            Assert.Same(ownText, scaled.Palette.Text);
            Assert.Same(ownLink, scaled.Palette.Link);
            Assert.Equal(newScale, scaled.InterfaceScale);
            Assert.InRange(Math.Abs(image.Bounds.Width - scaled.Size.Width), 0, .1);
            Assert.InRange(Math.Abs(image.Bounds.Height - scaled.Size.Height), 0, .1);
            Assert.Equal(newScale * 12, Assert.Single(VisibleGraphText(panel), text => text.Text == "1. Recorded step 1").FontSize);

            host.Resources.Remove("CuiTextBrush");
            host.Resources.Remove("CuiAccentBrush");
            await rig.SettleAsync();
            var light = Assert.IsType<ChatActionGraphImage>(image.Source);
            Assert.True(host.TryFindResource("CuiTextBrush", out var currentText));
            Assert.True(host.TryFindResource("CuiAccentBrush", out var currentLink));
            Assert.Same(currentText, light.Palette.Text);
            Assert.Same(currentLink, light.Palette.Link);
            Assert.Same(image, Find<Image>(panel, "chat-action-graph-image"));
            Assert.Same(popup, rig.CurrentPopup());
            Assert.True(close.IsFocused);
            Assert.Equal(draft, rig.Scene.Input.Text);
            Assert.Equal(selection, (rig.Scene.Input.SelectionStart, rig.Scene.Input.SelectionLength));
            rig.AssertOnlyPopup(popup); rig.AssertPanelFits(panel);
            CaptureGraph(rig, $"action-graph-light-scaled-{width}");

            var bindings = Assert.IsType<ChatConversationHeaderBindings>(typeof(ChatHavenScene)
                .GetField("_headerBindings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Scene));
            var notifications = 0;
            bindings.PropertyChanged += (_, _) => notifications++;
            var originalClose = rig.Scene.ToolsView.CloseAsync();
            await originalClose.WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.Same(originalClose, rig.Scene.ToolsView.CloseAsync());
            var retiredNotifications = notifications;
            host.Resources["CuiTextBrush"] = new SolidColorBrush(Colors.Magenta);
            await rig.SettleAsync();
            Assert.Equal(retiredNotifications, notifications);
            Assert.False(popup.IsOpen);
        });

    private static IEnumerable<TextBlock> VisibleGraphText(Control panel) =>
        AuthoredCuiControls.Enumerate(panel).OfType<TextBlock>().Where(text =>
            text.IsEffectivelyVisible && TopLevel.GetTopLevel(text) is not null);

    private static void CaptureGraph(ToolsRig rig, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = rig.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var directory = Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        frame.Save(Path.Combine(directory, name + ".png"));
    }

    [Fact]
    public Task Old_options_close_cannot_reclaim_focus_from_synchronously_reopened_options() =>
        WithRealRenderer(async token =>
        {
            await using var rig = await ToolsRig.CreateAsync(1000, 760, 1, token);
            await rig.OpenAsync("options");
            var composer = rig.Scene.ComposerView;
            var bindings = composer.Bindings;
            var opener = rig.Bubble("options");
            var oldPopup = Assert.IsType<Popup>(composer.OptionsPopup);
            var retainedPanel = Assert.IsAssignableFrom<Control>(oldPopup.Child);
            var focus = Assert.IsAssignableFrom<IFocusManager>(rig.Window.FocusManager);
            Assert.True(oldPopup.IsUsingOverlayLayer);
            var insideOldClose = false;
            var reopened = false;
            Task? originalReopen = null;
            Popup? replacement = null;
            Button? replacementClose = null;
            void ReopenDuringDismissal(bool open)
            {
                if (open || reopened) return;
                reopened = true;
                Assert.True(insideOldClose);
                Assert.False(oldPopup.IsOpen);
                Assert.Null(composer.OptionsPopup);
                var actual = composer.OpenOptionsFromAsync(
                    opener, rig.Scene.ToolsView.WorkspaceBounds).AsTask();
                originalReopen = actual;
                Assert.True(actual.IsCompletedSuccessfully,
                    "The replacement must open inside the old Closed callback, without a queued continuation.");
                replacement = Assert.IsType<Popup>(composer.OptionsPopup);
                Assert.NotSame(oldPopup, replacement);
                Assert.Same(retainedPanel, replacement.Child);
                Assert.True(replacement.IsOpen);
                replacementClose = Find<Button>(retainedPanel, "options-close");
                Assert.True(replacementClose.IsFocused,
                    "The replacement must own focus before the old Closed callback resumes.");
            }
            bindings.OptionsVisibilityChanged += ReopenDuringDismissal;
            try
            {
                // Remove the outside-focus exemption so the unchecked old close
                // would restore its opener after the replacement takes focus.
                // The first null focus may restore the Window's remembered element;
                // the second clears that restored scope through the same supported API.
                focus.Focus(null);
                focus.Focus(null);
                Assert.Null(focus.GetFocusedElement());
                insideOldClose = true;
                try { oldPopup.Close(); }
                finally { insideOldClose = false; }
                // Assert before any await, dispatcher pump or layout pass.
                Assert.True(reopened);
                var currentPopup = Assert.IsType<Popup>(replacement);
                var currentClose = Assert.IsType<Button>(replacementClose);
                Assert.Same(currentPopup, composer.OptionsPopup);
                Assert.True(currentClose.IsFocused,
                    "The old popup must not take focus back from its replacement.");
                Assert.False(opener.IsFocused);
                await rig.SettleAsync();
                rig.AssertOnlyPopup(currentPopup);
                Assert.True(currentClose.IsFocused);
            }
            finally
            {
                bindings.OptionsVisibilityChanged -= ReopenDuringDismissal;
                if (originalReopen is { } acquired)
                    await acquired.WaitAsync(TimeSpan.FromSeconds(10), token);
            }
        });

    [Fact]
    public Task Mounted_conversation_header_reflows_on_scale_only_changes_at_fixed_physical_bounds() => WithRealRenderer(async token =>
    {
        var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
        var previousAccessibility = CuiThemeResourceApplier.PublishedAccessibility;
        var context = new object();
        var bindings = new ChatConversationHeaderBindings
        {
            IsCurrentContext = value => ReferenceEquals(context, value),
            ToggleTemporary = _ => ValueTask.CompletedTask
        };
        bindings.UpdateConversation(context, "Existing conversation", "Observed model");
        bindings.SetTemporary(true, false);
        var view = new ChatConversationHeaderCuiView(bindings) { Width = 720, Height = 240 };
        var window = new Window { Width = 720, Height = 240, Content = view };
        try
        {
            ApplyScale(1d);
            window.Show();
            var initialization = view.InitializeAsync();
            await initialization.WaitAsync(TimeSpan.FromSeconds(15), token);
            await ChatConversationPresentationTests.PumpAsync(window);
            var host = Assert.IsType<CuiSceneHost>(view.Content);
            var controls = Find<Control>(view, "chat-conversation-controls");
            var identity = Find<Control>(view, "chat-conversation-identity");
            var originalBounds = view.Bounds;
            Assert.InRange(originalBounds.Width, 719.5, 720.5);
            Assert.Equal(1d, CuiInterfaceScale.For(host));
            Assert.Equal(0, Grid.GetRow(controls));
            Assert.Equal(1, Grid.GetColumn(controls));
            var physicalSizeChanges = 0;
            view.SizeChanged += (_, _) => physicalSizeChanges++;

            // 720 physical pixels / 1.125 = the existing 640 logical boundary.
            // None of these resource changes may rely on a SizeChanged notification.
            await ChangeScaleAsync(1.125d, row: 0, column: 1);
            await ChangeScaleAsync(1.25d, row: 1, column: 0);
            var identityOrigin = identity.TranslatePoint(default, view)!.Value;
            var controlsOrigin = controls.TranslatePoint(default, view)!.Value;
            Assert.True(controlsOrigin.Y >= identityOrigin.Y + identity.Bounds.Height - .5,
                "The retained controls must actually lay out below the title and model at narrow logical width.");
            await ChangeScaleAsync(1d, row: 0, column: 1);
            Assert.Equal(0, physicalSizeChanges);
            Assert.Same(initialization, view.InitializeAsync());
            Assert.Same(host, view.Content);
            Assert.Same(controls, Find<Control>(view, "chat-conversation-controls"));

            var notifications = 0;
            bindings.PropertyChanged += (_, _) => notifications++;
            var close = view.CloseAsync();
            await close.WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.Same(close, view.CloseAsync());
            var retiredNotifications = notifications;
            ApplyScale(1.5d);
            await ChatConversationPresentationTests.PumpAsync(window);
            Assert.Equal(retiredNotifications, notifications);

            async Task ChangeScaleAsync(double scale, int row, int column)
            {
                ApplyScale(scale);
                await ChatConversationPresentationTests.PumpAsync(window);
                Assert.Equal(scale, CuiInterfaceScale.For(host));
                Assert.Equal(originalBounds, view.Bounds);
                Assert.Equal(0, physicalSizeChanges);
                Assert.Equal(row, Grid.GetRow(controls));
                Assert.Equal(column, Grid.GetColumn(controls));
                Assert.True(controls.IsEffectivelyVisible && controls.Bounds.Width > 0 && controls.Bounds.Height > 0);
            }
        }
        finally
        {
            try { await view.CloseAsync().WaitAsync(TimeSpan.FromSeconds(15), token); }
            finally
            {
                window.Content = null; window.Close();
                CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, accessibility: previousAccessibility,
                    appearanceOverride: previousAppearance);
            }
        }
        static void ApplyScale(double scale) => CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
            accessibility: new() { DisplayScale = scale }, appearanceOverride: CuiAppearance.Dark);
    });
    [Theory]
    [InlineData(1440, 900, 1d, false)]
    [InlineData(720, 650, 1d, false)]
    [InlineData(400, 650, 1d, false)]
    [InlineData(720, 900, 1.75d, false)]
    [InlineData(900, 650, 1d, true)]
    public Task Three_tools_and_their_scrolling_overlay_fit_without_resizing_the_conversation(
        int width, int height, double scale, bool shortWorkspace) => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(width, height, scale, token);
        if (shortWorkspace)
        {
            // Choose the actual transcript height after the real header and draft
            // have measured, instead of assuming a fixed composer height.
            rig.Window.Height = rig.Window.ClientSize.Height - rig.Scene.ConversationViewport.Bounds.Height + 120;
            await rig.SettleAsync();
            Assert.InRange(rig.Scene.ConversationViewport.Bounds.Height, 1, 149);
        }
        var before = rig.State();
        var bubbles = new[] { "pinned", "options", "advanced" }.Select(rig.Bubble).ToArray();
        Assert.All(bubbles, bubble =>
        {
            Assert.True(bubble.IsEffectivelyVisible && bubble.IsEffectivelyEnabled);
            Assert.True(bubble.Bounds.Width >= 36 * scale - .5 && bubble.Bounds.Height >= 36 * scale - .5);
            AssertInside(rig.RectInWindow(bubble), new Rect(rig.Window.ClientSize), "conversation bubble");
        });

        await rig.OpenAsync("pinned");
        var popup = Assert.IsType<Popup>(rig.Scene.ToolsView.ActivePopup);
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        rig.AssertOnlyPopup(popup);
        rig.AssertPanelFits(panel);
        Assert.Contains(panel.GetVisualDescendants().OfType<ScrollViewer>(),
            scroll => scroll.IsEffectivelyVisible && scroll.Extent.Height > scroll.Viewport.Height + 1);
        Assert.Equal(before, rig.State());

        var scroll = panel.GetVisualDescendants().OfType<ScrollViewer>()
            .First(item => item.IsEffectivelyVisible && item.Extent.Height > item.Viewport.Height + 1);
        scroll.Offset = new Vector(0, Math.Min(100, scroll.Extent.Height - scroll.Viewport.Height));
        await rig.SettleAsync();
        Assert.True(scroll.Offset.Y > 0);
        Assert.Equal(before, rig.State());

        await rig.OpenAsync("advanced");
        Assert.Same(popup, rig.Scene.ToolsView.ActivePopup);
        rig.AssertOnlyPopup(popup);
        rig.AssertPanelFits(panel);
        await rig.ClickToolsAsync(Find<Button>(panel, "chat-conversation-graph"));
        rig.AssertOnlyPopup(popup);
        rig.AssertPanelFits(panel);
        Assert.Equal(before, rig.State());

        await rig.OpenAsync("options");
        Assert.Null(rig.Scene.ToolsView.ActivePopup);
        var options = Assert.IsType<Popup>(rig.Scene.ComposerView.OptionsPopup);
        rig.AssertOnlyPopup(options);
        rig.AssertPanelFits(Assert.IsAssignableFrom<Control>(options.Child));
        Assert.Equal(before, rig.State());

        var overlappingReplacement = false;
        options.Closed += (_, _) => overlappingReplacement |= rig.Scene.ToolsView.ActivePopup?.IsOpen == true;
        await rig.OpenAsync("pinned");
        Assert.False(overlappingReplacement, "The original options popup must close before its replacement opens.");
        Assert.False(options.IsOpen);
        rig.AssertOnlyPopup(Assert.IsType<Popup>(rig.Scene.ToolsView.ActivePopup));
        Assert.Equal(before, rig.State());
    });

    [Fact]
    public Task Floating_options_reuse_the_original_composer_panel_and_conversation_owner() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 760, 1, token);
        var before = rig.State();
        var originalComposer = rig.Scene.ComposerView;
        var originalInput = rig.Scene.Input;
        Assert.Same(rig.OptionsOwner, rig.Scene.ComposerSource.ConversationActions);

        await rig.OpenAsync("options");
        var panel = Assert.IsAssignableFrom<Control>(rig.Scene.ComposerView.OptionsPopup?.Child);
        Assert.Equal(1, rig.OptionsOwner.Refreshes);
        await rig.ClickComposerAsync(Find<Button>(panel, "options-temporary"));
        Assert.Equal(1, rig.OptionsOwner.TemporaryWrites);
        Assert.True(rig.OptionsOwner.Current.IsTemporary);
        Assert.Equal(before, rig.State());

        await rig.OpenAsync("options");
        Assert.Same(panel, rig.Scene.ComposerView.OptionsPopup?.Child);
        Assert.Equal(2, rig.OptionsOwner.Refreshes);
        Assert.Same(originalComposer, rig.Scene.ComposerView);
        Assert.Same(originalInput, rig.Scene.Input);
        Assert.Same(rig.OptionsOwner, rig.Scene.ComposerSource.ConversationActions);
        Assert.Equal(before, rig.State());
    });

    [Fact]
    public Task Direct_permissions_command_closes_the_current_card_before_reopening_the_original_options_owner() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 760, 1, token);
        var before = rig.State();
        var input = rig.Scene.Input;
        await rig.OpenAsync("options");
        var originalPanel = Assert.IsAssignableFrom<Control>(rig.Scene.ComposerView.OptionsPopup?.Child);
        await rig.ClickComposerAsync(Find<Button>(originalPanel, "options-close"));
        await rig.OpenAsync("pinned");
        var previous = rig.CurrentPopup();
        var previousClosed = false;
        var replacementAlreadyOpen = false;
        previous.Closed += (_, _) =>
        {
            previousClosed = true;
            replacementAlreadyOpen = rig.Scene.ComposerView.OptionsPopup?.IsOpen == true;
        };

        // Exercise the direct command entry point also used outside the floating
        // bubble, including its original permissions expansion and owner refresh.
        await rig.Scene.ComposerView.Bindings.DispatchAsync("composer.permissions", null, token).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(10), token);
        await rig.SettleAsync();

        Assert.True(previousClosed);
        Assert.False(replacementAlreadyOpen, "The previous card must close before the original options owner opens its popup.");
        Assert.False(previous.IsOpen);
        Assert.Null(rig.Scene.ToolsView.ActivePopup);
        var options = Assert.IsType<Popup>(rig.Scene.ComposerView.OptionsPopup);
        Assert.Same(originalPanel, options.Child);
        rig.AssertOnlyPopup(options);
        rig.AssertPanelFits(originalPanel);
        Assert.True(rig.Scene.ComposerView.Bindings.TryGetValue("Composer.PermissionsExpanded", out var expanded));
        Assert.True(Assert.IsType<bool>(expanded));
        Assert.Same(rig.OptionsOwner, rig.Scene.ComposerSource.ConversationActions);
        Assert.Equal(2, rig.OptionsOwner.Refreshes);
        Assert.Equal(0, rig.OptionsOwner.TemporaryWrites);
        Assert.True(Find<Button>(originalPanel, "options-close").IsFocused);
        Assert.Same(input, rig.Scene.Input);
        Assert.Equal(before, rig.State());

        await rig.ClickComposerAsync(Find<Button>(originalPanel, "options-close"));
        Assert.False(options.IsOpen);
        Assert.True(rig.Bubble("options").IsFocused, "A direct command still returns focus to the visible options bubble.");
        Assert.Equal(before, rig.State());
    });

    [Theory]
    [InlineData("pinned")]
    [InlineData("options")]
    [InlineData("advanced")]
    public Task Actual_outside_pointer_preserves_the_clicked_input_focus_and_close_controls_restore_the_opener(
        string bubble) => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 760, 1, token);
        var opener = rig.Bubble(bubble);
        await rig.OpenAsync(bubble);
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        Assert.True(popup.IsUsingOverlayLayer);
        Assert.True(popup.OverlayDismissEventPassThrough);
        using (var frame = rig.Window.CaptureRenderedFrame()) Assert.NotNull(frame);
        var point = rig.Input.TranslatePoint(new Point(rig.Input.Bounds.Width / 2, rig.Input.Bounds.Height / 2), rig.Window);
        Assert.NotNull(point);
        Assert.False(rig.RectInWindow(panel).Contains(point.Value));
        rig.Window.MouseMove(point.Value);
        rig.Window.MouseDown(point.Value, MouseButton.Left);
        rig.Window.MouseUp(point.Value, MouseButton.Left);
        await rig.SettleAsync();
        Assert.False(popup.IsOpen);
        Assert.True(rig.Input.IsFocused, "Passed-through input focus must survive the popup's Closed callback.");
        Assert.False(opener.IsFocused);

        await rig.OpenAsync(bubble);
        popup = rig.CurrentPopup();
        panel = Assert.IsAssignableFrom<Control>(popup.Child);
        var close = Find<Button>(panel, bubble == "options" ? "options-close" : "chat-tools-close");
        if (bubble == "options") await rig.ClickComposerAsync(close);
        else await rig.ClickToolsAsync(close);
        Assert.False(popup.IsOpen);
        Assert.True(opener.IsFocused, "Explicit X close returns focus to the opening bubble.");

        await rig.OpenAsync(bubble);
        popup = rig.CurrentPopup();
        panel = Assert.IsAssignableFrom<Control>(popup.Child);
        Assert.True(Find<Button>(panel, bubble == "options" ? "options-close" : "chat-tools-close").Focus());
        var top = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(panel));
        top.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        top.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await rig.SettleAsync();
        Assert.False(popup.IsOpen);
        Assert.True(opener.IsFocused, "Escape returns focus to the opening bubble.");
    });

    [Fact]
    public Task Pinned_summary_reopens_on_same_context_remount_without_taking_focus_and_unpin_stops_it() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1000, 760, 1, token);
        // Keep a real focus owner mounted while only the retained conversation leaves.
        // Do not replace its context token or call SetConversationHeader on return.
        rig.Window.Content = null;
        await rig.SettleAsync();
        var mount = new ContentControl { Content = rig.Host };
        var otherControl = new Button { Content = "Another workspace control", Height = 36 };
        var shell = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(otherControl, 1);
        shell.Children.Add(mount);
        shell.Children.Add(otherControl);
        rig.Window.Content = shell;
        await rig.SettleAsync();
        var before = rig.State();
        var input = rig.Scene.Input;

        await rig.OpenAsync("pinned");
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        var close = Find<Button>(panel, "chat-tools-close");
        Assert.True(close.IsFocused, "An explicit opening gesture focuses the card's close control.");
        var pin = Find<Button>(panel, "chat-tools-pin");
        await rig.ClickToolsAsync(pin);
        Assert.Equal("Unpin summary", AutomationProperties.GetName(pin));

        mount.Content = null;
        await rig.SettleAsync();
        Assert.False(popup.IsOpen);
        Assert.Null(rig.Scene.ToolsView.ActivePopup);
        Assert.Null(TopLevel.GetTopLevel(rig.Scene.ToolsView));
        Assert.True(otherControl.Focus());
        mount.Content = rig.Host;
        await rig.SettleAsync();

        popup = rig.CurrentPopup();
        Assert.Same(panel, popup.Child);
        rig.AssertOnlyPopup(popup);
        rig.AssertPanelFits(panel);
        Assert.Equal("Unpin summary", AutomationProperties.GetName(pin));
        Assert.True(otherControl.IsFocused, "A preference-driven remount must preserve the current focus owner.");
        Assert.False(close.IsFocused);
        Assert.Same(input, rig.Scene.Input);
        Assert.Equal(before, rig.State());

        await rig.ClickToolsAsync(close);
        Assert.False(popup.IsOpen);
        await rig.OpenAsync("pinned");
        Assert.True(close.IsFocused, "A later explicit opening gesture still transfers focus into the card.");
        await rig.ClickToolsAsync(pin);
        Assert.Equal("Keep summary open when returning to a conversation", AutomationProperties.GetName(pin));
        await rig.ClickToolsAsync(close);
        mount.Content = null;
        await rig.SettleAsync();
        Assert.True(otherControl.Focus());
        mount.Content = rig.Host;
        await rig.SettleAsync();

        Assert.Null(rig.Scene.ToolsView.ActivePopup);
        Assert.True(otherControl.IsFocused);
        Assert.Same(input, rig.Scene.Input);
        Assert.Equal(before, rig.State());
    });

    [Fact]
    public Task Live_interface_scale_keeps_all_three_tools_reachable_and_the_panel_bounded() => WithRealRenderer(async token =>
    {
        await using var rig = await ToolsRig.CreateAsync(1100, 900, 1, token);
        await rig.OpenAsync("pinned");
        var popup = rig.CurrentPopup();
        var panel = Assert.IsAssignableFrom<Control>(popup.Child);
        var input = rig.Scene.Input;
        var draft = input.Text;
        var selected = input.SelectedText;
        CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
            accessibility: new() { DisplayScale = 2 }, appearanceOverride: CuiAppearance.Dark);
        await rig.SettleAsync();
        Assert.Same(popup, rig.CurrentPopup());
        Assert.Equal(2d, rig.Scene.ToolsView.InterfaceScale);
        rig.AssertPanelFits(panel);
        foreach (var key in new[] { "pinned", "options", "advanced" })
        {
            var bubble = rig.Bubble(key);
            Assert.True(bubble.IsEffectivelyVisible && bubble.Bounds.Width >= 72 && bubble.Bounds.Height >= 72);
            AssertInside(rig.RectInWindow(bubble), new Rect(rig.Window.ClientSize), key);
        }
        Assert.Same(input, rig.Scene.Input);
        Assert.Equal(draft, input.Text);
        Assert.Equal(selected, input.SelectedText);
    });

    [Fact]
    public async Task Scoped_summary_clears_records_while_pin_survives_progress_and_conversation_return()
    {
        var originalContext = new object();
        var context = originalContext;
        var bindings = new ChatConversationHeaderBindings { IsCurrentContext = value => ReferenceEquals(value, context) };
        bindings.UpdateConversation(context, "Current conversation", "Model");
        TaskExecutionSnapshot? observed = RecordedTask(Guid.NewGuid(), 3);
        bindings.BindScopedTaskSummary(() => observed);
        var target = Value<object>(bindings, "Header.Target");
        Assert.True(Value<bool>(bindings, "Tools.HasTask"));
        Assert.Equal(3, Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.PlanRows").Count);
        Assert.Equal("Recorded delegated review",
            Assert.Single(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.DelegatedRows"))["Title"]);
        Assert.False(Value<bool>(bindings, "Tools.CanOpenTaskWorkspace"));

        await bindings.DispatchAsync("chat.tools.pinned", target, TestContext.Current.CancellationToken);
        await bindings.DispatchAsync("chat.tools.pin", target, TestContext.Current.CancellationToken);
        Assert.True(Value<bool>(bindings, "Tools.SummaryPinned"));
        var prior = Assert.IsType<TaskExecutionSnapshot>(observed);
        observed = prior with
        {
            PersistenceRevision = prior.PersistenceRevision + 1,
            Plan = prior.Plan.Select(node => node with { State = TaskPlanNodeState.Completed }).ToArray()
        };
        bindings.RefreshScopedTaskSummary();
        Assert.True(Value<bool>(bindings, "Tools.SummaryPinned"));
        Assert.Equal("pinned", bindings.PanelKey);
        Assert.All(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.PlanRows"),
            row => Assert.Equal("Completed", row["State"]));

        observed = null; // The real page owner supplies null for an unlinked/foreign observation.
        bindings.RefreshScopedTaskSummary();
        Assert.False(Value<bool>(bindings, "Tools.HasTask"));
        Assert.True(Value<bool>(bindings, "Tools.NoPlan"));
        Assert.Empty(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.PlanRows"));
        Assert.Empty(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.DelegatedRows"));
        Assert.Equal("Current conversation", Value<string>(bindings, "Tools.SummaryTitle"));

        context = new object();
        bindings.UpdateConversation(context, "New unlinked conversation", "Model");
        Assert.True(Value<bool>(bindings, "Tools.SummaryPinned"));
        Assert.Equal("pinned", bindings.PanelKey);
        await bindings.DispatchAsync("chat.tools.pinned", target, TestContext.Current.CancellationToken);
        Assert.Equal("pinned", bindings.PanelKey); // The stale opener cannot toggle the new conversation's card.
        Assert.Equal("New unlinked conversation", Value<string>(bindings, "Tools.SummaryTitle"));
        await bindings.DispatchAsync("chat.tools.close", Value<object>(bindings, "Header.Target"), TestContext.Current.CancellationToken);
        Assert.Null(bindings.PanelKey);
        Assert.True(Value<bool>(bindings, "Tools.SummaryPinned"));

        context = originalContext;
        bindings.UpdateConversation(context, "Current conversation", "Model");
        Assert.Equal("pinned", bindings.PanelKey);
        Assert.True(Value<bool>(bindings, "Tools.SummaryPinned"));
        Assert.False(Value<bool>(bindings, "Tools.HasTask"));
        Assert.Empty(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.PlanRows"));
        Assert.Empty(Value<IReadOnlyList<Dictionary<string, object?>>>(bindings, "Tools.DelegatedRows"));
        Assert.Equal("Current conversation", Value<string>(bindings, "Tools.SummaryTitle"));
        var returnedTarget = Value<object>(bindings, "Header.Target");
        Assert.NotSame(target, returnedTarget);
        await bindings.DispatchAsync("chat.tools.pin", returnedTarget, TestContext.Current.CancellationToken);
        await bindings.DispatchAsync("chat.tools.close", returnedTarget, TestContext.Current.CancellationToken);
        context = new object();
        bindings.UpdateConversation(context, "Another conversation", "Model");
        Assert.False(Value<bool>(bindings, "Tools.SummaryPinned"));
        Assert.Null(bindings.PanelKey);
    }

    private static T Value<T>(ChatConversationHeaderBindings bindings, string path)
    {
        Assert.True(bindings.TryGetValue(path, out var value));
        return Assert.IsAssignableFrom<T>(value);
    }

    private static TaskExecutionSnapshot RecordedTask(Guid context, int count)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        var plan = ids.Select((id, index) => new TaskPlanNode(id, index == 0 ? null : ids[index - 1],
            $"Recorded step {index + 1}", index == 0 ? TaskPlanNodeState.Running : TaskPlanNodeState.Pending,
            TaskActionInterruptionPolicy.ReadOnlyCancellable, 1)).ToArray();
        var time = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var taskId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        return new(taskId, context, executionId, "The already recorded task", TaskExecutionLifecycle.Running,
            TaskExecutionDurability.PersistedPlan, 1, plan, [], [], [], null, time, time)
        {
            PersistenceRevision = 1,
            Delegations =
            [
                new(Guid.NewGuid(), taskId, executionId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                    "recorded-child-request", new string('a', 64), "Recorded delegated review", [],
                    TaskRunDelegationState.ChildLinked, time, time, 2) { ObservedChildState = TaskExecutionLifecycle.Running }
            ]
        };
    }

    private static T Find<T>(Control owner, string id) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(owner).OfType<T>(), item =>
            item.Name == id || AutomationProperties.GetAutomationId(item) == id);

    private static void AssertInside(Rect actual, Rect allowed, string label) =>
        Assert.True(actual.Width > 0 && actual.Height > 0 &&
            actual.Left >= allowed.Left - .5 && actual.Top >= allowed.Top - .5 &&
            actual.Right <= allowed.Right + .5 && actual.Bottom <= allowed.Bottom + .5,
            $"{label}: actual {actual} must fit inside {allowed}.");

    private static async Task WithRealRenderer(Func<CancellationToken, Task> verify)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = HeadlessUnitTestSession.StartNew(typeof(ToolsRenderApplication));
        await session.Dispatch(async () => { await verify(token); return true; }, token);
    }

    public sealed class ToolsRenderApplication : Avalonia.Application
    {
        public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);
        public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(
            AppBuilder.Configure<ToolsRenderApplication>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
    }

    private sealed class ConversationOwner : IChatComposerConversationActions
    {
        public ChatComposerConversationOptions Current { get; private set; } =
            new(false, true, "Existing conversation", true, "Existing full history", "Local storage");
        internal int Refreshes, TemporaryWrites;
        public ValueTask RefreshAsync() { Refreshes++; return ValueTask.CompletedTask; }
        public ValueTask SetTemporary(bool temporary)
        {
            TemporaryWrites++;
            Current = Current with { IsTemporary = temporary };
            return ValueTask.CompletedTask;
        }
        public ValueTask CompactContext() => ValueTask.CompletedTask;
    }

    private sealed record WorkspaceState(HavenRect Transcript, HavenRect Footer, HavenRect Composer,
        double Scroll, string Draft, int SelectionStart, int SelectionLength);

    private sealed class ToolsRig : IAsyncDisposable
    {
        internal readonly ChatHavenScene Scene;
        internal readonly HavenSceneControl Host;
        internal readonly Window Window;
        internal readonly ConversationOwner OptionsOwner = new();
        private readonly HavenContainer _footer;
        private readonly CuiTheme _previousTheme;
        private readonly CuiAppearance _previousAppearance;
        private readonly CuiAccessibilitySettings _previousAccessibility;
        private readonly CancellationToken _token;
        private Task? _close;
        internal TextBox Input => Assert.Single(Scene.ComposerView.GetVisualDescendants().OfType<TextBox>(),
            item => AutomationProperties.GetName(item) == "Message");

        private ToolsRig(int width, int height, double scale, CancellationToken token)
        {
            _token = token;
            _previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
            _previousAppearance = CuiThemeScopeApplier.DetectAppearance();
            _previousAccessibility = CuiThemeResourceApplier.PublishedAccessibility;
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
                accessibility: new() { DisplayScale = scale }, appearanceOverride: CuiAppearance.Dark);
            var resolver = new ChatGenUiNativeControlResolver();
            Scene = new ChatHavenScene(resolver);
            Host = new HavenSceneControl(new HavenDesktopImageResolver(), resolver) { Root = Scene.Root };
            Window = new Window { Width = width, Height = height, Content = Host, Background = Brushes.Black };
            _footer = Scene.Root.DescendantsAndSelf().OfType<HavenContainer>().Single(item => item.Name == "Footer");
            var context = new object();
            Scene.BindHeaderActions(value => ReferenceEquals(value, context), _ => ValueTask.CompletedTask);
            Scene.SetConversationHeader(context, "Existing conversation", "Observed model");
            Scene.ComposerSource.ActionContextIdentity = () => context;
            Scene.ComposerSource.ConversationActions = OptionsOwner;
            Scene.SetTemporaryControl(true, false);
            var task = RecordedTask(Guid.NewGuid(), 40);
            Scene.BindScopedTaskSummary(() => task);
            Scene.SyncMessages(Enumerable.Range(0, 12).Select(index => new ChatSceneMessage(Guid.NewGuid(),
                MessageRole.Assistant, $"Existing reply {index + 1}.\n\n" + new string('x', 100),
                "Assistant", false, "")).ToArray());
        }

        internal static async Task<ToolsRig> CreateAsync(int width, int height, double scale, CancellationToken token)
        {
            var rig = new ToolsRig(width, height, scale, token);
            try
            {
                rig.Window.Show(); rig.Window.Activate();
                await Task.WhenAll(rig.Scene.HeaderInitialization, rig.Scene.ComposerInitialization)
                    .WaitAsync(TimeSpan.FromSeconds(15), token);
                await rig.SettleAsync();
                rig.Scene.Input.Text = "Keep this draft and its selected words.";
                rig.Scene.Input.Focus();
                rig.Scene.Input.SetSelection(5, 15);
                await rig.SettleAsync();
                rig.Scene.ConversationViewport.ScrollY = Math.Min(80, rig.Scene.ConversationViewport.MaxScrollY);
                await rig.SettleAsync();
                return rig;
            }
            catch
            {
                await rig.DisposeAsync();
                throw;
            }
        }

        internal Button Bubble(string key) => Find<Button>(Scene.ToolsView, "chat-tools-" + key);
        internal WorkspaceState State() => new(Scene.ConversationViewport.Bounds, _footer.Bounds, Scene.ComposerHost.Bounds,
            Scene.ConversationViewport.ScrollY, Scene.Input.Text, Scene.Input.SelectionStart, Scene.Input.SelectionLength);
        internal Rect RectInWindow(Control control)
        {
            var first = Window.PointToClient(control.PointToScreen(default));
            var last = Window.PointToClient(control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height)));
            return new Rect(first, last);
        }
        internal Popup CurrentPopup()
        {
            var values = new[] { Scene.ToolsView.ActivePopup, Scene.ComposerView.OptionsPopup }
                .Where(popup => popup?.IsOpen == true).ToArray();
            return Assert.Single(values)!;
        }
        internal void AssertOnlyPopup(Popup expected)
        {
            Assert.Same(expected, CurrentPopup());
            Assert.Single(Window.GetVisualDescendants().OfType<OverlayPopupHost>(),
                host => host.IsEffectivelyVisible && host.Bounds.Width > 0 && host.Bounds.Height > 0);
        }
        internal void AssertPanelFits(Control panel)
        {
            var workspace = Scene.ToolsView.WorkspaceBounds();
            Assert.NotNull(workspace);
            AssertInside(RectInWindow(panel), workspace.Value, "conversation panel");
        }
        internal Task OpenAsync(string key) => ClickToolsAsync(Bubble(key));
        internal async Task ClickToolsAsync(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Scene.ToolsView.CaptureOriginalActionSettlement()
                .WaitAsync(TimeSpan.FromSeconds(10), _token);
            await SettleAsync();
        }
        internal async Task ClickComposerAsync(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Scene.ComposerView.CaptureOriginalActionSettlement()
                .WaitAsync(TimeSpan.FromSeconds(10), _token);
            await SettleAsync();
        }
        internal async Task SettleAsync()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
                foreach (var popup in new[] { Scene.ToolsView.ActivePopup, Scene.ComposerView.OptionsPopup })
                    if (popup?.Child is Control child) TopLevel.GetTopLevel(child)?.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                await Dispatcher.UIThread.InvokeAsync(Window.UpdateLayout, DispatcherPriority.Background);
            }
        }
        public ValueTask DisposeAsync() => new(_close ??= CloseAsync());
        private async Task CloseAsync()
        {
            try
            {
                Scene.Dispose();
                await Task.WhenAll(Scene.JoinHeaderCloseAndReleaseAsync(), Scene.JoinComposerCloseAndReleaseAsync(),
                    Scene.JoinRecoveryCloseAndReleaseAsync()).WaitAsync(TimeSpan.FromSeconds(15), _token);
            }
            finally
            {
                Window.Content = null; Window.Close();
                CuiThemeScopeApplier.ApplyGlobalTheme(_previousTheme, accessibility: _previousAccessibility,
                    appearanceOverride: _previousAppearance);
            }
        }
    }
}

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Pinned_summary_uses_the_real_page_scope_and_clears_a_foreign_canonical_owner()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        await using var rig = new Rig(temporary: false);
        var model = rig.Provider.Model.Model with
        {
            Name = rig.Provider.Model.Key,
            Capabilities = new HashSet<ToolCapability> { ToolCapability.Text }
        };
        rig.Client.AvailableModels = [model];
        var directory = Directory.CreateTempSubdirectory("conversation-tools-scope-").FullName;
        var page = CreateNativeComposerPage(rig, directory, new NativeComposerDraftStore());
        var window = new Window { Width = 1100, Height = 850, Content = page };
        try
        {
            await page.OriginalInitialization.WaitAsync(timeout, token);
            page.ConfigureTaskMode();
            page.SelectModel(model);
            window.Show();
            await ChatConversationPresentationTests.PumpAsync(window);
            await page.SubmitOriginalInstructionAsync("A recorded task for this exact conversation");
            var sending = Assert.IsAssignableFrom<Task>(typeof(NewChatPage)
                .GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            await sending.WaitAsync(timeout, token);

            var ownTask = Assert.IsType<TaskExecutionSnapshot>(rig.Service.CurrentCanonicalTask);
            var ownConversation = page.ConversationId;
            Assert.Equal(HavenMode.Tasks, page.CurrentConversation.Mode);
            Assert.Equal(ownConversation, ownTask.ContextId);
            Assert.Equal(TaskExecutionLifecycle.Suspended, ownTask.State);
            page.SetDraft("Preserve this draft while another conversation is observed.");
            var input = page.ComposerInput;
            var draft = input.Text;
            var tools = Assert.Single(page.GetVisualDescendants().OfType<ChatConversationToolsCuiView>());
            await tools.InitializeAsync().WaitAsync(timeout, token);
            var linkedPanel = await OpenPinnedAsync();
            Assert.Contains("Output references remain available in their originating messages.", VisibleText(linkedPanel));
            Assert.Contains(ownTask.PromptSummary, VisibleText(linkedPanel));
            ChatConversationPresentationTests.Find<Button>(linkedPanel, "chat-tools-close")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await tools.CaptureOriginalActionSettlement().WaitAsync(timeout, token);
            await ChatConversationPresentationTests.PumpAsync(window);
            Assert.Null(tools.ActivePopup);

            // This is a second genuine original on the same service, not a fabricated
            // observation or a mutation of the first page's admitted conversation.
            await rig.RunAsync(tools: false).WaitAsync(timeout, token);
            var foreign = Assert.IsType<TaskExecutionSnapshot>(rig.Service.CurrentCanonicalTask);
            Assert.NotEqual(ownTask.TaskId, foreign.TaskId);
            Assert.NotEqual(ownConversation, foreign.ContextId);
            var unlinkedPanel = await OpenPinnedAsync();
            var text = VisibleText(unlinkedPanel);
            Assert.Contains("No task output is linked to this conversation.", text);
            Assert.Contains("No recorded plan is linked to this conversation.", text);
            Assert.Contains(page.CurrentConversation.Title, text);
            Assert.DoesNotContain(foreign.PromptSummary, text);
            Assert.Equal(ownConversation, page.ConversationId);
            Assert.Same(input, page.ComposerInput);
            Assert.Equal(draft, input.Text);
            var retained = Assert.IsType<TaskExecutionSnapshot>(await rig.Tasks.GetByContextAsync(ownConversation, token));
            Assert.Equal(ownTask.TaskId, retained.TaskId);
            Assert.Equal(ownTask.ExecutionId, retained.ExecutionId);
            Assert.Equal(TaskExecutionLifecycle.Suspended, retained.State);
            Assert.Equal(0, rig.Client.Dispatches);
            Assert.Equal(0, rig.Workspace.Effects);
            Assert.Empty(rig.Policy.Grants);

            async Task<Control> OpenPinnedAsync()
            {
                ChatConversationPresentationTests.Find<Button>(tools, "chat-tools-pinned")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await tools.CaptureOriginalActionSettlement().WaitAsync(timeout, token);
                await ChatConversationPresentationTests.PumpAsync(window);
                return Assert.IsAssignableFrom<Control>(tools.ActivePopup?.Child);
            }
            static string[] VisibleText(Control panel) => panel.GetVisualDescendants().OfType<TextBlock>()
                .Where(item => item.IsEffectivelyVisible).Select(item => item.Text ?? "").ToArray();
        }
        finally
        {
            await page.CloseAndDrainAsync().WaitAsync(timeout, token);
            window.Content = null;
            window.Close();
            Directory.Delete(directory, true);
        }
    }
}
