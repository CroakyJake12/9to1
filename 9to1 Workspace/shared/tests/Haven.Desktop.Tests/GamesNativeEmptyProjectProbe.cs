using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

/// <summary>Opt-in, real native input qualification starting with project.godot only.
/// All scene creation and edits go through the existing Games page controls.</summary>
internal static class GamesNativeEmptyProjectProbe
{
    private const string Profile = "games-empty-native-probe";
    private const string Xdotool = "/home/jacob/.local/bin/xdotool";
    private const double CanvasWidth = 640, CanvasHeight = 360;
    private sealed record NativeTarget(string HostWindow, string GameWindow, int ProcessId,
        long StartTimeUtcTicks, int Width, int Height);
    private readonly record struct PixelPoint(int X, int Y);

    internal static async Task RunAsync(string captureDirectory, string? godotExecutable, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess(); GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        Require(OperatingSystem.IsLinux() && File.Exists(Xdotool), "The empty-project native probe requires the private X11 display and installed xdotool.");
        Require(Path.IsPathFullyQualified(captureDirectory) && !string.IsNullOrWhiteSpace(godotExecutable)
            && Path.IsPathFullyQualified(godotExecutable) && File.Exists(godotExecutable),
            "Supply absolute evidence and installed Godot executable paths for the empty-project native probe.");
        var executable = godotExecutable!;
        var started = DateTimeOffset.UtcNow;
        var root = Path.Combine(captureDirectory, "games-empty-native-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var paths = new ProbePaths(Path.Combine(root, "profile"));
        Directory.CreateDirectory(project); Directory.CreateDirectory(paths.DataDirectory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(180));
        var token = deadline.Token;
        var display = Environment.GetEnvironmentVariable("DISPLAY")!;
        var authority = Environment.GetEnvironmentVariable("XAUTHORITY");
        var previousEnvironment = new Dictionary<string, string?>();
        var workspace = new LocalGodotProjectWorkspace();
        var runner = new GodotProcessRunner();
        var actions = new List<object>();
        var captures = new List<object>();
        var nativeTargets = new List<NativeTarget>();
        var cleanup = new List<string>();
        var steps = new List<object>();
        GamesWorkspacePage? page = null;
        Window? window = null;
        TextBox? sourceEditor = null;
        byte[]? originalConfig = null;
        string? worldSha = null, uiSha = null;
        Exception? failure = null;
        GamesEmbeddedWindowEvidence.Receipt? authoring = null, reopenedAuthoring = null, play = null;
        var reopened = false; var playedSelectedScene = false; var stopped = false;

        T Get<T>(string key) where T : Control => page!.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == "games-" + key);
        string? Text(string key) => page?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(control => control.Name == "games-" + key)?.Text;
        bool Visible(string key) => page?.GetVisualDescendants().OfType<Control>()
            .Any(control => control.Name == "games-" + key && control.IsEffectivelyVisible) == true;
        GodotSourceSnapshot? DisplayedSource() => page is null ? null : typeof(GamesWorkspacePage)
            .GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page) as GodotSourceSnapshot;
        string? ActualDraftText()
        {
            if (page is null) return null;
            // Read only the source TextBox from the existing page. Hidden CUI
            // controls need not appear in the visual tree during failure cleanup.
            var controls = typeof(GamesWorkspacePage).GetField("_controls", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(page) as IReadOnlyDictionary<string, Control>;
            return controls is not null && controls.TryGetValue("source", out var control) ? (control as TextBox)?.Text : null;
        }
        Task? OwnedAction() => page is null ? null : typeof(GamesWorkspacePage)
            .GetField("_action", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page) as Task;
        object State(string phase) => new
        {
            Phase = phase, Utc = DateTimeOffset.UtcNow, Project = Text("project"), Scene = Text("scene-heading"),
            Selected = Text("entity-name"), Mode = Text("viewport-mode"), Status = Text("status"),
            Source = DisplayedSource()?.RelativePath, SavedSourceSha256 = DisplayedSource()?.Sha256,
            Dirty = page?.HasDirtySource, Active = page?.HasActiveWork, RuntimeRunning = runner.IsRunning
        };
        void ConfigUnchanged()
        {
            Require(originalConfig is not null && File.ReadAllBytes(Path.Combine(project, "project.godot")).SequenceEqual(originalConfig),
                "The empty-project workflow changed project.godot.");
            Require(!File.ReadAllText(Path.Combine(project, "project.godot")).Contains("run/main_scene", StringComparison.Ordinal),
                "The empty-project workflow assigned a main scene implicitly.");
            Require(Directory.GetFiles(project, "*.gd", SearchOption.AllDirectories).Length == 0
                && Directory.GetFiles(project, "*.cs", SearchOption.AllDirectories).Length == 0,
                "The scene-creation workflow unexpectedly created a project script.");
        }
        GodotSceneDocument UiDraft()
        {
            Require(DisplayedSource()?.RelativePath == "hud.tscn" && sourceEditor is not null,
                "The retained source control no longer belongs to hud.tscn.");
            return GodotSceneDocument.Parse(project, "hud.tscn", sourceEditor!.Text ?? "");
        }
        async Task Input(string[] arguments, CancellationToken? inputToken = null)
        {
            // Every command retains this exact private display even during cleanup.
            Require(display == Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_DISPLAY"), "The private input display changed.");
            var result = await ToolAsync(Xdotool, arguments, display, authority, inputToken ?? token);
            Require(result.ExitCode == 0, "Native input failed: " + string.Join(' ', arguments) + ": " + result.Error);
        }
        string TopLevelId()
        {
            var handle = window!.TryGetPlatformHandle();
            Require(handle is { HandleDescriptor: "XID" } && handle.Handle != IntPtr.Zero, "The probe has no owned top-level X11 window.");
            return Xid(handle!.Handle);
        }
        async Task ClickControl(Control control)
        {
            control.BringIntoView(); await SettleAsync(window!, token);
            Require(TopLevel.GetTopLevel(control) == window && control.IsEffectivelyVisible && control.IsEffectivelyEnabled
                && control.Bounds.Width > 0 && control.Bounds.Height > 0, "The labelled control is unavailable: " + control.Name);
            var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window!);
            Require(centre is { } point && new Rect(default(Point), window!.ClientSize).Contains(point),
                "The measured control centre is outside the shown window: " + control.Name);
            var pixel = new PixelPoint((int)Math.Round(centre!.Value.X * window!.RenderScaling),
                (int)Math.Round(centre.Value.Y * window.RenderScaling));
            var top = TopLevelId();
            await Input(["windowfocus", "--sync", top]);
            await Input(["mousemove", "--window", top, Number(pixel.X), Number(pixel.Y)]);
            try { await Input(["mousedown", "1"]); await Task.Delay(40, token); }
            finally { await Input(["mouseup", "1"], CancellationToken.None); }
            actions.Add(new { Operation = "native-control-click", Control = control.Name, TopLevel = top,
                Pixel = new[] { pixel.X, pixel.Y }, window.RenderScaling, Utc = DateTimeOffset.UtcNow });
            await SettleAsync(window, token);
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
            var control = Get<TextBox>(key);
            Require(!control.IsReadOnly, "The native input is read-only: " + key);
            await ClickControl(control);
            await Input(["key", "--clearmodifiers", "ctrl+a"]);
            await Input(["type", "--clearmodifiers", "--delay", "1", "--", value]);
            await WaitUntilAsync(() => control.Text == value, "Native typing did not populate " + key + ".", token);
            actions.Add(new { Operation = "native-text-input", Control = control.Name, Value = value });
        }
        async Task Choose(string key, string value)
        {
            var control = Get<SelectingItemsControl>(key);
            var values = control.Items.Cast<object>().Select(item => item.ToString()).ToArray();
            var index = Array.IndexOf(values, value);
            Require(index >= 0 && index < 128, "The expected choice is absent from " + key + ": " + value);
            await ClickControl(control);
            var keys = new List<string> { "key", "--clearmodifiers", "Home" };
            for (var offset = 0; offset < index; offset++) keys.Add("Down");
            keys.Add("Return"); await Input(keys.ToArray());
            await WaitUntilAsync(() => control.SelectedItem?.ToString() == value,
                "Native keyboard selection did not choose " + value + ".", token);
            actions.Add(new { Operation = "native-choice", Control = control.Name, Selected = value, Index = index });
        }
        async Task CaptureShell(string name, Control anchor, CancellationToken? captureToken = null)
        {
            if (!ReferenceEquals(anchor, window)) anchor.BringIntoView();
            await SettleAsync(window!, captureToken ?? token);
            var scale = window!.RenderScaling;
            var pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.ClientSize.Width * scale)),
                Math.Max(1, (int)Math.Ceiling(window.ClientSize.Height * scale)));
            var path = Path.Combine(root, name + ".png");
            using (var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale)))
            { bitmap.Render(window); bitmap.Save(path); }
            captures.Add(new { File = path, Sha256 = Hash(path), pixels.Width, pixels.Height,
                Method = "Avalonia native control layout; embedded engine pixels are qualified separately by X11 capture" });
        }
        GodotEmbeddedGameHost Host() => page!.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
        async Task<NativeTarget> Target(bool bringIntoView = true)
        {
            await WaitUntilAsync(() => page!.GetVisualDescendants().OfType<GodotEmbeddedGameHost>()
                .Any(host => host.HasAttachedGame && host.HasRunLease && host.IsReady),
                "The owned native surface did not attach. " + Text("status"), token);
            var host = Host();
            if (bringIntoView) host.BringIntoView();
            await SettleAsync(window!, token);
            var target = await ReadOwnedTargetAsync(host.EmbeddedWindow!, executable, display, authority, token);
            nativeTargets.Add(target); return target;
        }
        void DemandTarget(NativeTarget target)
        {
            var host = Host(); var current = host.EmbeddedWindow;
            Require(host.HasAttachedGame && host.HasRunLease && current is not null
                && Xid(current.Handle) == target.HostWindow && current.Width == target.Width && current.Height == target.Height
                && Directory.Exists("/proc/" + Number(target.ProcessId)) && StartTicks(target.ProcessId) == target.StartTimeUtcTicks,
                "The owned native target changed before input; refusing stale coordinates.");
        }
        async Task SelectUiRoot()
        {
            var target = await Target(); DemandTarget(target);
            var pixel = ToPixel(target, 560, 310);
            await Input(["windowfocus", "--sync", target.GameWindow]);
            await Input(["mousemove", "--window", target.GameWindow, Number(pixel.X), Number(pixel.Y)]);
            try { await Input(["mousedown", "1"]); await Task.Delay(40, token); }
            finally { await Input(["mouseup", "1"], CancellationToken.None); }
            await WaitUntilAsync(() => !page!.HasActiveWork && Text("entity-name") == "UI", "The native canvas did not select the UI root.", token);
            actions.Add(new { Operation = "native-root-selection", target.GameWindow, Pixel = new[] { pixel.X, pixel.Y } });
        }
        async Task PlaceRectangle(string expectedPath, double x, double y)
        {
            var button = Get<Button>("palette-rectangle");
            button.BringIntoView(); await SettleAsync(window!, token);
            var target = await Target();
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "The rectangle palette is unavailable for the selected UI root.");
            var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window!);
            Require(centre is { } point && new Rect(default(Point), window!.ClientSize).Contains(point),
                "The rectangle palette and native canvas are not simultaneously visible.");
            var start = new PixelPoint((int)Math.Round(centre!.Value.X * window!.RenderScaling),
                (int)Math.Round(centre.Value.Y * window.RenderScaling));
            var end = ToPixel(target, x, y); DemandTarget(target);
            var top = TopLevelId();
            await Input(["windowfocus", "--sync", top]);
            await Input(["mousemove", "--window", top, Number(start.X), Number(start.Y)]);
            try
            {
                await Input(["mousedown", "1"]); await Task.Delay(40, token);
                await Input(["mousemove", "--window", target.GameWindow, Number(end.X), Number(end.Y)]);
                await Task.Delay(40, token);
            }
            finally { await Input(["mouseup", "1"], CancellationToken.None); }
            await WaitUntilAsync(() => !page!.HasActiveWork && page.HasDirtySource && Text("entity-name") == expectedPath
                && UiDraft().Nodes.Any(node => node.NodePath == expectedPath), "Native palette placement did not create " + expectedPath + ". " + Text("status"), token);
            var node = UiDraft().GetNode(expectedPath);
            Require(node.Type == "ColorRect" && node.Parent == "." && node.Control is { IsSupported: true }, "Palette placement created the wrong node or parent.");
            var scale = Math.Min(target.Width / CanvasWidth, target.Height / CanvasHeight);
            var actualX = (end.X - (target.Width - CanvasWidth * scale) / 2) / scale;
            var actualY = (end.Y - (target.Height - CanvasHeight * scale) / 2) / scale;
            Require(Math.Abs(node.Control!.OffsetLeft - actualX) < .1 && Math.Abs(node.Control.OffsetTop - actualY) < .1,
                "The authored rectangle does not match the actual native drop point.");
            actions.Add(new { Operation = "native-palette-rectangle", Node = expectedPath, TopLevel = top, target.GameWindow,
                StartPixel = new[] { start.X, start.Y }, EndPixel = new[] { end.X, end.Y }, Canvas = new[] { actualX, actualY } });
        }
        async Task PaintRectangle(string path, string colour, byte red, byte green, byte blue)
        {
            Require(Text("entity-name") == path, "The style inspector belongs to a different object.");
            await TypeText("hud-fill-color", colour);
            await ClickButton("apply-style", () => HasColor(UiDraft().GetNode(path), red, green, blue));
        }
        async Task<GamesEmbeddedWindowEvidence.Receipt> CaptureEngine(string name)
        {
            var target = await Target(); var renderWait = Stopwatch.StartNew();
            for (var attempt = 1; ; attempt++)
            {
                await Task.Delay(100, token); DemandTarget(target);
                var directory = Path.Combine(root, name, "attempt-" + Number(attempt)); Directory.CreateDirectory(directory);
                try
                {
                    var frame = await GamesEmbeddedWindowEvidence.CaptureAsync(Host().EmbeddedWindow!, window!.TryGetPlatformHandle()!.Handle,
                        executable, directory, token);
                    Require(frame.ProcessId == target.ProcessId && frame.GameWindow == target.GameWindow,
                        "Framebuffer evidence came from a different process/window than the verified input target.");
                    captures.Add(new { Name = name, Frame = frame, State = State(name) }); return frame;
                }
                catch (InvalidOperationException error) when (renderWait.Elapsed < TimeSpan.FromSeconds(6)
                    && error.Message.Contains("framebuffer did not contain", StringComparison.Ordinal))
                {
                    // A static scene has no script ready marker. Retain cold frames
                    // and wait briefly for its first draw; all identity and final
                    // blue/warm pixel assertions remain mandatory.
                    captures.Add(new { Name = name, Attempt = attempt, WaitingForFirstDraw = true, Directory = directory });
                }
            }
        }
        async Task SaveScene(string relative, Func<string>? currentText = null)
        {
            Require(page!.HasDirtySource, "The authoring operation did not produce a draft to save.");
            var expected = currentText?.Invoke();
            await ClickButton("save-scene", () => !page.HasDirtySource);
            var saved = await workspace.ReadAsync(project, relative, token);
            Require(DisplayedSource()?.RelativePath == relative && DisplayedSource()?.Sha256 == saved.Sha256,
                "The saved source identity differs from the selected scene.");
            if (expected is not null) Require(saved.Text == expected, "Save scene did not preserve the exact visible draft.");
            ConfigUnchanged();
        }
        void Mount()
        {
            page = new GamesWorkspacePage(paths, Profile, admitted => { admitted.ThrowIfCancellationRequested(); return Task.CompletedTask; },
                token, workspace: workspace, runner: runner);
            window = new Window { Title = "9to1 Games — empty disposable project qualification", Content = page, Width = 1180, Height = 900 };
            window.Show(); sourceEditor = null;
        }
        async Task ClosePage()
        {
            Require(page!.PrepareToClose(), "The empty-project page cannot close while its work or draft remains active.");
            await page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            page.Dispose(); page = null; window!.Close(); window = null; sourceEditor = null;
        }

        try
        {
            foreach (var key in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
            {
                previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
                var directory = Directory.CreateDirectory(Path.Combine(root, key.ToLowerInvariant())).FullName;
                Environment.SetEnvironmentVariable(key, directory);
            }
            previousEnvironment["LIBGL_ALWAYS_SOFTWARE"] = Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE");
            Environment.SetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE", "1");
            // The only project write made directly by this harness: a config-only
            // fixture. Every .tscn byte thereafter is produced by the Games controls.
            await CreateNewAsync(Path.Combine(project, "project.godot"), "config_version=5\n\n[application]\n"
                + "config/name=\"Empty native Games project\"\n\n[display]\nwindow/size/viewport_width=640\nwindow/size/viewport_height=360\n"
                + "\n[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n", token);
            originalConfig = File.ReadAllBytes(Path.Combine(project, "project.godot"));
            Require(Directory.GetFiles(project).Select(Path.GetFileName).SequenceEqual(new[] { "project.godot" }), "The fixture did not start empty.");
            var preferences = Directory.CreateDirectory(Path.Combine(paths.DataDirectory, "Games")).FullName;
            var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile))).ToLowerInvariant();
            await CreateNewAsync(Path.Combine(preferences, "workspace-" + profileHash + ".json"),
                JsonSerializer.Serialize(new { Schema = 1, Executable = executable }), token);

            Mount(); await page!.InitializeAsync(token); await page.OpenProjectAsync(project, token); await SettleAsync(window!, token);
            Require((await workspace.OpenAsync(project, token)).MainScene is null, "The empty fixture unexpectedly has a main scene.");
            await ClickButton("projects", () => Visible("recent"));
            await ClickButton("open-scene-creation", () => Visible("scene-create-path"));
            await TypeText("scene-create-path", "world.tscn"); await Choose("scene-create-type", "2D · Node2D");
            await CaptureShell("create-2d-input", Get<Button>("create-scene"));
            await ClickButton("create-scene", () => Text("scene-heading") == "world.tscn" && File.Exists(Path.Combine(project, "world.tscn")));
            Require(!page.HasDirtySource && Text("viewport-mode") == "2D · top view"
                && Get<SelectingItemsControl>("scene-picker").SelectedItem?.ToString() == "world.tscn", "The created 2D scene did not open in its native view.");
            var worldInitial = File.ReadAllText(Path.Combine(project, "world.tscn"));
            Require(GodotSceneDocument.Parse(project, "world.tscn", worldInitial).Nodes.Single().Type == "Node2D", "Create scene wrote the wrong 2D root.");
            var twoDTarget = await Target();
            await Choose("component-type", "Node2D"); await TypeText("component-name", "Actor");
            await ClickButton("add-component", () => page.HasDirtySource && Text("entity-name") == "Actor");
            Require(File.ReadAllText(Path.Combine(project, "world.tscn")) == worldInitial, "Adding a child wrote the scene before explicit Save.");
            await SaveScene("world.tscn"); worldSha = Hash(Path.Combine(project, "world.tscn"));
            Require(GodotSceneDocument.Parse(project, "world.tscn", File.ReadAllText(Path.Combine(project, "world.tscn"))).GetNode("Actor").Type == "Node2D",
                "The explicitly saved scene does not contain the child added through CUI.");
            steps.Add(new { Name = "Native typing/selection creates 2D scene; native Add child and Save", Passed = true, SceneSha256 = worldSha });

            await ClickButton("development", () => Visible("source")); sourceEditor = Get<TextBox>("source");
            Require(!Directory.Exists("/proc/" + Number(twoDTarget.ProcessId)), "Leaving 2D retained its owned authoring process.");
            await ClickButton("new-scene", () => Visible("scene-create-path"));
            await TypeText("scene-create-path", "hud.tscn"); await Choose("scene-create-type", "UI · Control");
            await CaptureShell("create-ui-input", Get<Button>("create-scene"));
            await ClickButton("create-scene", () => Text("scene-heading") == "hud.tscn" && File.Exists(Path.Combine(project, "hud.tscn")));
            Require(Text("viewport-mode") == "UI · HUD" && Text("entity-name") == "UI" && !page.HasDirtySource,
                "The created UI scene did not open with its own root selected.");
            var uiInitial = File.ReadAllText(Path.Combine(project, "hud.tscn"));
            var uiRoot = UiDraft().Nodes.Single();
            Require(uiRoot.Type == "Control" && uiRoot.Control is { IsSupported: true, AnchorRight: 1, AnchorBottom: 1 },
                "Create scene did not create a full-anchor root Control.");
            await PlaceRectangle("ColorRect", 40, 40); await PaintRectangle("ColorRect", "#245991", 36, 89, 145);
            await SelectUiRoot();
            await PlaceRectangle("ColorRect2", 300, 180); await PaintRectangle("ColorRect2", "#E6A52A", 230, 165, 42);
            Require(File.ReadAllText(Path.Combine(project, "hud.tscn")) == uiInitial, "Palette/style edits wrote the scene before explicit Save.");
            var authored = UiDraft();
            Require(authored.Nodes.Count == 3 && HasColor(authored.GetNode("ColorRect"), 36, 89, 145)
                && HasColor(authored.GetNode("ColorRect2"), 230, 165, 42), "The authored UI fixture is incomplete.");
            await SaveScene("hud.tscn", () => sourceEditor.Text ?? ""); uiSha = Hash(Path.Combine(project, "hud.tscn"));
            Require(Hash(Path.Combine(project, "world.tscn")) == worldSha, "Creating the UI scene changed the earlier 2D scene.");
            authoring = await CaptureEngine("saved-ui-authoring");
            steps.Add(new { Name = "Native UI create, two actual rectangle palette drags, native colour entry and explicit Save", Passed = true, SceneSha256 = uiSha });

            await ClosePage(); await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(authoring, token);
            Mount(); await page!.InitializeAsync(token); await SettleAsync(window!, token);
            Require(Text("scene-heading") == "hud.tscn" && Text("viewport-mode") == "UI · HUD" && Text("entity-name") == "ColorRect2"
                && Get<SelectingItemsControl>("scene-picker").SelectedItem?.ToString() == "hud.tscn"
                && DisplayedSource()?.RelativePath == "hud.tscn" && DisplayedSource()?.Sha256 == uiSha && !page.HasDirtySource,
                "A fresh page did not restore the same profile's saved UI scene, selected object and source identity.");
            ConfigUnchanged(); Require(Hash(Path.Combine(project, "world.tscn")) == worldSha, "Page restoration changed the 2D source.");
            reopenedAuthoring = await CaptureEngine("reopened-ui-authoring"); reopened = true;
            steps.Add(new { Name = "Same-profile page recreation restores exact saved scene and native rendering", Passed = true, FullApplicationRestart = false });

            await ClickButton("run-engine", () => runner.IsRunning, waitForIdle: false);
            play = await CaptureEngine("selected-scene-play");
            Require(!Directory.Exists("/proc/" + Number(reopenedAuthoring.ProcessId)), "Play did not retire the owned authoring renderer.");
            var commandLine = await File.ReadAllBytesAsync("/proc/" + Number(play.ProcessId) + "/cmdline", token);
            Require(commandLine.Length <= 32768, "The owned runtime command line exceeds the probe's evidence budget.");
            var arguments = Encoding.UTF8.GetString(commandLine).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var pathIndex = Array.IndexOf(arguments, "--path");
            Require(arguments.Contains("res://hud.tscn", StringComparer.Ordinal) && pathIndex >= 0 && pathIndex + 1 < arguments.Length
                && arguments[pathIndex + 1] == project && !arguments.Contains("--editor", StringComparer.Ordinal),
                "Play did not run the selected scene inside this disposable project.");
            Require(Text("scene-support")?.Contains("Running saved scene", StringComparison.Ordinal) == true
                && Text("scene-support")?.Contains("not executed", StringComparison.OrdinalIgnoreCase) != true,
                "The running scene is displaying a stale authoring status.");
            playedSelectedScene = true; ConfigUnchanged();
            var playingHost = Host();
            await ClickButton("stop", () => !runner.IsRunning && !playingHost.HasRunLease);
            await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(play, token); stopped = true;
            var runtimeOutput = Get<TextBox>("output").Text ?? "";
            await File.WriteAllTextAsync(Path.Combine(root, "selected-scene-runtime.log"), runtimeOutput, token);
            Require(GodotDiagnostics.Parse(runtimeOutput).ErrorCount == 0, "The selected saved scene emitted a runtime error.");
            Require(Hash(Path.Combine(project, "hud.tscn")) == uiSha && Hash(Path.Combine(project, "world.tscn")) == worldSha,
                "Play or Stop changed authored scene bytes.");
            ConfigUnchanged();
            steps.Add(new { Name = "Native Run selected scene with no main_scene setting; owned pixels/parent/PID and Stop verified", Passed = true,
                SelectedScene = "hud.tscn", ProjectConfigUnchanged = true });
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
                    await CaptureShell("failure-controls", window, captureDeadline.Token);
                }
            }
            catch (Exception captureError) { cleanup.Add("Failure control capture: " + captureError.Message); }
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
                    if (OwnedAction() is { IsCompleted: false } action)
                        await action.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                    await page.StopEngineAuthoringAsync().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                    if (page.HasDirtySource)
                    {
                        page.PersistDraftNow();
                        if (DisplayedSource()?.RelativePath is "world.tscn" or "hud.tscn")
                        {
                            var text = ActualDraftText();
                            if (text is not null) await File.WriteAllTextAsync(Path.Combine(root, "failed-source-draft.tscn"), text, CancellationToken.None);
                            // The exact failed draft remains in evidence/recovery. Reload
                            // changes only this fixture's editor buffer, never project bytes.
                            await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                            await page.ActAsync("reload").WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                        }
                    }
                    if (page.PrepareToClose()) page.Dispose();
                    else cleanup.Add("The fixture page retained work or a draft until standalone process exit.");
                }
                catch (Exception error) { cleanup.Add("Fixture retirement: " + error.Message); }
            }
            try { window?.Close(); }
            catch (Exception error) { cleanup.Add("Window close: " + error.Message); }
            foreach (var pair in previousEnvironment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            var configUnchanged = originalConfig is not null && File.Exists(Path.Combine(project, "project.godot"))
                && File.ReadAllBytes(Path.Combine(project, "project.godot")).SequenceEqual(originalConfig);
            var receipt = new
            {
                Schema = 1, Scenario = "empty-project", StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow,
                Passed = failure is null && cleanup.Count == 0 && reopened && playedSelectedScene && stopped && configUnchanged,
                Failure = failure?.ToString(), Cleanup = cleanup, Root = root, Project = project, ProfileDirectory = paths.DataDirectory,
                SourceRevision = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SOURCE_REVISION"), Display = display,
                ProjectConfigSha256 = originalConfig is null ? null : Convert.ToHexString(SHA256.HashData(originalConfig)).ToLowerInvariant(),
                ProjectConfigUnchanged = configUnchanged, WorldSceneSha256 = worldSha, UiSceneSha256 = uiSha,
                PageReopenVerified = reopened, FullApplicationRestartVerified = false, SelectedScenePlayVerified = playedSelectedScene,
                RuntimeStopVerified = stopped, Steps = steps, Actions = actions, NativeTargets = nativeTargets, Captures = captures,
                SavedAuthoring = authoring, ReopenedAuthoring = reopenedAuthoring, SelectedScenePlay = play,
                Scope = new[]
                {
                    "Fresh config-only project and private profile; no coursework paths, owner project files, models or services are used.",
                    "Scene paths/types, Create, Add child, palette drags, colour text, Apply, Save, Run and Stop use real X11 pointer/keyboard input against measured labelled controls.",
                    "Project selection and page retirement use existing production APIs; native file pickers and authenticated Home routing are not qualified.",
                    "The harness writes only initial project.godot directly. Scene files are created/edited/saved by Games controls; source and config hashes are checked.",
                    "Same-profile page recreation is verified; full application restart remains a separate gate. Failure evidence and the disposable project are retained."
                }
            };
            var receiptPath = Path.Combine(root, "receipt.json");
            await File.WriteAllTextAsync(receiptPath, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            Console.WriteLine("Games empty-project native receipt: " + receiptPath);
            if (failure is null && !receipt.Passed) throw new InvalidOperationException("The empty-project native qualification did not complete cleanly; inspect its receipt.");
        }
    }

    private static async Task<NativeTarget> ReadOwnedTargetAsync(GodotEmbeddedWindow target, string executable,
        string display, string? authority, CancellationToken token)
    {
        Require(target.HandleDescriptor == "XID", "The authoring input surface is not an X11 native child host.");
        var host = Xid(target.Handle);
        var tree = await ToolAsync("/usr/bin/xwininfo", ["-id", host, "-tree"], display, authority, token);
        Require(tree.ExitCode == 0, "The native host tree is unavailable.");
        foreach (Match child in Regex.Matches(tree.Output, @"(?m)^\s+(0x[0-9a-fA-F]+)\s"))
        {
            var game = child.Groups[1].Value;
            var properties = await ToolAsync("/usr/bin/xprop", ["-id", game, "_NET_WM_PID"], display, authority, token);
            var match = Regex.Match(properties.Output, @"_NET_WM_PID\([^)]*\)\s*=\s*(\d+)");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pid)) continue;
            var processRoot = "/proc/" + Number(pid);
            if (new FileInfo(Path.Combine(processRoot, "exe")).ResolveLinkTarget(true)?.FullName != Path.GetFullPath(executable)) continue;
            var status = await File.ReadAllTextAsync(Path.Combine(processRoot, "status"), token);
            var parentPid = Regex.Match(status, @"(?m)^PPid:\s*(\d+)\s*$");
            Require(parentPid.Success && parentPid.Groups[1].Value == Number(Environment.ProcessId), "The native input target is not this probe's directly owned Godot process.");
            var details = await ToolAsync("/usr/bin/xwininfo", ["-id", game, "-tree"], display, authority, token);
            var parent = Regex.Match(details.Output, @"Parent window id:\s*(0x[0-9a-fA-F]+)");
            Require(details.ExitCode == 0 && parent.Success && SameXid(parent.Groups[1].Value, host), "The native input target is outside the leased host.");
            var attributes = await ToolAsync("/usr/bin/xwininfo", ["-id", game], display, authority, token);
            Require(attributes.ExitCode == 0 && attributes.Output.Contains("Map State: IsViewable", StringComparison.Ordinal), "The native input target is not viewable.");
            int Dimension(string name) => int.Parse(Regex.Match(attributes.Output, @"(?m)^\s*" + name + @":\s*(\d+)\s*$").Groups[1].Value, CultureInfo.InvariantCulture);
            var width = Dimension("Width"); var height = Dimension("Height");
            Require(width == target.Width && height == target.Height && width > 80 && height > 80,
                "The native input target geometry does not match the current host.");
            return new(host, game, pid, StartTicks(pid), width, height);
        }
        throw new InvalidOperationException("No directly owned Godot child was found for native input.");
    }
    private static async Task<(int ExitCode, string Output, string Error)> ToolAsync(string executable, string[] arguments,
        string display, string? authority, CancellationToken token)
    {
        Require(File.Exists(executable), "The native evidence tool is missing: " + executable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DISPLAY"] = display;
        if (authority is not null) start.Environment["XAUTHORITY"] = authority;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The native evidence tool could not start.");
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
    private static bool HasColor(GodotSceneDocumentNode node, byte red, byte green, byte blue)
    {
        if (node.Property("color") is not { Kind: GodotSceneValueKind.Color, Components.Count: 4 } property) return false;
        var expected = new[] { red / 255d, green / 255d, blue / 255d, 1d };
        return Enumerable.Range(0, 4).All(index => Math.Abs(property.Components[index] - expected[index]) < .000001);
    }
    private static PixelPoint ToPixel(NativeTarget target, double x, double y)
    {
        var scale = Math.Min(target.Width / CanvasWidth, target.Height / CanvasHeight);
        var point = new PixelPoint((int)Math.Round((target.Width - CanvasWidth * scale) / 2 + x * scale),
            (int)Math.Round((target.Height - CanvasHeight * scale) / 2 + y * scale));
        Require(point.X >= 0 && point.X < target.Width && point.Y >= 0 && point.Y < target.Height, "The native canvas target is outside its verified window.");
        return point;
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
    private static long StartTicks(int pid) { using var process = Process.GetProcessById(pid); return process.StartTime.ToUniversalTime().Ticks; }
    private static string Xid(nint id) => "0x" + id.ToInt64().ToString("x", CultureInfo.InvariantCulture);
    private static bool SameXid(string a, string b) => ulong.Parse(a[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) == ulong.Parse(b[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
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
