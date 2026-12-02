using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotGameplayScriptAttachmentTests
{
    private const string InitialScene = "[gd_scene load_steps=1 format=3]\r\n; retained scene comment\r\n" +
        "[node name=\"Root\" type=\"Node2D\"]\r\nmetadata/keep = {\"text\": \"untouched\"}\r\n" +
        "[node name=\"Target\" type=\"Node2D\" parent=\".\"] ; retained target header\r\n" +
        "position = Vector2(1.00, 2e0) ; retained position\r\n" +
        "[node name=\"Other\" type=\"Node2D\" parent=\".\"]\nvisible = false\n";
    private const string ScenePath = "scenes/main.tscn";
    private const string GraphPath = "logic.9to1graph.json";
    private const string ScriptPath = "scripts/generated.gd";
    private static string PureRoot => Path.Combine(Path.GetTempPath(), "9to1-pure-gameplay-attachment");

    private sealed record Inputs(GodotSceneDocument Document, GodotSourceSnapshot Scene,
        GodotGameplayGraphSnapshot Graph, GodotSourceSnapshot Script);

    private static GodotSourceSnapshot Snapshot(string path, string text, bool bom = false)
    {
        var bytes = new UTF8Encoding(false, true).GetBytes(text);
        if (bom) bytes = [0xef, 0xbb, 0xbf, .. bytes];
        return new(path, text, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bom);
    }

    private static GamesGameplayGraph CompleteGraph()
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        var ready = Guid.NewGuid(); var move = Guid.NewGuid(); var x = Guid.NewGuid(); var y = Guid.NewGuid();
        graph = graph.AddNode(new(ready, GamesGameplayGraph.OnReady), new(ready, 0, 0), graph.Graph.Revision);
        graph = graph.AddNode(new(move, GamesGameplayGraph.SetPosition2D), new(move, 120, 0), graph.Graph.Revision);
        graph = graph.AddNode(new(x, GamesGameplayGraph.Number), new(x, 0, 100, 13.5), graph.Graph.Revision);
        graph = graph.AddNode(new(y, GamesGameplayGraph.Number), new(y, 120, 100, -24), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), ready, "next", move, "in"), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), x, "value", move, "x"), graph.Graph.Revision);
        return graph.Connect(new(Guid.NewGuid(), y, "value", move, "y"), graph.Graph.Revision);
    }

    private static Inputs Create(string scene = InitialScene, bool bom = false)
    {
        var graph = CompleteGraph();
        var document = GodotSceneDocument.Parse(PureRoot, ScenePath, scene);
        return new(document, Snapshot(ScenePath, scene, bom),
            new(PureRoot, Snapshot(GraphPath, graph.Serialize(), bom), graph),
            Snapshot(ScriptPath, graph.CompileGdscript(graph.Graph.Revision), bom));
    }

    private static GodotGameplayScriptAttachmentDraft Prepare(Inputs input, string target = "Target") =>
        input.Document.PrepareGeneratedGameplayScriptAttachment(input.Document.SourceText,
            new(input.Document.ProjectRoot, ScenePath, target), input.Scene, input.Graph, input.Script);

    [Fact]
    public void Draft_retains_every_source_identity_and_changes_only_the_explicit_resource_and_script_spans()
    {
        var input = Create(bom: true);
        var draft = Prepare(input);
        var expected = InitialScene.Replace("load_steps=1", "load_steps=2", StringComparison.Ordinal)
            .Replace("format=3]\r\n", "format=3]\r\n" +
                "[ext_resource type=\"Script\" path=\"res://scripts/generated.gd\" id=\"9to1_script_1\"]\r\n", StringComparison.Ordinal)
            .Replace("; retained target header\r\n", "; retained target header\r\nscript = ExtResource(\"9to1_script_1\")\r\n", StringComparison.Ordinal);

        Assert.Equal(expected, draft.EditedText);
        Assert.Equal(input.Document.ProjectRoot, draft.ProjectRoot);
        Assert.Equal(input.Graph.Graph.Graph.GraphID, draft.GraphId);
        Assert.Equal(input.Graph.Graph.Graph.Revision, draft.GraphRevision);
        Assert.Same(input.Graph.Source, draft.GraphSource);
        Assert.Same(input.Script, draft.GeneratedScript);
        Assert.Same(input.Scene, draft.OriginalScene);
        Assert.Equal(input.Document.GetNode("Target").Identity, draft.Target);
        Assert.True(draft.OriginalScene.Utf8Bom);
        Assert.Equal(InitialScene, input.Document.SourceText);
        var edited = GodotSceneDocument.Parse(PureRoot, ScenePath, draft.EditedText);
        Assert.Equal(ScriptPath, edited.GetNode("Target").ScriptPath);
        Assert.Null(edited.GetNode(".").ScriptPath);
        Assert.Null(edited.GetNode("Other").ScriptPath);
    }

    [Fact]
    public void Existing_unassigned_script_resource_is_reused_without_rewriting_uid_path_or_null_comment()
    {
        const string scene = "[gd_scene load_steps=2 format=3]\r\n" +
            "[ext_resource type=\"Script\" uid=\"uid://abc123\" path=\"../scripts/generated.gd\" id=\"existing\"] ; keep\r\n" +
            "[node name=\"Root\" type=\"Node2D\"]\r\nscript  =  null ; explicit empty slot\r\n";
        var input = Create(scene);
        Assert.Equal(scene.Replace("=  null", "=  ExtResource(\"existing\")", StringComparison.Ordinal),
            Prepare(input, ".").EditedText);
        Assert.Equal(scene, input.Document.SourceText);
    }

    [Fact]
    public void A_generated_attachment_draft_cannot_replace_its_own_existing_assignment()
    {
        var input = Create();
        var attached = Prepare(input);
        var document = GodotSceneDocument.Parse(PureRoot, ScenePath, attached.EditedText);
        Assert.Throws<InvalidDataException>(() => Prepare(input with
        {
            Document = document, Scene = Snapshot(ScenePath, attached.EditedText)
        }));
        Assert.Equal(attached.EditedText, document.SourceText);
    }

    [Theory]
    [InlineData("ExtResource(\"hand\")")]
    [InlineData("ExtResource(\"generated\")")]
    [InlineData("SubResource(\"built_in\")")]
    [InlineData("load(\"res://hand.gd\")")]
    public void Existing_non_null_script_assignments_are_never_replaced(string value)
    {
        var scene = "[gd_scene format=3]\n" +
            "[ext_resource type=\"Script\" path=\"res://hand.gd\" id=\"hand\"]\n" +
            "[ext_resource type=\"Script\" path=\"res://scripts/generated.gd\" id=\"generated\"]\n" +
            "[sub_resource type=\"GDScript\" id=\"built_in\"]\nscript/source = \"extends Node2D\\n\"\n" +
            "[node name=\"Root\" type=\"Node2D\"]\nscript = " + value + "\n";
        var input = Create(scene);
        Assert.Throws<InvalidDataException>(() => Prepare(input, "."));
        Assert.Equal(scene, input.Document.SourceText);
    }

    [Theory]
    [InlineData("Node")]
    [InlineData("Node3D")]
    [InlineData("Control")]
    [InlineData("Sprite2D")]
    [InlineData("CustomNode2D")]
    public void First_slice_does_not_guess_compatibility_for_other_node_classes(string type)
    {
        var input = Create("[gd_scene format=3]\n[node name=\"Root\" type=\"" + type + "\"]\n");
        Assert.Throws<InvalidDataException>(() => Prepare(input, "."));
    }

    public static TheoryData<string, string> UnsupportedTargets => new()
    {
        { "[gd_scene format=3]\n[ext_resource type=\"PackedScene\" path=\"res://base.tscn\" id=\"base\"]\n" +
          "[node name=\"Root\" type=\"Node2D\" instance=ExtResource(\"base\")]\n", "." },
        { "[gd_scene format=3]\n[ext_resource type=\"PackedScene\" path=\"res://base.tscn\" id=\"base\"]\n" +
          "[node name=\"Root\" instance=ExtResource(\"base\")]\n[node name=\"Target\" type=\"Node2D\" parent=\".\"]\n", "Target" },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\" instance_placeholder=\"res://base.tscn\"]\n" +
          "[node name=\"Target\" type=\"Node2D\" parent=\".\"]\n", "Target" },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\n" +
          "[node name=\"Target\" type=\"Node2D\" parent=\"Unexpanded\"]\n", "Unexpanded/Target" },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\n" +
          "[node name=\"Target\" type=\"Node2D\" parent=\"Parent\"]\n[node name=\"Parent\" type=\"Node2D\" parent=\".\"]\n", "Parent/Target" },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\nvisible = true\nvisible = false\n" +
          "[node name=\"Target\" type=\"Node2D\" parent=\".\"]\n", "Target" },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\nscript = null\nscript = null\n", "." },
        { "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\n" +
          "[node name=\"Target\" type=\"Node2D\" parent=\".\"]\n[node name=\"Target\" type=\"Node2D\" parent=\".\"]\n", "Target" },
        { "[gd_scene format=2]\n[node name=\"Root\" type=\"Node2D\"]\n", "." }
    };

    [Theory]
    [MemberData(nameof(UnsupportedTargets))]
    public void Inherited_instanced_ambiguous_and_unresolved_targets_remain_unmodified(string scene, string target)
    {
        var input = Create(scene);
        Assert.Throws<InvalidDataException>(() => Prepare(input, target));
        Assert.Equal(scene, input.Document.SourceText);
    }

    [Theory]
    [InlineData("append")]
    [InlineData("body")]
    [InlineData("line-endings")]
    public void Matching_header_and_valid_hash_do_not_authorise_modified_generated_code(string change)
    {
        var input = Create();
        var text = change switch
        {
            "append" => input.Script.Text + "# manually changed\n",
            "body" => input.Script.Text[..input.Script.Text.IndexOf('\n')] +
                "\nextends Node2D\nfunc _ready() -> void:\n    print(\"different code\")\n",
            _ => input.Script.Text.Replace("\n", "\r\n", StringComparison.Ordinal)
        };
        Assert.Throws<InvalidDataException>(() => Prepare(input with { Script = Snapshot(ScriptPath, text) }));
        Assert.Equal(InitialScene, input.Document.SourceText);
    }

    [Fact]
    public void Complete_saved_graph_equality_rejects_a_different_in_memory_layout_at_the_same_identity_and_revision()
    {
        var input = Create();
        var changed = input.Graph.Graph with
        {
            States = input.Graph.Graph.States.Select((state, index) => index == 0 ? state with { X = state.X + 1 } : state).ToArray()
        };
        Assert.Equal(input.Graph.Graph.CompileGdscript(input.Graph.Graph.Graph.Revision),
            changed.CompileGdscript(changed.Graph.Revision));
        Assert.Throws<IOException>(() => Prepare(input with { Graph = input.Graph with { Graph = changed } }));
    }

    [Fact]
    public void A_previous_generated_revision_is_refused_even_when_only_graph_layout_changed()
    {
        var input = Create();
        var first = input.Graph.Graph.States[0];
        var newer = input.Graph.Graph.SetNodeState(first with { X = first.X + 1 }, input.Graph.Graph.Graph.Revision);
        var saved = new GodotGameplayGraphSnapshot(PureRoot, Snapshot(GraphPath, newer.Serialize()), newer);
        Assert.Throws<InvalidDataException>(() => Prepare(input with { Graph = saved }));
        var foreign = CompleteGraph();
        Assert.Throws<InvalidDataException>(() => Prepare(input with
        {
            Script = Snapshot(ScriptPath, foreign.CompileGdscript(foreign.Graph.Revision))
        }));
    }

    [Theory]
    [InlineData("ASCII")]
    [InlineData("é")]
    [InlineData("🧩")]
    public void Repeated_text_payload_is_admitted_against_the_actual_script_size_before_compilation(string fragment)
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        var ready = Guid.NewGuid(); var text = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        graph = graph.AddNode(new(ready, GamesGameplayGraph.OnReady), new(ready, 0, 0), graph.Graph.Revision);
        graph = graph.AddNode(new(text, GamesGameplayGraph.Text),
            new(text, 0, 100, Text: string.Concat(Enumerable.Repeat(fragment, 64))), graph.Graph.Revision);
        graph = graph.AddNode(new(first, GamesGameplayGraph.PrintText), new(first, 120, 0), graph.Graph.Revision);
        graph = graph.AddNode(new(second, GamesGameplayGraph.PrintText), new(second, 240, 0), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), ready, "next", first, "in"), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), first, "next", second, "in"), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), text, "value", first, "text"), graph.Graph.Revision);
        graph = graph.Connect(new(Guid.NewGuid(), text, "value", second, "text"), graph.Graph.Revision);
        var canonical = graph.CompileGdscript(graph.Graph.Revision);
        var input = Create() with
        {
            Graph = new(PureRoot, Snapshot(GraphPath, graph.Serialize()), graph),
            Script = Snapshot(ScriptPath, canonical, bom: true)
        };
        Assert.Equal(ScriptPath, Prepare(input).GeneratedScript.RelativePath);
        // Keep a truthful header, canonical UTF-8 hash and valid standalone script,
        // but provide fewer bytes than the repeated literal payload can occupy.
        var tooShort = canonical[..canonical.IndexOf('\n')] + "\nextends Node2D\nfunc _ready() -> void:\n    pass\n";
        var error = Assert.Throws<InvalidDataException>(() => Prepare(input with { Script = Snapshot(ScriptPath, tooShort) }));
        Assert.Contains("payload alone exceeds", error.Message, StringComparison.Ordinal);
        Assert.Equal(InitialScene, input.Document.SourceText);
    }

    [Theory]
    [InlineData("scene", false)]
    [InlineData("scene", true)]
    [InlineData("graph", false)]
    [InlineData("graph", true)]
    [InlineData("script", false)]
    [InlineData("script", true)]
    public void Each_source_hash_covers_its_exact_utf8_bytes_and_bom(string source, bool alterBom)
    {
        var input = Create();
        GodotSourceSnapshot Changed(GodotSourceSnapshot value) => alterBom
            ? value with { Utf8Bom = !value.Utf8Bom } : value with { Sha256 = new string('0', 64) };
        var changed = source switch
        {
            "scene" => input with { Scene = Changed(input.Scene) },
            "graph" => input with { Graph = input.Graph with { Source = Changed(input.Graph.Source) } },
            _ => input with { Script = Changed(input.Script) }
        };
        Assert.Throws<IOException>(() => Prepare(changed));
        Assert.Equal(InitialScene, input.Document.SourceText);
    }

    [Fact]
    public void Malformed_utf16_is_refused_instead_of_silently_reencoded()
    {
        var input = Create();
        Assert.Throws<EncoderFallbackException>(() => Prepare(input with
        {
            Script = input.Script with { Text = input.Script.Text + "\ud800" }
        }));
    }

    [Theory]
    [InlineData("../generated.gd")]
    [InlineData("res://scripts/generated.gd")]
    [InlineData(".godot/generated.gd")]
    [InlineData("scripts/generated.cs")]
    public void Generated_script_paths_must_be_canonical_admitted_gd_paths(string path)
    {
        var input = Create();
        Assert.Throws<InvalidDataException>(() => Prepare(input with { Script = input.Script with { RelativePath = path } }));
    }

    [Fact]
    public void Current_text_saved_scene_project_and_node_fences_are_independent()
    {
        var input = Create();
        var target = input.Document.GetNode("Target").Identity;
        Assert.Throws<IOException>(() => input.Document.PrepareGeneratedGameplayScriptAttachment(
            InitialScene + "; unsaved draft\n", target, input.Scene, input.Graph, input.Script));
        Assert.Throws<IOException>(() => Prepare(input with { Scene = Snapshot(ScenePath, InitialScene + "; saved elsewhere\n") }));
        Assert.Throws<IOException>(() => Prepare(input with { Scene = input.Scene with { RelativePath = "other.tscn" } }));
        Assert.Throws<InvalidDataException>(() => input.Document.PrepareGeneratedGameplayScriptAttachment(
            InitialScene, target with { SceneRelativePath = "other.tscn" }, input.Scene, input.Graph, input.Script));
        Assert.Throws<InvalidDataException>(() => input.Document.PrepareGeneratedGameplayScriptAttachment(
            InitialScene, target with { ProjectRoot = Path.Combine(PureRoot, "other") }, input.Scene, input.Graph, input.Script));
        Assert.Throws<InvalidDataException>(() => Prepare(input, "Missing"));
        Assert.Throws<InvalidDataException>(() => Prepare(input with { Graph = input.Graph with { Root = Path.Combine(PureRoot, "other") } }));
        Assert.Throws<InvalidDataException>(() => Prepare(input with
        {
            Graph = input.Graph with { Source = input.Graph.Source with { RelativePath = "graph.json" } }
        }));
    }

    [Theory]
    [InlineData("Script", "generated", "[ext_resource type=\"Script\" path=\"res://scripts/generated.gd\" id=\"second\"]\n")]
    [InlineData("Texture2D", "generated", "")]
    [InlineData("Script", "generated", "[ext_resource type=\"Script\" path=\"res://other.gd\" id=\"generated\"]\n")]
    public void Resource_reuse_refuses_duplicate_paths_ids_and_incompatible_types(string type, string id, string extra)
    {
        var source = "[gd_scene format=3]\n[ext_resource type=\"" + type + "\" path=\"res://scripts/generated.gd\" id=\"" + id + "\"]\n" +
            extra + "[node name=\"Root\" type=\"Node2D\"]\n";
        var input = Create(source);
        Assert.Throws<InvalidDataException>(() => Prepare(input, "."));
        Assert.Equal(source, input.Document.SourceText);
    }

    private sealed class ProjectFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-graph-attachment-" + Guid.NewGuid().ToString("N"));
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public ProjectFixture()
        {
            Directory.CreateDirectory(Path.Combine(Root, "scenes"));
            Directory.CreateDirectory(Path.Combine(Root, "scripts"));
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Disposable attachment fixture\"\n");
            File.WriteAllText(Path.Combine(Root, ScenePath), InitialScene, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(Root, "hand.gd"), "# Hand-authored fixture text stays unchanged.\n");
        }
        public async Task<Inputs> CreateInputsAsync(CancellationToken token)
        {
            var service = new GodotGameplayGraphService(Workspace, Workspace);
            var graph = await service.CreateAsync(Root, GraphPath, CompleteGraph(), token);
            var script = await service.ExportNewScriptAsync(graph, ScriptPath, token);
            var scene = await Workspace.ReadAsync(Root, ScenePath, token);
            return new(GodotSceneDocument.Parse(Root, ScenePath, scene.Text), scene, graph, script);
        }
        public Dictionary<string, string> Files() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(Root, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    [Fact]
    public async Task Preparing_the_transaction_performs_no_disk_write_and_only_explicit_save_publishes_the_scene()
    {
        using var fixture = new ProjectFixture();
        var token = TestContext.Current.CancellationToken;
        var input = await fixture.CreateInputsAsync(token);
        var before = fixture.Files();
        var draft = Prepare(input);
        Assert.Equal(before.OrderBy(pair => pair.Key), fixture.Files().OrderBy(pair => pair.Key));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".godot")));
        var saved = await fixture.Workspace.SaveAsync(fixture.Root, draft.OriginalScene, draft.EditedText, token);
        Assert.Equal(draft.EditedText, saved.Text);
        Assert.True(saved.Utf8Bom);
        var after = fixture.Files();
        foreach (var (path, hash) in before.Where(pair => pair.Key != ScenePath.Replace('/', Path.DirectorySeparatorChar)))
            Assert.Equal(hash, after[path]);
        Assert.Equal(ScriptPath, GodotSceneDocument.Parse(fixture.Root, ScenePath, saved.Text).GetNode("Target").ScriptPath);
    }

    [Fact]
    public async Task The_transaction_keeps_the_original_save_baseline_when_the_scene_changes_after_review()
    {
        using var fixture = new ProjectFixture();
        var token = TestContext.Current.CancellationToken;
        var input = await fixture.CreateInputsAsync(token);
        var draft = Prepare(input);
        const string external = InitialScene + "; external edit after attachment review\n";
        File.WriteAllText(Path.Combine(fixture.Root, ScenePath), external, new UTF8Encoding(true));
        var before = fixture.Files();
        await Assert.ThrowsAsync<IOException>(() => fixture.Workspace.SaveAsync(fixture.Root, draft.OriginalScene, draft.EditedText, token));
        Assert.Equal(before.OrderBy(pair => pair.Key), fixture.Files().OrderBy(pair => pair.Key));
        Assert.Equal(external, (await fixture.Workspace.ReadAsync(fixture.Root, ScenePath, token)).Text);
    }

    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires a real installed Godot engine for disposable PackedScene validation.")]
    public async Task Explicitly_saved_attachment_loads_as_a_real_packed_scene_and_runs_only_on_its_selected_node()
    {
        using var fixture = new ProjectFixture();
        var token = TestContext.Current.CancellationToken;
        var input = await fixture.CreateInputsAsync(token);
        var draft = Prepare(input);
        await fixture.Workspace.SaveAsync(fixture.Root, draft.OriginalScene, draft.EditedText, token);
        File.WriteAllText(Path.Combine(fixture.Root, "verify.gd"), """
            extends SceneTree
            func _initialize() -> void:
                call_deferred("_verify")
            func _verify() -> void:
                var packed = load("res://scenes/main.tscn") as PackedScene
                if packed == null:
                    push_error("Attachment scene did not load as PackedScene")
                    quit(1)
                    return
                var scene = packed.instantiate()
                var target = scene.get_node("Target") as Node2D
                if target == null or target.get_script() == null or target.get_script().resource_path != "res://scripts/generated.gd":
                    push_error("Generated script did not bind to its selected node")
                    scene.free()
                    quit(2)
                    return
                if scene.get_script() != null or scene.get_node("Other").get_script() != null or target.position != Vector2(1, 2):
                    push_error("Attachment changed another node or ran before entering the tree")
                    scene.free()
                    quit(3)
                    return
                root.add_child(scene)
                if target.position != Vector2(13.5, -24.0) or scene.position != Vector2.ZERO:
                    push_error("The exact compiled Gameplay behavior did not run on its selected node")
                    scene.free()
                    quit(4)
                    return
                print("OWNED_GAMEPLAY_ATTACHMENT_PACKED_SCENE_OK")
                scene.free()
                quit(0)
            """);
        var before = fixture.Files();
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "--headless", "--path", fixture.Root, "--script", "res://verify.gd" })
            start.ArgumentList.Add(argument);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25)); // A test timeout, not a product graph/source cap.
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the disposable attachment fixture.");
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        var output = await stdout + "\n" + await stderr;
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("OWNED_GAMEPLAY_ATTACHMENT_PACKED_SCENE_OK", output);
        Assert.Equal(0, GodotDiagnostics.Parse(output).ErrorCount);
        var after = fixture.Files();
        foreach (var (path, hash) in before) Assert.Equal(hash, after[path]);
    }
}
