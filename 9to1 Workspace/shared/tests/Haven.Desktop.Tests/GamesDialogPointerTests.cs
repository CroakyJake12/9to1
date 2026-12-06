using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

/// <summary>The Create scene dialog is reached from Contents and from the shared
/// Add dialog. These tests drive it with real pointer input at the owner's laptop
/// geometry, so a painted control that is outside its own hit area (the owner's
/// reported painted-vs-hit offset) fails here rather than only in a screenshot.</summary>
public sealed class GamesDialogPointerTests
{
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }

    private sealed class Rig : IDisposable
    {
        public CancellationToken TestCancellation { get; } = TestContext.Current.CancellationToken;
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-dialog-pointer-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Path.Combine(Project, "materials"));
            Directory.CreateDirectory(Path.Combine(Project, "scenes"));
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Disposable Test\"\n");
            File.WriteAllText(Path.Combine(Project, "level.tscn"),
                "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node3D\"]\n");
            File.WriteAllText(Path.Combine(Project, "materials", "floor.tres"),
                "[gd_resource type=\"StandardMaterial3D\" format=3]\n");
            File.WriteAllText(Path.Combine(Project, "scenes", "room.tscn"),
                "[gd_scene format=3]\n\n[node name=\"Room\" type=\"Node2D\"]\n");
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mount : IDisposable
    {
        private readonly Window _window;
        public GamesWorkspacePage Page { get; }
        public CancellationToken TestCancellation { get; }
        public Mount(Rig rig, int width = 1366, int height = 768)
        {
            TestCancellation = rig.TestCancellation;
            Page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, TestCancellation);
            _window = new Window { Content = Page, Width = width, Height = height };
            _window.Show(); _window.Activate();
            Refresh();
        }
        public void Refresh()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
            _window.CaptureRenderedFrame()?.Dispose();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
        public T Get<T>(string key) where T : Control => Page.GetVisualDescendants().OfType<T>()
            .SingleOrDefault(control => control.Name == "games-" + key)
            ?? throw new InvalidOperationException("The Games visual tree has no control named games-" + key + ".");
        public Visual? Hit(Point point) => _window.InputHitTest(point) as Visual;
        public Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, _window)
            ?? throw new InvalidOperationException("The control is not attached to the test window.");
        public void Click(Control control)
        {
            var point = Center(control);
            _window.MouseMove(point);
            _window.MouseDown(point, MouseButton.Left);
            _window.MouseUp(point, MouseButton.Left);
            Refresh();
        }
        public void PressEscape()
        {
            _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            _window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Refresh();
        }
        public void SelectAllText(TextBox input)
        {
            input.CaretIndex = 0;
            input.SelectionStart = 0;
            input.SelectionEnd = (input.Text ?? "").Length;
        }
        public void Type(string text)
        {
            foreach (var character in text)
            {
                _window.KeyTextInput(character.ToString());
                Refresh();
            }
        }
        public void Dispose() { Page.Dispose(); _window.Close(); }
    }

    private static async Task OpenContentsAsync(Mount host, Rig rig)
    {
        await host.Page.InitializeAsync(host.TestCancellation);
        await host.Page.OpenProjectAsync(rig.Project, host.TestCancellation);
        await host.Page.ActAsync("contents");
        host.Refresh();
    }

    private static void SelectFolder(Mount host, string folder)
    {
        var folders = host.Get<SelectingItemsControl>("contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>()
            .Single(item => item.ToString() == folder);
        host.Refresh();
    }

    private static async Task SettleAsync(Mount host)
    {
        var token = host.TestCancellation;
        for (var pass = 0; pass < 400; pass++)
        {
            host.Refresh();
            if (!host.Page.HasActiveWork) return;
            await Task.Delay(10, token);
        }
        host.Refresh();
        Assert.False(host.Page.HasActiveWork, "The Games action did not settle.");
    }

    private static void AssertPainted(Control control, Visual? hit, string what)
    {
        Assert.True(hit is not null && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
            what + " is painted but not reachable at its own centre; hit "
            + (hit as Control)?.Name + " (" + hit?.GetType().Name + ").");
    }

    [AvaloniaFact]
    public async Task Create_level_dialog_follows_the_browsed_Contents_folder()
    {
        using var rig = new Rig();
        using var host = new Mount(rig);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "materials");

        // The Create scene toolbar action opens the dialog in the folder the
        // owner is browsing, not at the project root.
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);
        var location = host.Get<TextBlock>("scene-create-project");
        var path = host.Get<TextBox>("scene-create-path");
        Assert.Contains("materials", location.Text, StringComparison.Ordinal);
        Assert.Equal("materials/new_level.tscn", path.Text);

        // Browsing another folder while the dialog is open updates its location
        // and its own suggestion instead of leaving a stale captured folder.
        SelectFolder(host, "scenes");
        Assert.Contains("scenes", location.Text, StringComparison.Ordinal);
        Assert.Equal("scenes/new_level.tscn", path.Text);

        // A path the owner typed is preserved when the folder changes; a bare
        // name is still created inside the folder the dialog now shows.
        host.Click(path);
        Assert.True(path.IsFocused, "Real pointer input on the level path must focus it.");
        host.SelectAllText(path);
        host.Type("typed_level");
        Assert.Equal("typed_level", path.Text);
        SelectFolder(host, "materials");
        Assert.Equal("typed_level", path.Text);
        Assert.Contains("materials", location.Text, StringComparison.Ordinal);

        var submit = host.Get<Button>("create-scene");
        AssertPainted(submit, host.Hit(host.Center(submit)), "Create scene");
        host.Click(submit);
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.True(File.Exists(Path.Combine(rig.Project, "materials", "typed_level.tscn")));
    }

    [AvaloniaFact]
    public async Task Add_dialog_level_row_creates_the_panel_in_the_browsed_folder()
    {
        using var rig = new Rig();
        using var host = new Mount(rig);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "scenes");

        // The Add dialog's shared level row reveals the same Create scene panel,
        // holding the folder that was being browsed when it was opened.
        host.Click(host.Get<Button>("contents-add"));
        await SettleAsync(host);
        Assert.True(host.Page.IsContentsCreateOpen);
        host.Click(host.Get<Button>("new-scene-from-contents"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);
        Assert.Contains("scenes", host.Get<TextBlock>("scene-create-project").Text, StringComparison.Ordinal);
        Assert.Equal("scenes/new_level.tscn", host.Get<TextBox>("scene-create-path").Text);
    }

    [AvaloniaFact]
    public async Task Closing_the_Contents_create_level_dialog_keeps_Contents_and_focus()
    {
        using var rig = new Rig();
        using var host = new Mount(rig);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "materials");

        // Closing the dialog with a real pointer click on its painted Close
        // action must return the owner to Contents, not jump to the Scene
        // destination, and must give focus back to the Create scene action.
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);
        var close = host.Get<Button>("scene-create-close");
        AssertPainted(close, host.Hit(host.Center(close)), "Close");
        host.Click(close);
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.True(host.Page.IsContentsViewOpen, "Closing the Create scene dialog from Contents must keep Contents visible.");
        Assert.StartsWith("Create scene closed.", host.Get<TextBlock>("status").Text, StringComparison.Ordinal);
        var create = host.Get<Button>("contents-create-level");
        var focused = (TopLevel.GetTopLevel(host.Page)?.FocusManager?.GetFocusedElement() as Control)?.Name;
        if (!create.IsFocused)
            Assert.Fail("Closing the dialog must return focus to its Create scene action, not a hidden Scene control. Focused: "
                + (focused ?? "none") + "; visible=" + create.IsEffectivelyVisible + "; enabled=" + create.IsEffectivelyEnabled + ".");

        // Escape dismisses only the temporary dialog and also keeps Contents.
        // Reopen through the same action rather than a second pointer click in
        // the just-closed layout, then use a real Escape key press.
        await host.Page.ActAsync("contents-create-level");
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);
        // A real click in the dialog's path field, then Escape, mirrors the
        // owner dismissing the temporary interaction from inside the dialog.
        host.Click(host.Get<TextBox>("scene-create-path"));
        host.PressEscape();
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.True(host.Page.IsContentsViewOpen, "Escape must not navigate away from Contents.");
        Assert.True(create.IsFocused, "Escape must restore focus to the Create scene action.");
    }

    [AvaloniaFact]
    public async Task Painted_level_controls_accept_real_pointer_input_at_laptop_geometry()
    {
        using var rig = new Rig();
        using var host = new Mount(rig);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "materials");
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);

        // Each dialog control is reached through the window's real hit test at the
        // centre of its own painted rectangle, not by invoking its handler. The
        // failure the owner reported was the painted rectangle and the hit area
        // disagreeing at laptop geometry.
        foreach (var key in new[] { "scene-create-path", "scene-create-type", "scene-create-lighting", "create-scene" })
        {
            var control = host.Get<Control>(key);
            Assert.True(control.IsEffectivelyVisible, key + " must be visible in the open dialog.");
            AssertPainted(control, host.Hit(host.Center(control)), key);
        }
        AssertPainted(host.Get<Button>("scene-create-close"), host.Hit(host.Center(host.Get<Button>("scene-create-close"))), "Close");

        var path = host.Get<TextBox>("scene-create-path");
        host.Click(path);
        host.SelectAllText(path);
        host.Type("laptop_level");
        Assert.Equal("laptop_level", path.Text);

        // Predicting where a picker's list is painted is not enough: the painted
        // picker itself must open from a real pointer click and Escape must close
        // only that temporary interaction, leaving the dialog open.
        var type = host.Get<ComboBox>("scene-create-type");
        Assert.True(type.IsEffectivelyEnabled, "The level type picker is present but disabled.");
        host.Click(type);
        Assert.True(type.IsDropDownOpen, "A real click on the painted level type picker must open its list.");
        host.PressEscape();
        Assert.False(type.IsDropDownOpen);
        Assert.True(host.Page.IsSceneCreationOpen);
        var lighting = host.Get<ComboBox>("scene-create-lighting");
        Assert.True(lighting.IsEffectivelyEnabled, "The lighting picker is present but disabled.");
        host.Click(lighting);
        Assert.True(lighting.IsDropDownOpen, "A real click on the painted lighting picker must open its list.");
        host.PressEscape();
        Assert.False(lighting.IsDropDownOpen);
        Assert.True(host.Page.IsSceneCreationOpen);

        var submit = host.Get<Button>("create-scene");
        Assert.True(submit.IsEffectivelyEnabled, "The Create scene action is present but disabled.");
        host.Click(submit);
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen, "A real click on the painted Create scene action must complete creation.");
        Assert.True(File.Exists(Path.Combine(rig.Project, "materials", "laptop_level.tscn")));
    }

    [AvaloniaFact]
    public async Task Painted_level_controls_accept_real_pointer_input_at_owner_geometry()
    {
        using var rig = new Rig();
        using var host = new Mount(rig, 1678, 896);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "materials");
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);

        // The owner's acceptance screenshot is roughly 1678x896. The same painted
        // controls that are reachable at laptop geometry must stay reachable here;
        // otherwise the dialog looks open but its buttons and pickers receive
        // pointer input somewhere other than where they are painted.
        foreach (var key in new[] { "scene-create-path", "scene-create-type", "scene-create-lighting", "create-scene" })
        {
            var control = host.Get<Control>(key);
            Assert.True(control.IsEffectivelyVisible, key + " must be visible in the open dialog.");
            AssertPainted(control, host.Hit(host.Center(control)), key);
        }
        var close = host.Get<Button>("scene-create-close");
        AssertPainted(close, host.Hit(host.Center(close)), "Close");
        var type = host.Get<ComboBox>("scene-create-type");
        host.Click(type);
        Assert.True(type.IsDropDownOpen,
            "A real click on the painted level type picker must open its list at owner geometry.");
        host.PressEscape();
        Assert.True(host.Page.IsSceneCreationOpen);
        var lighting = host.Get<ComboBox>("scene-create-lighting");
        host.Click(lighting);
        Assert.True(lighting.IsDropDownOpen,
            "A real click on the painted lighting picker must open its list at owner geometry.");
        host.PressEscape();
        host.Click(close);
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.True(host.Page.IsContentsViewOpen);
    }

    [AvaloniaFact]
    public async Task Switching_Manage_Game_destination_dismisses_the_open_create_level_dialog()
    {
        using var rig = new Rig();
        using var host = new Mount(rig);
        await OpenContentsAsync(host, rig);
        SelectFolder(host, "materials");
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);

        // A page-level dialog belongs to the destination that opened it. Entering
        // Project Settings while it is open left the stale dialog painted over an
        // unrelated page, so the next Contents action had to reclaim the screen.
        await host.Page.ActAsync("settings");
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen,
            "Changing Manage Game destination must dismiss the temporary Create scene dialog.");
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "games-create-scene" && button.IsEffectivelyVisible);
        // The footer must not keep asking for a form that is no longer painted.
        Assert.StartsWith("Create scene closed.", host.Get<TextBlock>("status").Text, StringComparison.Ordinal);

        // Returning to Contents starts from a clean browser, not a resurrected
        // dialog or a stale suggested path.
        await host.Page.ActAsync("contents");
        await SettleAsync(host);
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.True(host.Page.IsContentsViewOpen);
        Assert.DoesNotContain("Choose the new level", host.Get<TextBlock>("status").Text, StringComparison.Ordinal);
        host.Click(host.Get<Button>("contents-create-level"));
        await SettleAsync(host);
        Assert.True(host.Page.IsSceneCreationOpen);
        Assert.Equal("materials/new_level.tscn", host.Get<TextBox>("scene-create-path").Text);
    }
}
