using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>
/// Games qualification against the engine actually installed on this machine. Every
/// fixture lives in the OS temporary directory, never in the owner's project, and a
/// missing engine skips rather than failing the build.
/// </summary>
public sealed class GamesGodotQualificationTests
{
    // Tests may opt into an explicit installed engine, matching the other real
    // engine suites. Otherwise use the same bounded discovery as the app.
    private static string? Engine =>
        Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE") is { Length: > 0 } explicitPath
            && File.Exists(explicitPath) ? explicitPath : GodotProcessRunner.FindExecutable();

    /// <summary>A real 1x1 PNG so the preview path decodes an actual supported format.</summary>
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string NewProject(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "games-qualification", name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "project.godot"), """
            ; Engine configuration file.
            config_version=5

            [application]

            config/name="Qualification"
            run/main_scene="res://main.tscn"

            [rendering]

            renderer/rendering_method="mobile"
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(Path.Combine(root, "main.tscn"), """
            [gd_scene format=3]

            [node name="Main" type="Node2D"]
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(Path.Combine(root, "main.gd"), """
            extends Node2D

            func _ready() -> void:
                print("games qualification")
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return root;
    }

    [Fact]
    public void Installed_engine_is_discoverable()
    {
        if (Engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        Assert.True(Path.IsPathFullyQualified(Engine));
        Assert.True(File.Exists(Engine));
    }

    [Fact]
    public async Task Disposable_project_opens_and_round_trips_authoring()
    {
        var root = NewProject("roundtrip");
        try
        {
            var workspace = new LocalGodotProjectWorkspace();
            var project = await workspace.OpenAsync(root, TestContext.Current.CancellationToken);
            Assert.Equal(root, project.Root);
            Assert.Contains(project.Files, file => file.RelativePath == "main.tscn" && file.Kind == GodotFileKind.Scene);
            Assert.Contains(project.Files, file => file.RelativePath == "main.gd" && file.Kind == GodotFileKind.Script);

            var scene = await workspace.ReadAsync(root, "main.tscn", TestContext.Current.CancellationToken);
            var saved = await workspace.SaveAsync(root, scene, scene.Text.Replace("Main", "Authored", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            Assert.Contains("Authored", saved.Text);
            var reopened = await workspace.ReadAsync(root, "main.tscn", TestContext.Current.CancellationToken);
            Assert.Equal(saved.Sha256, reopened.Sha256);
            Assert.Contains("Authored", reopened.Text);

            var script = await workspace.CreateSourceAsync(root,
                "player.gd", "extends CharacterBody2D\n\nfunc _ready() -> void:\n\tprint(\"ready\")\n", TestContext.Current.CancellationToken);
            Assert.Equal("player.gd", script.RelativePath);

            // An explicit, non-overwriting import: the parent folder is created first,
            // exactly as the Games asset picker does for a new destination.
            await workspace.CreateDirectoryAsync(root, "art", TestContext.Current.CancellationToken);
            var assetPath = Path.Combine(root, "icon.png");
            await File.WriteAllBytesAsync(assetPath, OnePixelPng, TestContext.Current.CancellationToken);
            var imported = await workspace.ImportAssetAsync(root, assetPath, "art/icon.png", TestContext.Current.CancellationToken);
            Assert.Equal("art/icon.png", imported.RelativePath);
            var preview = await workspace.ReadAssetPreviewAsync(root, "art/icon.png", TestContext.Current.CancellationToken);
            Assert.Equal("image/png", preview.MimeType);
            Assert.Equal(1, preview.Width);
            Assert.Equal(1, preview.Height);
            Assert.Equal(OnePixelPng, preview.Bytes);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Disposable_project_imports_and_checks_headless()
    {
        var engine = Engine;
        if (engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        var root = NewProject("check");
        try
        {
            var runner = new GodotProcessRunner();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var result = await runner.RunAsync(engine, root, GodotLaunchMode.Check, token: deadline.Token);
            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("SCRIPT ERROR", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("ERROR: Parse Error", result.Output, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private const string LevelLoadContract = """
        extends Node

        func _ready() -> void:
        	# Level adopts the startup scene from its own deferred callback.
        	call_deferred("_run")

        func _run() -> void:
        	await get_tree().process_frame
        	await get_tree().process_frame
        	var level := get_node_or_null("/root/Level")
        	if level == null:
        		_fail("the Level autoload is missing")
        		return
        	var startup: Node = level.Current()
        	if startup == null:
        		_fail("the startup level was not adopted")
        		return
        	if get_tree().current_scene != startup:
        		_fail("the startup level is not the current scene")
        		return

        	var failures: Array[String] = []
        	level.connect("level_failed", func(reason: String) -> void: failures.append(str(reason)))
        	var invalid := ["", "../escape.tscn", "/etc/passwd.tscn", "res://levels/missing.tscn",
        		"user://escape.tscn", "res://levels/not-a-scene.txt", "res://.9to1/private.tscn",
        		"res://levels/../escape.tscn"]
        	for reference in invalid:
        		if level.Load(reference) != null:
        			_fail("an unsafe or missing reference was accepted: " + str(reference))
        			return
        	if failures.size() != invalid.size():
        		_fail("expected " + str(invalid.size()) + " reported failures, got " + str(failures))
        		return
        	if level.Current() != startup:
        		_fail("an invalid load replaced the active level")
        		return
        	if get_tree().current_scene != startup:
        		_fail("an invalid load changed the current scene")
        		return

        	var first: Node = level.Load("levels/first.tscn")
        	if first == null:
        		_fail("a project-relative level did not load")
        		return
        	if level.Current() != first:
        		_fail("the loaded level was not adopted")
        		return
        	if get_tree().current_scene != first:
        		_fail("the loaded level was not made current")
        		return
        	await get_tree().process_frame
        	if is_instance_valid(startup):
        		_fail("the previous level was not removed")
        		return

        	var second: Node = level.Load("res://levels/second.tscn")
        	if second == null:
        		_fail("an explicit res:// level did not load")
        		return
        	if level.Current() != second:
        		_fail("the second level was not adopted")
        		return
        	await get_tree().process_frame
        	if is_instance_valid(first):
        		_fail("the second load left the previous level alive")
        		return
        	if get_tree().current_scene != second:
        		_fail("the second level was not made current")
        		return
        	var rect: CanvasItem = second.get_node_or_null("Rect") as CanvasItem
        	if rect == null:
        		_fail("the lit fixture lost its canvas item")
        		return
        	var material := rect.material as CanvasItemMaterial
        	if material == null:
        		_fail("Lit did not install an unshaded canvas material")
        		return
        	if material.light_mode != CanvasItemMaterial.LIGHT_MODE_UNSHADED:
        		_fail("Lit did not set the unshaded light mode")
        		return

        	print("LEVEL_LOAD_CONTRACT_OK")
        	get_tree().quit(0)

        func _fail(reason: String) -> void:
        	push_error("LEVEL_LOAD_CONTRACT_FAIL: " + reason)
        	get_tree().quit(9)
        """;

    [Fact]
    public async Task Installed_level_runtime_enforces_the_level_load_contract_one_level_at_a_time()
    {
        var engine = Engine;
        if (engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        var root = Path.Combine(Path.GetTempPath(), "games-level-contract", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "levels"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), """
                config_version=5
                [application]
                config/name="Level load contract"
                run/main_scene="res://startup.tscn"
                [autoload]
                Contract="*res://contract.gd"
                [rendering]
                renderer/rendering_method="gl_compatibility"
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "startup.tscn"), """
                [gd_scene format=3]

                [node name="Startup" type="Node2D"]
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "levels", "first.tscn"), """
                [gd_scene format=3]

