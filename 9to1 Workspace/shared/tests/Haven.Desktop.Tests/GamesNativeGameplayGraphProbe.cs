using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

/// <summary>Opt-in native Gameplay graph UI/export qualification. The graph is created and
/// edited through measured CUI controls and actual private-display keyboard/pointer input.
/// The default scenario qualifies UI/export only. A separate opt-in callback can qualify
/// attachment and runtime immediately after export, before the deliberate source conflict.</summary>
internal static class GamesNativeGameplayGraphProbe
{
    private const string Profile = "games-gameplay-native-probe";
    private const string GraphPath = "flow.9to1graph.json";
    private const string GeneratedPath = "generated.cs";
    private const string Xdotool = "/home/jacob/.local/bin/xdotool";
    private const string Literal = "NINETOONE_GAMEPLAY_NATIVE_PRINT: get_tree().quit(42) stays literal text.";
    private readonly record struct PixelPoint(int X, int Y);

    internal sealed record ExportExtensionContext
    {
        internal required GamesWorkspacePage Page { get; init; }
        internal required Window Window { get; init; }
        internal required TextBox SourceEditor { get; init; }
        internal required LocalGodotProjectWorkspace Workspace { get; init; }
        internal required GodotProcessRunner Runner { get; init; }
        internal required string ProjectRoot { get; init; }
        internal required string EvidenceDirectory { get; init; }
        internal required string Executable { get; init; }
        internal required CancellationToken Token { get; init; }
        internal required string GraphPath { get; init; }
        internal required string GraphText { get; init; }
        internal required string GraphSha256 { get; init; }
        internal required string ScriptPath { get; init; }
        internal required string ScriptText { get; init; }
        internal required string ScriptSha256 { get; init; }
        internal required string ExpectedOutput { get; init; }
        internal required string ScenePath { get; init; }
        internal required string OriginalSceneSha256 { get; init; }
        internal required IReadOnlyDictionary<string, string> UnrelatedFixtureHashes { get; init; }
        internal required Func<string, Control> Control { get; init; }
        internal required Func<string, string?> Label { get; init; }
        internal required Func<string, Func<bool>, bool, Task> ClickButtonAsync { get; init; }
        internal required Func<string, string, Task> ChooseAsync { get; init; }
        internal required Func<string, Task> OpenFileAsync { get; init; }
        internal required Func<string, Control, Task> CaptureWindowAsync { get; init; }
        internal required Action<object> Audit { get; init; }
    }
    internal sealed record ExportExtensionReceipt(string ScenePath, string OriginalSceneSha256, string SavedSceneSha256,
        bool SceneAttachmentVerified, bool GameplayExecutionVerified, bool RuntimeStopVerified, string EvidenceFile);

