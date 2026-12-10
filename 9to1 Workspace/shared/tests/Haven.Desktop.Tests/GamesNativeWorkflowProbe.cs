using System.Diagnostics;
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

/// <summary>
/// Standalone native-host qualification of the real Games page against a new,
/// disposable project/profile. Does not start Haven.App or open a Godot editor.
/// </summary>
public static class GamesNativeWorkflowProbe
{
    private const string Profile = "games-native-workflow-probe";
    private const string ReadyMarker = "NINETOONE_GAMES_NATIVE_READY";
    private const string SelectedSceneMarker = "NINETOONE_GAMES_SELECTED_SCENE_READY";
    private const string InitialScript = "extends Node\nfunc _ready():\n" +
        "    var background = ColorRect.new()\n    background.color = Color(0.12, 0.2, 0.35, 1)\n" +
        "    add_child(background)\n    background.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)\n" +
        "    var marker = ColorRect.new()\n    marker.color = Color(0.9, 0.55, 0.15, 1)\n" +
        "    marker.position = Vector2(40, 40)\n    marker.size = Vector2(240, 160)\n    background.add_child(marker)\n" +
        "    print(\"" + ReadyMarker + "\")\n";
    // Valid 32 x 32 RGBA PNG, including chunk CRCs. A headless bitmap stub is not
    // sufficient evidence that the native image decoder accepts an asset.
    private const string Sprite = "iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAS0lEQVR4nO3OsQ0AIAwDwcyFxEzMxyAMQxU2SApkufnC5csXY52sdvcs99sHAAAA7AD1QdcDAADAD1AfdD0AAAD8APVB1wMAAMAOeEPA1pcaUSg8AAAAAElFTkSuQmCC";