                [node name="First" type="Node2D"]
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "levels", "second.tscn"), """
                [gd_scene format=3]

                [node name="Second" type="Node2D"]
                metadata/_9to1_lighting_style = "lit"

                [node name="Rect" type="ColorRect" parent="."]
                offset_right = 12.0
                offset_bottom = 12.0
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "contract.gd"), LevelLoadContract, new UTF8Encoding(false));
            var workspace = new LocalGodotProjectWorkspace();
            var installed = await workspace.EnsureLevelRuntimeAsync(root, deadline.Token);
            Assert.True(installed.ScriptCreated);
            var runner = new GodotProcessRunner();
            var result = await runner.RunAsync(engine, root, GodotLaunchMode.Run, token: deadline.Token);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Contains("LEVEL_LOAD_CONTRACT_OK", result.Output);
            Assert.DoesNotContain("LEVEL_LOAD_CONTRACT_FAIL:", result.Output);
            Assert.DoesNotContain("SCRIPT ERROR", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("ERROR: Parse Error", result.Output, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Installed_engine_run_owns_stop_and_refuses_a_second_run_while_active()
    {
        var engine = Engine;
        if (engine is null) Assert.Skip("No Godot engine is installed or discoverable on this machine.");
        var root = Path.Combine(Path.GetTempPath(), "games-owned-run", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), """
                config_version=5
                [application]
                config/name="Owned run contract"
                run/main_scene="res://main.tscn"
                [rendering]
                renderer/rendering_method="gl_compatibility"
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "main.tscn"), """
                [gd_scene load_steps=2 format=3]

                [ext_resource type="Script" path="res://main.gd" id="1_main"]

                [node name="Main" type="Node2D"]
                script = ExtResource("1_main")
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(root, "main.gd"), """
                extends Node2D

                func _ready() -> void:
                	print("OWNED_RUN_READY")
                	await get_tree().create_timer(30.0).timeout
                	get_tree().quit(0)
                """, new UTF8Encoding(false));
            var runner = new GodotProcessRunner();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = runner.RunAsync(engine, root, GodotLaunchMode.Run,
                new ObservedOutput(text => { if (text.Contains("OWNED_RUN_READY", StringComparison.Ordinal)) ready.TrySetResult(); }),
                deadline.Token);
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), deadline.Token);
                Assert.True(runner.IsRunning);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    runner.RunAsync(engine, root, GodotLaunchMode.Run, token: deadline.Token));
                runner.Stop();
                var result = await running.WaitAsync(TimeSpan.FromSeconds(15), deadline.Token);
                Assert.True(result.Stopped);
                Assert.False(runner.IsRunning);
                Assert.Contains("OWNED_RUN_READY", result.Output);
                Assert.DoesNotContain("SCRIPT ERROR", result.Output, StringComparison.Ordinal);
            }
            finally
            {
                runner.Stop();
                try { await running.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); }
                catch (Exception error) when (error is TimeoutException or OperationCanceledException) { }
            }
        }
        finally { TryDelete(root); }
    }

    private sealed class ObservedOutput(Action<string> receive) : IProgress<string>
    {
        public void Report(string value) => receive(value);
    }
}
