using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesGraphAttachmentTests
{
    private const string Profile = "graph-attachment";
    private const string GraphPath = "scripts/logic.9to1graph.json";
    private const string ScriptPath = "scripts/generated.cs";
    private const string ScenePath = "level.tscn";
    private const string SceneText = "[gd_scene load_steps=2 format=3]\r\n" +
        "[ext_resource type=\"Script\" path=\"res://scripts/hand.gd\" id=\"hand\"]\r\n" +
        "; retain original scene\r\n[node name=\"World\" type=\"Node2D\"]\r\n" +
        "[node name=\"Target\" type=\"Node2D\" parent=\".\"]\r\nposition = Vector2(1.00, 2e0)\r\n" +
        "[node name=\"Other\" type=\"Node2D\" parent=\".\"]\r\nposition = Vector2(3, 4)\r\n" +
        "[node name=\"Scripted\" type=\"Node2D\" parent=\".\"]\r\nscript = ExtResource(\"hand\")\r\n";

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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-attachment-page-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public string OtherProject => Path.Combine(Root, "other-project");
        public Paths Paths { get; }
        public string Preferences => Path.Combine(Paths.DataDirectory, "Games", "workspace-" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile))).ToLowerInvariant() + ".json");
        public Rig()
        {
            Paths = new(Path.Combine(Root, "profile"));
            var graph = GamesGameplayGraph.Create(Guid.NewGuid()); var ready = Guid.NewGuid();
            graph = graph.AddNode(new(ready, GamesGameplayGraph.OnReady), new(ready, 0, 0), graph.Graph.Revision);
            foreach (var project in new[] { Project, OtherProject })
            {
                Directory.CreateDirectory(Path.Combine(project, "scripts"));
                File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Attachment fixture\"\n");
                File.WriteAllText(Path.Combine(project, ScenePath), SceneText, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(project, "other.tscn"), SceneText, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(project, "scripts/hand.gd"), "extends Node2D\n# Hand-authored fixture must remain unchanged.\n");
                File.WriteAllText(Path.Combine(project, GraphPath), graph.Serialize());
            }
        }
        public string FilePath(string relative) => Path.Combine(Project, relative);
        public Dictionary<string, string> ProjectHashes() => Directory.GetFiles(Project, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(Project, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mounted : IAsyncDisposable
    {
        public GamesWorkspacePage Page { get; }
        private readonly Window _window;
        private TextBox? _source;
        public Mounted(Rig rig, IGodotProjectWorkspace? workspace = null, Func<CancellationToken, Task>? authorize = null)
        {
            Page = new(rig.Paths, Profile, authorize ?? (token => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }),
                TestContext.Current.CancellationToken, workspace: workspace);
            _window = new Window { Content = Page, Width = 1500, Height = 1100 }; _window.Show(); Refresh();
        }
        public TextBox Source => _source ?? throw new InvalidOperationException("Materialize the real source editor in Development first.");
        public T Get<T>(string key) where T : Control => Page.AuthoredControls().OfType<T>()
            .SingleOrDefault(control => control.Name == "games-" + key)
            ?? throw new InvalidOperationException("The native Games visual tree has no control named games-" + key + ".");
        public void Refresh()
        {
            Dispatcher.UIThread.RunJobs(); _window.UpdateLayout();
            _source ??= Page.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(control => control.Name == "games-source");
        }
        public async Task Open(Rig rig)
        {
            await Page.InitializeAsync(TestContext.Current.CancellationToken);
            await Page.OpenProjectAsync(rig.Project, TestContext.Current.CancellationToken);
            await OpenFile("project.godot");
        }
        public async Task OpenFile(string relative)
        {
            await Act("assets");
            var files = Get<SelectingItemsControl>("files");
            files.SelectedItem = files.ItemsSource!.Cast<object>().Single(item => item.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
            await Act("open-file");
            await Act("development");
        }
        public async Task Export(Rig rig)
        {
            await Open(rig); await OpenFile(GraphPath);
            Get<TextBox>("graph-output-path").Text = ScriptPath;
            await Click("graph-generate"); await Click("graph-create-output");
            Assert.True(File.Exists(rig.FilePath(ScriptPath)));
            Assert.Contains(ScriptPath, Get<TextBlock>("graph-attachment-status").Text);
        }
        public async Task OpenScene()
        {
            var scenes = Get<SelectingItemsControl>("graph-attach-scene");
            scenes.SelectedItem = scenes.ItemsSource!.Cast<object>().Single(item => item.ToString() == ScenePath);
            await Click("graph-attach-open-scene");
        }
        public void SelectNode(string path)
        {
            var choices = Get<SelectingItemsControl>("authoring-nodes");
            choices.SelectedItem = choices.ItemsSource!.Cast<object>().Single(item => item.ToString()!.TrimStart().StartsWith(path + " · ", StringComparison.Ordinal));
            Refresh();
        }
        public async Task Act(string action) { await Page.ActAsync(action); Refresh(); }
        public async Task Click(string key)
        {
            var button = Get<Button>(key); Assert.True(button.IsEffectivelyVisible); Assert.True(button.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !Page.HasActiveWork); Refresh();
        }
        public async ValueTask DisposeAsync()
        {
            if (Page.HasDirtySource) { await Page.ActAsync("reload"); await Page.ActAsync("reload"); }
            await Page.StopEngineAuthoringAsync(); Page.Dispose(); _window.Close();
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!condition()) { await Task.Delay(1, timeout.Token); Dispatcher.UIThread.RunJobs(); }
    }
    private static GodotSourceSnapshot? Source(GamesWorkspacePage page) => typeof(GamesWorkspacePage)
        .GetField("_source", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page) as GodotSourceSnapshot;
    private static long SourceSession(GamesWorkspacePage page) => (long)typeof(GamesWorkspacePage)
        .GetField("_graphSourceSession", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
    private static Task AdmitSourceForRace(GamesWorkspacePage page, string relative)
    {
        // Failure injection re-enters the real source admission while another action
        // awaits. Successful workflows below use actual mounted CUI action controls.
        return (Task)typeof(GamesWorkspacePage).GetMethod("OpenSourceAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(page, [relative, TestContext.Current.CancellationToken, null, null])!;
    }

    [AvaloniaFact]
    public async Task Acknowledged_export_opens_selected_scene_and_prepares_one_journalled_draft_before_explicit_save()
    {
        using var rig = new Rig(); string saved;
        await using (var host = new Mounted(rig))
        {
            await host.Export(rig); var before = rig.ProjectHashes();
            await host.OpenScene(); host.SelectNode("Target");
            Assert.Contains("Target", host.Get<TextBlock>("graph-attachment-target").Text);
            await host.Click("graph-attach-prepare");
            Assert.True(host.Page.HasDirtySource);
            Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
            var draft = GodotSceneDocument.Parse(rig.Project, ScenePath, host.Source.Text!);
            Assert.Equal(ScriptPath, draft.GetNode("Target").ScriptPath);
            Assert.Equal("scripts/hand.gd", draft.GetNode("Scripted").ScriptPath);
            Assert.Null(draft.GetNode(".").ScriptPath); Assert.Null(draft.GetNode("Other").ScriptPath);
            Assert.Equal("Target", host.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
            var journals = Directory.GetFiles(rig.Paths.DataDirectory, "draft-*.json", SearchOption.AllDirectories)
                .Select(path => JsonSerializer.Deserialize<GamesDraftStore.Entry>(File.ReadAllText(path))!).ToArray();
            var journal = Assert.Single(journals, entry => entry.Base.RelativePath == ScenePath);
            Assert.Equal(host.Source.Text, journal.Text); Assert.Equal(SceneText, journal.Base.Text);
            Assert.Contains("Unsaved attachment draft", host.Get<TextBlock>("graph-attachment-status").Text);
            Assert.False(host.Get<Button>("graph-attach-prepare").IsEffectivelyEnabled);
            await host.Click("save-scene"); Assert.False(host.Page.HasDirtySource);
            saved = File.ReadAllText(rig.FilePath(ScenePath)); Assert.Equal(host.Source.Text, saved);
            Assert.Contains("Saved scene attachment", host.Get<TextBlock>("graph-attachment-status").Text);
            Assert.True(File.ReadAllBytes(rig.FilePath(ScenePath)).AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
            foreach (var (path, hash) in before.Where(pair => pair.Key != ScenePath)) Assert.Equal(hash, rig.ProjectHashes()[path]);
        }
        await using var reopened = new Mounted(rig);
        await reopened.Page.InitializeAsync(TestContext.Current.CancellationToken); reopened.Refresh();
        Assert.Equal(ScenePath, Source(reopened.Page)?.RelativePath); Assert.Equal(saved, Source(reopened.Page)?.Text);
        Assert.Equal(ScriptPath, GodotSceneDocument.Parse(rig.Project, ScenePath, saved).GetNode("Target").ScriptPath);
        Assert.False(reopened.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Previously_scripted_target_and_dirty_scene_are_refused_without_overwriting_the_existing_source()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Scripted"); var before = rig.ProjectHashes();
        Assert.False(host.Get<Button>("graph-attach-prepare").IsEffectivelyEnabled);
        await host.Act("graph-attach-prepare");
        Assert.Contains("already declares a script", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource);
        host.SelectNode("Target"); host.Source.Text += "; newer scene draft\n";
        await host.Act("graph-attach-prepare");
        Assert.True(host.Page.HasDirtySource); Assert.EndsWith("; newer scene draft\n", host.Source.Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaTheory]
    [InlineData(GraphPath)]
    [InlineData(ScriptPath)]
    public async Task Changed_saved_graph_or_script_retires_the_receipt_and_keeps_the_scene_clean(string changedPath)
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
        File.AppendAllText(rig.FilePath(changedPath), "\n"); var before = rig.ProjectHashes();
        await host.Click("graph-attach-prepare");
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("changed after script creation", host.Get<TextBlock>("status").Text);
        Assert.Contains("remains on disk", host.Get<TextBlock>("graph-attachment-status").Text);
        Assert.False(host.Get<Button>("graph-attach-prepare").IsEffectivelyEnabled);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    private sealed class GatedWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations
    {
        private readonly LocalGodotProjectWorkspace _inner = new();
        internal string? HoldNextRead;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<GodotProjectSnapshot> OpenAsync(string path, CancellationToken token = default) => _inner.OpenAsync(path, token);
        public async Task<GodotSourceSnapshot> ReadAsync(string root, string relative, CancellationToken token = default)
        {
            var source = await _inner.ReadAsync(root, relative, token);
            if (HoldNextRead == relative)
            { HoldNextRead = null; Entered.TrySetResult(); await Release.Task.WaitAsync(token); }
            return source;
        }
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default) => _inner.SaveAsync(root, expected, text, token);
        public Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relative, string text, CancellationToken token = default) => _inner.CreateSourceAsync(root, relative, text, token);
        public Task CreateDirectoryAsync(string root, string relative, CancellationToken token = default) => _inner.CreateDirectoryAsync(root, relative, token);
        public Task<GodotProjectFile> ImportAssetAsync(string root, string source, string relative, CancellationToken token = default) => _inner.ImportAssetAsync(root, source, relative, token);
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relative, CancellationToken token = default) => _inner.ReadAssetPreviewAsync(root, relative, token);
    }

    [AvaloniaTheory]
    [InlineData(GraphPath)]
    [InlineData(ScriptPath)]
    [InlineData(ScenePath)]
    public async Task Every_attachment_read_rejects_a_byte_identical_reopened_scene_session(string heldPath)
    {
        using var rig = new Rig(); var workspace = new GatedWorkspace(); await using var host = new Mounted(rig, workspace);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
        var before = rig.ProjectHashes(); var original = Source(host.Page); var session = SourceSession(host.Page);
        workspace.HoldNextRead = heldPath; var pending = host.Page.ActAsync("graph-attach-prepare");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await AdmitSourceForRace(host.Page, "other.tscn"); await AdmitSourceForRace(host.Page, ScenePath);
            Assert.Equal(original, Source(host.Page)); Assert.NotSame(original, Source(host.Page));
            Assert.True(SourceSession(host.Page) > session);
        }
        finally
        {
            workspace.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh();
        }
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("source session or draft changed", host.Get<TextBlock>("status").Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Both_actor_admissions_refuse_a_later_identical_scene_session(int admission)
    {
        using var rig = new Rig(); var armed = false; var calls = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Dispatcher.UIThread.VerifyAccess();
            if (armed && ++calls == admission) { armed = false; entered.TrySetResult(); await release.Task.WaitAsync(token); }
        }
        await using var host = new Mounted(rig, authorize: Authorize);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
        var before = rig.ProjectHashes(); var original = Source(host.Page); armed = true;
        var pending = host.Page.ActAsync("graph-attach-prepare");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await AdmitSourceForRace(host.Page, "other.tscn"); await AdmitSourceForRace(host.Page, ScenePath);
            Assert.Equal(original, Source(host.Page)); Assert.NotSame(original, Source(host.Page));
        }
        finally { release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh(); }
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("source session or draft changed", host.Get<TextBlock>("status").Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaTheory]
    [InlineData(GraphPath)]
    [InlineData(ScriptPath)]
    public async Task A_held_actor_admission_does_not_admit_an_export_changed_on_disk_during_the_wait(string changedPath)
    {
        using var rig = new Rig(); var armed = false; var calls = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (armed && ++calls == 2) { armed = false; entered.TrySetResult(); await release.Task.WaitAsync(token); }
        }
        await using var host = new Mounted(rig, authorize: Authorize);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target"); armed = true;
        Dictionary<string, string>? changedBytes = null;
        var pending = host.Page.ActAsync("graph-attach-prepare");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            File.AppendAllText(rig.FilePath(changedPath), "\n");
            changedBytes = rig.ProjectHashes();
        }
        finally { release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh(); }
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Equal(SceneText, File.ReadAllText(rig.FilePath(ScenePath)));
        Assert.Contains("changed after script creation", host.Get<TextBlock>("status").Text);
        Assert.Contains("remains on disk", host.Get<TextBlock>("graph-attachment-status").Text);
        Assert.False(host.Get<Button>("graph-attach-prepare").IsEffectivelyEnabled);
        Assert.NotNull(changedBytes);
        Assert.Equal(changedBytes.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task Scene_open_captures_its_admitted_session_before_the_real_preference_write_await()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig); await host.Export(rig);
        var before = rig.ProjectHashes();
        var gate = (SemaphoreSlim)typeof(GamesWorkspacePage).GetProperty("PreferencesGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(host.Page)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task? pending = null, away = null, back = null;
        try
        {
            var scenes = host.Get<SelectingItemsControl>("graph-attach-scene");
            scenes.SelectedItem = scenes.ItemsSource!.Cast<object>().Single(item => item.ToString() == ScenePath);
            pending = host.Page.ActAsync("graph-attach-open-scene");
            await Until(() => Source(host.Page)?.RelativePath == ScenePath);
            var admitted = Source(host.Page); var session = SourceSession(host.Page);
            away = AdmitSourceForRace(host.Page, "other.tscn");
            await Until(() => Source(host.Page)?.RelativePath == "other.tscn");
            back = AdmitSourceForRace(host.Page, ScenePath);
            await Until(() => Source(host.Page)?.RelativePath == ScenePath && !ReferenceEquals(Source(host.Page), admitted));
            Assert.Equal(admitted, Source(host.Page)); Assert.True(SourceSession(host.Page) > session);
        }
        finally
        {
            gate.Release();
            await Task.WhenAll(pending ?? Task.CompletedTask, away ?? Task.CompletedTask, back ?? Task.CompletedTask)
                .WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh();
        }
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("attachment scene changed", host.Get<TextBlock>("status").Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task A_late_read_cannot_attach_to_another_project_or_retire_that_projects_source()
    {
        using var rig = new Rig(); var workspace = new GatedWorkspace(); await using var host = new Mounted(rig, workspace);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target"); var before = rig.ProjectHashes();
        workspace.HoldNextRead = ScriptPath; var pending = host.Page.ActAsync("graph-attach-prepare");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await host.Page.OpenProjectAsync(rig.OtherProject, TestContext.Current.CancellationToken);
        }
        finally { workspace.Release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh(); }
        Assert.Null(Source(host.Page)); Assert.False(host.Page.HasDirtySource);
        Assert.False(File.Exists(Path.Combine(rig.OtherProject, ScriptPath)));
        Assert.Equal(SceneText, File.ReadAllText(Path.Combine(rig.OtherProject, ScenePath)));
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task Selection_changes_during_a_read_do_not_retarget_the_pending_generated_attachment()
    {
        using var rig = new Rig(); var workspace = new GatedWorkspace(); await using var host = new Mounted(rig, workspace);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target"); var before = rig.ProjectHashes();
        workspace.HoldNextRead = ScriptPath; var pending = host.Page.ActAsync("graph-attach-prepare");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            host.SelectNode("Other");
        }
        finally { workspace.Release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); host.Refresh(); }
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("selected scene object changed", host.Get<TextBlock>("status").Text);
        Assert.Equal("Other", host.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
        await Until(() => RememberedNode(rig) == "Other");
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    private static SemaphoreSlim PreferenceGate(GamesWorkspacePage page) => (SemaphoreSlim)typeof(GamesWorkspacePage)
        .GetProperty("PreferencesGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

    private static string? RememberedNode(Rig rig)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(rig.Preferences));
        return document.RootElement.GetProperty("Projects").EnumerateArray()
            .Single(project => project.GetProperty("Root").GetString() == rig.Project).GetProperty("Node").GetString();
    }

    [AvaloniaFact]
    public async Task Held_preferences_remember_the_latest_single_selection_and_preserve_attachment_feedback()
    {
        using var rig = new Rig(); var workspace = new GatedWorkspace();
        var selecting = false; var selectionAdmissions = 0;
        Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (selecting) selectionAdmissions++;
            return Task.CompletedTask;
        }
        await using var host = new Mounted(rig, workspace, Authorize);
        await host.Export(rig); await host.OpenScene();
        var before = rig.ProjectHashes();
        var gate = PreferenceGate(host.Page);
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task? pending = null;
        try
        {
            selecting = true; host.SelectNode("Target"); selecting = false;
            Assert.Equal(1, selectionAdmissions);
            workspace.HoldNextRead = ScriptPath; pending = host.Page.ActAsync("graph-attach-prepare");
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            selecting = true; host.SelectNode("Other"); selecting = false;
            Assert.Equal(2, selectionAdmissions);
            workspace.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); host.Refresh();
            Assert.Contains("selected scene object changed", host.Get<TextBlock>("status").Text);
            Assert.NotEqual("Other", RememberedNode(rig));
        }
        finally
        {
            selecting = false; gate.Release(); workspace.Release.TrySetResult();
            if (pending is not null) await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        await Until(() => RememberedNode(rig) == "Other");
        await gate.WaitAsync(TestContext.Current.CancellationToken); gate.Release(); host.Refresh();
        Assert.Contains("selected scene object changed", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Equal("Other", host.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(rig.Preferences)!, "*.tmp"));
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task A_late_failure_for_the_current_selection_does_not_replace_newer_attachment_feedback()
    {
        using var rig = new Rig(); var workspace = new GatedWorkspace();
        var armed = false; Task? heldAdmission = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task FailAfterRelease(CancellationToken token)
        {
            entered.TrySetResult(); await release.Task.WaitAsync(token);
            throw new UnauthorizedAccessException("Deliberate late preference admission failure.");
        }
        Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!armed) return Task.CompletedTask;
            armed = false; return heldAdmission = FailAfterRelease(token);
        }
        await using var host = new Mounted(rig, workspace, Authorize);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
        await Until(() => RememberedNode(rig) == "Target");
        var before = rig.ProjectHashes();
        workspace.HoldNextRead = ScriptPath; var pending = host.Page.ActAsync("graph-attach-prepare");
        string? refusal = null;
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            armed = true; host.SelectNode("Other");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            workspace.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); host.Refresh();
            refusal = host.Get<TextBlock>("status").Text;
            Assert.Contains("selected scene object changed", refusal);
        }
        finally
        {
            armed = false; release.TrySetResult(); workspace.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            if (heldAdmission is { } admission)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => admission.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
            // The failed authorization has no more I/O. Drain its already-registered UI
            // continuation before inspecting feedback; no delay or weaker assertion is used.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); host.Refresh();
        }
        Assert.NotNull(refusal); Assert.Equal(refusal, host.Get<TextBlock>("status").Text);
        Assert.Equal("Target", RememberedNode(rig));
        Assert.Equal("Other", host.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task A_current_selection_failure_is_reported_when_no_newer_feedback_intervened()
    {
        using var rig = new Rig(); var fail = false;
        Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (fail) throw new UnauthorizedAccessException("Current preference admission failed.");
            return Task.CompletedTask;
        }
        await using var host = new Mounted(rig, authorize: Authorize);
        await host.Export(rig); await host.OpenScene();
        var remembered = RememberedNode(rig); var before = rig.ProjectHashes();
        fail = true;
        try
        {
            host.SelectNode("Target");
            Assert.Contains("selection could not be remembered: Current preference admission failed.", host.Get<TextBlock>("status").Text);
            Assert.Equal(remembered, RememberedNode(rig));
            Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
            Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
        }
        finally { fail = false; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Latest_selection_survives_a_same_scene_edit_save_and_reopen_while_its_authorization_waits(bool openSourceView)
    {
        using var rig = new Rig(); var armed = false; Task? heldAdmission = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!armed) return Task.CompletedTask;
            armed = false; entered.TrySetResult();
            return heldAdmission = release.Task.WaitAsync(token);
        }
        string saved;
        await using (var host = new Mounted(rig, authorize: Authorize))
        {
            await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
            await Until(() => RememberedNode(rig) == "Target");
            var originalSource = Source(host.Page); var before = rig.ProjectHashes();
            armed = true;
            try
            {
                host.SelectNode("Other");
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                host.Get<NumericUpDown>("position-x").Value = 17;
                await host.Click("apply-transform");
                Assert.True(host.Page.HasDirtySource);
                await host.Click("save-scene");
                Assert.False(host.Page.HasDirtySource); Assert.NotSame(originalSource, Source(host.Page));
                saved = File.ReadAllText(rig.FilePath(ScenePath));
                Assert.NotEqual(SceneText, saved); Assert.Equal(host.Source.Text, saved);
                Assert.Equal(17f, GodotSceneDocument.Parse(rig.Project, ScenePath, saved).GetNode("Other").Position.X);
                if (openSourceView) await host.Act("scene-source");
                Assert.Equal("Target", RememberedNode(rig));
            }
            finally
            {
                armed = false; release.TrySetResult();
                if (heldAdmission is { } admission) await admission.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); host.Refresh();
            }
            await Until(() => RememberedNode(rig) == "Other");
            foreach (var (path, hash) in before.Where(pair => pair.Key != ScenePath)) Assert.Equal(hash, rig.ProjectHashes()[path]);
        }
        await using var reopened = new Mounted(rig);
        await reopened.Page.InitializeAsync(TestContext.Current.CancellationToken); reopened.Refresh();
        Assert.Equal(ScenePath, Source(reopened.Page)?.RelativePath); Assert.Equal(saved, Source(reopened.Page)?.Text);
        await reopened.Act("2d");
        Assert.Equal("Other", reopened.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
        Assert.False(reopened.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task An_older_authorized_preference_save_cannot_publish_a_newer_unadmitted_selection()
    {
        using var rig = new Rig(); var armed = false; Task? heldAdmission = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task FailAfterRelease(CancellationToken token)
        {
            entered.TrySetResult(); await release.Task.WaitAsync(token);
            throw new UnauthorizedAccessException("The newer selection was not admitted.");
        }
        Task Authorize(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!armed) return Task.CompletedTask;
            armed = false; return heldAdmission = FailAfterRelease(token);
        }
        await using var host = new Mounted(rig, authorize: Authorize);
        await host.Export(rig); await host.OpenScene(); var before = rig.ProjectHashes();
        var gate = PreferenceGate(host.Page);
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        var gateHeld = true;
        try
        {
            host.SelectNode("Target"); // Its actor passed; the real preference write is gated.
            armed = true; host.SelectNode("Other");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            gate.Release(); gateHeld = false;
            await Until(() => RememberedNode(rig) == "Target");
            Assert.Equal("Other", host.Page.GetVisualDescendants().OfType<GamesSceneViewport>().Single().SelectedPath);
        }
        finally
        {
            if (gateHeld) gate.Release();
            armed = false; release.TrySetResult();
            if (heldAdmission is { } admission)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => admission.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); host.Refresh();
        }
        Assert.Equal("Target", RememberedNode(rig));
        Assert.Contains("selection could not be remembered: The newer selection was not admitted.", host.Get<TextBlock>("status").Text);
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task A_changed_scene_disk_baseline_is_not_replaced_by_an_attachment_draft()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target");
        File.AppendAllText(rig.FilePath(ScenePath), "; external scene change\n"); var before = rig.ProjectHashes();
        await host.Click("graph-attach-prepare");
        Assert.False(host.Page.HasDirtySource); Assert.Equal(SceneText, host.Source.Text);
        Assert.Contains("selected scene changed on disk", host.Get<TextBlock>("status").Text);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaFact]
    public async Task Opening_a_scene_with_recovery_source_preserves_it_and_never_prepares_an_attachment_over_it()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig); await host.Export(rig);
        var workspace = new LocalGodotProjectWorkspace();
        var baseline = await workspace.ReadAsync(rig.Project, ScenePath, TestContext.Current.CancellationToken);
        var recovered = SceneText + "; recovered owner draft\n";
        using (var journal = new GamesDraftStore(rig.Preferences, rig.Project, ScenePath)) journal.Write(baseline, recovered);
        var before = rig.ProjectHashes(); await host.OpenScene();
        Assert.True(host.Page.HasDirtySource); Assert.Equal(recovered, host.Source.Text);
        Assert.Contains("recovered, changed or unsaved source", host.Get<TextBlock>("status").Text);
        await host.Act("graph-attach-prepare");
        Assert.Equal(recovered, host.Source.Text); Assert.True(host.Page.HasDirtySource);
        Assert.Equal(before.OrderBy(pair => pair.Key), rig.ProjectHashes().OrderBy(pair => pair.Key));
    }

    [AvaloniaTheory]
    [InlineData(GraphPath)]
    [InlineData(ScriptPath)]
    public async Task Editing_graph_or_generated_source_retires_the_receipt_and_raw_scene_edits_do_not_keep_a_stale_attachment_label(string changedPath)
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Export(rig); await host.OpenScene(); host.SelectNode("Target"); await host.Click("graph-attach-prepare");
        await host.Act("development");
        host.Source.Text = SceneText;
        Assert.DoesNotContain("Unsaved attachment draft", host.Get<TextBlock>("graph-attachment-status").Text);
        Assert.DoesNotContain("Saved scene attachment", host.Get<TextBlock>("graph-attachment-status").Text);
        await host.OpenFile(changedPath); host.Source.Text += "\n";
        Assert.Contains("changed in the editor", host.Get<TextBlock>("graph-attachment-status").Text);
        Assert.Equal(SceneText, File.ReadAllText(rig.FilePath(ScenePath)));
    }
}