    internal static async Task RunAsync(string captureDirectory, string? godotExecutable, CancellationToken cancellationToken,
        Func<ExportExtensionContext, Task<ExportExtensionReceipt>>? afterExport = null)
    {
        Dispatcher.UIThread.VerifyAccess(); GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        Require(OperatingSystem.IsLinux() && File.Exists(Xdotool), "The Gameplay probe requires the private X11 display and installed xdotool.");
        Require(Path.IsPathFullyQualified(captureDirectory), "Supply an absolute Gameplay evidence directory.");
        if (afterExport is not null)
            Require(!string.IsNullOrWhiteSpace(godotExecutable) && Path.IsPathFullyQualified(godotExecutable) && File.Exists(godotExecutable),
                "The attachment/runtime scenario requires the existing absolute Godot executable.");
        var scenario = afterExport is null ? "gameplay-graph" : "gameplay-attachment";
        var started = DateTimeOffset.UtcNow;
        var root = Path.Combine(captureDirectory, "games-gameplay-native-" + Guid.NewGuid().ToString("N"));
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var paths = new ProbePaths(Directory.CreateDirectory(Path.Combine(root, "profile")).FullName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(180));
        var token = deadline.Token;
        var display = Environment.GetEnvironmentVariable("DISPLAY")!;
        var authority = Environment.GetEnvironmentVariable("XAUTHORITY");
        var previousEnvironment = new Dictionary<string, string?>();
        var workspace = new LocalGodotProjectWorkspace(); var runner = new GodotProcessRunner();
        var actions = new List<object>(); var captures = new List<object>(); var steps = new List<object>();
        var cleanup = new List<string>(); var ids = new Dictionary<string, Guid>();
        var fixtureHashes = new Dictionary<string, string>();
        GamesWorkspacePage? page = null; Window? window = null; TextBox? sourceEditor = null;
        Exception? failure = null;
        string? graphSaved = null, graphReopened = null, generated = null, generatedSha = null;
        var movedNatively = false; var connectedNatively = false; var refusedOverwrite = false;
        var refusedConflict = false; var reopened = false;
        ExportExtensionReceipt? extension = null;
        string? relatedSceneOriginalSha = null;

        string FilePath(string relative) => Path.Combine(project, relative);
        T Get<T>(string key) where T : Control => page!.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == "games-" + key);
        string? Text(string key) => page?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(control => control.Name == "games-" + key)?.Text;
        bool Visible(string key) => page?.GetVisualDescendants().OfType<Control>()
            .Any(control => control.Name == "games-" + key && control.IsEffectivelyVisible) == true;
        GamesGraphCanvas Canvas() => Get<GamesGraphCanvas>("graph-canvas");
        GamesGameplayGraph Graph() => Canvas().Graph ?? throw new InvalidOperationException("The real canvas has no admitted Gameplay graph.");
        GodotSourceSnapshot? DisplayedSource() => page is null ? null : typeof(GamesWorkspacePage)
            .GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page) as GodotSourceSnapshot;
        Task? OwnedAction() => page is null ? null : typeof(GamesWorkspacePage)
            .GetField("_action", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page) as Task;
        string? FailureDraft()
        {
            if (page is null) return null;
            // Only the existing source editor is read here. Hidden controls need not appear
            // in the CUI visual tree during failure recovery; no private bridge/auth data is read.
            var controls = typeof(GamesWorkspacePage).GetField("_controls", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(page) as IReadOnlyDictionary<string, Control>;
            return controls is not null && controls.TryGetValue("source", out var control) ? (control as TextBox)?.Text : null;
        }
        object State(string phase) => new
        {
            Phase = phase, Utc = DateTimeOffset.UtcNow, Status = Text("status"), Source = DisplayedSource()?.RelativePath,
            SourceSha256 = DisplayedSource()?.Sha256, Dirty = page?.HasDirtySource, Active = page?.HasActiveWork,
            Graph = page?.GetVisualDescendants().OfType<GamesGraphCanvas>().FirstOrDefault()?.Graph?.Graph,
            Selection = page?.GetVisualDescendants().OfType<GamesGraphCanvas>().FirstOrDefault()?.Selection,
            RuntimeRunning = runner.IsRunning
        };
        void FixturesUnchanged()
        {
            foreach (var fixture in fixtureHashes)
                Require(Hash(FilePath(fixture.Key)) == fixture.Value, "The graph workflow changed unrelated fixture source: " + fixture.Key);
            if (extension is not null)
                Require(Hash(FilePath(extension.ScenePath)) == extension.SavedSceneSha256,
                    "The explicitly saved attachment scene changed during the later graph workflow.");
            Require(!File.ReadAllText(FilePath("project.godot")).Contains("run/main_scene", StringComparison.Ordinal),
                "The graph workflow assigned a main scene implicitly.");
            Require(!runner.IsRunning, "Graph creation, preview or export started a runtime process.");
        }
        void ExactGraphDraft()
        {
            Require(DisplayedSource()?.RelativePath == GraphPath && sourceEditor is not null,
                "The retained source editor no longer belongs to this graph.");
            var parsed = GamesGameplayGraph.Deserialize(sourceEditor!.Text ?? "");
            Require(parsed.Serialize() == Graph().Serialize(), "Canvas projection and the real source draft differ.");
        }
        async Task Input(string[] arguments, CancellationToken? inputToken = null)
        {
            Require(display == Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_DISPLAY"), "The private input display changed.");
            var result = await ToolAsync(Xdotool, arguments, display, authority, inputToken ?? token);
            Require(result.ExitCode == 0, "Native input failed: " + string.Join(' ', arguments) + ": " + result.Error);
        }
        string TopLevelId()
        {
            var handle = window!.TryGetPlatformHandle();
            Require(handle is { HandleDescriptor: "XID" } && handle.Handle != IntPtr.Zero, "The probe has no owned native X11 window.");
            return "0x" + handle!.Handle.ToInt64().ToString("x", CultureInfo.InvariantCulture);
        }
        PixelPoint Pixel(Control control, Point local)
        {
            Require(TopLevel.GetTopLevel(control) == window && control.IsEffectivelyVisible && control.IsEffectivelyEnabled,
                "The measured control is not available in the owned window: " + control.Name);
            var point = control.TranslatePoint(local, window!);
            Require(point is { } actual && new Rect(default(Point), window!.ClientSize).Contains(actual),
                "The measured input point is outside the 1180×900 window: " + control.Name);
            return new((int)Math.Round(point!.Value.X * window!.RenderScaling), (int)Math.Round(point.Value.Y * window.RenderScaling));
        }
        async Task ClickPixel(PixelPoint pixel)
        {
            var top = TopLevelId();
            await Input(["windowfocus", "--sync", top]);
            await Input(["mousemove", "--window", top, Number(pixel.X), Number(pixel.Y)]);
            try { await Input(["mousedown", "1"]); await Task.Delay(40, token); }
            finally { await Input(["mouseup", "1"], CancellationToken.None); }
            await SettleAsync(window!, token);
        }
        async Task ClickControl(Control control)
        {
            control.BringIntoView(); await SettleAsync(window!, token);
            Require(control.Bounds.Width > 0 && control.Bounds.Height > 0, "The labelled control has no layout: " + control.Name);
            var pixel = Pixel(control, new(control.Bounds.Width / 2, control.Bounds.Height / 2));
            await ClickPixel(pixel);
            actions.Add(new { Operation = "native-control-click", Control = control.Name, TopLevel = TopLevelId(),
                Pixel = new[] { pixel.X, pixel.Y }, window!.RenderScaling, Utc = DateTimeOffset.UtcNow });
        }
        async Task ClickButton(string key, Func<bool> completed, bool waitForIdle = true)
        {
            await ClickControl(Get<Button>(key));
            await WaitUntilAsync(() => completed() && (!waitForIdle || !page!.HasActiveWork),
                "The native " + key + " action did not complete. " + Text("status"), token);
            actions.Add(State("after:" + key));
        }
        async Task TypeText(string key, string value)
        {
            var control = Get<TextBox>(key); Require(!control.IsReadOnly, "The input is read-only: " + key);
            await ClickControl(control); await Input(["key", "--clearmodifiers", "ctrl+a"]);
            await Input(["type", "--clearmodifiers", "--delay", "1", "--", value]);
            await WaitUntilAsync(() => control.Text == value, "Native typing did not populate " + key + ".", token);
            actions.Add(new { Operation = "native-text-input", Control = control.Name, Value = value });
        }
        async Task Choose(string key, string value)
        {
            var control = Get<SelectingItemsControl>(key);
            var values = control.Items.Cast<object>().Select(item => item.ToString()).ToArray();
            var index = Array.IndexOf(values, value); Require(index >= 0, "The expected choice is absent from " + key + ": " + value);
            int FocusedChoiceIndex(SelectingItemsControl choices)
            {
                var focused = window!.FocusManager?.GetFocusedElement() as Control;
                if (focused is null) return -1;
                for (var candidate = 0; candidate < choices.Items.Count; candidate++)
                    if (choices.ContainerFromIndex(candidate) is { } container
                        && (ReferenceEquals(container, focused) || focused.GetVisualAncestors().Any(parent => ReferenceEquals(parent, container))))
                        return candidate;
                return -1;
            }
            void RecordChoice(string phase, Control? target = null, PixelPoint? targetPixel = null)
            {
                var focused = window!.FocusManager?.GetFocusedElement();
                var entry = new
                {
                    Operation = "native-choice-state", Phase = phase, Control = control.Name, Expected = value, ExpectedIndex = index,
                    SelectedIndex = control.SelectedIndex, Selected = control.SelectedItem?.ToString(),
                    PopupOpen = (control as ComboBox)?.IsDropDownOpen,
                    FocusedChoiceIndex = FocusedChoiceIndex(control),
                    Target = target is null ? null : new
                    {
                        Type = target.GetType().Name,
                        Bounds = new[] { target.Bounds.X, target.Bounds.Y, target.Bounds.Width, target.Bounds.Height },
                        WindowOrigin = target.TranslatePoint(default(Point), window!) is { } origin ? new[] { origin.X, origin.Y } : null,
                        Pixel = targetPixel is { } pixel ? new[] { pixel.X, pixel.Y } : null,
                        TopLevel = TopLevelId(), RenderScaling = window!.RenderScaling
                    },
                    FocusedType = focused?.GetType().Name, FocusedName = (focused as Control)?.Name, Utc = DateTimeOffset.UtcNow
                };
                actions.Add(entry);
                File.WriteAllText(Path.Combine(root, "native-choice-state.json"),
                    JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
            }
            RecordChoice("before-click");
            if (control is ListBox)
            {
                // A ListBox centre can belong to a different row. Target the actual
                // realized item; native selection must not depend on a subsequent
                // key being delivered to a container a presentation update replaced.
                control.BringIntoView(); await SettleAsync(window!, token);
                var target = control.ContainerFromIndex(index)
                    ?? throw new InvalidOperationException("The expected native list item is not realized: " + key + ": " + value);
                target.BringIntoView(); await SettleAsync(window!, token);
                // Reacquire after layout: asynchronous presentation may replace the
                // item containers without changing the expected fixture choice.
                target = control.ContainerFromIndex(index)
                    ?? throw new InvalidOperationException("The expected native list item was retired before input: " + key + ": " + value);
                Require(control.Items.Count > index && control.Items[index]?.ToString() == value,
                    "The expected native list item changed before input: " + key + ": " + value);
                Require(target.Bounds.Width > 0 && target.Bounds.Height > 0,
                    "The expected native list item has no layout: " + key + ": " + value);
                var centre = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
                Require(target.TranslatePoint(centre, control) is { } inList
                    && new Rect(default(Point), control.Bounds.Size).Contains(inList),
                    "The expected native list item is outside its visible list: " + key + ": " + value);
                var pixel = Pixel(target, centre);
                RecordChoice("target-list-item-measured", target, pixel);
                await ClickPixel(pixel);
                actions.Add(new { Operation = "native-list-item-click", Control = control.Name, Expected = value, Index = index,
                    TopLevel = TopLevelId(), Pixel = new[] { pixel.X, pixel.Y }, window!.RenderScaling, Utc = DateTimeOffset.UtcNow });
            }
            else if (control is ComboBox combo)
            {
                await ClickControl(control);
                await WaitUntilAsync(() => combo.IsDropDownOpen, "Native click did not open " + key + ".", token);
                RecordChoice("popup-opened");
                if (combo.SelectedIndex < 0)
                {
                    // With no selected item, this donor ComboBox keeps focus on the
                    // selector. Its first Down enters the popup; Home alone does not.
                    await Input(["key", "--clearmodifiers", "Down"]);
                    await WaitUntilAsync(() => combo.IsDropDownOpen && FocusedChoiceIndex(combo) == 0,
                        "Native Down did not enter the first popup choice for " + key + ".", token);
                    RecordChoice("entered-first-choice");
                }
                await Input(["key", "--clearmodifiers", "Home"]);
                await WaitUntilAsync(() => combo.IsDropDownOpen && FocusedChoiceIndex(combo) == 0,
                    "Native Home did not focus the first popup choice for " + key + ".", token);
                RecordChoice("home-first-choice");
                if (index > 0)
                {
                    var keys = new List<string> { "key", "--clearmodifiers" };
                    for (var offset = 0; offset < index; offset++) keys.Add("Down");
                    await Input(keys.ToArray());
                    await WaitUntilAsync(() => combo.IsDropDownOpen && FocusedChoiceIndex(combo) == index,
                        "Native arrows did not focus the intended popup choice for " + key + ".", token);
                    RecordChoice("target-choice-focused");
                }
                await Input(["key", "--clearmodifiers", "Return"]);
            }
            else
            {
                await ClickControl(control);
                var keys = new List<string> { "key", "--clearmodifiers", "Home" };
                for (var offset = 0; offset < index; offset++) keys.Add("Down");
                keys.Add("Return"); await Input(keys.ToArray());
            }
            RecordChoice("after-native-confirm");
            await WaitUntilAsync(() => control.SelectedItem?.ToString() == value, "Native selection did not choose " + value + ".", token);
            actions.Add(new { Operation = "native-choice", Control = control.Name, Selected = value, Index = index });
        }
        async Task ChooseNode(string key, Guid id)
        {
            var value = Get<SelectingItemsControl>(key).Items.Cast<object>().Select(item => item.ToString()!)
                .Single(item => item.EndsWith(id.ToString("N")[..8], StringComparison.Ordinal));
            await Choose(key, value);
        }
        async Task OpenFile(string relative)
        {
            var value = Get<SelectingItemsControl>("files").Items.Cast<object>().Select(item => item.ToString()!)
                .Single(item => item.EndsWith(" · " + relative, StringComparison.Ordinal));
            await Choose("files", value);
            await ClickButton("open-file", () => DisplayedSource()?.RelativePath == relative && Text("file-heading") == relative);
        }
        async Task Capture(string name, Control anchor, CancellationToken? captureToken = null)
        {
            if (!ReferenceEquals(anchor, window)) anchor.BringIntoView();
            await SettleAsync(window!, captureToken ?? token);
            var scale = window!.RenderScaling;
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.ClientSize.Width * scale)),
                Math.Max(1, (int)Math.Ceiling(window.ClientSize.Height * scale)));
            var path = Path.Combine(root, name + ".png");
            using (var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale)))
            { bitmap.Render(window); bitmap.Save(path); }
            Require(new FileInfo(path).Length > 256, "The native control capture was empty.");
            captures.Add(new { File = path, Sha256 = Hash(path), size.Width, size.Height, Scaling = scale,
                NativeWindow = TopLevelId(), Method = "RenderTargetBitmap of the shown native CUI Window; no engine framebuffer claim" });
        }
        async Task<Guid> Add(string action, string type)
        {
            var count = Graph().Graph.Nodes.Count;
            await ClickButton(action, () => Graph().Graph.Nodes.Count == count + 1 && Canvas().Selection.NodeId is not null);
            var id = Canvas().Selection.NodeId!.Value;
            Require(Graph().Graph.Nodes.Single(node => node.NodeID == id).TypeName == type, "The native palette added the wrong graph node.");
            ExactGraphDraft(); return id;
        }
        async Task ApplyNumber(Guid id, string value, double expected)
        {
            await ChooseNode("graph-nodes", id); await TypeText("graph-number", value);
            await ClickButton("graph-apply-node", () => Graph().States.Single(state => state.NodeID == id).Number == expected);
            ExactGraphDraft();
        }
        async Task ConnectControls(Guid from, string output, Guid to, string input)
        {
            var count = Graph().Graph.Connections.Count;
            await ChooseNode("graph-from-node", from); await Choose("graph-from-port", output);
            await ChooseNode("graph-to-node", to); await Choose("graph-to-port", input);
            await ClickButton("graph-connect", () => Graph().Graph.Connections.Count == count + 1
                && Graph().Graph.Connections.Any(edge => edge.FromNodeID == from && edge.FromPort == output && edge.ToNodeID == to && edge.ToPort == input));
            ExactGraphDraft();
        }
        async Task ConnectPointer(Guid from, string output, Guid to, string input)
        {
            var canvas = Canvas(); canvas.BringIntoView(); await SettleAsync(window!, token);
            var captured = canvas.Token; var count = Graph().Graph.Connections.Count;
            Require(canvas.TryGetPortScreenPoint(from, output, true, out var start), "The measured output port is not visible.");
            await ClickPixel(Pixel(canvas, start));
            Require(Equals(captured, canvas.Token), "The graph changed between native port clicks.");
            Require(canvas.TryGetPortScreenPoint(to, input, false, out var end), "The measured input port is not visible.");
            await ClickPixel(Pixel(canvas, end));
            await WaitUntilAsync(() => !page!.HasActiveWork && Graph().Graph.Connections.Count == count + 1
                && Graph().Graph.Connections.Any(edge => edge.FromNodeID == from && edge.FromPort == output && edge.ToNodeID == to && edge.ToPort == input),
                "Native output-to-input clicks did not create the intended typed connection. " + Text("status"), token);
            ExactGraphDraft(); connectedNatively = true;
            actions.Add(new { Operation = "native-port-connection", From = from, Output = output, To = to, Input = input,
                GraphId = Graph().Graph.GraphID, Revision = Graph().Graph.Revision });
        }
        async Task MovePointer(Guid id)
        {
            var canvas = Canvas(); canvas.BringIntoView(); await SettleAsync(window!, token);
            Require(canvas.TryGetNodeScreenBounds(id, out var before), "The native graph card is not visible.");
            var state = Graph().States.Single(node => node.NodeID == id); var captured = canvas.Token;
            var start = Pixel(canvas, before.Center);
            var end = new PixelPoint(start.X + (int)Math.Round(18 * window!.RenderScaling), start.Y + (int)Math.Round(12 * window.RenderScaling));
            var initialCanvasOrigin = canvas.TranslatePoint(default(Point), window!);
            var initialNodeOrigin = canvas.TranslatePoint(before.TopLeft, window!);
            var geometry = new List<object>();
            void RecordGeometry(string phase)
            {
                var hasBounds = canvas.TryGetNodeScreenBounds(id, out var currentBounds);
                var canvasOrigin = canvas.TranslatePoint(default(Point), window!);
                var nodeOrigin = hasBounds ? canvas.TranslatePoint(currentBounds.TopLeft, window!) : null;
                var currentState = Graph().States.Single(node => node.NodeID == id);
                var expectedX = (end.X - start.X) / window!.RenderScaling;
                var expectedY = (end.Y - start.Y) / window.RenderScaling;
                var modelDeltaX = currentState.X - state.X;
                var entry = new
                {
                    Operation = "native-card-drag-geometry", Phase = phase, NodeId = id, Utc = DateTimeOffset.UtcNow,
                    StartPixel = new[] { start.X, start.Y }, EndPixel = new[] { end.X, end.Y },
                    window.RenderScaling, ExpectedPointerDeltaDip = new[] { expectedX, expectedY },
                    CanvasBounds = new[] { canvas.Bounds.X, canvas.Bounds.Y, canvas.Bounds.Width, canvas.Bounds.Height },
                    CanvasWindowOrigin = canvasOrigin is { } origin ? new[] { origin.X, origin.Y } : null,
                    CanvasWindowDelta = canvasOrigin is { } currentOrigin && initialCanvasOrigin is { } firstOrigin
                        ? new[] { currentOrigin.X - firstOrigin.X, currentOrigin.Y - firstOrigin.Y } : null,
                    CanvasAlignment = canvas.VerticalAlignment.ToString(), canvas.IsMeasureValid, canvas.IsArrangeValid,
                    NodeCanvasBounds = hasBounds ? new[] { currentBounds.X, currentBounds.Y, currentBounds.Width, currentBounds.Height } : null,
                    NodeCanvasDelta = hasBounds ? new[] { currentBounds.X - before.X, currentBounds.Y - before.Y } : null,
                    NodeWindowOrigin = nodeOrigin is { } nodePoint ? new[] { nodePoint.X, nodePoint.Y } : null,
                    NodeWindowDelta = nodeOrigin is { } currentNode && initialNodeOrigin is { } firstNode
                        ? new[] { currentNode.X - firstNode.X, currentNode.Y - firstNode.Y } : null,
                    ZoomInferredFromHorizontalMove = modelDeltaX != 0 ? (double?)(expectedX / modelDeltaX) : null,
                    NodeBefore = state, NodeCurrent = currentState,
                    SourceRevision = canvas.Token?.SourceRevision, SourceSession = canvas.Token?.SourceSession,
                    GraphRevision = canvas.Token?.GraphRevision,
                    ScrollAncestors = canvas.GetVisualAncestors().OfType<ScrollViewer>().Select(scroll => new
                    {
                        scroll.Name, Offset = new[] { scroll.Offset.X, scroll.Offset.Y },
                        Viewport = new[] { scroll.Viewport.Width, scroll.Viewport.Height },
                        Extent = new[] { scroll.Extent.Width, scroll.Extent.Height }
                    }).ToArray()
                };
                geometry.Add(entry); actions.Add(entry);
                // Four fixed snapshots only. Retain them before an assertion can fail;
                // these evidence writes never touch the disposable project or source draft.
                File.WriteAllText(Path.Combine(root, "native-card-drag-geometry.json"),
                    JsonSerializer.Serialize(geometry, new JsonSerializerOptions { WriteIndented = true }));
            }
            RecordGeometry("before-press");
            var top = TopLevelId();
            await Input(["windowfocus", "--sync", top]);
            await Input(["mousemove", "--window", top, Number(start.X), Number(start.Y)]);
            try
            {
                await Input(["mousedown", "1"]); await Task.Delay(40, token);
                RecordGeometry("after-selection");
                Require(Equals(captured, canvas.Token), "Selecting the graph card changed the captured source identity.");
                await Input(["mousemove", "--window", top, Number(end.X), Number(end.Y)]); await Task.Delay(40, token);
                RecordGeometry("after-pointer-move");
                Require(Graph().States.Single(node => node.NodeID == id) == state, "The graph drag wrote source before pointer release.");
            }
            finally { await Input(["mouseup", "1"], CancellationToken.None); }
            await WaitUntilAsync(() => !page!.HasActiveWork && Graph().States.Single(node => node.NodeID == id) != state,
                "The native graph drag did not commit a layout proposal. " + Text("status"), token);
            var moved = Graph().States.Single(node => node.NodeID == id);
            RecordGeometry("after-release");
            Require(moved.Number == state.Number && moved.Text == state.Text && double.IsFinite(moved.X) && double.IsFinite(moved.Y),
                "The graph layout gesture changed the literal or proposed a nonfinite position.");
            Require(canvas.TryGetNodeScreenBounds(id, out var after)
                && Math.Abs(after.X - before.X - (end.X - start.X) / window!.RenderScaling) < 2
                && Math.Abs(after.Y - before.Y - (end.Y - start.Y) / window.RenderScaling) < 2,
                "Saved graph layout does not match the measured native drag displacement.");
            ExactGraphDraft(); movedNatively = true;
            actions.Add(new { Operation = "native-card-drag", NodeId = id, Before = state, After = moved,
                StartPixel = new[] { start.X, start.Y }, EndPixel = new[] { end.X, end.Y } });
        }
        async Task SaveGraph()
        {
            Require(page!.HasDirtySource, "No graph draft is pending explicit Save.");
            ExactGraphDraft(); var expected = sourceEditor!.Text!;
            await ClickButton("save", () => !page.HasDirtySource);
            var saved = await workspace.ReadAsync(project, GraphPath, token);
            Require(saved.Text == expected && DisplayedSource()?.RelativePath == GraphPath && DisplayedSource()?.Sha256 == saved.Sha256,
                "Explicit Save did not persist the exact graph source and baseline.");
            FixturesUnchanged();
        }
        void Mount()
        {
            page = new GamesWorkspacePage(paths, Profile, admitted => { admitted.ThrowIfCancellationRequested(); return Task.CompletedTask; },
                token, workspace: workspace, runner: runner);
            window = new Window { Title = "9to1 Games — disposable native Gameplay graph qualification", Content = page, Width = 1180, Height = 900 };
            window.Show(); sourceEditor = null;
        }
        async Task ClosePage()
        {
            Require(page!.PrepareToClose(), "The Gameplay page cannot close with an active draft or operation.");
            await page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            page.Dispose(); page = null; window!.Close(); window = null; sourceEditor = null;
        }

        try
        {
            foreach (var key in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
            {
                previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, Directory.CreateDirectory(Path.Combine(root, key.ToLowerInvariant())).FullName);
            }
            previousEnvironment["LIBGL_ALWAYS_SOFTWARE"] = Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE");
            Environment.SetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE", "1");
            // Initial disposable fixtures only. No graph JSON or generated script is seeded by the harness.
            var seeds = new Dictionary<string, string>
            {
                ["project.godot"] = "config_version=5\n\n[application]\nconfig/name=\"Native Gameplay graph fixture\"\n\n[display]\nwindow/size/viewport_width=640\nwindow/size/viewport_height=360\n\n[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n",
                ["handwritten.gd"] = "extends Node2D\n# Preserve this unrelated hand-authored fixture exactly.\n",
                ["handwritten.cs"] = "using Godot;\n\npublic partial class handwritten : Node2D\n{\n}\n",
                ["level.tscn"] = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n\n[node name=\"Blue\" type=\"ColorRect\" parent=\".\"]\noffset_right = 640.0\noffset_bottom = 360.0\ncolor = Color(0.14, 0.35, 0.57, 1)\n\n[node name=\"Warm\" type=\"ColorRect\" parent=\".\"]\noffset_left = 40.0\noffset_top = 40.0\noffset_right = 280.0\noffset_bottom = 200.0\ncolor = Color(0.9, 0.65, 0.16, 1)\n"
            };
            foreach (var seed in seeds) { await CreateNewAsync(FilePath(seed.Key), seed.Value, token); fixtureHashes[seed.Key] = Hash(FilePath(seed.Key)); }
            var preferences = Directory.CreateDirectory(Path.Combine(paths.DataDirectory, "Games")).FullName;
            var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile))).ToLowerInvariant();
            await CreateNewAsync(Path.Combine(preferences, "workspace-" + profileHash + ".json"),
                JsonSerializer.Serialize(new { Schema = 1, Executable = godotExecutable }), token);
            Mount(); await page!.InitializeAsync(token); await page.OpenProjectAsync(project, token); await SettleAsync(window!, token);
            var native = await ToolAsync("/usr/bin/xwininfo", ["-id", TopLevelId()], display, authority, token);
            Require(native.ExitCode == 0 && native.Output.Contains("Map State: IsViewable", StringComparison.Ordinal), "The owned native probe window is not viewable.");
            await File.WriteAllTextAsync(Path.Combine(root, "native-window.txt"), native.Output, token);
            await ClickButton("development", () => Visible("files"));
            await OpenFile("project.godot"); sourceEditor = Get<TextBox>("source");
            await TypeText("new-path", GraphPath);
            await ClickButton("graph-new", () => DisplayedSource()?.RelativePath == GraphPath && Visible("graph-canvas") && File.Exists(FilePath(GraphPath)));
            Require(Graph().Graph.Nodes.Count == 0 && !page.HasDirtySource, "Native graph creation did not open an empty saved graph.");
            var createdBytes = File.ReadAllBytes(FilePath(GraphPath));
            ExactGraphDraft();
            ids["ready"] = await Add("graph-add-ready", GamesGameplayGraph.OnReady);
            ids["x"] = await Add("graph-add-number", GamesGameplayGraph.Number); await ApplyNumber(ids["x"], "13.5", 13.5);
            ids["y"] = await Add("graph-add-number", GamesGameplayGraph.Number); await ApplyNumber(ids["y"], "-24", -24);
            ids["text"] = await Add("graph-add-text", GamesGameplayGraph.Text); await TypeText("graph-text", Literal);
            await ClickButton("graph-apply-node", () => Graph().States.Single(state => state.NodeID == ids["text"]).Text == Literal);
            ids["position"] = await Add("graph-add-position", GamesGameplayGraph.SetPosition2D);
            ids["print"] = await Add("graph-add-print", GamesGameplayGraph.PrintText);
            await ClickButton("graph-fit", () => true);
            await MovePointer(ids["x"]);
            await ConnectPointer(ids["ready"], "next", ids["position"], "in");
            await ConnectControls(ids["x"], "value", ids["position"], "x");
            await ConnectControls(ids["y"], "value", ids["position"], "y");
            await ConnectControls(ids["position"], "next", ids["print"], "in");
            await ConnectControls(ids["text"], "value", ids["print"], "text");
            Require(Graph().Graph.Nodes.Count == 6 && Graph().Graph.Connections.Count == 5 && page.HasDirtySource,
                "The native Gameplay graph did not contain the intended six nodes and five typed connections.");
            Require(File.ReadAllBytes(FilePath(GraphPath)).SequenceEqual(createdBytes), "Graph edits reached disk before explicit Save.");
            await Capture("native-graph-before-save", Canvas());
            await SaveGraph(); graphSaved = File.ReadAllText(FilePath(GraphPath));
            steps.Add(new { Name = "Actual CUI create, palette, literals, native card drag, native ports and selector connections; explicit Save", Passed = true,
                SourceSha256 = Hash(FilePath(GraphPath)), GraphId = Graph().Graph.GraphID, Revision = Graph().Graph.Revision });

            await TypeText("graph-output-path", GeneratedPath);
            await ClickButton("graph-generate", () => Visible("graph-generated"));
            generated = Get<TextBox>("graph-generated").Text;
            Require(generated is not null && generated == GamesGameplayGraph.Deserialize(graphSaved).CompileCsharp("generated", Graph().Graph.Revision)
                && generated.Contains("Position = new Vector2(13.5f, -24f);", StringComparison.Ordinal)
                && generated.Contains("public partial class generated : Node2D", StringComparison.Ordinal)
                && !generated.Contains("get_tree().quit(42)", StringComparison.Ordinal),
                "The complete native preview does not match the exact saved graph or treats a literal as code.");
            Require(!File.Exists(FilePath(GeneratedPath)), "Generating a preview created a script implicitly.");
            await Capture("complete-generated-preview", Get<TextBox>("graph-generated"));
            await TypeText("graph-output-path", "handwritten.cs");
            await ClickButton("graph-generate", () => Visible("graph-generated"));
            await ClickButton("graph-create-output", () => Text("status")?.Contains("already exists", StringComparison.OrdinalIgnoreCase) == true);
            FixturesUnchanged(); refusedOverwrite = true;
            await TypeText("graph-output-path", GeneratedPath);
            await ClickButton("graph-generate", () => Visible("graph-generated"));
            generated = Get<TextBox>("graph-generated").Text;
            await ClickButton("graph-create-output", () => File.Exists(FilePath(GeneratedPath)));
            Require(File.ReadAllText(FilePath(GeneratedPath)) == generated && sourceEditor!.Text == graphSaved && !page.HasDirtySource,
                "Native export changed the graph selection/draft or differs from the reviewed preview.");
            generatedSha = Hash(FilePath(GeneratedPath)); FixturesUnchanged();
            steps.Add(new { Name = "Complete preview; existing-script refusal; explicit new script export through CUI", Passed = true, ScriptSha256 = generatedSha });

            if (afterExport is not null)
            {
                // Only this named fixture becomes a related, intentionally edited scene.
                // Its original and explicitly saved hashes are recorded separately; the
                // config and hand-written fixture retain their original immutable baselines.
                relatedSceneOriginalSha = fixtureHashes["level.tscn"];
                fixtureHashes.Remove("level.tscn");
                extension = await afterExport(new ExportExtensionContext
                {
                    Page = page!, Window = window!, SourceEditor = sourceEditor!, Workspace = workspace, Runner = runner,
                    ProjectRoot = project, EvidenceDirectory = root, Executable = godotExecutable!, Token = token,
                    GraphPath = GraphPath, GraphText = graphSaved!, GraphSha256 = Hash(FilePath(GraphPath)),
                    ScriptPath = GeneratedPath, ScriptText = generated!, ScriptSha256 = generatedSha, ExpectedOutput = Literal,
                    ScenePath = "level.tscn", OriginalSceneSha256 = relatedSceneOriginalSha,
                    UnrelatedFixtureHashes = new Dictionary<string, string>(fixtureHashes),
                    Control = key => Get<Control>(key), Label = Text, ClickButtonAsync = ClickButton, ChooseAsync = Choose,
                    OpenFileAsync = OpenFile, CaptureWindowAsync = (name, control) => Capture(name, control), Audit = actions.Add
                });
                Require(extension.ScenePath == "level.tscn" && extension.OriginalSceneSha256 == relatedSceneOriginalSha
                    && extension.SceneAttachmentVerified && extension.GameplayExecutionVerified && extension.RuntimeStopVerified,
                    "The opt-in attachment callback did not verify the named scene, explicit execution and Stop.");
                Require(DisplayedSource()?.RelativePath == GraphPath && sourceEditor!.Text == graphSaved && !page!.HasDirtySource,
                    "The native attachment callback did not restore the original clean graph through Development.");
                ExactGraphDraft(); FixturesUnchanged();
                Require(Hash(FilePath(GeneratedPath)) == generatedSha, "Attachment or runtime changed the reviewed generated script.");
                steps.Add(new { Name = "Native attachment, explicit scene Save, selected-scene Play, owned framebuffer/output and Stop", Passed = true,
                    RelatedScene = extension, ReturnedToOriginalGraph = true });
            }

            // Deliberate external conflict, scoped to the probe's own graph. This is the only
            // direct project write after fixture seeding; all normal graph edits stay in CUI.
            var external = graphSaved + "\n ";
            await File.WriteAllTextAsync(FilePath(GraphPath), external, new UTF8Encoding(false, true), token);
            var externalSha = Hash(FilePath(GraphPath));
            await ApplyNumber(ids["x"], "88", 88); var unsaved = sourceEditor!.Text;
            await ClickButton("save", () => page.HasDirtySource && Text("status")?.Contains("changed on disk", StringComparison.OrdinalIgnoreCase) == true);
            Require(sourceEditor.Text == unsaved && Hash(FilePath(GraphPath)) == externalSha && Hash(FilePath(GeneratedPath)) == generatedSha,
                "A save conflict discarded the native draft or replaced the externally changed disk source.");
            await File.WriteAllTextAsync(Path.Combine(root, "retained-conflict-draft.json"), unsaved, token);
            await Capture("native-save-conflict", Get<TextBlock>("status")); refusedConflict = true;
            await ClickButton("reload", () => page.HasDirtySource && Text("status")?.Contains("Reload", StringComparison.OrdinalIgnoreCase) == true);
            await ClickButton("reload", () => !page.HasDirtySource && sourceEditor.Text == external);
            graphReopened = external; Require(Graph().States.Single(state => state.NodeID == ids["x"]).Number == 13.5,
                "Explicit Reload did not restore the actual saved graph after the preserved conflict.");
            FixturesUnchanged();
            steps.Add(new { Name = "External conflict refused without data loss; native two-step Reload restores disk", Passed = true, ExternalSourceSha256 = externalSha });

            await ClosePage(); Mount(); await page!.InitializeAsync(token); await SettleAsync(window!, token);
            Require(DisplayedSource()?.RelativePath == GraphPath && DisplayedSource()?.Sha256 == Hash(FilePath(GraphPath))
                && Visible("graph-canvas") && !page.HasDirtySource, "A fresh same-profile page did not reopen the exact saved visual graph.");
            Require(Graph().Serialize() == GamesGameplayGraph.Deserialize(graphReopened).Serialize(), "Reopened graph nodes, values, connections or layout changed.");
            await ClickButton("graph-toggle-source", () => Visible("source")); sourceEditor = Get<TextBox>("source");
            Require(sourceEditor.Text == graphReopened, "Page restoration normalized or lost saved source bytes.");
            await ClickButton("graph-toggle-source", () => !Visible("source"));
            await Capture("native-graph-reopened", Canvas());
            Require(Hash(FilePath(GeneratedPath)) == generatedSha, "Page restoration changed the exported script.");
            FixturesUnchanged(); reopened = true;
            steps.Add(new { Name = "Same-profile page recreation restores exact graph and preserves exported script", Passed = true, FullApplicationRestart = false });
            await ClosePage();
        }
        catch (Exception error)
        {
            failure = error; actions.Add(State("failed"));
            try
            {
                if (window is not null)
                {
                    using var captureDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await Capture("failure-controls", window, captureDeadline.Token);
                }
            }
            catch (Exception captureError) { cleanup.Add("Failure capture: " + captureError.Message); }
            throw;
        }
        finally
        {
            try { await Input(["mouseup", "1"], CancellationToken.None); }
            catch (Exception error) { cleanup.Add("Private pointer release: " + error.Message); }
            runner.Stop();
            if (page is not null)
            {
                try
                {
                    if (OwnedAction() is { IsCompleted: false } action) await action.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                    await page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                    if (page.HasDirtySource)
                    {
                        page.PersistDraftNow();
                        if ((DisplayedSource()?.RelativePath == GraphPath
                            || afterExport is not null && DisplayedSource()?.RelativePath == "level.tscn") && FailureDraft() is { } draft)
                        {
                            var failedDraft = DisplayedSource()?.RelativePath == GraphPath ? "failed-graph-draft.json" : "failed-attachment-scene.tscn";
                            await File.WriteAllTextAsync(Path.Combine(root, failedDraft), draft, CancellationToken.None);
                            await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                            await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                        }
                    }
                    if (page.PrepareToClose()) page.Dispose();
                    else cleanup.Add("The fixture page retained work or a draft until standalone process exit.");
                }
                catch (Exception error) { cleanup.Add("Fixture retirement: " + error.Message); }
            }
            try { window?.Close(); } catch (Exception error) { cleanup.Add("Window close: " + error.Message); }
            foreach (var pair in previousEnvironment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            var unchanged = fixtureHashes.All(fixture => File.Exists(FilePath(fixture.Key)) && Hash(FilePath(fixture.Key)) == fixture.Value);
            var relatedScenePreserved = extension is null || File.Exists(FilePath(extension.ScenePath))
                && Hash(FilePath(extension.ScenePath)) == extension.SavedSceneSha256;
            var receipt = new
            {
                Schema = 1, Scenario = scenario, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow,
                SourceRevision = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SOURCE_REVISION"), Root = root, Project = project,
                ProfileDirectory = paths.DataDirectory, Display = display, WindowSize = new[] { 1180, 900 },
                Passed = failure is null && cleanup.Count == 0 && unchanged && movedNatively && connectedNatively
                    && refusedOverwrite && refusedConflict && reopened && relatedScenePreserved
                    && (afterExport is null || extension is { SceneAttachmentVerified: true, GameplayExecutionVerified: true, RuntimeStopVerified: true }),
                Failure = failure?.ToString(), Cleanup = cleanup, Steps = steps, Actions = actions, Captures = captures,
                NativeMoveVerified = movedNatively, NativePortConnectionVerified = connectedNatively,
                ExistingScriptPreserved = refusedOverwrite, SourceConflictRefused = refusedConflict, PageReopenVerified = reopened,
                UnrelatedFixturesUnchanged = unchanged, GraphSourceSha256 = File.Exists(FilePath(GraphPath)) ? Hash(FilePath(GraphPath)) : null,
                GeneratedScriptSha256 = generatedSha, GraphNodeIds = ids,
                SceneAttachmentVerified = extension?.SceneAttachmentVerified == true,
                GameplayExecutionVerified = extension?.GameplayExecutionVerified == true,
                RuntimeStopVerified = extension?.RuntimeStopVerified == true, RelatedScene = extension,
                RelatedSceneOriginalSha256 = relatedSceneOriginalSha, RelatedScenePreservedAfterSave = extension is not null && relatedScenePreserved,
                FullApplicationRestartVerified = false,
                Scope = new[]
                {
                    "All success-path graph creation, edits, saves, previews, exports and reloads use actual private-display X11 input on measured CUI controls.",
                    "The harness seeds only project.godot, an unrelated hand-written script and an unattached scene; it appends whitespace once to its own graph to test an external conflict.",
                    "Canonical graph APIs are used only to read/verify actual page output; no graph model is seeded or mutated by the harness.",
                    "Project admission and same-profile page retirement/recreation use existing page APIs. Native project/file pickers and a full application restart are not qualified.",
                    afterExport is null
                        ? "This scenario qualifies graph UI and source export only. Scene attachment, Godot execution and framebuffer evidence remain a separate extension/gate."
                        : "The opt-in callback qualifies native attachment preparation, explicit scene Save, selected-scene Godot execution, framebuffer/output and Stop. The intentionally edited scene has separate original and saved baselines.",
                    "All fixture/profile/evidence paths are new under this receipt root; no assessed coursework, owner profile, model service, bootstrap or external editor is used."
                }
            };
            var receiptPath = Path.Combine(root, afterExport is null ? "native-gameplay-graph-receipt.json" : "native-gameplay-attachment-receipt.json");
            await File.WriteAllTextAsync(receiptPath, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            Console.WriteLine("Games Gameplay native probe receipt: " + receiptPath);
            if (failure is null && cleanup.Count != 0) throw new InvalidOperationException("Gameplay native cleanup was incomplete; inspect its receipt.");
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> ToolAsync(string executable, string[] arguments,
        string display, string? authority, CancellationToken token)
    {
        Require(File.Exists(executable), "The native tool is missing: " + executable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DISPLAY"] = display;
        if (authority is not null) start.Environment["XAUTHORITY"] = authority;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The native tool could not start.");
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token); var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try { await process.WaitForExitAsync(deadline.Token); return (process.ExitCode, await output, await error); }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            try { await Task.WhenAll(output, error); } catch (OperationCanceledException) { }
            throw;
        }
    }
    private static async Task WaitUntilAsync(Func<bool> ready, string message, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed > TimeSpan.FromSeconds(30)) throw new InvalidOperationException(message);
            await Task.Delay(25, token);
        }
    }
    private static async Task SettleAsync(Window window, CancellationToken token)
    {
        window.UpdateLayout(); await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(60, token); window.UpdateLayout();
    }
    private static async Task CreateNewAsync(string path, string text, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await file.WriteAsync(new UTF8Encoding(false, true).GetBytes(text), token); await file.FlushAsync(token);
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class ProbePaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
