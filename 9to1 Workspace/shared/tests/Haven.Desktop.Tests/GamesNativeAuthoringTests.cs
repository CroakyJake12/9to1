using System.Numerics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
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
        // Capture in the active test, before showing a window or pumping shared UI jobs.
        // Later helpers retain the token's cancellation semantics without re-reading an
        // ambient xUnit context after dispatch has crossed a context-lifetime boundary.
        public CancellationToken TestCancellation { get; } = TestContext.Current.CancellationToken;
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-native-authoring-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public string Scene => Path.Combine(Project, "level.tscn");
        public Paths Paths { get; }
        public Rig()
        {
            Directory.CreateDirectory(Project); Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Path.Combine(Project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Native authoring fixture\"\nrun/main_scene=\"res://level.tscn\"\n[display]\nwindow/size/viewport_width=1280\nwindow/size/viewport_height=720\n");
            File.WriteAllText(Path.Combine(Project, "movement.gd"), "extends CharacterBody3D\n@export var speed: float = 5.0\n");
            File.WriteAllText(Scene, """
                [gd_scene load_steps=3 format=3]

                [ext_resource type="Script" path="res://movement.gd" id="1_move"]
                [sub_resource type="BoxMesh" id="Box_real"]
                size = Vector3(2, 1, 3)

                [node name="Level" type="Node3D"]

                [node name="Player" type="CharacterBody3D" parent="."]
                transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 1, 3)
                script = ExtResource("1_move")
                speed = 5.0
                ; preserve this authored comment

                [node name="Mesh" type="MeshInstance3D" parent="Player"]
                mesh = SubResource("Box_real")

                [node name="HUD" type="Control" parent="."]
                anchor_right = 1.0
                anchor_bottom = 1.0

                [node name="Score" type="Label" parent="HUD"]
                offset_left = 24.0
                offset_top = 24.0
                offset_right = 214.0
                offset_bottom = 68.0
                text = "Score"
                """ + "\n");
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
    private sealed class Mounted : IAsyncDisposable
    {
        public GamesWorkspacePage Page { get; }
        public CancellationToken TestCancellation { get; }
        public Window Window => _window;
        private readonly Window _window;
        private bool _disposed;
        private Exception? _primaryFailure;
        public Mounted(Rig rig, int width = 1180, Func<CancellationToken, Task>? authorize = null,
            CancellationToken? testCancellation = null, int height = 900,
            GamesLevelDocumentRoute? levelDocument = null)
        {
            TestCancellation = testCancellation ?? rig.TestCancellation;
            Page = new(rig.Paths, "native-authoring", authorize ?? (_ => Task.CompletedTask), TestCancellation,
                levelDocument: levelDocument);
            _window = new Window { Content = Page, Width = width, Height = height };
            _window.Show(); Refresh();
        }
        public void Refresh() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        public async Task Open(Rig rig)
        { await Page.InitializeAsync(TestCancellation); await Page.OpenProjectAsync(rig.Project, TestCancellation); await Act("3d"); }
        public async Task Act(string action) { await Page.ActAsync(action); Refresh(); }
        public T Get<T>(string name) where T : Control => Page.AuthoredControls().OfType<T>()
            .SingleOrDefault(x => x.Name == "games-" + name)
            ?? throw new InvalidOperationException("The native Games visual tree has no control named games-" + name
                + ". Materialized controls: " + string.Join(", ", Page.AuthoredControls().OfType<Control>()
                    .Select(control => control.Name).Where(controlName => controlName is not null)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
        public GamesSceneViewport Viewport => Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single();
        public async Task Select(string path)
        {
            Viewport.SelectNode(path); Refresh();
            // Selection persistence is asynchronous and uses the same serialization gate.
            await Task.Delay(30, TestCancellation); Refresh();
        }
        private object? PageField(string name) => typeof(GamesWorkspacePage)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Page);
        public object? Field(string name) => PageField(name);
        public string DescribeWork()
        {
            // Capture ownership and source identity, never the complete source or profile.
            var source = PageField("_source") as GodotSourceSnapshot;
            var status = Page.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(control => control.Name == "games-status")?.Text ?? "";
            if (status.Length > 600) status = status[..600] + "…";
            return $"Active={Page.HasActiveWork}; Dirty={Page.HasDirtySource}; " +
                $"Action={(PageField("_action") as Task)?.Status}; Busy={PageField("_busy")}; " +
                $"Loading={PageField("_loadingProject")}; AuthoringStop={(PageField("_authoringStop") as Task)?.Status}; " +
                $"View={PageField("_activeView")}; Selected={PageField("_selectedSceneNode")}; " +
                $"Source={source?.RelativePath}; SourceSha256={source?.Sha256}; Revision={PageField("_sourceRevision")}; " +
                $"Status={status}";
        }
        public Exception CaptureFailure(Exception error, string phase)
        {
            var failure = new InvalidOperationException("Native authoring failed during " + phase + ". " + DescribeWork(), error);
            _primaryFailure ??= failure;
            return failure;
        }
        public async Task SettleAsync(CancellationToken token)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    Refresh();
                    await Task.Yield();
                    Refresh();
                    // Mouse release deliberately launches the production action without
                    // awaiting it. Join that exact task before inspecting or retiring its draft.
                    var owned = new[] { PageField("_action") as Task, PageField("_authoringStop") as Task }
                        .OfType<Task>().Distinct().ToArray();
                    foreach (var completed in owned.Where(task => task.IsCompleted && !task.IsCompletedSuccessfully))
                        await completed;
                    var pending = owned.Where(task => !task.IsCompleted).ToArray();
                    if (pending.Length == 0)
                    {
                        if (!Page.HasActiveWork) return;
                        throw new InvalidOperationException("Games reports active work without a joinable page action. " + DescribeWork());
                    }
                    var remaining = TimeSpan.FromSeconds(5) - elapsed.Elapsed;
                    if (remaining <= TimeSpan.Zero) throw new TimeoutException();
                    await Task.WhenAll(pending).WaitAsync(remaining, token);
                }
            }
            catch (TimeoutException error)
            { throw new TimeoutException("The UI designer action did not settle within five seconds. " + DescribeWork(), error); }
        }
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            var before = DescribeWork();
            try
            {
                // A reload sent while _busy is true is refused by the real action owner.
                // Wait first, then discard only this disposable fixture's unsaved draft.
                await SettleAsync(CancellationToken.None);
                if (Page.HasDirtySource)
                {
                    await Page.ActAsync("reload"); await SettleAsync(CancellationToken.None);
                    await Page.ActAsync("reload"); await SettleAsync(CancellationToken.None);
                }
                await Page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                await SettleAsync(CancellationToken.None);
                Page.Dispose(); _window.Close(); _disposed = true;
            }
            catch (Exception error)
            {
                var cleanup = new InvalidOperationException("Native authoring cleanup failed. Before: " + before +
                    ". After: " + DescribeWork(), error);
                if (_primaryFailure is not null)
                    throw new AggregateException("Native authoring failed and its cleanup also failed; both causes are retained.", _primaryFailure, cleanup);
                throw cleanup;
            }
        }
    }

    [AvaloniaFact]
    public async Task SceneHierarchyContextActions_OperateOnTheSelectedObject()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        var list = host.Get<ListBox>("authoring-nodes");
        // The hierarchy uses the canonical desktop menu component rather than a
        // private copy, so its surface, spacing and roles stay shared.
        Assert.IsType<Haven.Desktop.HavenUI.Components.HavenContextMenu>(list.ContextMenu);
        var menu = Assert.IsAssignableFrom<ContextMenu>(list.ContextMenu);
        static MenuItem[] Items(ContextMenu surface) => surface.Items.Cast<object>().OfType<MenuItem>().ToArray();

        // The menu offers real commands for the selected object; it is not a
        // decorative list of disabled labels. The owner can open the contextual
        // add dialog from the object it will parent.
        menu.Open(); host.Refresh();
        Assert.True(menu.IsOpen);
        var add = Assert.Single(Items(menu), item => (item.Header as string) == "Add child entity…");
        Assert.True(add.IsEnabled);
        var branch = Assert.Single(Items(menu), item => (item.Header as string) == "Collapse branch");
        Assert.True(branch.IsEnabled);
        // Each command names itself with the same outline glyph as the matching
        // toolbar action, so the menu's icon column is not an empty gutter.
        Assert.IsType<Image>(add.Icon);
        Assert.IsType<Image>(branch.Icon);
        Assert.IsType<Image>(Assert.Single(Items(menu), item => (item.Header as string) == "Open script or source").Icon);
        Assert.IsType<Image>(Assert.Single(Items(menu), item => (item.Header as string) == "Copy entity path").Icon);
        // The empty-selection hint is not a command and stays without an icon.
        Assert.Null(Assert.Single(Items(menu), item => (item.Header as string) == "Select an entity in the Scene Tree").Icon);
        Assert.True(Assert.Single(Items(menu), item => (item.Header as string) == "Open script or source").IsEnabled);
        Assert.True(Assert.Single(Items(menu), item => (item.Header as string) == "Copy entity path").IsEnabled);
        Assert.False(Assert.Single(Items(menu), item => (item.Header as string) == "Select an entity in the Scene Tree").IsVisible,
            "A selected object still showed the empty-selection hint.");
        foreach (var item in Items(menu).Where(item => item.IsVisible))
            Assert.True(item.IsEnabled, "The visible hierarchy command '" + item.Header + "' is disabled.");
        menu.Close();

        // A leaf object has no branch to collapse, so that command is absent
        // rather than a dead control.
        await host.Select("Player/Mesh");
        menu.Open(); host.Refresh();
        Assert.True(!Items(menu).Any(item => item.IsVisible
                && (item.Header as string) is "Collapse branch" or "Expand branch"),
            "A leaf object still offered a branch command. " + host.DescribeWork());
        var leafAdd = Assert.Single(Items(menu), item => (item.Header as string) == "Add child entity…");
        Assert.True(leafAdd.IsEnabled);
        menu.Close();

        // The contextual command opens the same real add dialog and names the
        // object that will receive the new child. Presenting that dialog must not
        // reset the realized hierarchy list beneath it.
        var rows = list.ItemsSource;
        leafAdd.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        host.Refresh();
        Assert.True(host.Page.IsComponentDialogOpen);
        Assert.Contains("Mesh", host.Get<TextBlock>("component-dialog-help").Text);
        Assert.Same(rows, list.ItemsSource);
        Assert.NotNull(list.SelectedItem);
    }

    [AvaloniaFact]
    public async Task Duplicate_entity_is_a_real_scene_draft_edit_until_the_ordinary_save()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        var authored = File.ReadAllBytes(rig.Scene);
        var list = host.Get<ListBox>("authoring-nodes");
        var menu = Assert.IsAssignableFrom<ContextMenu>(list.ContextMenu);
        MenuItem[] Items() => menu.Items.Cast<object>().OfType<MenuItem>().ToArray();
        menu.Open(); host.Refresh();
        var duplicate = Assert.Single(Items(), item => (item.Header as string) == "Duplicate entity");
        Assert.True(duplicate.IsEnabled);
        Assert.IsType<Image>(duplicate.Icon);
        duplicate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await host.SettleAsync(rig.TestCancellation);

        // The copy is a real draft edit, not a copied path, and disk only
        // changes when the ordinary Save scene action publishes it.
        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(authored, File.ReadAllBytes(rig.Scene));
        var draft = Assert.IsType<GodotSceneDocument>(host.Field("_sceneDocument"));
        var copy = draft.GetNode("Player2");
        Assert.Equal("CharacterBody3D", copy.Type);
        Assert.Equal(new Vector3(2, 1, 3), copy.Position);
        Assert.Equal("movement.gd", copy.ScriptPath);
        Assert.Equal(5, copy.Property("speed")!.Number);
        Assert.Equal("Player2", draft.GetNode("Player2/Mesh").Parent);
        Assert.Equal("Player", draft.GetNode("Player/Mesh").Parent);
        Assert.Equal("Player2", host.Viewport.SelectedPath);
        Assert.Equal("Player2", host.Get<TextBlock>("entity-name").Text);
        Assert.Contains("Duplicated Player as Player2", host.Get<TextBlock>("status").Text);

        await host.Act("save-scene");
        Assert.False(host.Page.HasDirtySource);
        var saved = File.ReadAllText(rig.Scene);
        Assert.Contains("[node name=\"Player2\" type=\"CharacterBody3D\" parent=\".\"]", saved);
        Assert.Contains("[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"Player2\"]", saved);
        Assert.Contains("; preserve this authored comment", saved);
    }

    [AvaloniaFact]
    public async Task SceneGraphCollapsesRealBranchesWithoutChangingSceneSource()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        var before = File.ReadAllBytes(rig.Scene);
        var list = host.Get<ListBox>("authoring-nodes");
        Assert.Contains(list.Items, row => row?.ToString()?.Contains("Mesh Component") == true);
        await host.Act("toggle-branch");
        Assert.DoesNotContain(list.Items, row => row?.ToString()?.Contains("Mesh Component") == true);
        await host.Act("toggle-branch");
        Assert.Contains(list.Items, row => row?.ToString()?.Contains("Mesh Component") == true);
        Assert.Equal(before, File.ReadAllBytes(rig.Scene));
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Native_views_share_real_node_identity_and_transform_edits_save_to_the_original_scene()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        Assert.Equal(GamesSceneViewKind.Perspective3D, host.Viewport.ViewKind);
        var mesh = Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player/Mesh");
        Assert.Equal(GamesPrimitiveKind.Box, mesh.Primitive); Assert.Equal(new Vector3(2, 1, 3), mesh.MeshSize);
        Assert.Equal(new Vector3(2, 1, 3), mesh.WorldPosition);
        host.Get<NumericUpDown>("position-x").Value = 4.5m;
        await host.Act("apply-transform");
        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(4.5f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player").Position.X);
        Assert.Equal(2f, GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene)).GetNode("Player").Position.X);
        Assert.True(host.Get<Button>("2d").IsEffectivelyEnabled);
        await host.Act("2d");
        Assert.Equal("Player", host.Viewport.SelectedPath); Assert.Equal(GamesSceneViewKind.Top2D, host.Viewport.ViewKind);
        Assert.Equal(4.5m, host.Get<NumericUpDown>("position-x").Value);
        await host.Act("save-scene");
        Assert.False(host.Page.HasDirtySource);
        var saved = File.ReadAllText(rig.Scene);
        Assert.Equal(4.5f, GodotSceneDocument.Parse(rig.Project, "level.tscn", saved).GetNode("Player").Position.X);
        Assert.Contains("; preserve this authored comment", saved);
        Assert.Contains("script = ExtResource(\"1_move\")", saved);
        await host.Act("entity-source");
        Assert.Equal("movement.gd", host.Get<TextBlock>("file-heading").Text);
        Assert.Contains("@export var speed", host.Get<TextBox>("source").Text);
    }

    [AvaloniaFact]
    public async Task Transform_axes_follow_the_selected_object_not_the_viewport_projection()
    {
        using var rig = new Rig();
        // A mixed scene: the 3D viewport stays open, but a Node2D is selected.
        // Its transform is still 2D, so it must not expose the Z position/scale
        // or the two extra rotation axes merely because the view is perspective.
        File.AppendAllText(rig.Scene, """

            [node name="Marker" type="Node2D" parent="."]
            position = Vector2(8, 6)
            rotation = 0.785398
            scale = Vector2(2, 3)
            """ + "\n");
        await using var host = new Mounted(rig, 1080);
        await host.Open(rig); await host.Select("Player");
        Assert.Equal(GamesSceneViewKind.Perspective3D, host.Viewport.ViewKind);
        Assert.True(host.Get<NumericUpDown>("position-z").IsEffectivelyVisible);
        Assert.True(host.Get<NumericUpDown>("rotation-x").IsEffectivelyVisible);
        Assert.True(host.Get<NumericUpDown>("scale-z").IsEffectivelyVisible);

        await host.Select("Marker");
        Assert.Equal(GamesSceneViewKind.Perspective3D, host.Viewport.ViewKind);
        // An invisible CUI control is not materialized in the rendered tree, so
        // its absence is the real observable form of "this axis is not offered".
        Control? Offered(string key) => host.Page.GetVisualDescendants().OfType<Control>()
            .SingleOrDefault(control => control.Name == "games-" + key);
        Assert.Null(Offered("position-z"));
        Assert.Null(Offered("rotation-x"));
        Assert.Null(Offered("rotation-y"));
        Assert.Null(Offered("scale-z"));
        var angle = host.Get<TextBlock>("auto-241");
        Assert.Equal("Angle", angle.Text);
        Assert.True(angle.IsEffectivelyVisible, "A 2D entity must label its single rotation field as Angle.");
        Assert.True(angle.Bounds.Width >= angle.DesiredSize.Width && angle.Bounds.Width >= 28,
            $"The Angle label only received {angle.Bounds.Width:0.#} px of the {angle.DesiredSize.Width:0.#} px its own text needs.");
        Assert.True(host.Get<NumericUpDown>("position-x").IsEffectivelyVisible);
        Assert.True(host.Get<NumericUpDown>("scale-y").IsEffectivelyVisible);
        Assert.Equal("Entity (2D) · Marker", ToolTip.GetTip(host.Get<TextBlock>("entity-role")) as string);
        Assert.Equal(8m, host.Get<NumericUpDown>("position-x").Value);
        Assert.Equal(6m, host.Get<NumericUpDown>("position-y").Value);
        Assert.Equal(45m, Math.Round(host.Get<NumericUpDown>("rotation-z").Value ?? 0m, 3));
        Assert.Equal(2m, host.Get<NumericUpDown>("scale-x").Value);
        Assert.Equal(3m, host.Get<NumericUpDown>("scale-y").Value);

        await host.Select("Player");
        Assert.True(host.Get<NumericUpDown>("position-z").IsEffectivelyVisible);
        Assert.True(host.Get<NumericUpDown>("rotation-x").IsEffectivelyVisible);
        Assert.True(host.Get<NumericUpDown>("scale-z").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Hud_content_anchor_and_width_edit_one_real_control_and_reopen_in_the_same_native_view()
    {
        using var rig = new Rig();
        await using (var host = new Mounted(rig, 700))
        {
            await host.Open(rig); await host.Act("ui"); await host.Select("HUD/Score");
            Assert.Equal(GamesSceneViewKind.Hud, host.Viewport.ViewKind);
            host.Get<TextBox>("hud-text").Text = "Collected toys";
            host.Get<SelectingItemsControl>("hud-anchor").SelectedIndex = 1;
            host.Get<NumericUpDown>("hud-x").Value = 30;
            host.Get<NumericUpDown>("hud-y").Value = 18;
            host.Get<NumericUpDown>("hud-width").Value = 240;
            await host.Act("apply-hud");
            Assert.True(host.Page.HasDirtySource);
            var preview = Assert.Single(host.Viewport.Nodes, x => x.NodePath == "HUD/Score");
            Assert.Equal("Collected toys", preview.HudText); Assert.Equal(240, preview.HudBounds!.Value.Width);
            Assert.Equal(1010, preview.HudBounds.Value.X);
            await host.Act("save-scene");
            var doc = GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene));
            var layout = doc.GetNode("HUD/Score").Control!;
            Assert.Equal("Collected toys", layout.Text); Assert.Equal(1, layout.AnchorLeft); Assert.Equal(-30, layout.OffsetRight);
            Assert.Equal(2f, doc.GetNode("Player").Position.X);
        }
        await using var reopened = new Mounted(rig, 700);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Equal(GamesSceneViewKind.Hud, reopened.Viewport.ViewKind);
        Assert.Equal("HUD/Score", reopened.Viewport.SelectedPath);
        Assert.Equal("Collected toys", reopened.Get<TextBox>("hud-text").Text);
    }

    [AvaloniaFact]
    public async Task Preview_starts_paused_preserves_authored_state_and_does_not_invent_script_execution()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        var authored = File.ReadAllBytes(rig.Scene);
        await host.Act("play-scene");
        Assert.Contains("Paused", host.Get<TextBlock>("viewport-mode").Text);
        Assert.Contains("actual scripts and physics", host.Get<TextBlock>("preview-info").Text);
        Assert.Equal(2f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player").Position.X);
        Assert.Equal(authored, File.ReadAllBytes(rig.Scene)); Assert.False(host.Page.HasDirtySource);
        await host.Act("preview-restart");
        Assert.Equal(2f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player").Position.X);
        Assert.Contains("Paused", host.Get<TextBlock>("viewport-mode").Text);
        await host.Act("stop-preview");
        Assert.Equal("Player", host.Viewport.SelectedPath);
        Assert.Equal(2m, host.Get<NumericUpDown>("position-x").Value);
        Assert.Equal(authored, File.ReadAllBytes(rig.Scene));
    }

    [AvaloniaFact]
    public async Task Native_scene_save_conflict_preserves_both_external_bytes_and_the_visual_draft()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        host.Get<NumericUpDown>("position-y").Value = 6;
        await host.Act("apply-transform");
        var external = File.ReadAllText(rig.Scene) + "; external owner edit\n";
        File.WriteAllText(rig.Scene, external);
        await host.Act("save-scene");
        Assert.True(host.Page.HasDirtySource); Assert.Equal(external, File.ReadAllText(rig.Scene));
        Assert.Equal(6f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player").Position.Y);
        Assert.Contains("changed", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Plain_node_breaks_spatial_inheritance_and_an_empty_preview_does_not_invent_a_player()
    {
        using var rig = new Rig();
        File.WriteAllText(rig.Scene, "[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\nposition = Vector3(8, 0, 0)\n[node name=\"Group\" type=\"Node\" parent=\".\"]\n[node name=\"Actual\" type=\"Node3D\" parent=\"Group\"]\nposition = Vector3(2, 0, 0)\n");
        await using var host = new Mounted(rig); await host.Open(rig);
        Assert.Equal(2f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Group/Actual").WorldPosition.X);
        await host.Act("play-scene");
        Assert.DoesNotContain(host.Viewport.Nodes, x => x.Name == "Player");
        Assert.Contains("No movement behaviour is inferred", host.Get<TextBlock>("preview-info").Text);
    }
}
