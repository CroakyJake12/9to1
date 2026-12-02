using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using Haven.UI.Components;
using NativeButton = Avalonia.Controls.Button;
using ProductTopRail = Haven.Desktop.Views.Shell.TopRail.TopRail;

namespace Haven.Desktop.Tests;

public sealed class TopRailDropdownRegressionTests
{
    [AvaloniaTheory]
    [InlineData(320, 420)]
    [InlineData(420, 360)]
    [InlineData(560, 620)]
    public async Task Apps_launcher_fits_short_and_narrow_workspaces_with_reachable_footer(double width, double height)
    {
        var apps = Catalogue(40);
        var launcher = new AppLauncherControl();
        launcher.Configure(apps, new HashSet<Guid>(), false, (_, _) => { }, () => { });
        launcher.ConstrainToWorkspace(new Size(width, height));
        var window = new Window { Width = width, Height = height, Content = launcher };
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            window.UpdateLayout();
            var scene = launcher.HavenScene;
            var sections = Assert.IsType<Container>(scene.Root.DescendantsAndSelf()
                .Single(element => element.Name == "HeaderDropdown.Apps.Sections"));

            Assert.True(scene.Root.Bounds.Width <= width + .01);
            Assert.True(scene.Root.Bounds.Height <= height + .01);
            Assert.True(scene.Search.Bounds.Right <= scene.Root.Bounds.Right);
            Assert.True(scene.ManageButton.Bounds.Bottom <= scene.Root.Bounds.Bottom);
            Assert.True(sections.Bounds.Bottom + 8 <= scene.ManageButton.Bounds.Y);
            Assert.Equal(apps.Length, scene.AppButtons.Count);
            Assert.True(sections.MaxScrollY > 0);
            var first = scene.AppButtons[0].Bounds;
            var second = scene.AppButtons[1].Bounds;
            if (width < 480)
            {
                Assert.InRange(Math.Abs(first.X - second.X), 0, .01);
                Assert.True(first.Bottom + 8 <= second.Y);
            }
            else
            {
                Assert.InRange(Math.Abs(first.Y - second.Y), 0, .01);
                Assert.True(first.Right + 8 <= second.X);
            }

            var router = new HavenInputRouter(scene.Root);
            Assert.True(router.Scroll(new HavenPoint(sections.Bounds.X + 12, sections.Bounds.Y + 12), 0, 10_000));
            window.UpdateLayout();
            Assert.True(scene.AppButtons[^1].Bounds.Bottom <= sections.Bounds.Bottom + .01);
            Assert.True(scene.ManageButton.Bounds.Bottom <= scene.Root.Bounds.Bottom);
            SaveCapture(window, $"apps-launcher-{width:0}x{height:0}");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Resizing_apps_launcher_preserves_search_pins_focus_and_exact_launch_target()
    {
        var apps = Catalogue(12);
        var pins = apps.Take(2).Select(app => app.Id).ToHashSet();
        ModeDefinition? launched = null;
        var manageRequests = 0;
        var launcher = new AppLauncherControl();
        launcher.Configure(apps, pins, true, (app, newTab) =>
        {
            Assert.True(newTab);
            launched = app;
        }, () => manageRequests++);
        var window = new Window { Width = 560, Height = 620, Content = launcher };
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            window.UpdateLayout();
            var scene = launcher.HavenScene;
            scene.Search.Text = "Test app";
            window.UpdateLayout();
            var originalButtons = scene.AppButtons.ToArray();
            var selected = originalButtons[^2];
            Assert.True(launcher.FocusSearch());
            Press(window, Key.Down);
            Press(window, Key.End);
            Press(window, Key.Left);
            Assert.True(selected.State.HasFlag(HavenElementState.Focused));

            launcher.ConstrainToWorkspace(new Size(320, 420));
            window.Width = 320;
            window.Height = 420;
            await SettleLauncherAsync(window, launcher);

            Assert.Equal(new Size(320, 420), window.ClientSize);
            Assert.Equal("Test app", scene.Search.Text);
            Assert.Equal(originalButtons, scene.AppButtons);
            Assert.True(selected.State.HasFlag(HavenElementState.Focused));
            Assert.Equal(apps.Select(app => app.Name), scene.AppButtons.Select(button => button.Content));
            AssertAppVisible(scene, selected);
            Press(window, Key.Enter);
            Assert.Same(apps[^2], launched);
            Assert.True(launcher.SceneHost.FocusElement(scene.ManageButton));
            Press(window, Key.Space);
            Assert.Equal(1, manageRequests);

            launcher.ConstrainToWorkspace(new Size(560, 620));
            window.Width = 560;
            window.Height = 620;
            await SettleLauncherAsync(window, launcher);
            Assert.Equal(new Size(560, 620), window.ClientSize);
            Assert.Equal(originalButtons, scene.AppButtons);
            Assert.InRange(Math.Abs(scene.AppButtons[0].Bounds.Y - scene.AppButtons[1].Bounds.Y), 0, .01);
            Assert.True(scene.ManageButton.Bounds.Bottom <= scene.Root.Bounds.Bottom,
                $"Manage footer {scene.ManageButton.Bounds} exceeds root {scene.Root.Bounds}; " +
                $"launcher={launcher.Bounds}, host={launcher.SceneHost.Bounds}, window={window.ClientSize}.");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Apps_menu_arrow_keys_scroll_to_the_selected_app_and_keep_search_editing_available()
    {
        var apps = Catalogue(24);
        ModeDefinition? launched = null;
        var manageRequests = 0;
        var launcher = new AppLauncherControl();
        launcher.Configure(apps, new HashSet<Guid>(), false, (app, _) => launched = app, () => manageRequests++);
        launcher.ConstrainToWorkspace(new Size(320, 420));
        var window = new Window { Width = 320, Height = 420, Content = launcher };
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            window.UpdateLayout();
            var scene = launcher.HavenScene;
            Assert.True(launcher.FocusSearch());
            Press(window, Key.Down);
            Assert.True(scene.AppButtons[0].State.HasFlag(HavenElementState.Focused));
            AssertFocusedButtonRing(scene, scene.AppButtons[0]);
            SaveCapture(window, "apps-launcher-keyboard-first-app");
            Press(window, Key.Down);
            Assert.True(scene.AppButtons[1].State.HasFlag(HavenElementState.Focused));
            Assert.Null(launched);
            Press(window, Key.End);
            var last = scene.AppButtons[^1];
            Assert.True(last.State.HasFlag(HavenElementState.Focused));
            AssertAppVisible(scene, last);
            AssertFocusedButtonRing(scene, last);
            SaveCapture(window, "apps-launcher-keyboard-last-app");
            Press(window, Key.Enter);
            Assert.Same(apps[^1], launched);

            // The regular fixture supports the fast headless renderer. Its
            // visual gate opts into Skia, where this protects the actual filled
            // Manage button from a blue-on-blue focus indication.
            using var manageRestingFrame = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR"))
                ? null : HavenButtonFocusIndicatorTests.Capture(window);
            Press(window, Key.Down);
            Assert.True(scene.ManageButton.State.HasFlag(HavenElementState.Focused));
            AssertFocusedButtonRing(scene, scene.ManageButton);
            SaveCapture(window, "apps-launcher-keyboard-manage-apps");
            if (manageRestingFrame is not null)
            {
                using var focusedFrame = HavenButtonFocusIndicatorTests.Capture(window);
                HavenButtonFocusIndicatorTests.AssertRenderedContrast(window, launcher.SceneHost,
                    scene.ManageButton, manageRestingFrame, focusedFrame);
            }
            Press(window, Key.Space);
            Assert.Equal(1, manageRequests);
            Press(window, Key.Up);
            Assert.True(last.State.HasFlag(HavenElementState.Focused));
            Press(window, Key.Home);
            Assert.True(scene.AppButtons[0].State.HasFlag(HavenElementState.Focused));
            AssertAppVisible(scene, scene.AppButtons[0]);
            Press(window, Key.Up);
            Assert.True(scene.Search.State.HasFlag(HavenElementState.Focused));
            Assert.Empty(new HavenSceneRenderer().Render(scene.Root).OfType<HavenFocusRingCommand>());
            SaveCapture(window, "apps-launcher-keyboard-search-return");
            scene.Search.Text = "Test app";
            scene.Search.PlaceCaretAtEnd();
            var caret = scene.Search.CaretIndex;
            Press(window, Key.Left);
            Assert.Equal(caret - 1, scene.Search.CaretIndex);
            Assert.True(scene.Search.State.HasFlag(HavenElementState.Focused));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [Theory]
    [InlineData(0, 76)]
    [InlineData(404, 76)]
    public void Launcher_uses_room_on_the_available_side_of_top_or_bottom_rail(double anchorY, double anchorHeight)
    {
        var size = Haven.Desktop.Views.Shell.TopRail.TopRail.AppLauncherAvailableSize(
            new Size(360, 480), new Rect(240, anchorY, 86, anchorHeight));
        Assert.Equal(336, size.Width);
        Assert.Equal(384, size.Height);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apps_popup_tracks_visible_opener_and_escape_returns_keyboard_focus(bool bottomRail)
    {
        using var rig = new LauncherWindow(bottomRail);
        var flyout = await rig.OpenAsync();
        var launcher = Assert.IsType<AppLauncherControl>(flyout.Content);
        launcher.HavenScene.Search.Text = "Test app";
        var buttons = launcher.HavenScene.AppButtons.ToArray();
        await SettleLauncherAsync(rig.Window, launcher);

        Assert.Same(rig.Rail.SceneHost, flyout.Target);
        Assert.Same(rig.Rail.SceneHost, flyout.Popup.PlacementTarget);
        AssertVisibleAnchor(rig.Rail, flyout);
        AssertPopupInsideWindow(rig.Window, launcher);

        rig.Window.Width = 960;
        rig.Window.Height = 500;
        await SettleLauncherAsync(rig.Window, launcher);
        Assert.Equal("Test app", launcher.HavenScene.Search.Text);
        Assert.Equal(buttons, launcher.HavenScene.AppButtons);
        AssertVisibleAnchor(rig.Rail, flyout);
        AssertPopupInsideWindow(rig.Window, launcher);
        SaveCapture(rig.Window, bottomRail ? "apps-popup-bottom-rail" : "apps-popup-top-rail");

        var popupTop = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(launcher));
        Press(popupTop, Key.Escape);
        Assert.False(flyout.IsOpen);
        Assert.Same(rig.Rail.SceneHost, rig.Window.FocusManager?.GetFocusedElement());
        Assert.True(rig.Rail.HavenOwnedScene!.AppsButton.State.HasFlag(HavenElementState.Focused));

        // The restored semantic opener must be usable, not merely a stale
        // focus flag on a non-interactive migration anchor.
        Press(rig.Window, Key.Enter);
        var reopened = Assert.IsAssignableFrom<Flyout>(rig.Rail.AppLauncherPopup);
        Assert.NotSame(flyout, reopened);
        Assert.True(reopened.IsOpen);
        Assert.Same(rig.Rail.SceneHost, reopened.Target);
        reopened.Hide();
    }

    [AvaloniaFact]
    public async Task Clicking_outside_action_closes_apps_popup_and_keeps_that_action_focused()
    {
        using var rig = new LauncherWindow(bottomRail: false);
        var flyout = await rig.OpenAsync();
        var launcher = Assert.IsType<AppLauncherControl>(flyout.Content);
        Assert.True(flyout.OverlayDismissEventPassThrough);
        var centre = rig.OutsideAction.TranslatePoint(
            new Point(rig.OutsideAction.Bounds.Width / 2, rig.OutsideAction.Bounds.Height / 2), rig.Window);
        Assert.NotNull(centre);
        var outsidePoint = centre.GetValueOrDefault();
        var popupOrigin = rig.Window.PointToClient(launcher.PointToScreen(default));
        Assert.False(new Rect(popupOrigin, launcher.Bounds.Size).Contains(outsidePoint));

        rig.Window.MouseMove(outsidePoint);
        rig.Window.MouseDown(outsidePoint, MouseButton.Left);
        rig.Window.MouseUp(outsidePoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        rig.Window.UpdateLayout();

        Assert.False(flyout.IsOpen);
        Assert.Equal(1, rig.OutsideClicks);
        Assert.Same(rig.OutsideAction, rig.Window.FocusManager?.GetFocusedElement());
        Press(rig.Window, Key.Enter);
        Assert.Equal(2, rig.OutsideClicks);
        Assert.False(flyout.IsOpen);
        SaveCapture(rig.Window, "apps-popup-outside-action-focused");
    }

    [AvaloniaFact]
    public async Task Actions_footer_stays_inside_popup_and_long_catalogue_scrolls()
    {
        var scene = new ActionsFlyoutFinalScene();
        scene.SetActions(Enumerable.Range(0, 48)
            .Select(index => new DynamicActionToolbar.ToolbarAction(
                $"Action {index}", "bolt", () => { }, Category: "Tools", Description: $"Action {index}"))
            .ToArray());

        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 690, Height = 650, Content = host };
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            window.UpdateLayout();

            Assert.True(scene.EditButton.Bounds.Bottom <= scene.Root.Bounds.Bottom + 0.01d);
            var sections = Assert.IsType<Container>(scene.Root.DescendantsAndSelf()
                .Single(element => element.Name == "HeaderDropdown.Actions.Sections"));
            Assert.True(sections.MaxScrollY > 0);

            var router = new HavenInputRouter(scene.Root);
            var point = new HavenPoint(sections.Bounds.X + 12, sections.Bounds.Y + 12);
            Assert.True(router.Scroll(point, 0, 10_000));
            Assert.True(sections.ScrollY > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Apps_manage_footer_stays_inside_popup()
    {
        var scene = new AppLauncherFinalScene();
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 560, Height = 620, Content = host };
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            window.UpdateLayout();

            Assert.True(scene.ManageButton.Bounds.Bottom <= scene.Root.Bounds.Bottom + 0.01d);
            var sections = Assert.IsType<Container>(scene.Root.DescendantsAndSelf()
                .Single(element => element.Name == "HeaderDropdown.Apps.Sections"));
            Assert.True(sections.Bounds.Bottom <= scene.ManageButton.Bounds.Y + 0.01d);
        }
        finally
        {
            window.Close();
        }
    }

    private static ModeDefinition[] Catalogue(int count)
    {
        var template = BuiltInModeSeed.Modes.First();
        return Enumerable.Range(0, count).Select(index => template with
        {
            Id = Guid.NewGuid(),
            Key = $"launcher-test-{index}",
            Name = $"Test app {index}",
            IsEnabled = true
        }).ToArray();
    }

    private static void Press(TopLevel window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertVisibleAnchor(ProductTopRail rail, Flyout flyout)
    {
        var bounds = rail.HavenOwnedScene!.AppsButton.Bounds;
        Assert.Equal(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height), flyout.Popup.PlacementRect);
    }

    private static void AssertPopupInsideWindow(Window window, AppLauncherControl launcher)
    {
        var origin = window.PointToClient(launcher.PointToScreen(default));
        var popup = new Rect(origin, launcher.Bounds.Size);
        var geometry = $"Popup={popup}, launcher={launcher.Bounds}, host={launcher.SceneHost.Bounds}, window={window.ClientSize}.";
        Assert.True(origin.X >= -.5, geometry);
        Assert.True(origin.Y >= -.5, geometry);
        Assert.True(origin.X + launcher.Bounds.Width <= window.ClientSize.Width + .5, geometry);
        Assert.True(origin.Y + launcher.Bounds.Height <= window.ClientSize.Height + .5, geometry);
    }

    private static async Task SettleLauncherAsync(Window window, AppLauncherControl launcher)
    {
        // HeadlessWindowImpl posts owner resizes at Send priority. Settle those
        // callbacks and the following scene layout before checking geometry in
        // either direction; an immediate UpdateLayout still sees old ClientSize.
        for (var index = 0; index < 4; index++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        Assert.True(launcher.IsAttachedToVisualTree());
        Assert.True(launcher.Bounds.Width > 0);
        Assert.True(launcher.Bounds.Height > 0);
    }

    private sealed class LauncherWindow : IDisposable
    {
        public LauncherWindow(bool bottomRail)
        {
            Rail = new ProductTopRail();
            OutsideAction = new NativeButton
            {
                Content = "Continue working",
                Width = 180,
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(20)
            };
            OutsideAction.Click += (_, _) => OutsideClicks++;
            var layout = new Grid { RowDefinitions = new RowDefinitions(bottomRail ? "*,76" : "76,*") };
            Grid.SetRow(Rail, bottomRail ? 1 : 0);
            Grid.SetRow(OutsideAction, bottomRail ? 0 : 1);
            layout.Children.Add(Rail);
            layout.Children.Add(OutsideAction);
            Window = new Window { Width = 1100, Height = 700, Content = layout };
            var apps = Catalogue(24);
            Rail.AppsRequested += (_, _) => Rail.ShowAppLauncher(apps, new HashSet<Guid>(), false, (_, _) => { }, () => { });
            Window.Show();
            Window.UpdateLayout();
        }

        public ProductTopRail Rail { get; }
        public NativeButton OutsideAction { get; }
        public Window Window { get; }
        public int OutsideClicks { get; private set; }

        public async Task<Flyout> OpenAsync()
        {
            Assert.True(Rail.SceneHost.FocusElement(Rail.HavenOwnedScene!.AppsButton));
            Press(Window, Key.Enter);
            var flyout = Assert.IsAssignableFrom<Flyout>(Rail.AppLauncherPopup);
            Assert.True(flyout.IsOpen);
            await SettleLauncherAsync(Window, Assert.IsType<AppLauncherControl>(flyout.Content));
            return flyout;
        }

        public void Dispose()
        {
            Rail.Dispose();
            Window.Content = null;
            Window.Close();
        }
    }

    private static void AssertAppVisible(AppLauncherFinalScene scene, Haven.UI.Components.Button app)
    {
        var sections = Assert.IsType<Container>(scene.Root.DescendantsAndSelf()
            .Single(element => element.Name == "HeaderDropdown.Apps.Sections"));
        var geometry = $"Selected app={app.Bounds}, catalogue={sections.Bounds}, scroll={sections.ScrollY}, root={scene.Root.Bounds}.";
        Assert.True(app.Bounds.Y >= sections.Bounds.Y - .01, geometry);
        Assert.True(app.Bounds.Bottom <= sections.Bounds.Bottom + .01, geometry);
    }

    private static void AssertFocusedButtonRing(AppLauncherFinalScene scene, Haven.UI.Components.Button button)
    {
        // A focus flag alone did not protect visible keyboard navigation: the
        // original launcher could focus/activate a row while drawing it exactly
        // like its neighbours. There must be one indicator for the current row.
        var ring = Assert.Single(new HavenSceneRenderer().Render(scene.Root).OfType<HavenFocusRingCommand>());
        Assert.Equal(button.Bounds, ring.Rect);
        Assert.True(ring.Opacity > 0);
    }

    private static void SaveCapture(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("CUI_SPRINT_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"));
    }
}