    public static async Task RunAsync(string captureDirectory, string? godotExecutable = null,
        CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Path.IsPathFullyQualified(captureDirectory))
            throw new ArgumentException("The native Games evidence directory must be absolute.", nameof(captureDirectory));
        VerifyPrivateDisplay();
        if (Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") is "project-agent-preflight" or "project-agent" or "project-agent-edit")
        {
            await GamesNativeProjectTaskProbe.RunAsync(captureDirectory,
                Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") != "project-agent-preflight", cancellationToken,
                reviewedEdit: Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") == "project-agent-edit",
                godotExecutable: godotExecutable);
            return;
        }
        if (!string.IsNullOrWhiteSpace(godotExecutable)
            && (!Path.IsPathFullyQualified(godotExecutable) || !File.Exists(godotExecutable)))
            throw new InvalidDataException("NINETOONE_GODOT_EXECUTABLE must name an existing absolute executable path.");
        if (Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") == "gameplay-attachment")
        {
            await GamesNativeGameplayGraphProbe.RunAsync(captureDirectory, godotExecutable, cancellationToken,
                GamesNativeGameplayAttachmentProbe.RunAsync);
            return;
        }
        if (Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") == "gameplay-graph")
        {
            await GamesNativeGameplayGraphProbe.RunAsync(captureDirectory, godotExecutable, cancellationToken);
            return;
        }
        if (Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO") == "empty-project")
        {
            await GamesNativeEmptyProjectProbe.RunAsync(captureDirectory, godotExecutable, cancellationToken);
            return;
        }

        var started = DateTimeOffset.UtcNow;
        var root = Path.Combine(captureDirectory, "games-native-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var paths = new ProbePaths(Path.Combine(root, "profile"));
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(paths.DataDirectory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(180));
        var token = deadline.Token;
        var steps = new List<object>();
        var captures = new List<object>();
        var previewStatuses = new List<object>();
        var cleanup = new List<string>();
        var previousEnvironment = new Dictionary<string, string?>();
        var runner = new GodotProcessRunner();
        var workspace = new LocalGodotProjectWorkspace();
        GamesWorkspacePage? page = null;
        Window? window = null;
        Task? activeAction = null;
        Exception? failure = null;
        object? nativeHandle = null;
        var engineQualified = false;
        var reopened = false;
        GamesEmbeddedWindowEvidence.Receipt? embeddedEvidence = null;
        GamesEmbeddedWindowEvidence.Receipt? resizedEmbeddedEvidence = null;
        object? nativeAuthoringEvidence = null;

        async Task Act(string action)
        {
            activeAction = page!.ActAsync(action);
            await activeAction.WaitAsync(TimeSpan.FromSeconds(30), token);
            activeAction = null;
            await SettleAsync(window!, token);
        }
        async Task OpenFile(string relative)
        {
            await Act("development");
            var list = Find<SelectingItemsControl>(page!, "files");
            list.SelectedItem = list.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
            await Act("open-file");
            Require(Find<TextBlock>(page!, "file-heading").Text == relative, "Selected file did not open: " + relative);
        }
        async Task Capture(string name, Control anchor)
        {
            anchor.BringIntoView();
            await SettleAsync(window!, token);
            Require(anchor.IsEffectivelyVisible && anchor.Bounds.Width > 0 && anchor.Bounds.Height > 0,
                "The capture anchor has no visible native layout: " + anchor.Name);
            var path = Path.Combine(root, name + ".png");
            var scale = window!.RenderScaling;
            var size = window.ClientSize;
            var pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)),
                Math.Max(1, (int)Math.Ceiling(size.Height * scale)));
            using (var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale)))
            { bitmap.Render(window); bitmap.Save(path); }
            Require(new FileInfo(path).Length > 256, "Native capture was empty: " + name);
            captures.Add(new { File = path, pixels.Width, pixels.Height, Scaling = scale,
                Sha256 = Hash(path), Method = "RenderTargetBitmap of a shown native Window; not an X11 framebuffer capture" });
        }
        void RequirePreviewStatus(string checkpoint, string expectedSupport, string expectedMode, string expectedInfo)
        {
            var support = Find<TextBlock>(page!, "scene-support").Text ?? "";
            var mode = Find<TextBlock>(page!, "viewport-mode").Text ?? "";
            var info = Find<TextBlock>(page!, "preview-info").Text ?? "";
            previewStatuses.Add(new { Checkpoint = checkpoint, Support = support, Mode = mode, Info = info });
            Require(support.Contains(expectedSupport, StringComparison.Ordinal)
                && mode.Contains(expectedMode, StringComparison.Ordinal)
                && info.Contains(expectedInfo, StringComparison.Ordinal),
                "Preview status does not match the owned process at " + checkpoint + ": " + support + " / " + mode + " / " + info);
            Require(!support.Contains("not executed", StringComparison.OrdinalIgnoreCase)
                && !support.Contains("declarative authoring", StringComparison.OrdinalIgnoreCase),
                "A stale authoring warning leaked into Play at " + checkpoint + ": " + support);
        }
        void Mount()
        {
            page = new GamesWorkspacePage(paths, Profile, authorizationToken =>
            { authorizationToken.ThrowIfCancellationRequested(); return Task.CompletedTask; }, token,
                workspace: workspace, runner: runner);
            window = new Window { Title = "9to1 Games — disposable native qualification", Content = page,
                Width = 1180, Height = 900 };
            window.Show();
        }

