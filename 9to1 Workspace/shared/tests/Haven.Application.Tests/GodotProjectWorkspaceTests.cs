using System.Diagnostics;
using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotProjectWorkspaceTests(ITestOutputHelper output)
{
    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));
    public static bool IsLinux => OperatingSystem.IsLinux();
    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-godot-" + Guid.NewGuid().ToString("N"));
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public Rig()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Sample game\"\nrun/main_scene=\"res://main.tscn\"\n");
            File.WriteAllText(Path.Combine(Root, "main.tscn"), "[gd_scene format=3]\n[node name=\"Main\" type=\"Node\"]\n");
            File.WriteAllText(Path.Combine(Root, "player.gd"), "extends Node\n");
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public async Task Opening_existing_project_indexes_source_and_preserves_engine_files()
    {
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Root, ".godot"));
        File.WriteAllText(Path.Combine(rig.Root, ".godot", "cache.gd"), "generated");
        File.WriteAllBytes(Path.Combine(rig.Root, "image.png"), [0, 1, 2, 3]);
        var before = File.ReadAllBytes(Path.Combine(rig.Root, "project.godot"));
        var project = await rig.Workspace.OpenAsync(Path.Combine(rig.Root, "project.godot"), TestContext.Current.CancellationToken);
        Assert.Equal("Sample game", project.Name);
        Assert.Equal("res://main.tscn", project.MainScene);
        Assert.False(project.Truncated);
        Assert.DoesNotContain(project.Files, x => x.RelativePath.StartsWith(".godot/", StringComparison.Ordinal));
        Assert.Equal(GodotFileKind.Scene, Assert.Single(project.Files, x => x.RelativePath == "main.tscn").Kind);
        Assert.False(Assert.Single(project.Files, x => x.RelativePath == "image.png").CanEdit);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(rig.Root, "project.godot")));
    }

    [Fact]
    public async Task Saving_source_preserves_utf8_bom_line_endings_and_detects_a_stale_editor()
    {
        using var rig = new Rig();
        var path = Path.Combine(rig.Root, "player.gd");
        File.WriteAllBytes(path, [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes("extends Node\r\n")]);
        var source = await rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken);
        var saved = await rig.Workspace.SaveAsync(rig.Root, source, "extends Node\r\n# my change\r\n", TestContext.Current.CancellationToken);
        Assert.True(saved.Utf8Bom);
        Assert.Equal("extends Node\r\n# my change\r\n", saved.Text);
        Assert.NotEqual(source.Sha256, saved.Sha256);
        Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, File.ReadAllBytes(path)[..3]);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.SaveAsync(rig.Root, source, "stale", TestContext.Current.CancellationToken));
        Assert.Equal(saved.Text, (await rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken)).Text);
        Assert.Empty(Directory.GetFiles(rig.Root, ".9to1-save-*"));
    }

    [Fact]
    public async Task Concurrent_workspace_instances_cannot_both_replace_the_same_source_revision()
    {
        using var rig = new Rig();
        var source = await rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string?> Save(string text)
        {
            await start.Task;
            try
            {
                await new LocalGodotProjectWorkspace().SaveAsync(rig.Root, source, text, TestContext.Current.CancellationToken);
                return text;
            }
            catch (IOException) { return null; }
        }
        var writes = Enumerable.Range(0, 8).Select(x => Save("extends Node\n# editor " + x + "\n")).ToArray();
        start.SetResult();
        var outcomes = await Task.WhenAll(writes);
        var published = Assert.Single(outcomes, x => x is not null);
        Assert.Equal(published, File.ReadAllText(Path.Combine(rig.Root, "player.gd")));
        Assert.Empty(Directory.GetFiles(rig.Root, ".9to1-save-*"));
    }

    [Fact]
    public async Task External_change_is_retained_after_save_conflict()
    {
        using var rig = new Rig();
        var source = await rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(rig.Root, "player.gd"), "extends Node2D\n");
        var error = await Assert.ThrowsAsync<IOException>(() => rig.Workspace.SaveAsync(rig.Root, source, "my unsaved draft", TestContext.Current.CancellationToken));
        Assert.Contains("changed on disk", error.Message);
        Assert.Equal("extends Node2D\n", File.ReadAllText(Path.Combine(rig.Root, "player.gd")));
    }

    [Theory]
    [InlineData("../outside.gd")]
    [InlineData("sub/../../outside.gd")]
    [InlineData(".godot/cache.gd")]
    [InlineData(".git/config")]
    [InlineData("sub\\outside.gd")]
    public async Task Source_access_refuses_escape_and_generated_paths(string path)
    {
        using var rig = new Rig();
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAsync(rig.Root, path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Binary_or_oversized_source_is_not_reinterpreted_as_editable_text()
    {
        using var rig = new Rig();
        File.WriteAllBytes(Path.Combine(rig.Root, "player.gd"), [0, 4, 8]);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken));
        File.WriteAllBytes(Path.Combine(rig.Root, "player.gd"), new byte[LocalGodotProjectWorkspace.MaximumSourceBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.ReadAsync(rig.Root, "player.gd", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Invalid_drafts_never_replace_valid_project_source()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(rig.Root, "player.gd");
        File.WriteAllBytes(path, [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes("extends Node\n")]);
        var before = File.ReadAllBytes(path);
        var source = await rig.Workspace.ReadAsync(rig.Root, "player.gd", token);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.SaveAsync(rig.Root, source, "extends Node\0", token));
        Assert.Equal(before, File.ReadAllBytes(path));
        await Assert.ThrowsAsync<EncoderFallbackException>(() => rig.Workspace.SaveAsync(rig.Root, source, new string((char)0xd800, 1), token));
        Assert.Equal(before, File.ReadAllBytes(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.SaveAsync(rig.Root, source,
            new string('é', LocalGodotProjectWorkspace.MaximumSourceBytes / 2), token));
        Assert.Equal(before, File.ReadAllBytes(path));
        var saved = await rig.Workspace.SaveAsync(rig.Root, source, "extends Node2D\n", token);
        Assert.Equal("extends Node2D\n", saved.Text);
        Assert.Empty(Directory.GetFiles(rig.Root, ".9to1-save-*"));
    }

    [Fact]
    public async Task Deep_subtree_does_not_hide_other_project_files()
    {
        using var rig = new Rig();
        // Many independent siblings make the test independent of enumeration order:
        // deep resources must be indexed without losing shallow sibling files.
        for (var i = 0; i < 4; i++)
        {
            var sibling = Directory.CreateDirectory(Path.Combine(rig.Root, "branch" + i)).FullName;
            File.WriteAllText(Path.Combine(sibling, "visible.gd"), "extends Node");
            var deep = sibling;
            for (var j = 0; j < 34; j++)
                deep = Directory.CreateDirectory(Path.Combine(deep, "d")).FullName;
            File.WriteAllText(Path.Combine(deep, "hidden.gd"), "extends Node");
        }
        var project = await rig.Workspace.OpenAsync(rig.Root, TestContext.Current.CancellationToken);
        Assert.False(project.Truncated);
        Assert.Equal(4, project.Files.Count(x => x.RelativePath.EndsWith("/visible.gd", StringComparison.Ordinal)));
        Assert.Equal(4, project.Files.Count(x => x.RelativePath.EndsWith("/hidden.gd", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Project_requires_a_folder_with_an_engine_project_or_a_9to1_manifest()
    {
        using var rig = new Rig();
        File.Delete(Path.Combine(rig.Root, "project.godot"));
        // A folder that holds neither entry point is not a project; the refusal
        // names both accepted files instead of failing on an arbitrary read.
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.OpenAsync(rig.Root, TestContext.Current.CancellationToken));
        Assert.Contains("project.godot", error.Message, StringComparison.Ordinal);
        Assert.Contains("project.9to1game", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Godot_arguments_preserve_project_path_as_one_argument_without_a_shell()
    {
        using var rig = new Rig();
        var executable = Environment.ProcessPath!;
        var start = GodotProcessRunner.Prepare(executable, rig.Root, GodotLaunchMode.Check);
        Assert.False(start.UseShellExecute);
        Assert.Equal(["--headless", "--import", "--path", rig.Root], start.ArgumentList);
        Assert.True(start.RedirectStandardError);
        Assert.True(start.RedirectStandardOutput);
        Assert.Throws<NotSupportedException>(() => GodotProcessRunner.Prepare(executable, rig.Root, GodotLaunchMode.Editor));
    }

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Set NINETOONE_GODOT_EXECUTABLE to opt into a real installed engine and display test.")]
    public async Task Installed_Godot_imports_runs_and_reports_real_script_errors_for_a_disposable_project()
    {
        using var rig = new Rig();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        File.AppendAllText(Path.Combine(rig.Root, "project.godot"), "[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n");
        File.WriteAllText(Path.Combine(rig.Root, "main.tscn"),
            "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1\"]\n" +
            "[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
        File.WriteAllText(Path.Combine(rig.Root, "main.gd"),
            "extends Node\nfunc _ready():\n    print(\"NINETOONE_GODOT_SMOKE_READY\")\n    get_tree().quit(0)\n");
        var executable = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!;
        var runner = new GodotProcessRunner();
        var imported = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Check, token: timeout.Token);
        output.WriteLine("Import output (exit " + imported.ExitCode + "):\n" + imported.Output);
        Assert.Equal(0, imported.ExitCode); Assert.False(imported.Stopped);
        var played = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Run, token: timeout.Token);
        output.WriteLine("Run output (exit " + played.ExitCode + "):\n" + played.Output);
        Assert.Equal(0, played.ExitCode); Assert.False(played.Stopped);
        Assert.Contains("NINETOONE_GODOT_SMOKE_READY", played.Output);
        File.WriteAllText(Path.Combine(rig.Root, "main.gd"), "extends Node\nfunc _ready(\n");
        var invalid = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Check, token: timeout.Token);
        output.WriteLine("Invalid-source import output (exit " + invalid.ExitCode + "):\n" + invalid.Output);
        Assert.Contains("Parse Error", invalid.Output);
        var diagnostics = GodotDiagnostics.Parse(invalid.Output);
        Assert.Contains(diagnostics.Diagnostics, item => item.Severity == GodotDiagnosticSeverity.Error
            && item.RelativePath == "main.gd" && item.Line > 0);
        Assert.False(runner.IsRunning);
    }

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires an installed Godot engine.")]
    public async Task Inspector_edits_are_loaded_as_actual_transform_and_hud_by_installed_Godot()
    {
        using var rig = new Rig();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        File.AppendAllText(Path.Combine(rig.Root, "project.godot"), "[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n");
        File.WriteAllText(Path.Combine(rig.Root, "main.tscn"),
            "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1\"]\n" +
            "[node name=\"Main\" type=\"Node3D\"]\nscript = ExtResource(\"1\")\n" +
            "[node name=\"Player\" type=\"Node3D\" parent=\".\"]\ntransform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 3, 4)\n" +
            "[node name=\"Hud\" type=\"Label\" parent=\".\"]\noffset_right = 180.0\noffset_bottom = 60.0\ntext = \"Original\"\n");
        File.WriteAllText(Path.Combine(rig.Root, "main.gd"),
            "extends Node3D\nfunc _ready():\n    if $Player.position == Vector3(7.5, 3, 4) and $Hud.text == \"Changed HUD\":\n        print(\"NINETOONE_INSPECTOR_ROUNDTRIP_OK\")\n        get_tree().quit(0)\n    else:\n        get_tree().quit(9)\n");
        var source = await rig.Workspace.ReadAsync(rig.Root, "main.tscn", timeout.Token);
        var property = GodotSceneProperties.ReadNode(source.Text, "main.tscn", "Player").Single();
        var edited = GodotSceneProperties.ReplaceComponent(source.Text, "main.tscn", "Player", property, 9, 7.5);
        var label = GodotSceneProperties.ReadNode(edited, "main.tscn", "Hud").Single(p => p.Name == "text");
        edited = GodotSceneProperties.ReplaceText(edited, "main.tscn", "Hud", label, "Changed HUD");
        await rig.Workspace.SaveAsync(rig.Root, source, edited, timeout.Token);
        var runner = new GodotProcessRunner();
        var executable = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!;
        var imported = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Check, token: timeout.Token);
        Assert.Equal(0, imported.ExitCode); Assert.False(imported.Stopped);
        var result = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Run, token: timeout.Token);
        output.WriteLine(result.Output);
        Assert.Equal(0, result.ExitCode); Assert.False(result.Stopped);
        Assert.Contains("NINETOONE_INSPECTOR_ROUNDTRIP_OK", result.Output);
        Assert.Equal(edited, File.ReadAllText(Path.Combine(rig.Root, "main.tscn")));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Real Linux child-process fixture; this is not a Godot engine qualification.")]
    [InlineData(7)]
    [InlineData(137)]
    public async Task Real_child_output_and_nonzero_exit_are_retained(int expectedExitCode)
    {
        using var rig = new Rig();
        var executable = Path.Combine(rig.Root, "fixture-engine");
        File.WriteAllText(executable, $"#!/bin/sh\nprintf 'standard output\\n'\nprintf 'script error\\n' >&2\nexit {expectedExitCode}\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new GodotProcessRunner();
        var result = await runner.RunAsync(executable, rig.Root, GodotLaunchMode.Check, token: TestContext.Current.CancellationToken);
        Assert.Equal(expectedExitCode, result.ExitCode); Assert.False(result.Stopped); Assert.False(result.ExpectedStopExit); Assert.True(result.ProcessId > 0);
        Assert.Contains("standard output", result.Output); Assert.Contains("script error", result.Output);
        Assert.False(runner.IsRunning);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Real Linux output-volume fixture; this is not a Godot engine qualification.")]
    public async Task Bounded_output_explicitly_reports_truncation_and_keeps_the_tail()
    {
        using var rig = new Rig();
        var executable = Path.Combine(rig.Root, "output-volume-fixture");
        File.WriteAllText(executable, "#!/bin/sh\nhead -c 150000 /dev/zero | tr '\\0' 'x'\nprintf '\\nTAIL_MARKER\\n'\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var result = await new GodotProcessRunner().RunAsync(executable, rig.Root, GodotLaunchMode.Check,
            token: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.OutputTruncated);
        Assert.Equal(131072, result.Output.Length);
        Assert.EndsWith("TAIL_MARKER\n", result.Output);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Real Linux owned-child cancellation fixture; this is not a Godot engine qualification.")]
    public async Task Stop_joins_the_owned_child_before_allowing_another_run()
    {
        using var rig = new Rig();
        var executable = Path.Combine(rig.Root, "fixture-engine");
        File.WriteAllText(executable, "#!/bin/sh\nprintf 'ready\\n'\nsleep 20\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new GodotProcessRunner();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<string>(value => { if (value.Contains("ready", StringComparison.Ordinal)) ready.TrySetResult(); });
        var run = runner.RunAsync(executable, rig.Root, GodotLaunchMode.Run, progress, TestContext.Current.CancellationToken);
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(executable, rig.Root, GodotLaunchMode.Run, token: TestContext.Current.CancellationToken));
        }
        finally { runner.Stop(); }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(result.Stopped); Assert.Equal(137, result.ExitCode); Assert.True(result.ExpectedStopExit);
        Assert.False(runner.IsRunning);
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Real Linux inherited-pipe fixture; this is not a Godot engine qualification.")]
    [InlineData("timeout")]
    [InlineData("stop")]
    [InlineData("cancel")]
    public async Task Exited_parent_with_inherited_output_pipes_settles_without_claiming_its_descendant_stopped(string intervention)
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(token);
        readiness.CancelAfter(TimeSpan.FromSeconds(5));
        var executable = Path.Combine(rig.Root, "inherited-pipe-fixture");
        var parentPidPath = Path.Combine(rig.Root, "parent.pid");
        var childPidPath = Path.Combine(rig.Root, "child.pid");
        File.WriteAllText(executable, "#!/bin/sh\nprintf '%s\\n' \"$$\" > parent.pid\n" +
            "sleep 30 &\nprintf '%s\\n' \"$!\" > child.pid\nprintf 'parent output retained\\n'\nexit 0\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new GodotProcessRunner();
        var run = runner.RunAsync(executable, rig.Root, GodotLaunchMode.Run, token: cancellation.Token);
        Process? child = null;
        try
        {
            var parentId = 0;
            var childId = 0;
            while ((parentId = ReadPid(parentPidPath)) == 0 || (childId = ReadPid(childPidPath)) == 0)
                await Task.Delay(10, readiness.Token);
            child = Process.GetProcessById(childId);
            while (!HasExited(parentId)) await Task.Delay(10, readiness.Token);
            Assert.False(child.HasExited); // The test, not Games, owns final descendant cleanup.
            Assert.False(run.IsCompleted);

            if (intervention == "stop") runner.Stop();
            if (intervention == "cancel") cancellation.Cancel();
            var result = await run.WaitAsync(intervention == "timeout" ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(1.5), token);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(intervention != "timeout", result.Stopped);
            Assert.False(result.ExpectedStopExit);
            Assert.True(result.OutputTruncated);
            Assert.Contains("parent output retained", result.Output);
            Assert.Contains("Output capture incomplete", result.Output);
            Assert.Contains("Games has not confirmed that it stopped", result.Output);
            Assert.False(child.HasExited);
            Assert.False(runner.IsRunning);

            var next = Path.Combine(rig.Root, "next-run-fixture");
            File.WriteAllText(next, "#!/bin/sh\nprintf 'next run complete\\n'\n");
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(next, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var retry = await runner.RunAsync(next, rig.Root, GodotLaunchMode.Run, token: token)
                .WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(0, retry.ExitCode);
            Assert.False(retry.Stopped); Assert.False(retry.OutputTruncated);
            Assert.Contains("next run complete", retry.Output);
        }
        finally
        {
            runner.Stop();
            var childId = ReadPid(childPidPath);
            if (child is null && childId > 0)
            {
                try { child = Process.GetProcessById(childId); }
                catch (ArgumentException) { }
            }
            if (child is not null)
            {
                try
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    // Cleanup remains bounded but must join the already-killed fixture
                    // even when the test's cancellation request caused the failure.
                    await child.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                }
                finally { child.Dispose(); }
            }
            await run.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }

        static int ReadPid(string path) => File.Exists(path) && int.TryParse(File.ReadAllText(path), out var id) ? id : 0;
        static bool HasExited(int id)
        {
            try { using var process = Process.GetProcessById(id); return process.HasExited; }
            catch (ArgumentException) { return true; }
        }
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Linux symbolic-link filesystem fixture.")]
    public async Task Linked_sources_are_not_read_or_replaced()
    {
        using var rig = new Rig();
        var target = Path.Combine(rig.Root, "main.tscn");
        File.CreateSymbolicLink(Path.Combine(rig.Root, "linked.gd"), target);
        await Assert.ThrowsAsync<IOException>(() => rig.Workspace.ReadAsync(rig.Root, "linked.gd", TestContext.Current.CancellationToken));
        var project = await rig.Workspace.OpenAsync(rig.Root, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(project.Files, x => x.RelativePath == "linked.gd");
        Assert.StartsWith("[gd_scene", File.ReadAllText(target));
    }

    [Fact]
    public async Task Relocation_refuses_the_project_entry_points_and_folder_self_references()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Root, "levels"));
        File.WriteAllText(Path.Combine(rig.Root, "levels", "door.gd"), "extends Node\n");
        File.WriteAllText(Path.Combine(rig.Root, "levels", "room.gd"),
            "const DOOR = preload(\"res://levels/door.gd\")\n");
        File.WriteAllText(Path.Combine(rig.Root, "project.9to1game"), "{}");
        var engineProject = File.ReadAllBytes(Path.Combine(rig.Root, "project.godot"));

        // The engine and 9to1 open the project through these two files. Renaming
        // either one would leave a folder that cannot be reopened, so the writer
        // refuses before anything changes.
        var engineEntry = await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.MoveAsync(rig.Root, "project.godot", "engine.godot", token));
        Assert.Contains("open the project through that file", engineEntry.Message);
        var nativeEntry = await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.MoveAsync(rig.Root, "project.9to1game", "project.json", token));
        Assert.Contains("open the project through that file", nativeEntry.Message);
        Assert.Equal(engineProject, File.ReadAllBytes(Path.Combine(rig.Root, "project.godot")));
        Assert.True(File.Exists(Path.Combine(rig.Root, "project.9to1game")));

        // Saved text inside a folder still names that folder's old res:// path, so
        // moving the folder would leave a dangling preload. The check reports the
        // inner file instead of the folder moving silently.
        var references = await rig.Workspace.FindReferencesAsync(rig.Root, "levels", token);
        Assert.Contains("levels/room.gd", references);
        Assert.True(File.Exists(Path.Combine(rig.Root, "levels", "room.gd")));
    }
}
