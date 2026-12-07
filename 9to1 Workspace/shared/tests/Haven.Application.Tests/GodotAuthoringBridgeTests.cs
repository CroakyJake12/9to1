using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotAuthoringBridgeTests
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    // A real encoded one-pixel PNG; larger-header fixtures below only exercise pre-decode admission limits.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==");
    private static readonly byte[] WiderPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC");
    private static readonly GodotAuthoringTheme Theme = new(new(.1, .1, .1), new(.2, .2, .2), new(.8, .6, .2), new(.8, .6, .2, .2));

    [Fact]
    public async Task Private_staging_contains_the_embedded_trusted_bundle_and_hash_named_admitted_bytes_only()
    {
        using var folder = new TempFolder();
        var ownerFile = Path.Combine(folder.Path, "owner-project.godot");
        await File.WriteAllTextAsync(ownerFile, "Owner source must remain unchanged.", Token);
        var asset = Png.ToArray();
        string stage;
        await using (var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [new("test_texture", asset)], Token))
        {
            stage = bridge.StageRoot;
            asset[0] = 0; // CreateAsync must have copied caller-owned memory.
            var expectedPath = "assets/" + Convert.ToHexString(SHA256.HashData(Png)).ToLowerInvariant() + ".png";
            Assert.Equal(expectedPath, bridge.TexturePaths["test_texture"]);
            Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(stage, expectedPath), Token));
            foreach (var name in new[] { "project.godot", "Bridge.tscn", "Bridge.gd" })
            {
                await using var embedded = typeof(GodotAuthoringBridge).Assembly.GetManifestResourceStream(
                    "Haven.Infrastructure.Games.EngineBridge." + name);
                Assert.NotNull(embedded);
                using var copy = new MemoryStream();
                await embedded.CopyToAsync(copy, Token);
                Assert.Equal(copy.ToArray(), await File.ReadAllBytesAsync(Path.Combine(stage, name), Token));
            }
            using var configuration = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(stage, "bridge-config.json"), Token));
            var config = configuration.RootElement;
            Assert.Equal(1, config.GetProperty("protocol").GetInt32());
            Assert.InRange(config.GetProperty("port").GetInt32(), 1, 65535);
            Assert.Equal(64, config.GetProperty("token").GetString()!.Length);
            Assert.False(bridge.Ready.IsCompleted);
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(stage));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(stage, "bridge-config.json")));
            }
        }
        Assert.False(Directory.Exists(stage));
        Assert.Equal("Owner source must remain unchanged.", await File.ReadAllTextAsync(ownerFile, Token));
    }

    [Fact]
    public async Task Wrong_token_and_invalid_UTF8_clients_do_not_take_the_single_authenticated_slot()
    {
        await using var fixture = await Fixture.CreateAsync();
        using (var wrong = await fixture.ConnectAsync(new string('0', 64)))
        {
            Assert.Equal(0, await wrong.GetStream().ReadAsync(new byte[1], Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Token));
        }
        using (var malformed = await fixture.ConnectAsync(sendHello: false))
        {
            await malformed.GetStream().WriteAsync(new byte[] { 0xff, (byte)'\n' }, Token);
            Assert.Equal(0, await malformed.GetStream().ReadAsync(new byte[1], Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Token));
        }
        Assert.False(fixture.Bridge.Ready.IsCompleted);
        await fixture.AuthenticateAsync();
        Assert.Equal("test-engine-1", fixture.Bridge.EngineVersion);
        Assert.False(fixture.Bridge.Completion.IsCompleted);
        Assert.Equal(0, fixture.StopCount);
    }

    [Fact]
    public async Task Publish_copies_the_manifest_and_waits_for_the_exact_engine_acknowledgement()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var nodes = new List<GodotAuthoringNode>
        {
            new("root", null, GodotAuthoringNodeKind.Node2D),
            new("root/box", "root", GodotAuthoringNodeKind.ColorRect)
            { Editable = true, Offsets = new(20, 30, 120, 80), Color = new(.8, .2, .3) }
        };
        var state = State() with { Nodes = nodes };
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        nodes.Clear();
        var wire = await fixture.ReadAsync();
        Assert.Equal("scene_a", wire.GetProperty("sceneId").GetString());
        Assert.Equal(2, wire.GetProperty("nodes").GetArrayLength());
        Assert.True(wire.GetProperty("nodes")[0].TryGetProperty("transform", out _));
        Assert.False(wire.GetProperty("nodes")[0].TryGetProperty("offsets", out _));
        Assert.True(wire.GetProperty("nodes")[1].TryGetProperty("offsets", out _));
        Assert.False(wire.GetProperty("nodes")[1].TryGetProperty("transform", out _));
        Assert.False(wire.GetProperty("nodes")[1].TryGetProperty("centered", out _));
        Assert.False(wire.GetProperty("nodes")[1].TryGetProperty("text", out _));
        Assert.False(publishing.IsCompleted);
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.PublishAsync(State(), Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.PublishAsync(State() with { Sequence = 2, Revision = 3 }, Token));
        Assert.False(fixture.Bridge.Completion.IsCompleted);
    }

    [Fact]
    public async Task Gestures_are_typed_and_fenced_by_scene_generation_revision_node_selection_and_tool()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        var moved = new TaskCompletionSource<GodotAuthoringMoveProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += _ => throw new InvalidOperationException("Deliberate view observer failure.");
        fixture.Bridge.ProposalReceived += proposal =>
        {
            proposals.Enqueue(proposal);
            if (proposal is GodotAuthoringMoveProposal move) moved.TrySetResult(move);
        };
        await fixture.PublishAsync(State());
        var current = State() with { SceneId = "scene_b", Sequence = 2, Revision = 0 };
        await fixture.PublishAsync(current);
        await fixture.SendAsync(new { type = "select", sceneId = "scene_a", sequence = 1, revision = 4, id = "root/box" });
        await fixture.SendAsync(new { type = "select", sceneId = "scene_b", sequence = 1, revision = 0, id = "root/box" });
        await fixture.SendAsync(new { type = "select", sceneId = "scene_b", sequence = 2, revision = 1, id = "root/box" });
        await fixture.SendAsync(new { type = "edit", sceneId = "scene_b", sequence = 2, revision = 0,
            operation = "move", nodeId = "root/box", property = "offsets", value = new[] { 30, 40, 130, 90 } });
        var accepted = await moved.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Single(proposals);
        Assert.Equal("scene_b", accepted.SceneId);
        Assert.Equal(2, accepted.Sequence);
        Assert.Equal(0, accepted.Revision);
        Assert.Null(accepted.Position);
        Assert.Equal(new GodotAuthoringEdges(30, 40, 130, 90), accepted.Offsets);
        Assert.Equal(0, fixture.StopCount);
    }

    [Theory]
    [InlineData(false, "move", "offsets")]
    [InlineData(true, "move", "script")]
    [InlineData(true, "move", "position")]
    [InlineData(true, "resize", "offsets")]
    public async Task Unsupported_or_unadmitted_edits_fail_the_session_and_stop_only_its_bound_run(bool editable, string operation, string property)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = State();
        state = state with { Nodes = state.Nodes.Select(node => node with { Editable = editable }).ToArray() };
        await fixture.PublishAsync(state);
        var observed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.Faulted += _ => throw new InvalidOperationException("Deliberate fault observer failure.");
        fixture.Bridge.Faulted += error => observed.TrySetResult(error);
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            operation, nodeId = "root/box", property, value = new[] { 1, 2, 3, 4 } });
        Assert.IsType<InvalidDataException>(await observed.Task.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.Equal(1, fixture.StopCount);
        Assert.True(Directory.Exists(fixture.Bridge.StageRoot));
    }

    [Fact]
    public async Task Resize_admits_only_selected_editable_Control_offsets_and_never_writes_source()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        await fixture.PublishAsync(State() with { Tool = GodotAuthoringTool.Resize });
        var received = new TaskCompletionSource<GodotAuthoringResizeProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += proposal =>
        { if (proposal is GodotAuthoringResizeProposal resize) received.TrySetResult(resize); };
        var before = await File.ReadAllBytesAsync(Path.Combine(fixture.Bridge.StageRoot, "Bridge.tscn"), Token);
        await fixture.SendAsync(new { type = "edit", sceneId = "scene_a", sequence = 1, revision = 4,
            operation = "resize", nodeId = "root/box", property = "offsets", value = new[] { 20, 30, 200, 100 } });
        var accepted = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(new GodotAuthoringEdges(20, 30, 200, 100), accepted.Offsets);
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(fixture.Bridge.StageRoot, "Bridge.tscn"), Token));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(256)]
    public async Task The_renderer_accepts_the_full_supported_source_font_size_range(int fontSize)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = State() with { SelectedNodeId = "label", Nodes =
            [new("label", null, GodotAuthoringNodeKind.Label) { Text = "Owned fixture", FontSize = fontSize }] };
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync();
        Assert.Equal(fontSize, wire.GetProperty("nodes")[0].GetProperty("fontSize").GetInt32());
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
    }

    [Theory]
    [InlineData(-1024)]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(1024)]
    public async Task CanvasLayer_HUD_uses_only_its_fixed_screen_wire_fields_and_keeps_child_identity(int layerNumber)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CanvasLayerState(layerNumber);
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync();
        var nodes = wire.GetProperty("nodes"); var layer = nodes[1];
        Assert.Equal("CanvasLayer", layer.GetProperty("type").GetString());
        Assert.Equal(layerNumber, layer.GetProperty("layer").GetInt32());
        Assert.Equal("root/hud", layer.GetProperty("id").GetString());
        Assert.Equal("root", layer.GetProperty("parent").GetString());
        Assert.True(layer.GetProperty("visible").GetBoolean());
        Assert.False(layer.GetProperty("editable").GetBoolean());
        Assert.Equal(new[] { "editable", "id", "layer", "name", "parent", "type", "visible" },
            layer.EnumerateObject().Select(field => field.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.False(nodes[0].TryGetProperty("layer", out _));
        Assert.False(nodes[2].TryGetProperty("layer", out _));
        Assert.Equal("root/hud", nodes[2].GetProperty("parent").GetString());
        Assert.Equal("Score", nodes[2].GetProperty("text").GetString());
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        // This protocol peer supplies no layout; the host must not invent one from offsets.
        Assert.Empty(Assert.IsType<GodotAuthoringAppliedLayout>(fixture.Bridge.LastAppliedLayout).Nodes);
        Assert.Equal(0, fixture.StopCount);
    }

    [Fact]
    public async Task Distinct_nested_CanvasLayers_preserve_structural_parentage_and_explicit_visibility()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CanvasLayerState();
        state = state with { Nodes =
            [state.Nodes[0], state.Nodes[1] with { Visible = false }, state.Nodes[2],
             new("root/hud/background", "root/hud", GodotAuthoringNodeKind.CanvasLayer) { Layer = -2 },
             new("root/hud/background/panel", "root/hud/background", GodotAuthoringNodeKind.ColorRect)
                { Offsets = new(0, 0, 80, 40) }] };
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync(); var nodes = wire.GetProperty("nodes");
        Assert.False(nodes[1].GetProperty("visible").GetBoolean());
        Assert.Equal(-2, nodes[3].GetProperty("layer").GetInt32());
        Assert.Equal("root/hud", nodes[3].GetProperty("parent").GetString());
        Assert.Equal("root/hud/background", nodes[4].GetProperty("parent").GetString());
        Assert.True(nodes[3].GetProperty("visible").GetBoolean());
        Assert.False(nodes[3].TryGetProperty("name", out _));
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
    }

    [Theory]
    [InlineData("zero")]
    [InlineData("duplicate")]
    [InlineData("below-range")]
    [InlineData("above-range")]
    [InlineData("other-kind")]
    [InlineData("transform")]
    [InlineData("editable")]
    [InlineData("canvas-z")]
    [InlineData("modulate")]
    [InlineData("control-offsets")]
    [InlineData("text")]
    [InlineData("texture")]
    [InlineData("sprite-offset")]
    public async Task Invalid_CanvasLayer_projection_is_refused_before_engine_connection(string defect)
    {
        using var folder = new TempFolder();
        IReadOnlyList<GodotAuthoringAsset> assets = defect == "texture" ? [new("admitted_texture", Png)] : [];
        await using var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, assets, Token);
        var state = CanvasLayerState(); var nodes = state.Nodes.ToArray(); var layer = nodes[1];
        switch (defect)
        {
            case "zero": nodes[1] = new(layer.Id, layer.ParentId, GodotAuthoringNodeKind.CanvasLayer); break;
            case "duplicate": nodes = [.. nodes, new("other_layer", null, GodotAuthoringNodeKind.CanvasLayer) { Layer = 1 }]; break;
            case "below-range": nodes[1] = layer with { Layer = -1025 }; break;
            case "above-range": nodes[1] = layer with { Layer = 1025 }; break;
            case "other-kind": nodes[2] = nodes[2] with { Layer = 1 }; break;
            case "transform": nodes[1] = layer with { Transform = new(1, 0, 0, 1, 10, 20) }; break;
            case "editable": nodes[1] = layer with { Editable = true }; break;
            case "canvas-z": nodes[1] = layer with { ZIndex = 1 }; break;
            case "modulate": nodes[1] = layer with { Modulate = new(.5, 1, 1) }; break;
            case "control-offsets": nodes[1] = layer with { Offsets = new(0, 0, 40, 20) }; break;
            case "text": nodes[1] = layer with { Text = "Not a Control" }; break;
            case "texture": nodes[1] = layer with { TextureId = "admitted_texture" }; break;
            case "sprite-offset": nodes[1] = layer with { Offset = new(1, 0) }; break;
            default: throw new InvalidOperationException();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            bridge.PublishAsync(state with { Nodes = nodes }, Token).WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.False(bridge.Ready.IsCompleted);
        Assert.False(bridge.Completion.IsCompleted);
        Assert.Null(bridge.LastAppliedLayout);
    }

    [Fact]
    public async Task CanvasLayer_is_not_a_canvas_item_and_cannot_supply_acknowledged_geometry()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CanvasLayerState();
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        await fixture.ReadAsync();
        await fixture.SendAsync(new { type = "applied", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            layout = new object[] { new { id = "root/hud", visible = true,
                corners = new[] { new[] { 0, 0 }, new[] { 100, 0 }, new[] { 100, 50 }, new[] { 0, 50 } } } } });
        await Assert.ThrowsAsync<InvalidDataException>(() => publishing.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, fixture.StopCount);
        Assert.Null(fixture.Bridge.LastAppliedLayout);
    }

    [Theory]
    [InlineData("move", "position")]
    [InlineData("resize", "offsets")]
    public async Task CanvasLayer_edit_proposals_are_rejected_even_when_the_layer_is_selected(string operation, string property)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CanvasLayerState() with { SelectedNodeId = "root/hud",
            Tool = operation == "move" ? GodotAuthoringTool.Move : GodotAuthoringTool.Resize };
        await fixture.PublishAsync(state);
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        fixture.Bridge.ProposalReceived += proposals.Enqueue;
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            nodeId = "root/hud", operation, property, value = operation == "move" ? new[] { 1, 2 } : new[] { 1, 2, 3, 4 } });
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, fixture.StopCount);
        Assert.Empty(proposals);
    }

    [Theory]
    [InlineData(GodotAuthoringShape2DKind.Rectangle)]
    [InlineData(GodotAuthoringShape2DKind.Circle)]
    [InlineData(GodotAuthoringShape2DKind.Capsule)]
    public async Task Passive_collision_wire_preserves_only_admitted_primitive_dimensions_and_canvas_state(GodotAuthoringShape2DKind kind)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CollisionState(kind);
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync(); var node = wire.GetProperty("nodes")[1];
        Assert.Equal("CollisionShape2D", node.GetProperty("type").GetString());
        Assert.Equal("root/hitbox", node.GetProperty("id").GetString());
        Assert.Equal("root", node.GetProperty("parent").GetString());
        Assert.True(node.GetProperty("editable").GetBoolean());
        Assert.True(node.GetProperty("disabled").GetBoolean());
        Assert.True(node.GetProperty("visible").GetBoolean());
        Assert.Equal(new double[] { 2, 0, 0, 3, 7, 9 }, node.GetProperty("transform").EnumerateArray().Select(value => value.GetDouble()).ToArray());
        Assert.Equal(new[] { "disabled", "editable", "id", "modulate", "parent", "shape", "topLevel", "transform", "type", "visible", "zAsRelative", "zIndex" },
            node.EnumerateObject().Select(field => field.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        var shape = node.GetProperty("shape");
        var keys = shape.EnumerateObject().Select(field => field.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        switch (kind)
        {
            case GodotAuthoringShape2DKind.Rectangle:
                Assert.Equal("RectangleShape2D", shape.GetProperty("type").GetString());
                Assert.Equal(new[] { "size", "type" }, keys);
                Assert.Equal(new double[] { 40, 60 }, shape.GetProperty("size").EnumerateArray().Select(value => value.GetDouble()).ToArray());
                break;
            case GodotAuthoringShape2DKind.Circle:
                Assert.Equal("CircleShape2D", shape.GetProperty("type").GetString());
                Assert.Equal(new[] { "radius", "type" }, keys);
                Assert.Equal(12.5, shape.GetProperty("radius").GetDouble());
                break;
            case GodotAuthoringShape2DKind.Capsule:
                Assert.Equal("CapsuleShape2D", shape.GetProperty("type").GetString());
                Assert.Equal(new[] { "height", "radius", "type" }, keys);
                Assert.Equal(12.5, shape.GetProperty("radius").GetDouble());
                Assert.Equal(25, shape.GetProperty("height").GetDouble());
                break;
        }
        Assert.False(wire.GetProperty("nodes")[0].TryGetProperty("shape", out _));
        Assert.False(wire.GetProperty("nodes")[0].TryGetProperty("disabled", out _));
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        // A protocol peer supplied no measurements; the host must not invent bounds from primitive dimensions.
        Assert.Empty(Assert.IsType<GodotAuthoringAppliedLayout>(fixture.Bridge.LastAppliedLayout).Nodes);
        Assert.Equal(0, fixture.StopCount);
    }

    [Fact]
    public async Task Camera_marker_is_inert_Node2D_metadata_and_does_not_replace_the_editor_camera()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = State() with
        {
            SelectedNodeId = "camera", Camera = new(new(17, -9), 2),
            Nodes = [new("camera", null, GodotAuthoringNodeKind.Node2D)
                { CameraMarker = true, Editable = true, Transform = new(1, 0, 0, 1, 100, 200) },
                new("camera/child", "camera", GodotAuthoringNodeKind.Node2D)]
        };
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync(); var cameraNode = wire.GetProperty("nodes")[0];
        Assert.Equal("Node2D", cameraNode.GetProperty("type").GetString());
        Assert.True(cameraNode.GetProperty("cameraMarker").GetBoolean());
        Assert.False(cameraNode.TryGetProperty("enabled", out _));
        Assert.False(cameraNode.TryGetProperty("zoom", out _));
        Assert.False(wire.GetProperty("nodes")[1].TryGetProperty("cameraMarker", out _));
        Assert.Equal(new double[] { 17, -9 }, wire.GetProperty("camera").GetProperty("offset").EnumerateArray().Select(value => value.GetDouble()).ToArray());
        Assert.Equal(2, wire.GetProperty("camera").GetProperty("zoom").GetDouble());
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(new GodotAuthoringCamera(new(17, -9), 2), state.Camera);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unsupported")]
    [InlineData("zero-width")]
    [InlineData("negative-size")]
    [InlineData("nonfinite")]
    [InlineData("over-limit")]
    [InlineData("unused-radius")]
    [InlineData("unused-size")]
    [InlineData("zero-radius")]
    [InlineData("short-capsule")]
    [InlineData("other-kind")]
    [InlineData("disabled-other-kind")]
    [InlineData("marker-other-kind")]
    [InlineData("control-offsets")]
    [InlineData("sprite-texture")]
    [InlineData("colour-override")]
    public async Task Invalid_or_inapplicable_passive_geometry_is_refused_before_engine_connection(string defect)
    {
        using var folder = new TempFolder();
        await using var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [], Token);
        var state = CollisionState(); var node = state.Nodes[1];
        node = defect switch
        {
            "missing" => node with { Shape = null },
            "unsupported" => node with { Shape = new((GodotAuthoringShape2DKind)99) },
            "zero-width" => node with { Shape = new(GodotAuthoringShape2DKind.Rectangle, new(0, 60)) },
            "negative-size" => node with { Shape = new(GodotAuthoringShape2DKind.Rectangle, new(40, -1)) },
            "nonfinite" => node with { Shape = new(GodotAuthoringShape2DKind.Circle, Radius: double.NaN) },
            "over-limit" => node with { Shape = new(GodotAuthoringShape2DKind.Rectangle, new(1_000_001, 60)) },
            "unused-radius" => node with { Shape = new(GodotAuthoringShape2DKind.Rectangle, new(40, 60), Radius: 1) },
            "unused-size" => node with { Shape = new(GodotAuthoringShape2DKind.Circle, new(40, 60), Radius: 12.5) },
            "zero-radius" => node with { Shape = new(GodotAuthoringShape2DKind.Circle) },
            "short-capsule" => node with { Shape = new(GodotAuthoringShape2DKind.Capsule, Radius: 12.5, Height: 24) },
            "other-kind" => node with { Kind = GodotAuthoringNodeKind.Node2D, Disabled = false },
            "disabled-other-kind" => node with { Kind = GodotAuthoringNodeKind.Node2D, Shape = null },
            "marker-other-kind" => node with { CameraMarker = true },
            "control-offsets" => node with { Offsets = new(0, 0, 40, 60) },
            "sprite-texture" => node with { TextureId = "res://owner-resource.png" },
            "colour-override" => node with { Color = new(1, 0, 0) },
            _ => throw new InvalidOperationException()
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => bridge.PublishAsync(state with { Nodes = [state.Nodes[0], node] }, Token)
            .WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.False(bridge.Ready.IsCompleted); Assert.False(bridge.Completion.IsCompleted);
        Assert.Null(bridge.LastAppliedLayout);
    }

    [Fact]
    public async Task Disabled_collision_overlay_admits_a_position_proposal_without_changing_primitive_data()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CollisionState(); var originalShape = state.Nodes[1].Shape;
        var received = new TaskCompletionSource<GodotAuthoringMoveProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += proposal =>
        { if (proposal is GodotAuthoringMoveProposal move) received.TrySetResult(move); };
        await fixture.PublishAsync(state);
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            nodeId = "root/hitbox", operation = "move", property = "position", value = new[] { 17, 23 } });
        var move = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal("root/hitbox", move.NodeId); Assert.Equal(state.SceneId, move.SceneId);
        Assert.Equal(state.Sequence, move.Sequence); Assert.Equal(state.Revision, move.Revision);
        Assert.Equal(new GodotAuthoringVector(17, 23), move.Position); Assert.Null(move.Offsets);
        Assert.Equal(originalShape, state.Nodes[1].Shape); Assert.True(state.Nodes[1].Disabled);
        Assert.Equal(0, fixture.StopCount); Assert.False(fixture.Bridge.Completion.IsCompleted);
    }

    [Theory]
    [InlineData("resize", "offsets")]
    [InlineData("move", "shape")]
    public async Task Passive_collision_geometry_cannot_be_resized_or_replaced_by_a_position_gesture(string operation, string property)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CollisionState() with { Tool = operation == "resize" ? GodotAuthoringTool.Resize : GodotAuthoringTool.Move };
        await fixture.PublishAsync(state);
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        fixture.Bridge.ProposalReceived += proposals.Enqueue;
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            nodeId = "root/hitbox", operation, property, value = new[] { 0, 0, 80, 120 } });
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Empty(proposals); Assert.Equal(1, fixture.StopCount);
    }

    [Fact]
    public async Task Passive_collision_layout_uses_only_the_exact_acknowledged_canvas_corners()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = CollisionState(); var publishing = fixture.Bridge.PublishAsync(state, Token);
        await fixture.ReadAsync();
        // A protocol-only peer supplies distinctive corners; no native rendering is claimed here.
        await fixture.SendAsync(new { type = "applied", sceneId = state.SceneId, sequence = state.Sequence, revision = state.Revision,
            layout = new[] { new { id = "root/hitbox", visible = true,
                corners = new[] { new[] { -33.0, -81.0 }, new[] { 47.0, -81.0 }, new[] { 47.0, 99.0 }, new[] { -33.0, 99.0 } } } } });
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        var applied = Assert.IsType<GodotAuthoringAppliedLayout>(fixture.Bridge.LastAppliedLayout);
        Assert.Equal(state.SceneId, applied.SceneId); Assert.Equal(state.Sequence, applied.Sequence); Assert.Equal(state.Revision, applied.Revision);
        var layout = Assert.Single(applied.Nodes); Assert.Equal("root/hitbox", layout.Id);
        Assert.Equal(new GodotAuthoringVector(-33, -81), layout.Corners[0]);
        Assert.Equal(new GodotAuthoringVector(47, 99), layout.Corners[2]);
        Assert.Null(layout.Position); Assert.Null(layout.Size);
    }

    [Fact]
    public async Task Actual_layout_is_immutable_bound_to_the_exact_ack_and_unavailable_during_publication()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var publishing = fixture.Bridge.PublishAsync(State(), Token);
        await fixture.ReadAsync();
        Assert.Null(fixture.Bridge.LastAppliedLayout);
        await fixture.SendAsync(new { type = "applied", sceneId = "scene_a", sequence = 1, revision = 4,
            layout = new object[] {
                new { id = "root", corners = new[] { new[] { -5, -5 }, new[] { 5, -5 }, new[] { 5, 5 }, new[] { -5, 5 } }, visible = true },
                new { id = "root/box", corners = new[] { new[] { 20, 30 }, new[] { 120, 30 }, new[] { 120, 80 }, new[] { 20, 80 } },
                    visible = true, position = new[] { 20, 30 }, size = new[] { 100, 50 } }
            } });
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        var layout = Assert.IsType<GodotAuthoringAppliedLayout>(fixture.Bridge.LastAppliedLayout);
        Assert.Equal(("scene_a", 1L, 4L), (layout.SceneId, layout.Sequence, layout.Revision));
        Assert.Equal(2, layout.Nodes.Count);
        var control = layout.Nodes.Single(node => node.Id == "root/box");
        Assert.Equal(new GodotAuthoringVector(20, 30), control.Position);
        Assert.Equal(new GodotAuthoringVector(100, 50), control.Size);
        Assert.Throws<NotSupportedException>(() => { ((IList<GodotAuthoringLayoutNode>)layout.Nodes)[0] = control; });
        Assert.Throws<NotSupportedException>(() => { ((IList<GodotAuthoringVector>)control.Corners)[0] = new(0, 0); });
        var next = fixture.Bridge.PublishAsync(State() with { Sequence = 2, Camera = new(new(10, 20), 2) }, Token);
        var wire = await fixture.ReadAsync();
        Assert.Null(fixture.Bridge.LastAppliedLayout);
        await fixture.AcknowledgeAsync(wire); // Legacy/private peers may omit optional geometry.
        await next.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(2, fixture.Bridge.LastAppliedLayout!.Sequence);
        Assert.Empty(fixture.Bridge.LastAppliedLayout.Nodes);
        Assert.Equal(2, layout.Nodes.Count); // The earlier snapshot remains independently readable.
    }

    [Theory]
    [InlineData("outside")]
    [InlineData("duplicate")]
    [InlineData("corners")]
    [InlineData("unbounded")]
    [InlineData("negative-size")]
    [InlineData("node2d-size")]
    [InlineData("visibility")]
    [InlineData("unknown-field")]
    public async Task Invalid_acknowledged_geometry_cannot_complete_publication_or_escape_its_membership_bound(string defect)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var publishing = fixture.Bridge.PublishAsync(State(), Token);
        await fixture.ReadAsync();
        var entry = new Dictionary<string, object?> {
            ["id"] = "root/box", ["visible"] = true,
            ["corners"] = new[] { new[] { 20d, 30d }, new[] { 120d, 30d }, new[] { 120d, 80d }, new[] { 20d, 80d } }
        };
        switch (defect)
        {
            case "outside": entry["id"] = "foreign-node"; break;
            case "corners": entry["corners"] = new[] { new[] { 1, 2 } }; break;
            case "unbounded": entry["corners"] = new[] { new[] { 1_000_000_001d, 0 }, new[] { 0d, 0 }, new[] { 0d, 0 }, new[] { 0d, 0 } }; break;
            case "negative-size": entry["position"] = new[] { 0, 0 }; entry["size"] = new[] { -1, 10 }; break;
            case "node2d-size": entry["id"] = "root"; entry["position"] = new[] { 0, 0 }; entry["size"] = new[] { 10, 10 }; break;
            case "visibility": entry["visible"] = "true"; break;
            case "unknown-field": entry["script"] = "res://untrusted.gd"; break;
        }
        await fixture.SendAsync(new { type = "applied", sceneId = "scene_a", sequence = 1, revision = 4,
            layout = defect == "duplicate" ? new[] { entry, entry } : new[] { entry } });
        await Assert.ThrowsAsync<InvalidDataException>(() => publishing.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Null(fixture.Bridge.LastAppliedLayout);
        Assert.Equal(1, fixture.StopCount);
    }

    [Theory]
    [InlineData(GodotAuthoringTool.Rotate, "rotate", "degrees", 42)]
    [InlineData(GodotAuthoringTool.Scale, "scale", "factor", 1.5)]
    public async Task Native_basis_gestures_are_bounded_by_the_selected_node_and_tool(
        GodotAuthoringTool tool, string operation, string property, double value)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = State() with
        {
            Tool = tool, SelectedNodeId = "root/box",
            Nodes = [new("root", null, GodotAuthoringNodeKind.Node2D),
                new("root/box", "root", GodotAuthoringNodeKind.Node2D) { Editable = true }]
        };
        await fixture.PublishAsync(state);
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        var received = new TaskCompletionSource<GodotAuthoringProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += proposal => { proposals.Enqueue(proposal); received.TrySetResult(proposal); };
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence,
            revision = state.Revision - 1, nodeId = "root/box", operation, property, value = new[] { value } });
        await fixture.SendAsync(new { type = "edit", sceneId = state.SceneId, sequence = state.Sequence,
            revision = state.Revision, nodeId = "root/box", operation, property, value = new[] { value } });
        var accepted = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Single(proposals);
        if (tool == GodotAuthoringTool.Rotate)
            Assert.Equal(value, Assert.IsType<GodotAuthoringRotateProposal>(accepted).Degrees);
        else
            Assert.Equal(value, Assert.IsType<GodotAuthoringScaleProposal>(accepted).Factor);
        Assert.Equal(0, fixture.StopCount);
    }

    [Fact]
    public async Task Viewport_pointer_down_is_chrome_only_and_uses_the_applied_identity()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        await fixture.PublishAsync(State());
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        var received = new TaskCompletionSource<GodotAuthoringPointerDownProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += proposal =>
        {
            proposals.Enqueue(proposal);
            if (proposal is GodotAuthoringPointerDownProposal pointer) received.TrySetResult(pointer);
        };
        await fixture.SendAsync(new { type = "pointer-down", sceneId = "scene_a", sequence = 1, revision = 3 });
        await fixture.SendAsync(new { type = "pointer-down", sceneId = "scene_a", sequence = 1, revision = 4 });
        var accepted = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Single(proposals);
        Assert.Equal(4, accepted.Revision);
        Assert.Equal(0, fixture.StopCount);
    }

    [Fact]
    public async Task Camera_gestures_are_separate_from_edits_fenced_by_the_applied_state_and_never_write_source()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = State() with { SelectedNodeId = null, Tool = GodotAuthoringTool.Select,
            Nodes = State().Nodes.Select(node => node with { Editable = false }).ToArray() };
        await fixture.PublishAsync(state);
        var proposals = new ConcurrentQueue<GodotAuthoringProposal>();
        var received = new TaskCompletionSource<GodotAuthoringCameraProposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.ProposalReceived += proposal =>
        { proposals.Enqueue(proposal); if (proposal is GodotAuthoringCameraProposal camera) received.TrySetResult(camera); };
        var before = await File.ReadAllBytesAsync(Path.Combine(fixture.Bridge.StageRoot, "Bridge.tscn"), Token);
        await fixture.SendAsync(new { type = "camera", sceneId = "scene_a", sequence = 1, revision = 3, offset = new[] { 10, 10 }, zoom = 2 });
        await fixture.SendAsync(new { type = "camera", sceneId = "scene_a", sequence = 1, revision = 4, offset = new[] { 30, -40 }, zoom = 2 });
        var camera = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Single(proposals);
        Assert.Equal(new GodotAuthoringVector(30, -40), camera.Offset);
        Assert.Equal(2, camera.Zoom);
        Assert.Equal(4, camera.Revision);
        await fixture.PublishAsync(state with { Sequence = 2, Camera = new(camera.Offset, camera.Zoom) });
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(fixture.Bridge.StageRoot, "Bridge.tscn"), Token));
        Assert.Equal(0, fixture.StopCount);
    }

    [Theory]
    [InlineData("ui")]
    [InlineData("offset")]
    [InlineData("zoom")]
    [InlineData("mixed-source-edit")]
    public async Task Camera_proposals_reject_the_wrong_view_unbounded_values_or_source_edit_fields(string defect)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        await fixture.PublishAsync(State() with { View = defect == "ui" ? GodotAuthoringView.Ui : GodotAuthoringView.TwoD });
        var message = new Dictionary<string, object?> {
            ["type"] = "camera", ["sceneId"] = "scene_a", ["sequence"] = 1, ["revision"] = 4,
            ["offset"] = new[] { 20, 30 }, ["zoom"] = 1
        };
        if (defect == "offset") message["offset"] = new[] { 1_000_001, 0 };
        if (defect == "zoom") message["zoom"] = .001;
        if (defect == "mixed-source-edit") message["nodeId"] = "root/box";
        await fixture.SendAsync(message);
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.Null(fixture.Bridge.LastAppliedLayout);
    }

    [Fact]
    public async Task Wrong_snapshot_acknowledgement_cannot_complete_a_publish_successfully()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var publishing = fixture.Bridge.PublishAsync(State(), Token);
        await fixture.ReadAsync();
        await fixture.SendAsync(new { type = "applied", sceneId = "scene_a", sequence = 2, revision = 4 });
        await Assert.ThrowsAsync<InvalidDataException>(() => publishing.WaitAsync(TimeSpan.FromSeconds(5), Token));
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, fixture.StopCount);
    }

    [Fact]
    public async Task An_oversized_authenticated_frame_is_bounded_and_retires_the_owned_renderer()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var oversized = Enumerable.Repeat((byte)'x', 1024 * 1024 + 1).ToArray();
        try { await fixture.Client!.GetStream().WriteAsync(oversized, Token); }
        catch (IOException) { /* The reader may close as soon as the limit is crossed. */ }
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.Equal(1, fixture.StopCount);
    }

    [Fact]
    public async Task Cancellation_before_dispatch_keeps_the_session_usable_but_after_dispatch_stops_its_run()
    {
        await using var fixture = await Fixture.CreateAsync();
        using (var beforeDispatch = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            var unpublished = fixture.Bridge.PublishAsync(State(), beforeDispatch.Token);
            beforeDispatch.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => unpublished);
        }
        Assert.False(fixture.Bridge.Completion.IsCompleted);
        Assert.Equal(0, fixture.StopCount);
        await fixture.AuthenticateAsync();
        await fixture.PublishAsync(State());
        using var afterDispatch = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var uncertain = fixture.Bridge.PublishAsync(State() with { Sequence = 2 }, afterDispatch.Token);
        await fixture.ReadAsync();
        afterDispatch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uncertain);
        await fixture.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, fixture.StopCount);
    }

    [Fact]
    public async Task Invalid_scene_data_is_rejected_before_waiting_for_an_engine_or_sending_a_frame()
    {
        using var folder = new TempFolder();
        await using var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [], Token);
        var source = State();
        var invalid = new[]
        {
            source with { SceneId = "../owner" },
            source with { Sequence = 0 },
            source with { Canvas = new(640.5, 480) },
            source with { Canvas = new(8192, 8192) },
            source with { View = GodotAuthoringView.Ui, Camera = new(new(0, 0), 1) },
            source with { Nodes = [new("cycle", "cycle", GodotAuthoringNodeKind.Node)] },
            source with { Nodes = [new("bad", null, GodotAuthoringNodeKind.Node2D) { Transform = new(1, 0, 0, 1, double.NaN, 0) }] },
            source with { Nodes = [new("bad", null, GodotAuthoringNodeKind.Control) { Anchors = new(0, 0, 2, 1) }] },
            source with { Nodes = [new("bad", null, GodotAuthoringNodeKind.Sprite2D) { TextureId = "unadmitted" }] },
            source with { Nodes = [new("bad", null, GodotAuthoringNodeKind.Label) { Text = new string('a', 4097) }] },
            source with { Nodes = Enumerable.Range(0, 513).Select(i => new GodotAuthoringNode("n" + i, null, GodotAuthoringNodeKind.Node)).ToArray() },
            source with { SelectedNodeId = "absent" },
            source with { Theme = Theme with { Outline = new(2, 0, 0) } }
        };
        foreach (var state in invalid)
            await Assert.ThrowsAsync<InvalidDataException>(() => bridge.PublishAsync(state, Token));
        var tooMuchText = source with
        {
            SelectedNodeId = null,
            Nodes = Enumerable.Range(0, 512).Select(i => new GodotAuthoringNode("label" + i, null, GodotAuthoringNodeKind.Label)
                { Text = new string('x', 4096) }).ToArray()
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => bridge.PublishAsync(tooMuchText, Token));
        Assert.False(bridge.Ready.IsCompleted);
        Assert.False(bridge.Completion.IsCompleted);
    }

    [Fact]
    public async Task Texture_paths_and_dimensions_are_bounded_before_an_engine_can_decode_anything()
    {
        using var folder = new TempFolder();
        await Assert.ThrowsAsync<InvalidDataException>(() => GodotAuthoringBridge.CreateAsync(folder.Path,
            [new("../owner.png", Png)], Token));
        var excessiveEdge = Png.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(excessiveEdge.AsSpan(16), 8193);
        await Assert.ThrowsAsync<InvalidDataException>(() => GodotAuthoringBridge.CreateAsync(folder.Path,
            [new("excessive_edge", excessiveEdge)], Token));
        var twelveMillionPixels = Png.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(twelveMillionPixels.AsSpan(16), 4000);
        BinaryPrimitives.WriteUInt32BigEndian(twelveMillionPixels.AsSpan(20), 3000);
        await Assert.ThrowsAsync<InvalidDataException>(() => GodotAuthoringBridge.CreateAsync(folder.Path,
            [new("large_a", twelveMillionPixels), new("large_b", twelveMillionPixels)], Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => GodotAuthoringBridge.CreateAsync(folder.Path,
            [new("excessive_bytes", new byte[16 * 1024 * 1024 + 1])], Token));
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
    }

    [Fact]
    public async Task A_texture_newly_referenced_by_a_live_scene_joins_the_same_session_before_publishing()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        var state = SpriteState("late_texture");
        // A renderer started without the dropped PNG must not silently accept its identity.
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Bridge.PublishAsync(state, Token).WaitAsync(TimeSpan.FromSeconds(5), Token));
        Assert.False(fixture.Bridge.Completion.IsCompleted);
        var expected = "assets/" + Convert.ToHexString(SHA256.HashData(Png)).ToLowerInvariant() + ".png";
        await fixture.Bridge.AdmitAsync([new("late_texture", Png.ToArray())], Token);
        Assert.Equal(expected, fixture.Bridge.TexturePaths["late_texture"]);
        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(fixture.Bridge.StageRoot, expected), Token));
        var publishing = fixture.Bridge.PublishAsync(state, Token);
        var wire = await fixture.ReadAsync();
        Assert.Equal(expected, wire.GetProperty("nodes")[1].GetProperty("texture").GetString());
        await fixture.AcknowledgeAsync(wire);
        await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
    }

    [Fact]
    public async Task Live_texture_admission_refuses_rebinding_and_oversized_bytes_without_ending_the_session()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AuthenticateAsync();
        await fixture.Bridge.AdmitAsync([new("late_texture", Png)], Token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Bridge.AdmitAsync([new("late_texture", WiderPng)], Token));
        var oversized = new byte[16 * 1024 * 1024 + 1];
        Png.CopyTo(oversized, 0);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Bridge.AdmitAsync([new("oversized", oversized)], Token));
        Assert.Equal(new[] { "late_texture" }, fixture.Bridge.TexturePaths.Keys.ToArray());
        Assert.False(fixture.Bridge.Completion.IsCompleted);
        Assert.Equal("test-engine-1", fixture.Bridge.EngineVersion);
    }

    [Fact]
    public async Task Disposal_waits_for_the_exact_bound_run_before_removing_private_staging()
    {
        using var folder = new TempFolder();
        var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [], Token);
        var execution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stops = 0;
        bridge.BindExecution(execution.Task, () => { Interlocked.Increment(ref stops); stopped.TrySetResult(); });
        var disposal = bridge.DisposeAsync().AsTask();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(Directory.Exists(bridge.StageRoot));
        Assert.False(disposal.IsCompleted);
        execution.TrySetResult();
        await disposal.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(Directory.Exists(bridge.StageRoot));
        Assert.Equal(1, stops);
        await bridge.DisposeAsync();
        Assert.Equal(1, stops);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Linked-parent admission is qualified on Linux.")]
    public async Task A_linked_staging_parent_is_rejected_without_changing_its_target()
    {
        using var folder = new TempFolder();
        var target = Directory.CreateDirectory(Path.Combine(folder.Path, "original")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "retain.txt"), "original", Token);
        var linked = Path.Combine(folder.Path, "linked");
        Directory.CreateSymbolicLink(linked, target);
        await Assert.ThrowsAsync<IOException>(() => GodotAuthoringBridge.CreateAsync(Path.Combine(linked, "nested"), [], Token));
        Assert.Single(Directory.GetFileSystemEntries(target));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(target, "retain.txt"), Token));
    }

    [Fact]
    public async Task Replaced_ownership_marker_retains_staging_and_preserves_the_parent()
    {
        using var folder = new TempFolder();
        var sentinel = Path.Combine(folder.Path, "retain.txt");
        await File.WriteAllTextAsync(sentinel, "original", Token);
        var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [], Token);
        await File.WriteAllTextAsync(Path.Combine(bridge.StageRoot, ".bridge-owner"), "changed", Token);
        await Assert.ThrowsAsync<IOException>(() => bridge.DisposeAsync().AsTask());
        Assert.True(Directory.Exists(bridge.StageRoot));
        Assert.Equal("original", await File.ReadAllTextAsync(sentinel, Token));
    }

    private static GodotAuthoringState State() => new("scene_a", 1, 4, GodotAuthoringView.TwoD,
        new(640, 480), "root/box", GodotAuthoringTool.Move,
        [new("root", null, GodotAuthoringNodeKind.Node2D),
         new("root/box", "root", GodotAuthoringNodeKind.ColorRect) { Editable = true, Offsets = new(20, 30, 120, 80) }], Theme);

    private static GodotAuthoringState SpriteState(string textureId) => State() with
    {
        SelectedNodeId = "root/sprite",
        Nodes = [new("root", null, GodotAuthoringNodeKind.Node2D),
            new("root/sprite", "root", GodotAuthoringNodeKind.Sprite2D) { Editable = true, TextureId = textureId }]
    };

    private static GodotAuthoringState CanvasLayerState(int layer = 1) => State() with
    {
        View = GodotAuthoringView.Ui, SelectedNodeId = "root/hud/score",
        Nodes = [new("root", null, GodotAuthoringNodeKind.Node2D) { Transform = new(1, 0, 0, 1, 200, 100) },
            new("root/hud", "root", GodotAuthoringNodeKind.CanvasLayer) { Name = "HUD", Layer = layer },
            new("root/hud/score", "root/hud", GodotAuthoringNodeKind.Label)
                { Editable = true, Offsets = new(20, 30, 120, 80), Text = "Score" }]
    };

    private static GodotAuthoringState CollisionState(GodotAuthoringShape2DKind kind = GodotAuthoringShape2DKind.Rectangle) => State() with
    {
        SelectedNodeId = "root/hitbox",
        Nodes = [new("root", null, GodotAuthoringNodeKind.Node2D),
            new("root/hitbox", "root", GodotAuthoringNodeKind.CollisionShape2D)
            {
                Editable = true, Disabled = true, Transform = new(2, 0, 0, 3, 7, 9),
                Shape = kind switch
                {
                    GodotAuthoringShape2DKind.Rectangle => new(kind, new(40, 60)),
                    GodotAuthoringShape2DKind.Circle => new(kind, Radius: 12.5),
                    GodotAuthoringShape2DKind.Capsule => new(kind, Radius: 12.5, Height: 25),
                    _ => throw new InvalidOperationException()
                }
            }]
    };

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempFolder _folder;
        private readonly int _port;
        private readonly string _secret;
        private readonly TaskCompletionSource _execution = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private StreamReader? _reader;
        private int _stopCount;
        private Fixture(TempFolder folder, GodotAuthoringBridge bridge, int port, string secret)
        {
            _folder = folder; Bridge = bridge; _port = port; _secret = secret;
            bridge.BindExecution(_execution.Task, () =>
            {
                Interlocked.Increment(ref _stopCount);
                Stopped.TrySetResult();
                _execution.TrySetResult();
            });
        }
        public GodotAuthoringBridge Bridge { get; }
        public TcpClient? Client { get; private set; }
        public int StopCount => Volatile.Read(ref _stopCount);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static async Task<Fixture> CreateAsync()
        {
            var folder = new TempFolder();
            try
            {
                var bridge = await GodotAuthoringBridge.CreateAsync(folder.Path, [], Token);
                using var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(bridge.StageRoot, "bridge-config.json"), Token));
                return new Fixture(folder, bridge, config.RootElement.GetProperty("port").GetInt32(),
                    config.RootElement.GetProperty("token").GetString()!);
            }
            catch { folder.Dispose(); throw; }
        }
        public async Task<TcpClient> ConnectAsync(string? token = null, bool sendHello = true)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, _port, Token);
            if (sendHello) await SendAsync(client, new { type = "hello", protocol = 1, token = token ?? _secret, engineVersion = "test-engine-1" });
            return client;
        }
        public async Task AuthenticateAsync()
        {
            Client = await ConnectAsync();
            _reader = new StreamReader(Client.GetStream(), new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
            await Bridge.Ready.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
        public async Task<JsonElement> ReadAsync()
        {
            var line = await _reader!.ReadLineAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.NotNull(line);
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }
        public Task SendAsync(object value) => SendAsync(Client!, value);
        private static async Task SendAsync(TcpClient client, object value)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n");
            await client.GetStream().WriteAsync(bytes, Token);
        }
        public Task AcknowledgeAsync(JsonElement state) => SendAsync(new { type = "applied",
            sceneId = state.GetProperty("sceneId").GetString(), sequence = state.GetProperty("sequence").GetInt64(),
            revision = state.GetProperty("revision").GetInt64() });
        public async Task PublishAsync(GodotAuthoringState state)
        {
            var publishing = Bridge.PublishAsync(state, Token);
            await AcknowledgeAsync(await ReadAsync());
            await publishing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
        public async ValueTask DisposeAsync()
        {
            try { await Bridge.DisposeAsync(); }
            finally { _reader?.Dispose(); Client?.Dispose(); _folder.Dispose(); }
        }
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "9to1-authoring-bridge-tests-" + Guid.NewGuid().ToString("N"));
        public TempFolder() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
