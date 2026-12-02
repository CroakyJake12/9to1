using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

/// <summary>
/// An opt-in native qualification used only by the disposable Games workflow probe.
/// Inputs go to the exact verified game XID on the caller's private display. The
/// project scene is never instantiated: its real Godot rendering is the trusted
/// declarative projection, and resource validation only loads its PackedScene.
/// </summary>
internal static class GamesNativeAuthoringProbe
{
    private const string ScenePath = "authoring.tscn";
    private const string CanaryPath = "authoring-canary.gd";
    private const string Xdotool = "/home/jacob/.local/bin/xdotool";
    private const string ValidationMarker = "NINETOONE_AUTHORING_RESOURCE_VALID ";
    private const string EditedText = "Edited HUD";
    private const double CanvasWidth = 640, CanvasHeight = 360;

    private const string InitialScene = """
        [gd_scene load_steps=3 format=3]

        [ext_resource type="Script" path="res://authoring-canary.gd" id="1_canary"]
        [ext_resource type="Texture2D" path="res://assets/sprite.png" id="2_sprite"]

        [node name="Authoring" type="Node2D"]
        script = ExtResource("1_canary")

        [node name="Background" type="ColorRect" parent="."]
        z_index = -100
        offset_right = 640.0
        offset_bottom = 360.0
        color = Color(0.12, 0.2, 0.35, 1)

        [node name="UI" type="Control" parent="."]
        offset_right = 640.0
        offset_bottom = 360.0
        grow_horizontal = 2
        grow_vertical = 2

        [node name="Title" type="Label" parent="UI"]
        offset_left = 350.0
        offset_top = 40.0
        offset_right = 590.0
        offset_bottom = 88.0
        theme_override_font_sizes/font_size = 16
        theme_override_colors/font_color = Color(1, 1, 1, 1)
        text = "Original HUD"

        [node name="Button" type="Button" parent="UI"]
        offset_left = 350.0
        offset_top = 110.0
        offset_right = 550.0
        offset_bottom = 158.0
        text = "Start test"

        [node name="Warm" type="ColorRect" parent="UI"]
        offset_left = 40.0
        offset_top = 220.0
        offset_right = 220.0
        offset_bottom = 290.0
        color = Color(0.9, 0.55, 0.15, 1)

        [node name="Sprite" type="Sprite2D" parent="."]
        z_index = 10
        ; This comment and every other unrelated source span must survive both edits.
        position = Vector2(160, 100)
        texture = ExtResource("2_sprite")
        """ + "\n";

    // Loading and inspecting the saved resource proves engine syntax/resource
    // compatibility without calling PackedScene.instantiate or the scene's script.
    private const string ValidationScript = """
        extends SceneTree
        func _initialize():
            var packed = ResourceLoader.load("res://authoring.tscn", "PackedScene", ResourceLoader.CACHE_MODE_IGNORE)
            if not packed is PackedScene:
                printerr("AUTHORING_RESOURCE_LOAD_FAILED")
                quit(3)
                return
            var state = packed.get_state()
            var result = {"node_count": state.get_node_count(), "texture_32x32": false}
            for index in range(state.get_node_count()):
                var path = str(state.get_node_path(index)).trim_prefix("./")
                if path == "UI/Control":
                    result["created_control_type"] = str(state.get_node_type(index))
                    result["created_control_parent"] = str(state.get_node_path(index, true)).trim_prefix("./")
                for property_index in range(state.get_node_property_count(index)):
                    var key = str(state.get_node_property_name(index, property_index))
                    var value = state.get_node_property_value(index, property_index)
                    if path == "Sprite" and key == "position" and value is Vector2:
                        result["sprite_position"] = [value.x, value.y]
                    elif path == "Sprite" and key == "texture" and value is Texture2D:
                        result["texture_32x32"] = value.get_width() == 32 and value.get_height() == 32
                    elif path == "UI/Title" and key == "text":
                        result["title_text"] = value
                    elif path == "UI/Title" and key == "theme_override_font_sizes/font_size":
                        result["font_size"] = value
                    elif path == "UI/Warm" and key in ["offset_right", "offset_bottom"]:
                        result["warm_" + key] = value
                    elif path == "UI/Control" and key in ["offset_left", "offset_top", "offset_right", "offset_bottom"]:
                        result["created_" + key] = value
            print("NINETOONE_AUTHORING_RESOURCE_VALID " + JSON.stringify(result))
            quit(0)
        """ + "\n";

