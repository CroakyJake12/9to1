using System.Security.Cryptography;
using System.Text;
using Avalonia;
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

public sealed class GamesNativeGraphTests
{
    private const string Profile = "native-graph";
    private const string GraphPath = "scripts/gameplay.9to1graph.json";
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
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-native-graph-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public string OtherProject => Path.Combine(Root, "other");
        public Paths Paths { get; }
        public string Preferences => Path.Combine(Paths.DataDirectory, "Games", "workspace-" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile))).ToLowerInvariant() + ".json");
        public Rig()
        {
            Paths = new(Path.Combine(Root, "profile"));
            foreach (var project in new[] { Project, OtherProject })
            {
                Directory.CreateDirectory(Path.Combine(project, "scripts"));
                File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Graph fixture\"\n");
                File.WriteAllText(Path.Combine(project, "level.tscn"), "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n");
                File.WriteAllText(Path.Combine(project, "scripts", "handwritten.gd"), "extends Node2D\n# Keep this source exactly.\n");
                File.WriteAllText(Path.Combine(project, "scripts", "handwritten.cs"),
                    "using Godot;\n\npublic partial class handwritten : Node2D\n{\n}\n");
            }
        }
        public string FilePath(string relative = GraphPath, bool other = false) => Path.Combine(other ? OtherProject : Project, relative);
        public void Write(GamesGameplayGraph graph, string relative = GraphPath, bool other = false) => File.WriteAllText(FilePath(relative, other), graph.Serialize());
        public void Dispose() => Directory.Delete(Root, true);
    }
    private sealed class Mounted : IAsyncDisposable
    {
        public GamesWorkspacePage Page { get; }
        private readonly Window _window;
        private GamesGraphCanvas? _canvas;
        private TextBox? _source;
        public Mounted(Rig rig, IGodotProjectWorkspace? workspace = null, Func<CancellationToken, Task>? authorize = null,
            int width = 1500, int height = 1100)
        {
            Page = new(rig.Paths, Profile, authorize ?? (_ => Task.CompletedTask), TestContext.Current.CancellationToken, workspace: workspace);
            _window = new Window { Content = Page, Width = width, Height = height }; _window.Show(); Refresh();
        }
        public GamesGraphCanvas Canvas => _canvas ??= Get<GamesGraphCanvas>("graph-canvas");
        public TextBox Source => _source ??= Get<TextBox>("source");
        public T Get<T>(string name) where T : Control => Page.AuthoredControls().OfType<T>().Single(control => control.Name == "games-" + name);
        public void Refresh()
        {
            Dispatcher.UIThread.RunJobs(); _window.UpdateLayout();
            // Retain only controls actually materialized by the native CUI. A hidden
            // section may be detached lazily; its original mounted source owner persists.
            _source ??= Page.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(control => control.Name == "games-source");
            _canvas ??= Page.GetVisualDescendants().OfType<GamesGraphCanvas>().SingleOrDefault(control => control.Name == "games-graph-canvas");
        }
        public async Task Open(Rig rig)
        {
            await Page.InitializeAsync(TestContext.Current.CancellationToken);
            await Page.OpenProjectAsync(rig.Project, TestContext.Current.CancellationToken);
            await OpenFile("project.godot"); // Materialize and retain the real existing source editor before visual mode hides it.
        }
        public async Task OpenFile(string relative)
        {
            await Act("assets");
            var files = Get<SelectingItemsControl>("files");
            files.SelectedItem = files.ItemsSource!.Cast<object>().Single(item => item.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
            await Act("open-file");
            await Act("development");
        }
        public async Task Act(string action) { await Page.ActAsync(action); Refresh(); }
        public async Task Click(string name)
        {
            var button = Get<Button>(name);
            Assert.True(button.IsEffectivelyVisible, name + " must be visible in the native CUI workflow.");
            Assert.True(button.IsEffectivelyEnabled, name + " must be enabled in the native CUI workflow.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (Page.HasActiveWork && DateTime.UtcNow < deadline)
            { await Task.Delay(1, TestContext.Current.CancellationToken); Refresh(); }
            Assert.False(Page.HasActiveWork, "Native graph action did not settle."); Refresh();
        }
        public async Task<Guid> Add(string action)
        { await Click(action); return Canvas.Selection.NodeId ?? throw new InvalidOperationException("Added node was not selected."); }
        public void Choose(string control, Guid id)
        {
            var select = Get<SelectingItemsControl>(control);
            select.SelectedItem = select.ItemsSource!.Cast<object>().Single(item => item.ToString()!.EndsWith(id.ToString("N")[..8], StringComparison.Ordinal));
            Refresh();
        }
        public async Task Connect(Guid from, string output, Guid to, string input)
        {
            Choose("graph-from-node", from); Get<SelectingItemsControl>("graph-from-port").SelectedItem = output;
            Choose("graph-to-node", to); Get<SelectingItemsControl>("graph-to-port").SelectedItem = input;
            await Click("graph-connect");
        }
        public async Task Select(GamesGraphSelection selection)
        { await Page.SubmitGraphCanvasRequestAsync(new GamesGraphSelectRequest(Canvas.Token!, selection)); Refresh(); }
        public async ValueTask DisposeAsync()
        {
            if (Page.HasDirtySource) { await Page.ActAsync("reload"); await Page.ActAsync("reload"); }
            await Page.StopEngineAuthoringAsync(); Page.Dispose(); _window.Close();
        }
    }

    private static GamesGameplayGraph Add(GamesGameplayGraph graph, string type, out Guid id, double? number = null, string? text = null)
    {
        id = Guid.NewGuid(); return graph.AddNode(new(id, type),
            new(id, graph.Graph.Nodes.Count * 260d, 30, number, text), graph.Graph.Revision);
    }
    private static GamesGameplayGraph Connect(GamesGameplayGraph graph, Guid from, string output, Guid to, string input)
        => graph.Connect(new(Guid.NewGuid(), from, output, to, input), graph.Graph.Revision);
    private static GamesGameplayGraph Complete(string text = "Owner's graph text")
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Add(graph, GamesGameplayGraph.OnReady, out var ready);
        graph = Add(graph, GamesGameplayGraph.SetPosition2D, out var move);
        graph = Add(graph, GamesGameplayGraph.Number, out var x, number: 13.5);
        graph = Add(graph, GamesGameplayGraph.Number, out var y, number: -24);
        graph = Add(graph, GamesGameplayGraph.Text, out var value, text: text);
        graph = Add(graph, GamesGameplayGraph.PrintText, out var print);
        graph = Connect(graph, ready, "next", move, "in");
        graph = Connect(graph, x, "value", move, "x"); graph = Connect(graph, y, "value", move, "y");
        graph = Connect(graph, move, "next", print, "in"); return Connect(graph, value, "value", print, "text");
    }

    [AvaloniaTheory]
    [InlineData(1500, 900)]
    [InlineData(1180, 900)]
    public async Task Selecting_literal_nodes_keeps_the_canvas_window_geometry_stable_without_editing_source(int width, int height)
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        var disk = File.ReadAllBytes(rig.FilePath());
        await using var host = new Mounted(rig, width: width, height: height);
        await host.Open(rig); await host.OpenFile(GraphPath);
        var source = host.Source.Text;
        var ready = graph.Graph.Nodes.Single(node => node.TypeName == GamesGameplayGraph.OnReady).NodeID;
        host.Choose("graph-nodes", ready);
        var canvas = host.Canvas;
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(canvas));
        Assert.True(canvas.IsEffectivelyVisible);
        Assert.Equal(width, window.ClientSize.Width); Assert.Equal(height, window.ClientSize.Height);
        Rect CanvasWindowBounds()
        {
            var origin = canvas.TranslatePoint(default(Point), window)
                ?? throw new InvalidOperationException("The graph canvas must remain mounted in its actual Window.");
            return new Rect(origin, canvas.Bounds.Size);
        }
        var baseline = CanvasWindowBounds();
        Assert.True(baseline.Width > 0 && baseline.Height > 0);
        foreach (var kind in new[] { GamesGameplayGraph.Number, GamesGameplayGraph.Text, GamesGameplayGraph.OnReady })
        {
            var node = graph.Graph.Nodes.First(item => item.TypeName == kind);
            host.Choose("graph-nodes", node.NodeID);
            Assert.Equal(node.NodeID, canvas.Selection.NodeId);
            if (kind == GamesGameplayGraph.Number)
                Assert.True(host.Get<TextBox>("graph-number").IsEffectivelyVisible);
            if (kind == GamesGameplayGraph.Text)
                Assert.True(host.Get<TextBox>("graph-text").IsEffectivelyVisible);
            if (kind == GamesGameplayGraph.OnReady)
                Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<TextBox>(), control =>
                    (control.Name is "games-graph-number" or "games-graph-text") && control.IsEffectivelyVisible);
            // Pointer-down selects synchronously. Expanding its inspector must not
            // change the Window-to-canvas coordinates used by the following drag.
            Assert.Equal(baseline, CanvasWindowBounds());
            Assert.Equal(source, host.Source.Text); Assert.False(host.Page.HasDirtySource);
            Assert.Equal(disk, File.ReadAllBytes(rig.FilePath()));
        }
    }

    [AvaloniaFact]
    public async Task Native_palette_literals_connections_save_reopen_and_reviewed_new_script_use_one_source_owner()
    {
        using var rig = new Rig();
        var config = File.ReadAllBytes(rig.FilePath("project.godot"));
        var scene = File.ReadAllBytes(rig.FilePath("level.tscn"));
        var handwritten = File.ReadAllBytes(rig.FilePath("scripts/handwritten.gd"));
        string saved, generated; Guid graphId; int revision;
        await using (var host = new Mounted(rig))
        {
            await host.Open(rig);
            await host.Act("assets");
            await host.Act("contents-add");
            host.Get<TextBox>("new-path").Text = GraphPath;
            await host.Click("graph-new");
            Assert.Equal(GraphPath, host.Get<TextBlock>("file-heading").Text);
            Assert.Empty(host.Canvas.Graph!.Graph.Nodes);
            Assert.True(host.Canvas.IsEffectivelyVisible);
            Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "games-source" && control.IsEffectivelyVisible);
            var initial = File.ReadAllText(rig.FilePath());
            var ready = await host.Add("graph-add-ready");
            var x = await host.Add("graph-add-number");
            host.Get<TextBox>("graph-number").Text = "13.5";
            host.Get<TextBox>("graph-x").Text = "-12.25"; host.Get<TextBox>("graph-y").Text = "40";
            await host.Click("graph-apply-node");
            var y = await host.Add("graph-add-number"); host.Get<TextBox>("graph-number").Text = "-24"; await host.Click("graph-apply-node");
            var text = await host.Add("graph-add-text");
            const string literal = "A quoted \"message\"\nUnicode 🌍; get_tree().quit(42) is text.";
            host.Get<TextBox>("graph-text").Text = literal; await host.Click("graph-apply-node");
            var move = await host.Add("graph-add-position"); var print = await host.Add("graph-add-print");
            await host.Connect(ready, "next", move, "in"); await host.Connect(x, "value", move, "x");
            await host.Connect(y, "value", move, "y"); await host.Connect(move, "next", print, "in");
            await host.Connect(text, "value", print, "text");
            Assert.True(host.Page.HasDirtySource); Assert.Equal(initial, File.ReadAllText(rig.FilePath()));
            Assert.Equal(-12.25, host.Canvas.Graph!.States.Single(state => state.NodeID == x).X);
            host.Page.PersistDraftNow();
            await host.Click("save"); Assert.False(host.Page.HasDirtySource);
            saved = File.ReadAllText(rig.FilePath()); Assert.Equal(host.Source.Text, saved);
            graphId = host.Canvas.Graph!.Graph.GraphID; revision = host.Canvas.Graph.Graph.Revision;
            host.Get<TextBox>("graph-output-path").Text = "scripts/reviewed.cs";
            await host.Click("graph-generate");
            generated = host.Get<TextBox>("graph-generated").Text!;
            Assert.Equal(GamesGameplayGraph.Deserialize(saved).CompileCsharp("reviewed", revision), generated);
            Assert.Contains("Position = new Vector2(13.5f, -24f);", generated);
            Assert.Contains("public partial class reviewed : Node2D", generated);
            Assert.DoesNotContain("get_tree().quit(42)", generated);
            await host.Click("graph-create-output");
            Assert.Equal(generated, File.ReadAllText(rig.FilePath("scripts/reviewed.cs")));
            Assert.Equal(GraphPath, host.Get<TextBlock>("file-heading").Text); Assert.False(host.Page.HasDirtySource);
            await host.Click("graph-toggle-source"); Assert.True(host.Source.IsEffectivelyVisible);
            Assert.Equal(saved, host.Source.Text);
        }
        await using var reopened = new Mounted(rig);
        await reopened.Page.InitializeAsync(TestContext.Current.CancellationToken); reopened.Refresh();
        Assert.True(reopened.Canvas.IsEffectivelyVisible);
        Assert.Equal(graphId, reopened.Canvas.Graph!.Graph.GraphID); Assert.Equal(revision, reopened.Canvas.Graph.Graph.Revision);
        await reopened.Click("graph-toggle-source"); Assert.True(reopened.Source.IsEffectivelyVisible);
        Assert.Equal(saved, reopened.Source.Text); Assert.Equal(saved, File.ReadAllText(rig.FilePath()));
        Assert.Equal(generated, File.ReadAllText(rig.FilePath("scripts/reviewed.cs")));
        Assert.Equal(config, File.ReadAllBytes(rig.FilePath("project.godot")));
        Assert.Equal(scene, File.ReadAllBytes(rig.FilePath("level.tscn")));
        Assert.Equal(handwritten, File.ReadAllBytes(rig.FilePath("scripts/handwritten.gd")));
    }

    [AvaloniaFact]
    public async Task Opening_graph_preserves_exact_JSON_and_BOM_until_an_explicit_edit_and_Save()
    {
        using var rig = new Rig(); var graph = Complete();
        var text = " \r\n" + graph.Serialize() + "\r\n  ";
        var bytes = new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        File.WriteAllBytes(rig.FilePath(), bytes);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        Assert.Equal(text, host.Source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Equal(bytes, File.ReadAllBytes(rig.FilePath()));
        await host.Click("graph-generate"); Assert.Equal(bytes, File.ReadAllBytes(rig.FilePath()));
        var number = graph.Graph.Nodes.First(node => node.TypeName == GamesGameplayGraph.Number);
        host.Choose("graph-nodes", number.NodeID); host.Get<TextBox>("graph-number").Text = "8";
        await host.Click("graph-apply-node"); Assert.Equal(bytes, File.ReadAllBytes(rig.FilePath()));
        await host.Click("save");
        var saved = File.ReadAllBytes(rig.FilePath()); Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, saved[..3]);
        Assert.Equal(8, GamesGameplayGraph.Deserialize(Encoding.UTF8.GetString(saved[3..])).States.Single(state => state.NodeID == number.NodeID).Number);
    }

    [AvaloniaTheory]
    [InlineData("syntax")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    public async Task Malformed_graph_open_clears_the_previous_graph_and_preview_but_retains_repairable_source(string kind)
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        var bad = kind switch
        {
            "syntax" => "{ broken JSON",
            "duplicate" => graph.Serialize().Replace("\"SchemaVersion\":1", "\"SchemaVersion\":99,\"SchemaVersion\":1", StringComparison.Ordinal),
            _ => graph.Serialize().Replace("\"SchemaVersion\":1", "\"Unknown\":true,\"SchemaVersion\":1", StringComparison.Ordinal)
        };
        const string path = "scripts/bad.9to1graph.json"; File.WriteAllText(rig.FilePath(path), bad);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        await host.Click("graph-generate"); var generated = host.Get<TextBox>("graph-generated"); Assert.NotEmpty(generated.Text!);
        await host.OpenFile(path);
        Assert.Equal(path, host.Get<TextBlock>("file-heading").Text); Assert.Null(host.Canvas.Graph); Assert.Null(host.Canvas.Token);
        Assert.Equal("", generated.Text); Assert.True(host.Source.IsEffectivelyVisible);
        Assert.False(host.Source.IsReadOnly); Assert.Equal(bad, host.Source.Text); Assert.Equal(bad, File.ReadAllText(rig.FilePath(path)));
        Assert.False(host.Get<Button>("graph-generate").IsEffectivelyEnabled);
        Assert.Contains("Visual graph unavailable", host.Get<TextBlock>("graph-status").Text); Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Old_canvas_requests_cannot_edit_new_drafts_identical_other_files_or_identical_other_projects()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph); rig.Write(graph, other: true);
        const string otherFile = "scripts/identical.9to1graph.json"; rig.Write(graph, otherFile);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        var node = graph.Graph.Nodes[0].NodeID; await host.Select(new(node));
        var old = host.Canvas.Token!;
        await host.Click("graph-toggle-source"); host.Source.Text += "\n"; var draft = host.Source.Text;
        await host.Page.SubmitGraphCanvasRequestAsync(new GamesGraphMoveRequest(old, node, 777, 888)); host.Refresh();
        Assert.Equal(draft, host.Source.Text); Assert.DoesNotContain(host.Canvas.Graph!.States, state => state.X == 777);
        await host.Act("reload"); await host.Act("reload");
        await host.OpenFile(otherFile); var otherSource = host.Source.Text;
        await host.Page.SubmitGraphCanvasRequestAsync(new GamesGraphMoveRequest(old, node, 777, 888));
        Assert.Equal(otherSource, host.Source.Text); Assert.False(host.Page.HasDirtySource);
        await host.Page.OpenProjectAsync(rig.OtherProject, TestContext.Current.CancellationToken); host.Refresh();
        await host.OpenFile(GraphPath);
        await host.Page.SubmitGraphCanvasRequestAsync(new GamesGraphMoveRequest(old, node, 777, 888));
        Assert.Equal(graph.Serialize(), host.Source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Contains("earlier source, file or project", host.Get<TextBlock>("status").Text);
        Assert.Equal(graph.Serialize(), File.ReadAllText(rig.FilePath()));
        Assert.Equal(graph.Serialize(), File.ReadAllText(rig.FilePath(otherFile)));
        Assert.Equal(graph.Serialize(), File.ReadAllText(rig.FilePath(other: true)));
    }

    [AvaloniaFact]
    public async Task Returning_to_an_identical_saved_graph_does_not_revive_a_retired_editor_session_gesture()
    {
        using var rig = new Rig(); var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Add(graph, GamesGameplayGraph.OnReady, out var ready);
        graph = Add(graph, GamesGameplayGraph.PrintText, out var print);
        rig.Write(graph);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        var retired = host.Canvas.Token!;
        await host.OpenFile("scripts/handwritten.gd"); await host.OpenFile(GraphPath);
        var current = host.Canvas.Token!;
        Assert.Equal(retired.SourceRevision, current.SourceRevision);
        Assert.Equal(retired.SourceSha, current.SourceSha); Assert.Equal(retired.BaselineSha, current.BaselineSha);
        Assert.NotEqual(retired.SourceSession, current.SourceSession);
        await host.Page.SubmitGraphCanvasRequestAsync(new GamesGraphConnectRequest(retired, ready, "next", print, "in"));
        Assert.Empty(host.Canvas.Graph!.Graph.Connections); Assert.False(host.Page.HasDirtySource);
        Assert.Equal(graph.Serialize(), host.Source.Text); Assert.Equal(graph.Serialize(), File.ReadAllText(rig.FilePath()));
        Assert.Contains("earlier source, file or project", host.Get<TextBlock>("status").Text);
    }

    [AvaloniaFact]
    public async Task Pending_authorization_cannot_apply_previous_literal_fields_over_newer_user_input()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var pause = false;
        async Task Authorize(CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!pause) return; pause = false; entered.SetResult(); await release.Task.WaitAsync(token);
        }
        await using var host = new Mounted(rig, authorize: Authorize); await host.Open(rig); await host.OpenFile(GraphPath);
        var number = graph.Graph.Nodes.First(node => node.TypeName == GamesGameplayGraph.Number);
        host.Choose("graph-nodes", number.NodeID); host.Get<TextBox>("graph-number").Text = "15";
        pause = true; var pending = host.Page.ActAsync("graph-apply-node");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            host.Get<TextBox>("graph-number").Text = "99";
        }
        finally { release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); host.Refresh(); }
        Assert.Equal("99", host.Get<TextBox>("graph-number").Text);
        Assert.Equal(graph.Serialize(), host.Source.Text); Assert.False(host.Page.HasDirtySource);
        Assert.Contains("fields changed", host.Get<TextBlock>("status").Text);
    }

    [AvaloniaFact]
    public async Task Incompatible_connection_and_incomplete_generation_preserve_the_draft_and_existing_disk()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        var text = graph.Graph.Nodes.Single(node => node.TypeName == GamesGameplayGraph.Text).NodeID;
        var move = graph.Graph.Nodes.Single(node => node.TypeName == GamesGameplayGraph.SetPosition2D).NodeID;
        await host.Connect(text, "value", move, "x");
        Assert.Equal(graph.Serialize(), host.Source.Text); Assert.False(host.Page.HasDirtySource);
        var removed = graph.Graph.Connections.Single(edge => edge.ToNodeID == move && edge.ToPort == "x");
        await host.Select(new(ConnectionId: removed.ConnectionID)); await host.Click("graph-disconnect");
        var incomplete = host.Source.Text; Assert.True(host.Page.HasDirtySource);
        Assert.DoesNotContain(host.Canvas.Graph!.Graph.Connections, edge => edge.ConnectionID == removed.ConnectionID);
        await host.Click("graph-generate");
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "games-graph-generated" && control.IsEffectivelyVisible);
        Assert.Equal(incomplete, host.Source.Text); Assert.Contains("unconnected required input", host.Get<TextBlock>("status").Text);
        await host.Select(new(move)); await host.Click("graph-remove-node");
        Assert.DoesNotContain(host.Canvas.Graph!.Graph.Connections, edge => edge.FromNodeID == move || edge.ToNodeID == move);
        Assert.Equal(graph.Serialize(), File.ReadAllText(rig.FilePath()));
    }

    [AvaloniaFact]
    public async Task Recovered_graph_draft_uses_its_original_baseline_and_refuses_external_save_conflict()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        var workspace = new LocalGodotProjectWorkspace(); var snapshot = await workspace.ReadAsync(rig.Project, GraphPath, TestContext.Current.CancellationToken);
        var number = graph.States.First(state => state.Number is not null);
        var draft = graph.SetNodeState(number with { Number = 88, X = 109.5 }, graph.Graph.Revision).Serialize();
        using (var journal = new GamesDraftStore(rig.Preferences, rig.Project, GraphPath)) journal.Write(snapshot, draft);
        var external = graph.Serialize() + "\n "; File.WriteAllText(rig.FilePath(), external);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        Assert.True(host.Page.HasDirtySource); Assert.Equal(draft, host.Source.Text);
        Assert.Equal(88, host.Canvas.Graph!.States.Single(state => state.NodeID == number.NodeID).Number);
        Assert.Contains("Recovered an unsaved draft", host.Get<TextBlock>("status").Text);
        Assert.Equal(external, File.ReadAllText(rig.FilePath()));
        await host.Click("save");
        Assert.True(host.Page.HasDirtySource); Assert.Equal(draft, host.Source.Text);
        Assert.Equal(external, File.ReadAllText(rig.FilePath()));
        Assert.Contains("changed", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Script_export_refuses_existing_destinations_and_a_changed_saved_graph_without_overwriting_any_source()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph);
        var handwritten = File.ReadAllBytes(rig.FilePath("scripts/handwritten.cs"));
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        host.Get<TextBox>("graph-output-path").Text = "scripts/handwritten.cs";
        await host.Click("graph-generate"); var preview = host.Get<TextBox>("graph-generated").Text;
        Assert.Contains("public partial class handwritten : Node2D", preview ?? "", StringComparison.Ordinal);
        await host.Click("graph-create-output");
        Assert.Equal(handwritten, File.ReadAllBytes(rig.FilePath("scripts/handwritten.cs")));
        File.WriteAllText(rig.FilePath(), graph.Serialize() + "\n");
        host.Get<TextBox>("graph-output-path").Text = "scripts/stale.cs";
        await host.Click("graph-generate"); await host.Click("graph-create-output");
        Assert.False(File.Exists(rig.FilePath("scripts/stale.cs")));
        Assert.Contains("public partial class stale : Node2D", host.Get<TextBox>("graph-generated").Text, StringComparison.Ordinal);
        Assert.Equal(graph.Serialize(), host.Source.Text);
        Assert.Contains("Graph changed on disk", host.Get<TextBlock>("status").Text);
    }

    private sealed class GatedWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations
    {
        private readonly LocalGodotProjectWorkspace _inner = new();
        internal bool PauseNextGraphRead;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<GodotProjectSnapshot> OpenAsync(string path, CancellationToken token = default) => _inner.OpenAsync(path, token);
        public async Task<GodotSourceSnapshot> ReadAsync(string root, string relative, CancellationToken token = default)
        {
            var source = await _inner.ReadAsync(root, relative, token);
            if (PauseNextGraphRead && relative == GraphPath)
            { PauseNextGraphRead = false; Entered.SetResult(); await Release.Task.WaitAsync(token); }
            return source;
        }
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default) => _inner.SaveAsync(root, expected, text, token);
        public Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relative, string text, CancellationToken token = default) => _inner.CreateSourceAsync(root, relative, text, token);
        public Task CreateDirectoryAsync(string root, string relative, CancellationToken token = default) => _inner.CreateDirectoryAsync(root, relative, token);
        public Task<GodotProjectFile> ImportAssetAsync(string root, string source, string relative, CancellationToken token = default) => _inner.ImportAssetAsync(root, source, relative, token);
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relative, CancellationToken token = default) => _inner.ReadAssetPreviewAsync(root, relative, token);
    }

    [AvaloniaFact]
    public async Task Export_service_rechecks_page_identity_on_UI_thread_after_its_background_disk_read_before_publication()
    {
        using var rig = new Rig(); var graph = Complete(); rig.Write(graph); var workspace = new GatedWorkspace();
        Task Authorize(CancellationToken token) { token.ThrowIfCancellationRequested(); Dispatcher.UIThread.VerifyAccess(); return Task.CompletedTask; }
        await using var host = new Mounted(rig, workspace, Authorize); await host.Open(rig); await host.OpenFile(GraphPath);
        host.Get<TextBox>("graph-output-path").Text = "scripts/blocked.cs"; await host.Click("graph-generate");
        workspace.PauseNextGraphRead = true; var pending = host.Page.ActAsync("graph-create-output");
        try
        {
            await workspace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await host.Page.OpenProjectAsync(rig.OtherProject, TestContext.Current.CancellationToken);
        }
        finally { workspace.Release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); host.Refresh(); }
        Assert.False(File.Exists(rig.FilePath("scripts/blocked.cs"))); Assert.False(File.Exists(rig.FilePath("scripts/blocked.cs", other: true)));
        Assert.Null(host.Canvas.Graph); Assert.False(host.Page.HasDirtySource);
        // Opening another project lands on its Contents browser; the refused graph
        // publication left no source draft and no generated file in either project.
        Assert.Contains("Graph fixture", host.Get<TextBlock>("contents-path").Text);
        await host.Act("development");
        Assert.Equal("Choose a source file", host.Get<TextBlock>("file-heading").Text);
        Assert.Contains("changed", host.Get<TextBlock>("status").Text);
    }

    [AvaloniaFact]
    public async Task Shared_text_amplification_is_refused_at_the_actual_workspace_output_byte_budget()
    {
        using var rig = new Rig(); var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Add(graph, GamesGameplayGraph.OnReady, out var previous);
        graph = Add(graph, GamesGameplayGraph.Text, out var text, text: new string('x', LocalGodotProjectWorkspace.MaximumSourceBytes / 3));
        for (var index = 0; index < 4; index++)
        {
            graph = Add(graph, GamesGameplayGraph.PrintText, out var print);
            graph = Connect(graph, previous, "next", print, "in"); graph = Connect(graph, text, "value", print, "text"); previous = print;
        }
        var source = graph.Serialize(); Assert.True(Encoding.UTF8.GetByteCount(source) < LocalGodotProjectWorkspace.MaximumSourceBytes);
        rig.Write(graph);
        await using var host = new Mounted(rig); await host.Open(rig); await host.OpenFile(GraphPath);
        await host.Click("graph-generate");
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "games-graph-generated" && control.IsEffectivelyVisible);
        Assert.Contains("complete generated script would exceed", host.Get<TextBlock>("status").Text);
        Assert.Equal(source, host.Source.Text); Assert.Equal(source, File.ReadAllText(rig.FilePath())); Assert.False(host.Page.HasDirtySource);
        Assert.False(File.Exists(rig.FilePath("scripts/gameplay.cs")));
    }

    [Fact]
    public void Output_preflight_does_not_reject_a_valid_script_that_fits_close_to_the_real_source_limit()
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Add(graph, GamesGameplayGraph.OnReady, out var ready);
        graph = Add(graph, GamesGameplayGraph.PrintText, out var print);
        graph = Add(graph, GamesGameplayGraph.Text, out var text, text: new string('x', 1_572_000));
        graph = Connect(graph, ready, "next", print, "in"); graph = Connect(graph, text, "value", print, "text");
        var generated = graph.CompileCsharp("gameplay", graph.Graph.Revision);
        Assert.InRange(Encoding.UTF8.GetByteCount(generated), LocalGodotProjectWorkspace.MaximumSourceBytes - 1200,
            LocalGodotProjectWorkspace.MaximumSourceBytes);
        GamesWorkspacePage.DemandGraphGeneratedBudget(graph);
    }
}
