using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaTheory]
    [InlineData("2D · Node2D", "Node2D", "Sprite2D", "Top2D")]
    [InlineData("3D · Node3D", "Node3D", "Node3D", "Perspective3D")]
    public async Task Empty_project_can_create_a_scene_add_a_child_save_and_restore_the_native_view(
        string template, string rootType, string childType, string expectedView)
    {
        using var rig = EmptySceneCreationRig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "scenes"));
        var config = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        const string relative = "scenes/first.tscn";
        var path = Path.Combine(rig.Project, "scenes", "first.tscn");
        string saved;
        await using (var host = new Mounted(rig))
        {
            await OpenEmptySceneProjectAsync(host, rig);
            await host.Act("projects");
            Assert.True(host.Get<Button>("open-scene-creation").IsEffectivelyVisible);
            await host.Act("open-scene-creation");
            ConfigureSceneCreation(host, relative, template);
            await ClickAuthoringControlAsync(host, "create-scene");

            Assert.Equal(expectedView, host.Viewport.ViewKind.ToString());
            Assert.Equal(relative, host.Get<TextBlock>("scene-heading").Text);
            AssertSceneChoice(host, relative);
            Assert.False(host.Page.HasDirtySource);
            var initial = File.ReadAllText(path);
            var document = GodotSceneDocument.Parse(rig.Project, relative, initial);
            Assert.True(document.IsEditable);
            Assert.Equal(rootType, Assert.Single(document.Nodes).Type);
            Assert.True(host.Get<Button>("new-scene").IsEffectivelyVisible);
            Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "games-create-scene" && button.IsEffectivelyVisible);
            await host.Act("hierarchy-add");
            host.Get<SelectingItemsControl>("component-type").SelectedItem = childType;
            host.Get<TextBox>("component-name").Text = "Object";
            await ClickAuthoringControlAsync(host, "add-component");
            Assert.True(host.Page.HasDirtySource);
            Assert.Equal(initial, File.ReadAllText(path));
            await ClickAuthoringControlAsync(host, "save-scene");
            Assert.False(host.Page.HasDirtySource);
            saved = File.ReadAllText(path);
            Assert.Equal(childType, GodotSceneDocument.Parse(rig.Project, relative, saved).GetNode("Object").Type);
            Assert.Equal(config, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
        }
        await using var reopened = new Mounted(rig);
        await ReopenSceneAsync(reopened, relative);
        Assert.Equal(expectedView, reopened.Viewport.ViewKind.ToString());
        Assert.Equal(relative, reopened.Get<TextBlock>("scene-heading").Text);
        AssertSceneChoice(reopened, relative);
        Assert.Contains(reopened.Viewport.Nodes, node => node.NodePath == "Object");
        Assert.Equal(saved, File.ReadAllText(path));
        Assert.Equal(config, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
        Assert.Empty(Directory.GetFiles(rig.Project, "*.gd", SearchOption.AllDirectories));
    }

    [AvaloniaFact]
    public async Task Empty_project_can_create_a_full_canvas_UI_scene_and_place_a_real_palette_child()
    {
        using var rig = EmptySceneCreationRig();
        var config = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        var path = Path.Combine(rig.Project, "hud.tscn");
        await using (var host = new Mounted(rig, 1480))
        {
            await OpenEmptySceneProjectAsync(host, rig);
            ConfigureSceneCreation(host, "hud.tscn", "UI · CUI Canvas");
            await ClickAuthoringControlAsync(host, "create-scene");
            Assert.Equal(GamesSceneViewKind.Hud, host.Viewport.ViewKind);
            Assert.Equal(".", host.Viewport.SelectedPath);
            AssertSceneChoice(host, "hud.tscn");
            var original = File.ReadAllText(path);
            var root = Assert.Single(GodotSceneDocument.Parse(rig.Project, "hud.tscn", original).Nodes);
            Assert.Equal("Control", root.Type); Assert.True(root.Control!.IsSupported);
            Assert.Equal(1, root.Control.AnchorRight); Assert.Equal(1, root.Control.AnchorBottom);
            Assert.Equal(new Rect(0, 0, 1280, 720), Assert.Single(host.Viewport.Nodes).HudBounds!.Value);
            Assert.False(host.Page.HasDirtySource);

            await host.Act("development");
            var source = host.Get<TextBox>("source");
            await host.Act("ui"); await host.Select(".");
            await host.Act("hierarchy-add");
            var palette = host.Get<Button>("palette-label");
            BeginUiPointerDrag(host, palette);
            Assert.True(host.Viewport.TryGetHudScreenBounds(".", out var frame));
            var target = host.Viewport.TranslatePoint(new Point(frame.Left + frame.Width / 4,
                frame.Top + frame.Height / 4), UiWindow(host));
            Assert.NotNull(target);
            Assert.InRange(target.Value.X, 0, UiWindow(host).ClientSize.Width);
            Assert.InRange(target.Value.Y, 0, UiWindow(host).ClientSize.Height);
            UiWindow(host).MouseMove(target.Value); UiWindow(host).MouseUp(target.Value, MouseButton.Left);
            await SettleUiDesignerAsync(host);
            Assert.True(host.Page.HasDirtySource);
            Assert.Equal(original, File.ReadAllText(path));
            var drafted = GodotSceneDocument.Parse(rig.Project, "hud.tscn", source.Text!);
            Assert.Equal(2, drafted.Nodes.Count);
            Assert.Equal("Label", drafted.GetNode("Label").Type);
            Assert.InRange(drafted.GetNode("Label").Control!.OffsetLeft, 319, 321);
            Assert.InRange(drafted.GetNode("Label").Control!.OffsetTop, 179, 181);
            await ClickAuthoringControlAsync(host, "save-scene");
            Assert.False(host.Page.HasDirtySource);
            Assert.Equal(source.Text, File.ReadAllText(path));
            await host.Act("play-scene");
            Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "games-create-scene" && button.IsEffectivelyVisible);
            await ClickAuthoringControlAsync(host, "stop-preview");
        }
        await using var reopened = new Mounted(rig, 1480);
        await ReopenSceneAsync(reopened, "hud.tscn");
        Assert.Equal(GamesSceneViewKind.Hud, reopened.Viewport.ViewKind);
        AssertSceneChoice(reopened, "hud.tscn");
        Assert.Equal("Label", reopened.Viewport.SelectedPath);
        Assert.Equal(config, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
        Assert.Empty(Directory.GetFiles(rig.Project, "*.gd", SearchOption.AllDirectories));
    }

    [AvaloniaFact]
    public async Task Scene_creation_refuses_invalid_paths_missing_parents_and_existing_files_without_leaving_the_working_scene()
    {
        using var rig = EmptySceneCreationRig(); await using var host = new Mounted(rig);
        await OpenEmptySceneProjectAsync(host, rig);
        ConfigureSceneCreation(host, "working.tscn", "2D · Node2D");
        await ClickAuthoringControlAsync(host, "create-scene");
        var saved = File.ReadAllBytes(Path.Combine(rig.Project, "working.tscn"));
        var config = File.ReadAllBytes(Path.Combine(rig.Project, "project.godot"));
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "games-create-scene" && button.IsEffectivelyVisible);
        await host.Act("new-scene");
        foreach (var relative in new[] { "wrong.gd", "../escaped.tscn", Path.Combine(rig.Root, "absolute.tscn"),
                     "missing/new.tscn", ".godot/new.tscn", "working.tscn" })
        {
            ConfigureSceneCreation(host, relative, "UI · CUI Canvas");
            await ClickAuthoringControlAsync(host, "create-scene");
            Assert.Equal("working.tscn", host.Get<TextBlock>("scene-heading").Text);
            AssertSceneChoice(host, "working.tscn");
            Assert.Equal(GamesSceneViewKind.Top2D, host.Viewport.ViewKind);
            Assert.False(host.Page.HasDirtySource);
            Assert.Equal(saved, File.ReadAllBytes(Path.Combine(rig.Project, "working.tscn")));
            Assert.Equal(config, File.ReadAllBytes(Path.Combine(rig.Project, "project.godot")));
            Assert.DoesNotContain("Created and opened", host.Get<TextBlock>("status").Text);
        }
        Assert.Equal(new[] { "project.godot", "working.tscn" }, Directory.GetFiles(rig.Project)
            .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        Assert.False(File.Exists(Path.Combine(rig.Root, "escaped.tscn")));
        Assert.False(File.Exists(Path.Combine(rig.Root, "absolute.tscn")));
        Assert.False(Directory.Exists(Path.Combine(rig.Project, "missing")));
    }

    [AvaloniaFact]
    public async Task Scene_object_search_prefers_current_dimension_without_hiding_other_types()
    {
        using var rig = EmptySceneCreationRig();
        await using var host = new Mounted(rig);
        await OpenEmptySceneProjectAsync(host, rig);
        ConfigureSceneCreation(host, "picker.tscn", "2D · Node2D");
        await ClickAuthoringControlAsync(host, "create-scene");
        await host.Act("hierarchy-add");

        var search = host.Get<TextBox>("component-query");
        var types = host.Get<SelectingItemsControl>("component-type");
        var category = host.Get<ComboBox>("component-category");
        search.Text = "camera";
        await host.SettleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "Camera2D", "Camera3D" }, types.Items.OfType<string>().ToArray());
        Assert.Null(types.SelectedItem);
        Assert.False(host.Get<Button>("add-component").IsEffectivelyEnabled);

        category.SelectedItem = "3D";
        await host.SettleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Camera3D", Assert.Single(types.Items.OfType<string>()));
        search.Text = "not an object type";
        await host.SettleAsync(TestContext.Current.CancellationToken);
        Assert.Empty(types.Items);
        Assert.False(host.Get<Button>("add-component").IsEffectivelyEnabled);

        category.SelectedItem = "All types";
        search.Text = "Camera2D";
        await host.SettleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Camera2D", Assert.Single(types.Items.OfType<string>()));
        types.SelectedItem = "Camera2D";
        host.Get<TextBox>("component-name").Text = "FoundCamera";
        await ClickAuthoringControlAsync(host, "add-component");
        Assert.True(host.Page.HasDirtySource);
        Assert.Contains(host.Viewport.Nodes, node => node.NodePath == "FoundCamera" && node.Type == "Camera2D");
    }

    [AvaloniaFact]
    public async Task Scene_creation_is_disabled_for_a_dirty_draft_and_the_action_also_refuses_without_losing_it()
    {
        using var rig = EmptySceneCreationRig(); await using var host = new Mounted(rig);
        await OpenEmptySceneProjectAsync(host, rig);
        ConfigureSceneCreation(host, "working.tscn", "2D · Node2D");
        await ClickAuthoringControlAsync(host, "create-scene");
        await host.Act("development"); var source = host.Get<TextBox>("source"); await host.Act("2d");
        var saved = File.ReadAllBytes(Path.Combine(rig.Project, "working.tscn"));
        await host.Act("hierarchy-add");
        host.Get<SelectingItemsControl>("component-type").SelectedItem = "Node2D";
        host.Get<TextBox>("component-name").Text = "Unsaved";
        await ClickAuthoringControlAsync(host, "add-component");
        var draft = source.Text;
        await host.Act("new-scene");
        ConfigureSceneCreation(host, "blocked.tscn", "UI · CUI Canvas", canCreate: false);
        await host.Act("create-scene"); // Exercise the same refusal behind the disabled control.
        Assert.Contains("Save the current draft", host.Get<TextBlock>("status").Text);
        Assert.True(host.Page.HasDirtySource); Assert.Equal(draft, source.Text);
        Assert.Equal("working.tscn", host.Get<TextBlock>("scene-heading").Text);
        Assert.Contains(host.Viewport.Nodes, node => node.NodePath == "Unsaved");
        Assert.Equal(saved, File.ReadAllBytes(Path.Combine(rig.Project, "working.tscn")));
        Assert.False(File.Exists(Path.Combine(rig.Project, "blocked.tscn")));
    }

    [AvaloniaFact]
    public async Task Scene_request_captured_before_authorization_cannot_create_in_a_newly_selected_project()
    {
        using var rig = EmptySceneCreationRig();
        var other = MakeOtherEmptySceneProject(rig);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseOnce = false;
        async Task Authorize(CancellationToken token)
        {
            if (!pauseOnce) return;
            pauseOnce = false; entered.SetResult(); await release.Task.WaitAsync(token);
        }
        await using var host = new SceneCreationMount(rig, new LocalGodotProjectWorkspace(), Authorize);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "captured.tscn";
        pauseOnce = true;
        var action = host.Page.ActAsync("create-scene");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            await host.Page.OpenProjectAsync(other, rig.TestCancellation);
        }
        finally { release.TrySetResult(); await action.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation); host.Refresh(); }
        Assert.False(File.Exists(Path.Combine(rig.Project, "captured.tscn")));
        Assert.False(File.Exists(Path.Combine(other, "captured.tscn")));
        Assert.Contains("Other empty project", host.Get<TextBlock>("project").Text);
        Assert.Contains("changed", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Late_scene_read_cannot_replace_the_source_of_a_different_project()
    {
        using var rig = EmptySceneCreationRig(); var other = MakeOtherEmptySceneProject(rig);
        var workspace = new SceneCreationGateWorkspace { Stage = "read" };
        await using var host = new SceneCreationMount(rig, workspace);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
        var action = host.Page.ActAsync("create-scene");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            await host.Page.OpenProjectAsync(other, rig.TestCancellation);
        }
        finally { workspace.Release.TrySetResult(); await action.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation); host.Refresh(); }
        Assert.True(File.Exists(Path.Combine(rig.Project, "delayed.tscn")));
        Assert.False(File.Exists(Path.Combine(other, "delayed.tscn")));
        // The newly selected project opens at Contents; the source pane still reports
        // that no document from that project replaced the late read.
        await host.Act("development");
        Assert.Equal("Choose a source file", host.Get<TextBlock>("file-heading").Text);
        Assert.Contains("Other empty project", host.Get<TextBlock>("project").Text);
        Assert.Contains("Created delayed.tscn", host.Get<TextBlock>("status").Text);
        Assert.Contains("changed", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task A_source_edit_while_creation_finishes_is_preserved_and_the_created_file_is_reported_honestly()
    {
        using var rig = EmptySceneCreationRig(); var workspace = new SceneCreationGateWorkspace();
        await using var host = new SceneCreationMount(rig, workspace);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "working.tscn";
        await host.Page.ActAsync("create-scene"); await host.Page.ActAsync("development"); host.Refresh();
        var source = host.Get<TextBox>("source"); var original = source.Text!;
        workspace.Stage = "create";
        await host.Act("new-scene");
        host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
        var action = host.Page.ActAsync("create-scene");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            Assert.True(source.IsReadOnly);
            source.Text = original + "; newer draft arrived while the file provider completed\n";
        }
        finally { workspace.Release.TrySetResult(); await action.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation); host.Refresh(); }
        Assert.True(host.Page.HasDirtySource);
        Assert.Contains("newer draft arrived", source.Text);
        // The focused document's heading lives in the contextual Source pane, which
        // belongs to the Code destination; the Scene destination keeps the viewport.
        await host.Act("development");
        Assert.Equal("working.tscn", host.Get<TextBlock>("file-heading").Text);
        Assert.Equal(original, File.ReadAllText(Path.Combine(rig.Project, "working.tscn")));
        Assert.True(File.Exists(Path.Combine(rig.Project, "delayed.tscn")));
        Assert.Contains("Created delayed.tscn", host.Get<TextBlock>("status").Text);
        Assert.Contains("source changed", host.Get<TextBlock>("status").Text);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Created_scene_admission_preserves_external_content_or_a_recovery_draft_and_the_previous_source(bool recoveryDraft)
    {
        using var rig = EmptySceneCreationRig(); var workspace = new SceneCreationGateWorkspace();
        await using var host = new SceneCreationMount(rig, workspace);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "working.tscn";
        await host.Page.ActAsync("create-scene"); await host.Page.ActAsync("development"); host.Refresh();
        var source = host.Get<TextBox>("source"); var previous = source.Text!;
        workspace.Stage = "create";
        await host.Act("new-scene");
        host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
        var action = host.Page.ActAsync("create-scene");
        string? expectedDisk = null, journalPath = null;
        byte[]? journalBytes = null;
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            var baseline = await new LocalGodotProjectWorkspace().ReadAsync(rig.Project, "delayed.tscn", rig.TestCancellation);
            if (recoveryDraft)
            {
                expectedDisk = baseline.Text;
                var state = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "workspace-*.json"));
                using (var journal = new GamesDraftStore(state, rig.Project, "delayed.tscn"))
                    journal.Write(baseline, baseline.Text + "; recovered work must not disappear\n");
                journalPath = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json"));
                journalBytes = File.ReadAllBytes(journalPath);
            }
            else
            {
                expectedDisk = baseline.Text + "; another editor changed this newly created file\n";
                File.WriteAllText(Path.Combine(rig.Project, "delayed.tscn"), expectedDisk);
            }
        }
        finally { workspace.Release.TrySetResult(); await action.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation); host.Refresh(); }
        // The focused document's heading lives in the contextual Source pane.
        await host.Act("development");
        Assert.Equal("working.tscn", host.Get<TextBlock>("file-heading").Text);
        Assert.Equal(previous, source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Equal(expectedDisk, File.ReadAllText(Path.Combine(rig.Project, "delayed.tscn")));
        Assert.Contains("Created delayed.tscn", host.Get<TextBlock>("status").Text);
        Assert.Contains(recoveryDraft ? "recovery draft" : "changed before", host.Get<TextBlock>("status").Text);
        if (journalPath is not null) Assert.Equal(journalBytes, File.ReadAllBytes(journalPath));
    }

    [AvaloniaFact]
    public async Task Recreating_the_deleted_selected_scene_admits_the_new_snapshot_and_keeps_a_working_draft_lease()
    {
        using var rig = EmptySceneCreationRig();
        var path = Path.Combine(rig.Project, "delayed.tscn");
        string saved;
        await using (var host = new SceneCreationMount(rig, new LocalGodotProjectWorkspace()))
        {
            await host.Open(rig.Project);
            host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
            await host.Page.ActAsync("create-scene");
            await host.Page.ActAsync("development"); host.Refresh();
            var source = host.Get<TextBox>("source");
            var previous = source.Text!;
            File.Delete(path);
            await host.Act("new-scene");
            host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
            var templates = host.Get<SelectingItemsControl>("scene-create-type");
            templates.SelectedItem = Assert.Single(templates.Items.Cast<object>(), item => item.ToString() == "UI · CUI Canvas");

            await host.Page.ActAsync("create-scene"); host.Refresh();

            Assert.Contains("Created and opened delayed.tscn", host.Get<TextBlock>("status").Text);
            Assert.Equal("delayed.tscn", host.Get<TextBlock>("scene-heading").Text);
            Assert.NotEqual(previous, source.Text);
            Assert.Equal(File.ReadAllText(path), source.Text);
            Assert.Equal("Control", Assert.Single(GodotSceneDocument.Parse(rig.Project, "delayed.tscn", source.Text!).Nodes).Type);
            Assert.False(host.Page.HasDirtySource);

            await host.Page.ActAsync("development"); host.Refresh();
            Assert.Equal("delayed.tscn", host.Get<TextBlock>("file-heading").Text);
            source.Text += "; explicit edit after recreation\n";
            Assert.True(host.Page.HasDirtySource);
            await host.Page.ActAsync("save"); host.Refresh();
            Assert.False(host.Page.HasDirtySource);
            saved = File.ReadAllText(path);
            Assert.Equal(source.Text, saved);
            Assert.Contains("explicit edit after recreation", saved);
        }
        await using var reopened = new SceneCreationMount(rig, new LocalGodotProjectWorkspace());
        await reopened.Page.InitializeAsync(rig.TestCancellation); reopened.Refresh();
        await reopened.Page.ActAsync("development"); reopened.Refresh();
        Assert.Equal("delayed.tscn", reopened.Get<TextBlock>("file-heading").Text);
        Assert.Equal(saved, reopened.Get<TextBox>("source").Text);
        Assert.False(reopened.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Same_path_recreation_cannot_skip_a_conflicting_read_even_when_the_old_snapshot_matches_the_template()
    {
        using var rig = EmptySceneCreationRig(); var workspace = new SceneCreationGateWorkspace();
        await using var host = new SceneCreationMount(rig, workspace);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
        await host.Page.ActAsync("create-scene");
        await host.Page.ActAsync("development"); host.Refresh();
        var source = host.Get<TextBox>("source"); var previous = source.Text!;
        var path = Path.Combine(rig.Project, "delayed.tscn");
        File.Delete(path);
        workspace.Stage = "create";
        await host.Act("new-scene");
        host.Get<TextBox>("scene-create-path").Text = "delayed.tscn";
        var action = host.Page.ActAsync("create-scene");
        var external = previous + "; another editor changed the recreated target\n";
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            File.WriteAllText(path, external);
        }
        finally { workspace.Release.TrySetResult(); await action.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation); host.Refresh(); }

        Assert.Contains("Created delayed.tscn", host.Get<TextBlock>("status").Text);
        Assert.Contains("changed before", host.Get<TextBlock>("status").Text);
        Assert.DoesNotContain("Created and opened", host.Get<TextBlock>("status").Text);
        Assert.Equal(previous, source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Equal(external, File.ReadAllText(path));

        source.Text = previous + "; retained working draft after conflict\n";
        host.Page.PersistDraftNow();
        var journal = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json"));
        Assert.Contains("retained working draft after conflict", File.ReadAllText(journal));
        await host.Page.ActAsync("save"); host.Refresh();
        Assert.True(host.Page.HasDirtySource);
        Assert.Contains("retained working draft after conflict", source.Text);
        Assert.Equal(external, File.ReadAllText(path));
    }

    [AvaloniaFact]
    public async Task A_recovery_journal_from_before_target_deletion_is_preserved_when_creation_publishes_a_different_template()
    {
        using var rig = EmptySceneCreationRig(); var workspace = new LocalGodotProjectWorkspace();
        await using var host = new SceneCreationMount(rig, workspace);
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = "working.tscn";
        await host.Page.ActAsync("create-scene");
        await host.Page.ActAsync("development"); host.Refresh();
        var source = host.Get<TextBox>("source"); var previous = source.Text!;
        const string relative = "deleted-target.tscn";
        var path = Path.Combine(rig.Project, relative);
        var baseline = await workspace.CreateSourceAsync(rig.Project, relative,
            "[gd_scene format=3]\n[node name=\"Original\" type=\"Node2D\"]\n; original target before deletion\n",
            rig.TestCancellation);
        var state = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "workspace-*.json"));
        using (var journal = new GamesDraftStore(state, rig.Project, relative))
            journal.Write(baseline, baseline.Text + "; unsaved work from before target deletion\n");
        var journalPath = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "draft-*.json"));
        var journalBytes = File.ReadAllBytes(journalPath);
        File.Delete(path);
        await host.Act("new-scene");
        host.Get<TextBox>("scene-create-path").Text = relative;
        var templates = host.Get<SelectingItemsControl>("scene-create-type");
        templates.SelectedItem = Assert.Single(templates.Items.Cast<object>(), item => item.ToString() == "UI · CUI Canvas");

        await host.Page.ActAsync("create-scene"); host.Refresh();

        Assert.Contains("Created deleted-target.tscn", host.Get<TextBlock>("status").Text);
        Assert.Contains("recovery draft", host.Get<TextBlock>("status").Text);
        Assert.DoesNotContain("Created and opened", host.Get<TextBlock>("status").Text);
        // The focused document's heading lives in the contextual Source pane.
        await host.Act("development");
        Assert.Equal("working.tscn", host.Get<TextBlock>("file-heading").Text);
        Assert.Equal(previous, source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Equal(journalBytes, File.ReadAllBytes(journalPath));
        Assert.Equal("Control", Assert.Single(GodotSceneDocument.Parse(rig.Project, relative, File.ReadAllText(path)).Nodes).Type);
    }

    [AvaloniaFact]
    public async Task Creating_a_lit_level_persists_the_style_and_installs_the_level_runtime()
    {
        using var rig = EmptySceneCreationRig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "levels"));
        const string relative = "levels/lit.tscn";
        await using var host = new SceneCreationMount(rig, new LocalGodotProjectWorkspace());
        await host.Open(rig.Project);
        host.Get<TextBox>("scene-create-path").Text = relative;
        host.Get<SelectingItemsControl>("scene-create-type").SelectedItem = Assert.Single(
            host.Get<SelectingItemsControl>("scene-create-type").Items.Cast<object>(),
            item => item.ToString() == "2D · Node2D");
        host.Get<SelectingItemsControl>("scene-create-lighting").SelectedItem = "Lit";
        await host.Page.ActAsync("create-scene"); host.Refresh();

        var text = File.ReadAllText(Path.Combine(rig.Project, relative));
        Assert.Contains("metadata/_9to1_level = true", text);
        Assert.Contains("metadata/_9to1_lighting_style = \"lit\"", text);
        var document = GodotSceneDocument.Parse(rig.Project, relative, text);
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(document));
        Assert.True(GodotLevelStyle.IsLevel(document));
        Assert.True(File.Exists(Path.Combine(rig.Project, "addons/9to1_level_runtime/level_runtime.gd")));
        var configuration = File.ReadAllText(Path.Combine(rig.Project, "project.godot"));
        Assert.Contains("[autoload]", configuration);
        Assert.Contains("Level=\"*res://addons/9to1_level_runtime/level_runtime.gd\"", configuration);
        Assert.Equal("Scene runtime ready", host.Get<TextBlock>("level-runtime-state").Text);
        Assert.Contains("Lighting: Lit", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Applying_level_lighting_is_a_reversible_draft_and_saved_style_survives_reopen()
    {
        using var rig = new Rig();
        var baseline = File.ReadAllBytes(rig.Scene);
        await using (var host = new Mounted(rig))
        {
            await host.Open(rig);
            host.Get<SelectingItemsControl>("level-lighting").SelectedItem = "Lit";
            await host.Act("apply-level-lighting");
            Assert.True(host.Page.HasDirtySource, host.Get<TextBlock>("status").Text + " / selected="
                + host.Get<SelectingItemsControl>("level-lighting").SelectedItem);
            Assert.Equal(baseline, File.ReadAllBytes(rig.Scene));
            Assert.True(File.Exists(Path.Combine(rig.Project, "addons/9to1_level_runtime/level_runtime.gd")));
            Assert.Contains("Level=\"*res://addons/9to1_level_runtime/level_runtime.gd\"",
                File.ReadAllText(Path.Combine(rig.Project, "project.godot")));
            Assert.Equal("Scene runtime ready", host.Get<TextBlock>("level-runtime-state").Text);

            await host.Act("history-undo");
            Assert.False(host.Page.HasDirtySource);
            Assert.DoesNotContain("9to1_lighting_style", File.ReadAllText(rig.Scene));
            await host.Act("history-redo");
            Assert.True(host.Page.HasDirtySource);
            await ClickAuthoringControlAsync(host, "save-scene");
            Assert.False(host.Page.HasDirtySource);
            var saved = GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene));
            Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(saved));
        }
        await using var reopened = new Mounted(rig);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Equal("Lit", reopened.Get<SelectingItemsControl>("level-lighting").SelectedItem?.ToString());
        Assert.Equal("Scene runtime ready", reopened.Get<TextBlock>("level-runtime-state").Text);
    }

    [AvaloniaFact]
    public async Task Contents_add_creates_a_real_interface_material_and_script_and_opens_each_editor()
    {
        using var rig = EmptySceneCreationRig();
        Directory.CreateDirectory(Path.Combine(rig.Project, "assets"));
        await using var host = new Mounted(rig);
        await OpenEmptySceneProjectAsync(host, rig);
        await host.Act("contents");

        var folders = host.Get<SelectingItemsControl>("contents-folders");
        folders.SelectedItem = folders.Items.Cast<object>().Single(item => item.ToString() == "assets");
        host.Refresh();
        await host.Act("contents-add");
        Assert.StartsWith("assets/", host.Get<TextBox>("new-path").Text, StringComparison.Ordinal);

        // New interface starts the real scene creator with a Control root in the
        // current folder, and the created file is a real project scene.
        await ClickAuthoringControlAsync(host, "new-interface-from-contents");
        Assert.True(host.Get<Button>("create-scene").IsEffectivelyVisible);
        Assert.Equal("assets/new_interface.tscn", host.Get<TextBox>("scene-create-path").Text);
        Assert.Equal("UI · CUI Canvas", host.Get<SelectingItemsControl>("scene-create-type").SelectedItem?.ToString());
        await ClickAuthoringControlAsync(host, "create-scene");
        Assert.Equal(GamesSceneViewKind.Hud, host.Viewport.ViewKind);
        Assert.Equal("assets/new_interface.tscn", host.Get<TextBlock>("scene-heading").Text);
        var interfacePath = Path.Combine(rig.Project, "assets", "new_interface.tscn");
        Assert.Equal("Control", Assert.Single(GodotSceneDocument.Parse(
            rig.Project, "assets/new_interface.tscn", File.ReadAllText(interfacePath)).Nodes).Type);
        Assert.False(host.Page.HasDirtySource);

        // New material creates a real StandardMaterial3D resource and opens its
        // own source for editing. A bare name gains the .tres extension.
        await host.Act("contents");
        await host.Act("contents-add");
        host.Get<TextBox>("new-path").Text = "assets/test_material";
        await ClickAuthoringControlAsync(host, "new-material");
        await host.Act("development");
        Assert.Equal("assets/test_material.tres", host.Get<TextBlock>("file-heading").Text);
        Assert.Contains("[gd_resource type=\"StandardMaterial3D\"", host.Get<TextBox>("source").Text);
        Assert.True(File.Exists(Path.Combine(rig.Project, "assets", "test_material.tres")));

        // New script creates a real C# gameplay script and opens it in Code.
        await host.Act("contents");
        await host.Act("contents-add");
        host.Get<TextBox>("new-path").Text = "assets/test_script.cs";
        await ClickAuthoringControlAsync(host, "new-script");
        await host.Act("development");
        Assert.Equal("assets/test_script.cs", host.Get<TextBlock>("file-heading").Text);
        Assert.Equal("using Godot;\n\npublic partial class test_script : Node\n{\n}\n",
            host.Get<TextBox>("source").Text);
        Assert.True(File.Exists(Path.Combine(rig.Project, "assets", "test_script.cs")));

        // Repeating a creation path refuses the overwrite and keeps the real file.
        await host.Act("contents");
        await host.Act("contents-add");
        host.Get<TextBox>("new-path").Text = "assets/test_script.cs";
        await ClickAuthoringControlAsync(host, "new-script");
        Assert.Contains("already exists", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("using Godot;\n\npublic partial class test_script : Node\n{\n}\n",
            File.ReadAllText(Path.Combine(rig.Project, "assets", "test_script.cs")));
        Assert.False(host.Page.HasDirtySource);
    }

    private static Rig EmptySceneCreationRig()
    {
        var rig = new Rig();
        File.Delete(rig.Scene); File.Delete(Path.Combine(rig.Project, "movement.gd"));
        File.WriteAllText(Path.Combine(rig.Project, "project.godot"), "config_version=5\n\n[application]\n"
            + "config/name=\"Empty scene creation fixture\"\n\n[display]\n"
            + "window/size/viewport_width=1280\nwindow/size/viewport_height=720\n");
        return rig;
    }

    private static string MakeOtherEmptySceneProject(Rig rig)
    {
        var project = Directory.CreateDirectory(Path.Combine(rig.Root, "other-project")).FullName;
        File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Other empty project\"\n");
        return project;
    }

    private static async Task OpenEmptySceneProjectAsync(Mounted host, Rig rig)
    {
        Assert.Equal(new[] { "project.godot" }, Directory.GetFiles(rig.Project).Select(Path.GetFileName));
        await host.Page.InitializeAsync(rig.TestCancellation);
        await host.Page.OpenProjectAsync(rig.Project, rig.TestCancellation); host.Refresh();
        // A game opens at Contents. The level editor is a separate destination, and its
        // create action is reached from there rather than forced on project open.
        await host.Act("open-scene-creation"); host.Refresh();
        Assert.True(host.Get<Button>("create-scene").IsEffectivelyVisible);
    }

    private static void ConfigureSceneCreation(Mounted host, string relative, string template, bool canCreate = true)
    {
        var path = host.Get<TextBox>("scene-create-path");
        var type = host.Get<SelectingItemsControl>("scene-create-type");
        Assert.True(path.IsEffectivelyVisible); Assert.True(type.IsEffectivelyVisible);
        path.Text = relative;
        type.SelectedItem = Assert.Single(type.Items.Cast<object>(), item => item.ToString() == template);
        Assert.Equal(canCreate, host.Get<Button>("create-scene").IsEffectivelyEnabled);
    }

    private sealed class SceneCreationMount : IAsyncDisposable
    {
        public GamesWorkspacePage Page { get; }
        private readonly CancellationToken _testCancellation;
        private readonly Window _window;
        public SceneCreationMount(Rig rig, IGodotProjectWorkspace workspace, Func<CancellationToken, Task>? authorize = null)
        {
            _testCancellation = rig.TestCancellation;
            Page = new(rig.Paths, "scene-creation", authorize ?? (_ => Task.CompletedTask), _testCancellation, workspace: workspace);
            _window = new Window { Content = Page, Width = 1180, Height = 900 }; _window.Show(); Refresh();
        }
        public void Refresh() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        public async Task Act(string action) { await Page.ActAsync(action); Refresh(); }
        public T Get<T>(string name) where T : Control => Page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + name);
        public async Task Open(string project)
        {
            await Page.InitializeAsync(_testCancellation); await Page.OpenProjectAsync(project, _testCancellation);
            // Contents-first project open: enter the level editor through its visible
            // create-level action, the same route an owner follows.
            await Act("open-scene-creation");
        }
        public async ValueTask DisposeAsync()
        {
            if (Page.HasDirtySource) { await Page.ActAsync("reload"); await Page.ActAsync("reload"); }
            await Page.StopEngineAuthoringAsync(); Page.Dispose(); _window.Close();
        }
    }

    private sealed class SceneCreationGateWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations
    {
        private readonly LocalGodotProjectWorkspace _inner = new();
        public string? Stage { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task Pause(string stage, CancellationToken token)
        {
            if (Stage != stage) return;
            Stage = null; Entered.TrySetResult(); await Release.Task.WaitAsync(token);
        }
        public Task<GodotProjectSnapshot> OpenAsync(string path, CancellationToken token = default) => _inner.OpenAsync(path, token);
        public async Task<GodotSourceSnapshot> ReadAsync(string root, string relativePath, CancellationToken token = default)
        { if (relativePath == "delayed.tscn") await Pause("read", token); return await _inner.ReadAsync(root, relativePath, token); }
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default)
            => _inner.SaveAsync(root, expected, text, token);
        public async Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relativePath, string text, CancellationToken token = default)
        { var created = await _inner.CreateSourceAsync(root, relativePath, text, token); await Pause("create", token); return created; }
        public Task CreateDirectoryAsync(string root, string relativePath, CancellationToken token = default) => _inner.CreateDirectoryAsync(root, relativePath, token);
        public Task<GodotProjectFile> ImportAssetAsync(string root, string sourcePath, string relativePath, CancellationToken token = default)
            => _inner.ImportAssetAsync(root, sourcePath, relativePath, token);
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relativePath, CancellationToken token = default)
            => _inner.ReadAssetPreviewAsync(root, relativePath, token);
    }
}