    internal static async Task<object> RunAsync(GamesWorkspacePage page, Window window, string project,
        string evidenceDirectory, LocalGodotProjectWorkspace workspace, string godotExecutable,
        CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        Require(OperatingSystem.IsLinux() && File.Exists(Xdotool), "The authoring probe requires the admitted private X11 display and installed xdotool.");
        Require(Path.IsPathFullyQualified(project) && Path.IsPathFullyQualified(evidenceDirectory)
            && Path.IsPathFullyQualified(godotExecutable) && File.Exists(godotExecutable), "Use absolute disposable fixture, evidence and installed engine paths.");
        Require(!page.HasDirtySource && !page.HasActiveWork, "The previous native probe step has not settled.");

        var started = DateTimeOffset.UtcNow;
        var evidence = Path.Combine(evidenceDirectory, "native-authoring");
        Directory.CreateDirectory(evidence);
        var canaryMarker = Path.Combine(project, "authoring-canary-executed.txt");
        Require(!File.Exists(canaryMarker), "The disposable authoring canary marker already exists.");
        var originalFiles = new[] { "main.gd", "main.tscn", "selected.gd", "selected.tscn", "scripts/probe.gd", "assets/sprite.png" }
            .ToDictionary(relative => relative, relative => Hash(Path.Combine(project, relative)), StringComparer.Ordinal);
        var captures = new List<GamesEmbeddedWindowEvidence.Receipt>();
        var gestures = new List<object>();
        var actions = new List<object>();
        var authoringDiagnostics = new List<object>();
        var cleanup = new List<string>();
        TextBox? source = null;
        Task? activeAction = null;
        GodotSceneDocument? savedDocument = null;
        object? validation = null;
        object? palettePlacement = null;
        string? canaryHash = null;
        Exception? failure = null;
        var stopped = false;
        var display = Environment.GetEnvironmentVariable("DISPLAY")!;
        var authority = Environment.GetEnvironmentVariable("XAUTHORITY");

        string Status() => page.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(x => x.Name == "games-status")?.Text ?? "";
        string SelectedName() => page.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(x => x.Name == "games-entity-name")?.Text ?? "";
        object RecordAuthoringState(string phase)
        {
            // Read only this explicit geometry/selection allowlist. Never serialize
            // the bridge, its private fields, configuration, asset bytes or secret.
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(GamesWorkspacePage);
            var bridge = type.GetField("_authoringBridge", fields)?.GetValue(page) as GodotAuthoringBridge;
            var publication = type.GetField("_authoringPublication", fields)?.GetValue(page);
            var state = publication?.GetType().GetProperty("State")?.GetValue(publication) as GodotAuthoringState;
            var layout = bridge?.LastAppliedLayout;
            string? Short(string? value) => value is { Length: > 256 } ? value[..256] : value;
            var snapshot = new
            {
                Phase = Short(phase), Utc = DateTimeOffset.UtcNow, page.HasActiveWork,
                SelectedName = Short(SelectedName()), SelectedPath = Short(type.GetField("_selectedSceneNode", fields)?.GetValue(page) as string),
                Status = Short(Status()),
                Published = state is null ? null : new
                {
                    state.SceneId, state.Sequence, state.Revision, state.View, state.Tool, state.Canvas,
                    SelectedPath = Short(state.SelectedNodeId), NodeCount = state.Nodes.Count, Truncated = state.Nodes.Count > 16,
                    Nodes = state.Nodes.Take(16).Select(node => new { Id = Short(node.Id), Parent = Short(node.ParentId),
                        node.Kind, node.Visible, node.Editable, node.ZIndex, node.TopLevel, node.Transform, node.Anchors, node.Offsets }).ToArray()
                },
                Acknowledged = layout is null ? null : new
                {
                    layout.SceneId, layout.Sequence, layout.Revision, NodeCount = layout.Nodes.Count, Truncated = layout.Nodes.Count > 16,
                    Nodes = layout.Nodes.Take(16).Select(node => new { Id = Short(node.Id), node.Visible, node.Position, node.Size,
                        Corners = node.Corners.Take(4).ToArray() }).ToArray()
                }
            };
            if (authoringDiagnostics.Count == 32) authoringDiagnostics.RemoveAt(0);
            authoringDiagnostics.Add(snapshot);
            return snapshot;
        }
        GodotSceneDocument Draft() => GodotSceneDocument.Parse(project, ScenePath, source?.Text ?? throw new InvalidOperationException("The authoring source editor was not captured."));
        void CanaryAbsent() => Require(!File.Exists(canaryMarker), "Authoring executed the fixture's project script canary.");
        void FilesUnchanged()
        {
            foreach (var file in originalFiles)
                Require(Hash(Path.Combine(project, file.Key)) == file.Value, "Authoring changed an unrelated project file: " + file.Key);
            Require(Hash(Path.Combine(project, CanaryPath)) == canaryHash, "Authoring changed its attached script.");
            CanaryAbsent();
        }
        async Task Act(string action)
        {
            await WaitUntilAsync(() => !page.HasActiveWork, "Previous page work did not settle before " + action + ". " + Status(), token);
            activeAction = page.ActAsync(action);
            await activeAction.WaitAsync(TimeSpan.FromSeconds(30), token);
            activeAction = null;
            await SettleAsync(window, token);
            actions.Add(new { Action = action, Status = Status(), Utc = DateTimeOffset.UtcNow });
            CanaryAbsent();
        }
        async Task<GamesEmbeddedWindowEvidence.Receipt> Capture(string name)
        {
            var host = page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
            await WaitUntilAsync(() => host.HasAttachedGame && host.HasRunLease && host.IsReady,
                "The trusted authoring renderer did not attach. " + Status(), token);
            host.BringIntoView();
            await SettleAsync(window, token);
            // An acknowledged source state must have a rendered native frame too.
            await Task.Delay(100, token);
            var directory = Path.Combine(evidence, name);
            Directory.CreateDirectory(directory);
            var receipt = await GamesEmbeddedWindowEvidence.CaptureAsync(host.EmbeddedWindow!,
                window.TryGetPlatformHandle()!.Handle, godotExecutable, directory, token);
            Require(receipt.Width > 80 && receipt.Height > 80, "The embedded authoring viewport is too small for the gesture fixture.");
            if (captures.Count != 0)
                Require(receipt.ProcessId == captures[0].ProcessId && receipt.GameWindow == captures[0].GameWindow,
                    "Switching 2D/UI or saving replaced the live authoring process unexpectedly.");
            captures.Add(receipt);
            RecordAuthoringState("frame:" + name);
            CanaryAbsent();
            return receipt;
        }
        async Task Click(GamesEmbeddedWindowEvidence.Receipt receipt, double x, double y, string expectedName)
        {
            RecordAuthoringState("before-click:" + expectedName);
            DemandCurrentTarget(page, receipt);
            var point = ToPixel(receipt, x, y);
            await InputAsync(["windowfocus", "--sync", receipt.GameWindow], display, authority, token);
            await InputAsync(["mousemove", "--window", receipt.GameWindow, Number(point.X), Number(point.Y)], display, authority, token);
            try
            {
                await InputAsync(["mousedown", "1"], display, authority, token);
                await Task.Delay(40, token);
            }
            finally { await ReleaseAsync(display, authority); }
            try
            {
                await WaitUntilAsync(() => !page.HasActiveWork && page.GetVisualDescendants().OfType<TextBlock>()
                    .Any(x => x.Name == "games-entity-name" && x.Text == expectedName),
                    "The native click did not select " + expectedName + ". " + Status(), token);
            }
            catch (Exception error)
            {
                var diagnostic = RecordAuthoringState("failed-click:" + expectedName);
                try
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { ExpectedName = expectedName, receipt.GameWindow,
                        Canvas = new[] { x, y }, Pixel = new[] { point.X, point.Y }, State = diagnostic },
                        new JsonSerializerOptions { WriteIndented = true });
                    Require(bytes.Length <= 128 * 1024, "The bounded click diagnostic exceeded its evidence budget.");
                    using var evidenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await File.WriteAllBytesAsync(Path.Combine(evidence, "failed-native-click.json"), bytes, evidenceDeadline.Token);
                }
                catch (Exception captureError) { cleanup.Add("Click diagnostic capture: " + captureError.Message); }
                if (error is OperationCanceledException) throw;
                throw new InvalidOperationException("The native click expected " + expectedName + " but selected '" + SelectedName()
                    + "'. Acknowledged geometry and selection were retained in the authoring receipt. " + Status(), error);
            }
            RecordAuthoringState("after-click:" + expectedName);
            gestures.Add(new { Operation = "select", receipt.GameWindow, Canvas = new[] { x, y }, Pixel = new[] { point.X, point.Y }, Selected = expectedName });
        }
        async Task<(double X, double Y)> Drag(GamesEmbeddedWindowEvidence.Receipt receipt, double x, double y,
            double toX, double toY, string operation)
        {
            DemandCurrentTarget(page, receipt);
            var start = ToPixel(receipt, x, y); var end = ToPixel(receipt, toX, toY);
            var scale = CanvasScale(receipt);
            await InputAsync(["windowfocus", "--sync", receipt.GameWindow], display, authority, token);
            await InputAsync(["mousemove", "--window", receipt.GameWindow, Number(start.X), Number(start.Y)], display, authority, token);
            try
            {
                await InputAsync(["mousedown", "1"], display, authority, token);
                await Task.Delay(40, token);
                await InputAsync(["mousemove", "--window", receipt.GameWindow, Number(end.X), Number(end.Y)], display, authority, token);
                await Task.Delay(40, token);
            }
            finally { await ReleaseAsync(display, authority); }
            var delta = (X: (end.X - start.X) / scale, Y: (end.Y - start.Y) / scale);
            gestures.Add(new { Operation = operation, receipt.GameWindow, StartPixel = new[] { start.X, start.Y }, EndPixel = new[] { end.X, end.Y },
                CanvasDelta = new[] { delta.X, delta.Y }, Scale = scale });
            return delta;
        }
        async Task<(double X, double Y)> DragPaletteControl(GamesEmbeddedWindowEvidence.Receipt receipt, Button button)
        {
            DemandCurrentTarget(page, receipt);
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 && button.Bounds.Height > 0,
                "The selected UI parent has no visible, enabled Control palette button.");
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Require(center is { } point && new Rect(default(Point), window.ClientSize).Contains(point),
                "The actual Control palette button centre is outside the visible native window.");
            var handle = window.TryGetPlatformHandle();
            Require(handle is { HandleDescriptor: "XID" } && handle.Handle != IntPtr.Zero,
                "The palette has no owned native top-level X11 input target.");
            var topLevel = "0x" + handle!.Handle.ToInt64().ToString("x", CultureInfo.InvariantCulture);
            var start = new PixelPoint((int)Math.Round(center!.Value.X * window.RenderScaling),
                (int)Math.Round(center.Value.Y * window.RenderScaling));
            var end = ToPixel(receipt, 300, 180);
            await InputAsync(["windowfocus", "--sync", topLevel], display, authority, token);
            await InputAsync(["mousemove", "--window", topLevel, Number(start.X), Number(start.Y)], display, authority, token);
            try
            {
                await InputAsync(["mousedown", "1"], display, authority, token);
                await Task.Delay(40, token);
                await InputAsync(["mousemove", "--window", receipt.GameWindow, Number(end.X), Number(end.Y)], display, authority, token);
                await Task.Delay(40, token);
            }
            finally { await ReleaseAsync(display, authority); }
            var scale = CanvasScale(receipt);
            var drop = (X: (end.X - (receipt.Width - CanvasWidth * scale) / 2) / scale,
                Y: (end.Y - (receipt.Height - CanvasHeight * scale) / 2) / scale);
            gestures.Add(new { Operation = "palette-control-drag", SourceTopLevel = topLevel, receipt.GameWindow,
                Button = button.Name, StartPixel = new[] { start.X, start.Y }, EndPixel = new[] { end.X, end.Y },
                CanvasDrop = new[] { drop.X, drop.Y }, Scale = scale, window.RenderScaling });
            return drop;
        }
        async Task SaveScene()
        {
            var expected = source!.Text;
            Require(page.HasDirtySource && Find<Button>(page, "save-scene").IsEffectivelyEnabled, "The native scene edit did not enable Save scene.");
            await Act("save-scene");
            var snapshot = await workspace.ReadAsync(project, ScenePath, token);
            Require(!page.HasDirtySource && snapshot.Text == expected && source.Text == expected,
                "Save scene did not persist the exact native authoring draft. " + Status());
            savedDocument = GodotSceneDocument.Parse(project, ScenePath, snapshot.Text);
            FilesUnchanged();
        }

        try
        {
            var quotedMarker = JsonSerializer.Serialize(canaryMarker);
            var canary = "extends Node2D\n# This script must never run in authoring.\nfunc _ready():\n" +
                "    var marker = FileAccess.open(" + quotedMarker + ", FileAccess.WRITE)\n" +
                "    if marker != null:\n        marker.store_string(\"PROJECT_SCRIPT_EXECUTED\")\n" +
                "    print(\"NINETOONE_AUTHORING_CANARY_EXECUTED\")\n";
            await CreateNewUtf8Async(Path.Combine(project, CanaryPath), canary, token);
            canaryHash = Hash(Path.Combine(project, CanaryPath));
            await CreateNewUtf8Async(Path.Combine(project, ScenePath), InitialScene, token);
            var original = GodotSceneDocument.Parse(project, ScenePath, InitialScene);
            Require(original.IsEditable && original.Nodes.Count == 7, "The declarative authoring fixture is malformed.");

            await Act("development");
            await Act("refresh");
            var files = Find<SelectingItemsControl>(page, "files");
            files.SelectedItem = files.Items.Cast<object>().Single(item => item.ToString()!.EndsWith(" · " + ScenePath, StringComparison.Ordinal));
            await Act("open-file");
            Require(Find<TextBlock>(page, "file-heading").Text == ScenePath, "The actual Development file list did not open the authoring scene.");
            // CUI lazily removes hidden visual subtrees; retain the real editable
            // TextBox before leaving Development instead of querying a hidden tree.
            source = Find<TextBox>(page, "source");
            Require(source.Text == InitialScene, "The authoring scene did not open with its exact source bytes.");

            await Act("2d");
            var twoD = await Capture("2d-before");
            await Act("tool-select");
            await Click(twoD, 160, 100, "Sprite");
            await Act("tool-move");
            var moveDelta = await Drag(twoD, 160, 100, 208, 124, "move-sprite");
            await WaitUntilAsync(() => !page.HasActiveWork && page.HasDirtySource && Draft().GetNode("Sprite").Position.X > 180,
                "The actual native Move gesture did not become a source draft. " + Status(), token);
            var moved = Draft();
            Near(moved.GetNode("Sprite").Position.X, 160 + moveDelta.X, "Sprite X after native move");
            Near(moved.GetNode("Sprite").Position.Y, 100 + moveDelta.Y, "Sprite Y after native move");
            OnlyValuesChanged(original, moved, [("Sprite", "position")]);
            await SaveScene();
            await Capture("2d-saved");

            await Act("ui");
            var ui = await Capture("ui-before");
            await Act("tool-select");
            await Click(ui, 470, 64, "Title");
            await SettleAsync(window, token);
            var text = Find<TextBox>(page, "hud-text");
            Require(!text.IsReadOnly && Find<Button>(page, "apply-hud").IsEffectivelyEnabled, "The selected native Label has no usable text inspector.");
            text.Text = EditedText;
            var beforeText = Draft();
            await Act("apply-hud");
            Require(Draft().GetNode("UI/Title").Control?.Text == EditedText, "HUD text Apply did not change the selected Label.");
            OnlyValuesChanged(beforeText, Draft(), [("UI/Title", "text")]);

            var fontSize = Find<NumericUpDown>(page, "hud-font-size");
            var fontColor = Find<TextBox>(page, "hud-font-color");
            Require(fontSize.IsEffectivelyEnabled && !fontColor.IsReadOnly, "The native Label styling controls are unavailable.");
            fontSize.Value = 22;
            fontColor.Text = "#FFEEDD";
            await Act("apply-style");
            Require(Draft().GetNode("UI/Title").Property("theme_override_font_sizes/font_size")?.Number == 22,
                "The native font-size inspector did not write the real Godot property.");
            ColorEquals(Draft().GetNode("UI/Title").Property("theme_override_colors/font_color"), 255, 238, 221);

            await Act("tool-select");
            await Click(ui, 130, 255, "Warm");
            await SettleAsync(window, token);
            var fill = Find<TextBox>(page, "hud-fill-color");
            Require(!fill.IsReadOnly, "The selected native ColorRect has no usable fill inspector.");
            fill.Text = "#E69632";
            await Act("apply-style");
            ColorEquals(Draft().GetNode("UI/Warm").Property("color"), 230, 150, 50);
            await Act("tool-resize");
            var beforeResize = await Capture("ui-before-resize");
            var resizeDelta = await Drag(beforeResize, 218, 288, 266, 312, "resize-control-bottom-right");
            await WaitUntilAsync(() => !page.HasActiveWork && Draft().GetNode("UI/Warm").Control?.OffsetRight > 240,
                "The actual native Resize gesture did not become source offsets. " + Status(), token);
            var resized = Draft();
            var bounds = resized.GetNode("UI/Warm").Control!;
            Near(bounds.OffsetRight, 220 + resizeDelta.X, "ColorRect right after native resize");
            Near(bounds.OffsetBottom, 290 + resizeDelta.Y, "ColorRect bottom after native resize");
            Require(bounds.OffsetLeft == 40 && bounds.OffsetTop == 220, "Bottom-right resize moved the opposite corner.");
            OnlyValuesChanged(original, resized,
            [
                ("Sprite", "position"), ("UI/Title", "text"), ("UI/Title", "theme_override_font_sizes/font_size"),
                ("UI/Title", "theme_override_colors/font_color"), ("UI/Warm", "color"),
                // The native proposal contains all four offsets; the writer may
                // normalize unchanged numeric lexemes. Their values stay fixed above.
                ("UI/Warm", "offset_left"), ("UI/Warm", "offset_top"),
                ("UI/Warm", "offset_right"), ("UI/Warm", "offset_bottom")
            ]);
            await SaveScene();
            var sevenNodeFrame = await Capture("ui-saved");

            await Act("tool-select");
            await Click(sevenNodeFrame, 320, 180, "UI");
            await SettleAsync(window, token);
            var palette = Find<Button>(page, "palette-control");
            palette.BringIntoView();
            await SettleAsync(window, token);
            var paletteFrame = await Capture("ui-palette-ready");
            var beforePalette = Draft();
            Require(beforePalette.Nodes.Count == 7 && !page.HasDirtySource,
                "The seven-node authoring checkpoint was not saved before native palette placement.");
            var drop = await DragPaletteControl(paletteFrame, palette);
            await WaitUntilAsync(() => !page.HasActiveWork && page.HasDirtySource
                && Draft().Nodes.Any(node => node.NodePath == "UI/Control"),
                "Dragging the actual CUI Control palette button onto the native engine surface did not append a source node. " + Status(), token);
            var placed = Draft();
            var created = placed.GetNode("UI/Control");
            Require(placed.Nodes.Count == 8 && created.Type == "Control" && created.Parent == "UI"
                && created.ScriptPath is null && created.Control is { IsSupported: true },
                "Native palette placement created the wrong node, parent, script or layout.");
            Require(placed.SourceText.StartsWith(beforePalette.SourceText, StringComparison.Ordinal),
                "Native palette placement changed existing nodes, values, resource links or comments instead of appending its new node.");
            var createdBounds = created.Control!;
            Require(createdBounds.AnchorLeft == 0 && createdBounds.AnchorTop == 0
                && createdBounds.AnchorRight == 0 && createdBounds.AnchorBottom == 0,
                "The new Control has unexpected anchors.");
            // Child native pixels and Avalonia's logical host edges can differ by
            // subpixel rounding. Allow one native pixel in the local drop position.
            var dropTolerance = 1 / CanvasScale(paletteFrame) + .1;
            Require(Math.Abs(createdBounds.OffsetLeft - drop.X) < dropTolerance
                && Math.Abs(createdBounds.OffsetTop - drop.Y) < dropTolerance,
                "The new Control's parent-local position differs from the actual native palette drop.");
            Near(createdBounds.OffsetRight - createdBounds.OffsetLeft, 200, "Palette Control width");
            Near(createdBounds.OffsetBottom - createdBounds.OffsetTop, 96, "Palette Control height");
            palettePlacement = new { NodePath = created.NodePath, created.Type, created.Parent,
                X = createdBounds.OffsetLeft, Y = createdBounds.OffsetTop,
                Width = createdBounds.OffsetRight - createdBounds.OffsetLeft, Height = createdBounds.OffsetBottom - createdBounds.OffsetTop,
                BeforeSha256 = beforePalette.SourceSha256, AfterSha256 = placed.SourceSha256,
                ExistingSourcePrefixPreserved = true, AppendedSource = placed.SourceText[beforePalette.SourceText.Length..] };
            await SaveScene();
            var finalFrame = await Capture("ui-palette-saved");
            await Act("development");
            await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(finalFrame, token);
            stopped = true;
            Require(!page.HasDirtySource && !page.HasActiveWork, "Returning to Development did not settle authoring.");

            await Act("check");
            var importOutput = Find<TextBox>(page, "output").Text ?? "";
            await File.WriteAllTextAsync(Path.Combine(evidence, "production-import.log"), importOutput, token);
            Require(Status().Contains("exited with code 0", StringComparison.Ordinal)
                && GodotDiagnostics.Parse(importOutput).ErrorCount == 0,
                "The production Import/check reported a Godot error for the saved authoring project. " + Status());
            FilesUnchanged();

            var validator = Path.Combine(evidence, "validate-authoring.gd");
            await CreateNewUtf8Async(validator, ValidationScript, token);
            var validationRun = await ProcessAsync(godotExecutable,
                ["--headless", "--path", project, "--script", validator], TimeSpan.FromSeconds(12), token,
                workingDirectory: project);
            var validationOutput = validationRun.Stdout + "\n" + validationRun.Stderr;
            await File.WriteAllTextAsync(Path.Combine(evidence, "saved-resource-validation.log"), validationOutput, token);
            var marker = validationRun.Stdout.Split('\n').SingleOrDefault(line => line.StartsWith(ValidationMarker, StringComparison.Ordinal));
            Require(validationRun.ExitCode == 0 && marker is not null && GodotDiagnostics.Parse(validationOutput).ErrorCount == 0,
                "The installed Godot engine did not load the saved authoring PackedScene cleanly.");
            using var actual = JsonDocument.Parse(marker![ValidationMarker.Length..]);
            var root = actual.RootElement;
            Require(root.GetProperty("node_count").GetInt32() == 8 && root.GetProperty("texture_32x32").GetBoolean()
                && root.GetProperty("title_text").GetString() == EditedText && root.GetProperty("font_size").GetInt32() == 22,
                "The actual Godot resource does not contain the edited nodes, text, font and decoded sprite texture.");
            var spritePosition = root.GetProperty("sprite_position");
            Near(spritePosition[0].GetDouble(), savedDocument!.GetNode("Sprite").Position.X, "Engine-loaded Sprite X");
            Near(spritePosition[1].GetDouble(), savedDocument.GetNode("Sprite").Position.Y, "Engine-loaded Sprite Y");
            Near(root.GetProperty("warm_offset_right").GetDouble(), bounds.OffsetRight, "Engine-loaded rectangle right");
            Near(root.GetProperty("warm_offset_bottom").GetDouble(), bounds.OffsetBottom, "Engine-loaded rectangle bottom");
            Require(root.GetProperty("created_control_type").GetString() == "Control"
                && root.GetProperty("created_control_parent").GetString() == "UI",
                "The actual Godot resource did not contain the Control created by native palette placement beneath UI.");
            Near(root.GetProperty("created_offset_left").GetDouble(), createdBounds.OffsetLeft, "Engine-loaded palette Control X");
            Near(root.GetProperty("created_offset_top").GetDouble(), createdBounds.OffsetTop, "Engine-loaded palette Control Y");
            Near(root.GetProperty("created_offset_right").GetDouble() - root.GetProperty("created_offset_left").GetDouble(), 200,
                "Engine-loaded palette Control width");
            Near(root.GetProperty("created_offset_bottom").GetDouble() - root.GetProperty("created_offset_top").GetDouble(), 96,
                "Engine-loaded palette Control height");
            validation = new { validationRun.ExitCode, PackedScene = root.Clone(), SourceSha256 = savedDocument.SourceSha256,
                SceneInstantiated = false, Log = Path.Combine(evidence, "saved-resource-validation.log") };
            Require(Hash(Path.Combine(project, ScenePath)) == savedDocument.SourceSha256, "Engine validation changed the saved scene.");
            FilesUnchanged();
            Require(!page.HasDirtySource && !page.HasActiveWork, "The authoring qualification left pending page work or an unsaved draft.");
        }
        catch (Exception error)
        {
            failure = error;
            // Preserve the exact failed draft before clearing this disposable page.
            if (source?.Text is { } failedDraft)
                try { await File.WriteAllTextAsync(Path.Combine(evidence, "failed-draft.tscn"), failedDraft, CancellationToken.None); }
                catch (Exception captureError) { cleanup.Add("Failed draft capture: " + captureError.Message); }
            try
            {
                await page.ActAsync("stop");
                await page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(6));
                if (activeAction is not null) await activeAction.WaitAsync(TimeSpan.FromSeconds(6));
                if (!page.HasActiveWork)
                {
                    await page.ActAsync("development").WaitAsync(TimeSpan.FromSeconds(6));
                    if (page.HasDirtySource) await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(6));
                    if (page.HasDirtySource) await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(6));
                }
                if (captures.Count != 0)
                {
                    await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(captures[^1], CancellationToken.None);
                    stopped = true;
                }
                if (page.HasActiveWork || page.HasDirtySource) cleanup.Add("The failed fixture page still has work or an unsaved draft; its parent must settle retirement.");
            }
            catch (Exception cleanupError) { cleanup.Add("Authoring cleanup: " + cleanupError.Message); }
            throw;
        }
        finally
        {
            var receipt = Receipt();
            await File.WriteAllTextAsync(Path.Combine(evidence, "receipt.json"),
                JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
        }
        return Receipt();

        object Receipt() => new
        {
            Schema = 1, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow, Passed = failure is null && cleanup.Count == 0,
            Failure = failure?.ToString(), Cleanup = cleanup, Project = project, Scene = ScenePath,
            EvidenceDirectory = evidence, Display = display, Canvas = new { Width = CanvasWidth, Height = CanvasHeight },
            SourceSha256 = savedDocument?.SourceSha256, AttachedScriptSha256 = canaryHash,
            CanaryMarkerAbsent = !File.Exists(canaryMarker), ProtectedFileHashes = originalFiles,
            ProcessAndWindowStopped = stopped, FullApplicationRestartVerified = false,
            SourceValues = savedDocument is null ? null : new
            {
                SpritePosition = new[] { savedDocument.GetNode("Sprite").Position.X, savedDocument.GetNode("Sprite").Position.Y },
                LabelText = savedDocument.GetNode("UI/Title").Control?.Text,
                FontSize = savedDocument.GetNode("UI/Title").Property("theme_override_font_sizes/font_size")?.Number,
                FontColor = savedDocument.GetNode("UI/Title").Property("theme_override_colors/font_color")?.Components,
                RectangleOffsets = new[] { savedDocument.GetNode("UI/Warm").Control!.OffsetLeft, savedDocument.GetNode("UI/Warm").Control!.OffsetTop,
                    savedDocument.GetNode("UI/Warm").Control!.OffsetRight, savedDocument.GetNode("UI/Warm").Control!.OffsetBottom }
            },
            Actions = actions, NativeGestures = gestures, NativeFrames = captures, AuthoringDiagnostics = authoringDiagnostics,
            PalettePlacement = palettePlacement, EngineResourceValidation = validation,
            Scope = "Real X11 child-window selection, movement and resize, plus a real CUI palette-button drag onto the embedded engine surface; inspector values edited programmatically; exact source-span and append-only preservation, explicit Save scene, installed-engine resource loading without instantiation, and owned authoring-process exit. No coursework, external editor, authenticated Home, AI, file-picker or full application restart qualification."
        };
    }

    private static void DemandCurrentTarget(GamesWorkspacePage page, GamesEmbeddedWindowEvidence.Receipt receipt)
    {
        var host = page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
        Require(host.HasAttachedGame && host.HasRunLease && host.EmbeddedWindow is { } target
            && target.Width == receipt.Width && target.Height == receipt.Height
            && Directory.Exists("/proc/" + Number(receipt.ProcessId)),
            "The verified native input target changed before the gesture; refusing stale coordinates.");
    }

    private static async Task InputAsync(string[] arguments, string display, string? authority, CancellationToken token)
    {
        var result = await ProcessAsync(Xdotool, arguments, TimeSpan.FromSeconds(3), token, display: display, authority: authority);
        Require(result.ExitCode == 0, "Native input command failed: " + string.Join(' ', arguments) + ": " + result.Stderr);
    }

    private static async Task ReleaseAsync(string display, string? authority)
    {
        // Never leave a button pressed on the private server when a gesture is
        // cancelled. This is still bounded and cannot target the owner's display.
        await InputAsync(["mouseup", "1"], display, authority, CancellationToken.None);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> ProcessAsync(string executable, string[] arguments,
        TimeSpan timeout, CancellationToken token, string? workingDirectory = null, string? display = null, string? authority = null)
    {
        var info = new ProcessStartInfo(executable)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (workingDirectory is not null) info.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (display is not null) info.Environment["DISPLAY"] = display;
        if (authority is not null) info.Environment["XAUTHORITY"] = authority;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start " + executable + ".");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { }
            throw;
        }
    }

    private static double CanvasScale(GamesEmbeddedWindowEvidence.Receipt receipt) => Math.Min(receipt.Width / CanvasWidth, receipt.Height / CanvasHeight);
    private static PixelPoint ToPixel(GamesEmbeddedWindowEvidence.Receipt receipt, double x, double y)
    {
        var scale = CanvasScale(receipt);
        var point = new PixelPoint((int)Math.Round((receipt.Width - CanvasWidth * scale) / 2 + x * scale),
            (int)Math.Round((receipt.Height - CanvasHeight * scale) / 2 + y * scale));
        Require(point.X >= 0 && point.X < receipt.Width && point.Y >= 0 && point.Y < receipt.Height,
            "The mapped native gesture falls outside the verified child window.");
        return point;
    }

    private static void OnlyValuesChanged(GodotSceneDocument before, GodotSceneDocument after, (string Node, string Property)[] allowed)
    {
        string Mask(GodotSceneDocument document)
        {
            var spans = allowed.Select(item => document.GetNode(item.Node).Property(item.Property)?.ValueSpan
                ?? throw new InvalidOperationException("A required fixture property disappeared: " + item.Node + ":" + item.Property))
                .OrderByDescending(span => span.Start);
            var text = new StringBuilder(document.SourceText);
            foreach (var span in spans) text.Remove(span.Start, span.Length).Insert(span.Start, "__EXPLICIT_PROBE_EDIT__");
            return text.ToString();
        }
        Require(Mask(before) == Mask(after), "A native edit changed source outside its explicitly requested value spans (including anchors, other nodes or resource links).");
    }

    private static void ColorEquals(GodotSceneDocumentProperty? property, byte red, byte green, byte blue)
    {
        Require(property is { Kind: GodotSceneValueKind.Color, Components.Count: 4 }, "The inspector did not write a valid four-channel Godot Color.");
        var expected = new[] { red / 255d, green / 255d, blue / 255d, 1d };
        for (var index = 0; index < 4; index++)
            Require(Math.Abs(property!.Components[index] - expected[index]) < 0.000001, "The inspector wrote the wrong colour channel.");
    }

    private static void Near(double actual, double expected, string label) =>
        Require(double.IsFinite(actual) && Math.Abs(actual - expected) < .1, label + " differs from its actual pixel-to-canvas gesture: " + actual + " / " + expected);

    private static async Task CreateNewUtf8Async(string path, string contents, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(new UTF8Encoding(false, true).GetBytes(contents), token);
        await stream.FlushAsync(token);
    }

    private static async Task WaitUntilAsync(Func<bool> ready, string message, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed > TimeSpan.FromSeconds(6)) throw new InvalidOperationException(message);
            await Task.Delay(25, token);
        }
    }

    private static async Task SettleAsync(Window window, CancellationToken token)
    {
        window.UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(60, token);
        window.UpdateLayout();
    }

    private static T Find<T>(GamesWorkspacePage page, string key) where T : Control =>
        page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + key);
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