        try
        {
            // Godot's Linux user data/settings remain in this probe's own process
            // environment and evidence tree, independently of the owner's profile.
            foreach (var key in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
            {
                previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
                var directory = Path.Combine(root, key.ToLowerInvariant());
                Directory.CreateDirectory(directory);
                Environment.SetEnvironmentVariable(key, directory);
            }
            previousEnvironment["LIBGL_ALWAYS_SOFTWARE"] = Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE");
            Environment.SetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE", "1");
            await File.WriteAllTextAsync(Path.Combine(project, "project.godot"),
                "config_version=5\n[application]\nconfig/name=\"Disposable native Games probe\"\nrun/main_scene=\"res://main.tscn\"\n" +
                "[display]\nwindow/size/viewport_width=640\nwindow/size/viewport_height=360\n" +
                "[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n", token);
            await File.WriteAllTextAsync(Path.Combine(project, "main.gd"), InitialScript, token);
            await File.WriteAllTextAsync(Path.Combine(project, "main.tscn"),
                "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1_main\"]\n\n" +
                "[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"1_main\")\n", token);
            await File.WriteAllTextAsync(Path.Combine(project, "selected.gd"),
                InitialScript.Replace(ReadyMarker, SelectedSceneMarker, StringComparison.Ordinal), token);
            await File.WriteAllTextAsync(Path.Combine(project, "selected.tscn"),
                "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://selected.gd\" id=\"1_selected\"]\n\n" +
                "[node name=\"Selected\" type=\"Node\"]\nscript = ExtResource(\"1_selected\")\n", token);
            if (!string.IsNullOrWhiteSpace(godotExecutable))
            {
                var preferences = Path.Combine(paths.DataDirectory, "Games");
                Directory.CreateDirectory(preferences);
                var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile))).ToLowerInvariant();
                await File.WriteAllTextAsync(Path.Combine(preferences, "workspace-" + profileHash + ".json"),
                    JsonSerializer.Serialize(new { Schema = 1, Executable = godotExecutable }), token);
            }

            Mount();
            await page!.InitializeAsync(token);
            await page.OpenProjectAsync(project, token);
            await SettleAsync(window!, token);
            var handle = window!.TryGetPlatformHandle();
            Require(handle is not null && handle.Handle != IntPtr.Zero, "No native window handle was created.");
            nativeHandle = new { Descriptor = handle!.HandleDescriptor, Value = handle.Handle.ToString(),
                Display = Environment.GetEnvironmentVariable("DISPLAY") };
            Require(Find<TextBlock>(page, "project").Text == "Disposable native Games probe", "Project identity is incorrect.");
            steps.Add(new { Name = "Open existing disposable Godot project", Passed = true, Root = project });

            await OpenFile("main.tscn");
            Require(Find<SelectingItemsControl>(page, "scene-nodes").Items.Count == 1, "Scene hierarchy did not expose its root node.");
            Require(Find<Button>(page, "open-node-script").IsEffectivelyEnabled, "Scene script navigation is disabled.");
            await Act("open-node-script");
            Require(Find<TextBox>(page, "source").Text == InitialScript, "Scene node did not open its actual script.");
            steps.Add(new { Name = "Browse scene hierarchy and open its script", Passed = true });

            Find<TextBox>(page, "new-path").Text = "scripts";
            await Act("new-folder");
            Require(Directory.Exists(Path.Combine(project, "scripts")), "New folder was not created.");
            Find<TextBox>(page, "new-path").Text = "scripts/probe.cs";
            await Act("new-script");
            var newSource = "using Godot;\n\npublic partial class probe : Node\n{\n}\n// Native probe authored edit\n";
            Find<TextBox>(page, "source").Text = newSource;
            Require(page.HasDirtySource && !page.PrepareToClose(), "A dirty source was not protected from close.");
            await Act("save");
            await Act("refresh");
            Require(File.ReadAllText(Path.Combine(project, "scripts", "probe.cs")) == newSource && !page.HasDirtySource,
                "New source did not save exactly.");
            Find<TextBox>(page, "new-path").Text = "scripts/probe.cs";
            await Act("new-script");
            Require(File.ReadAllText(Path.Combine(project, "scripts", "probe.cs")) == newSource,
                "Creation collision overwrote existing source.");
            Require(Find<TextBlock>(page, "status").Text?.Contains("already exists", StringComparison.Ordinal) == true,
                "Creation collision was not reported.");
            steps.Add(new { Name = "Create folder/source; edit, save, refresh; refuse overwrite", Passed = true });

            Find<TextBox>(page, "new-path").Text = "assets";
            await Act("new-folder");
            var incoming = Path.Combine(root, "sprite.png");
            await File.WriteAllBytesAsync(incoming, Convert.FromBase64String(Sprite), token);
            await workspace.ImportAssetAsync(project, incoming, "assets/sprite.png", token);
            await Act("refresh");
            await OpenFile("assets/sprite.png");
            var preview = Find<Image>(page, "asset-preview");
            Require(preview.Source is Bitmap { PixelSize.Width: 32, PixelSize.Height: 32 }, "Native PNG decoding failed.");
            Require(Hash(incoming) == Hash(Path.Combine(project, "assets", "sprite.png")), "Asset import changed original bytes.");
            await Capture("asset-preview", preview);
            steps.Add(new { Name = "Import asset through production file API, refresh and decode native preview", Passed = true,
                FilePickerExercised = false });

            if (!string.IsNullOrWhiteSpace(godotExecutable))
            {
                nativeAuthoringEvidence = await GamesNativeAuthoringProbe.RunAsync(page, window, project, root,
                    workspace, godotExecutable, token);
                steps.Add(new { Name = "Native integrated 2D/UI selection, transforms, styling, source save and engine resource loading", Passed = true });
            }

            await OpenFile("main.gd");
            var savedScript = InitialScript + "# Saved native workflow checkpoint\n";
            Find<TextBox>(page, "source").Text = savedScript;
            await Act("save");
            Require(!page.HasDirtySource && File.ReadAllText(Path.Combine(project, "main.gd")) == savedScript,
                "The main script was not saved exactly.");
            await Capture("source-wide", Find<TextBox>(page, "source"));
            window.Width = 700;
            await SettleAsync(window, token);
            await Capture("source-narrow", Find<TextBox>(page, "source"));
            window.Width = 1180;
            await SettleAsync(window, token);

            if (!string.IsNullOrWhiteSpace(godotExecutable))
            {
                await Act("check");
                var checkedOutput = Find<TextBox>(page, "output").Text ?? "";
                await File.WriteAllTextAsync(Path.Combine(root, "godot-import.log"), checkedOutput, token);
                Require(Find<TextBlock>(page, "status").Text?.Contains("exited with code 0", StringComparison.Ordinal) == true
                    && GodotDiagnostics.Parse(checkedOutput).ErrorCount == 0, "Actual Godot import/check did not complete cleanly.");

                await OpenFile("selected.tscn");
                activeAction = page.ActAsync("run-engine");
                await WaitUntilAsync(() => runner.IsRunning
                    && page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().FirstOrDefault()?.HasAttachedGame == true
                    && (Find<TextBox>(page, "output").Text ?? "").Contains(SelectedSceneMarker, StringComparison.Ordinal),
                    activeAction, TimeSpan.FromSeconds(20), token);
                Require(!(Find<TextBox>(page, "output").Text ?? "").Contains(ReadyMarker, StringComparison.Ordinal),
                    "Play executed the project's main scene instead of the selected scene.");
                Require(Find<Button>(page, "stop").IsEffectivelyEnabled, "Owned run has no enabled Stop control.");
                var embeddedHost = page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
                Require(embeddedHost.HasRunLease && embeddedHost.IsReady, "The running game has no live native host lease.");
                embeddedHost.BringIntoView();
                await SettleAsync(window, token);
                RequirePreviewStatus("Running", "Running saved scene", "Playing · engine", "project is executing");
                await Task.Delay(150, token);
                embeddedEvidence = await GamesEmbeddedWindowEvidence.CaptureAsync(embeddedHost.EmbeddedWindow!,
                    window.TryGetPlatformHandle()!.Handle, godotExecutable, root, token);
                Require(Find<Button>(page, "preview-toggle").IsEffectivelyEnabled, "The actual engine's pause control is disabled.");
                await page.ActAsync("preview-toggle");
                await WaitUntilAsync(() => runner.IsPaused && ProcessStopped(embeddedEvidence.ProcessId),
                    activeAction, TimeSpan.FromSeconds(3), token);
                await SettleAsync(window, token);
                RequirePreviewStatus("Paused", "Game runtime paused", "Paused · engine", "game process is paused");
                await page.ActAsync("preview-toggle");
                await WaitUntilAsync(() => !runner.IsPaused && !ProcessStopped(embeddedEvidence.ProcessId),
                    activeAction, TimeSpan.FromSeconds(3), token);
                await SettleAsync(window, token);
                RequirePreviewStatus("Resumed", "Running saved scene", "Playing · engine", "project is executing");
                var originalWidth = embeddedHost.EmbeddedWindow!.Width;
                window.Width = 1080;
                await SettleAsync(window, token);
                await Task.Delay(150, token);
                Require(embeddedHost.EmbeddedWindow!.Width != originalWidth, "The native viewport did not resize with the workspace.");
                var resizedDirectory = Path.Combine(root, "resized"); Directory.CreateDirectory(resizedDirectory);
                resizedEmbeddedEvidence = await GamesEmbeddedWindowEvidence.CaptureAsync(embeddedHost.EmbeddedWindow!,
                    window.TryGetPlatformHandle()!.Handle, godotExecutable, resizedDirectory, token);
                window.Width = 1180;
                await SettleAsync(window, token);
                await page.ActAsync("stop");
                await activeAction.WaitAsync(TimeSpan.FromSeconds(10), token);
                activeAction = null;
                await SettleAsync(window, token);
                Require(!runner.IsRunning && !page.HasActiveWork
                    && Find<TextBlock>(page, "status").Text?.Contains("stopped", StringComparison.Ordinal) == true,
                    "Stop did not observe the actual owned run ending.");
                Require(!embeddedHost.HasRunLease, "The embedded game lease remained active after Stop settled.");
                var stoppedMode = Find<TextBlock>(page, "viewport-mode").Text ?? "";
                previewStatuses.Add(new { Checkpoint = "Stopped", Support = Find<TextBlock>(page, "scene-support").Text ?? "",
                    Mode = stoppedMode, Info = Find<TextBlock>(page, "preview-info").Text ?? "" });
                Require(stoppedMode is "2D · top view" or "3D" or "3D · perspective" or "3D · orthographic" or "UI · HUD",
                    "Stop did not hand the scene back to authoring: " + stoppedMode);
                Require(Find<SelectingItemsControl>(page, "authoring-nodes").IsEffectivelyEnabled,
                    "The scene hierarchy stayed inert after Stop.");
                await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(embeddedEvidence, token);
                await File.WriteAllTextAsync(Path.Combine(root, "godot-play.log"), Find<TextBox>(page, "output").Text, token);

                await OpenFile("main.gd");
                Find<TextBox>(page, "source").Text = "extends Node\nfunc _ready(\n";
                await Act("save");
                await Act("check");
                var errorOutput = Find<TextBox>(page, "output").Text ?? "";
                await File.WriteAllTextAsync(Path.Combine(root, "godot-error.log"), errorOutput, token);
                var report = GodotDiagnostics.Parse(errorOutput);
                var diagnostic = report.Diagnostics.FirstOrDefault(x => x.RelativePath == "main.gd" && x.Line is > 0);
                Require(report.ErrorCount > 0 && diagnostic is not null, "Actual Godot parser error did not produce a located diagnostic.");
                var diagnostics = Find<SelectingItemsControl>(page, "diagnostics");
                diagnostics.SelectedItem = diagnostics.Items.Cast<object>().First(x =>
                    x.ToString()!.Contains("main.gd:" + diagnostic!.Line + " · ", StringComparison.Ordinal));
                await Act("open-diagnostic");
                Require(Find<TextBlock>(page, "file-heading").Text == "main.gd", "Diagnostic did not open its source.");
                var errorLines = "extends Node\nfunc _ready(\n".Split('\n');
                Require(diagnostic!.Line!.Value <= errorLines.Length, "Godot reported a diagnostic beyond the fixture source.");
                var expectedLine = errorLines[diagnostic.Line.Value - 1];
                Require(Find<TextBox>(page, "source").SelectedText == expectedLine, "Diagnostic did not select the reported source line.");
                await Capture("godot-error", Find<TextBox>(page, "output"));
                Find<TextBox>(page, "source").Text = savedScript;
                await Act("save");
                Require(File.ReadAllText(Path.Combine(project, "main.gd")) == savedScript, "Fixture error source was not restored.");
                engineQualified = true;
                steps.Add(new { Name = "Installed Godot selected scene, native parenting/render/resize, actual pause/resume/stop and located parser error", Passed = true,
                    Executable = godotExecutable, ErrorLine = diagnostic.Line });
            }
            else steps.Add(new { Name = "Installed Godot execution", Passed = false, Skipped = true,
                Reason = "NINETOONE_GODOT_EXECUTABLE was not supplied; no engine qualification is claimed." });

            Require(page.PrepareToClose(), "Finished workspace could not close cleanly.");
            await page.StopEngineAuthoringAsync();
            page.Dispose(); page = null;
            window.Close(); window = null;
            Mount();
            await page!.InitializeAsync(token);
            await SettleAsync(window!, token);
            Require(Find<TextBlock>(page, "file-heading").Text == "main.gd"
                && Find<TextBox>(page, "source").Text == savedScript && !page.HasDirtySource,
                "A fresh Games page did not restore the persisted project, selection and exact saved source.");
            await Capture("reopened-source", Find<TextBox>(page, "source"));
            reopened = true;
            steps.Add(new { Name = "Dispose and recreate Games page using isolated persisted profile", Passed = true,
                FullApplicationRestart = false });
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            runner.Stop();
            if (activeAction is not null)
            {
                try { await activeAction.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception error) { cleanup.Add("Action drain: " + error.Message); }
            }
            if (page is not null)
            {
                try
                {
                    // Only the probe's own known source can be restored for disposal.
                    // Failed evidence and the whole disposable project remain on disk.
                    if (!page.HasActiveWork && page.HasDirtySource)
                    {
                        var relative = Find<TextBlock>(page, "file-heading").Text;
                        if (relative is "main.gd" or "scripts/probe.cs")
                            Find<TextBox>(page, "source").Text = File.ReadAllText(Path.Combine(project, relative));
                    }
                    if (page.PrepareToClose()) { await page.StopEngineAuthoringAsync(); page.Dispose(); }
                    else cleanup.Add("Page retained an active operation or draft until standalone process exit.");
                }
                catch (Exception error) { cleanup.Add("Page disposal: " + error.Message); }
            }
            try { window?.Close(); }
            catch (Exception error) { cleanup.Add("Window close: " + error.Message); }
            foreach (var pair in previousEnvironment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            var receipt = new
            {
                Schema = 1, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow,
                Passed = failure is null && cleanup.Count == 0, Failure = failure?.ToString(), Cleanup = cleanup,
                Root = root, Project = project, ProfileDirectory = paths.DataDirectory, NativeHandle = nativeHandle,
                SourceRevision = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SOURCE_REVISION"),
                EngineQualified = engineQualified, PageReopenVerified = reopened, FullApplicationRestartVerified = false,
                Steps = steps, Captures = captures, NativeAuthoring = nativeAuthoringEvidence,
                PreviewStatuses = previewStatuses,
                EmbeddedGame = embeddedEvidence, ResizedEmbeddedGame = resizedEmbeddedEvidence,
                Scope = new[]
                {
                    "Standalone Application with real Games CUI page, filesystem services and optional installed Godot runner.",
                    "Native X11 authoring gestures target the verified child window on a private display. Other control edits use production action dispatch; file pickers are not qualified.",
                    "Fixture authorization only; authenticated Home routing, production AI and live owner profile were not exercised.",
                    "No external Godot editor opened. Integrated 2D/UI authoring is qualified only when NativeAuthoring evidence succeeds; advanced 3D remains a separate gate.",
                    "Evidence and disposable project are retained. No assessed coursework files are used."
                }
            };
            var receiptPath = Path.Combine(root, "receipt.json");
            await File.WriteAllTextAsync(receiptPath, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Games native probe receipt: " + receiptPath);
            if (failure is null && cleanup.Count != 0)
                throw new InvalidOperationException("Native probe cleanup was incomplete; inspect its receipt.");
        }
    }

    /// <summary>Call before native platform setup so a missing test display cannot open the owner's desktop.</summary>
    public static void VerifyPrivateDisplay()
    {
        if (!OperatingSystem.IsLinux()) return;
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var expected = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_DISPLAY");
        if (string.IsNullOrWhiteSpace(display) || string.IsNullOrWhiteSpace(expected) || !string.Equals(display, expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Set DISPLAY and HAVEN_GAMES_PROBE_DISPLAY to the same private test X server.");
        var suffix = display[(display.LastIndexOf(':') + 1)..].Split('.')[0];
        if (!int.TryParse(suffix, out var number) || number == 0)
            throw new InvalidOperationException("The Games probe refuses the owner's default X display. Use a private test X server.");
    }

    private static T Find<T>(GamesWorkspacePage page, string key) where T : Control =>
        page.AuthoredControls().OfType<T>().Single(x => x.Name == "games-" + key);

    private static async Task SettleAsync(Window window, CancellationToken token)
    {
        window.UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(60, token);
        window.UpdateLayout();
    }

    private static async Task WaitUntilAsync(Func<bool> ready, Task operation, TimeSpan timeout, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            token.ThrowIfCancellationRequested();
            if (operation.IsCompleted || timer.Elapsed >= timeout)
                throw new InvalidOperationException("The owned Godot run did not reach its fixture ready marker in time.");
            await Task.Delay(30, token);
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static bool ProcessStopped(int pid) => Regex.IsMatch(File.ReadAllText("/proc/" + pid + "/status"), @"(?m)^State:\s+T\s");
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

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
