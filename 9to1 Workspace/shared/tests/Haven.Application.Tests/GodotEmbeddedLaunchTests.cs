using Haven.Application.Games;
using Haven.Infrastructure.Games;
using System.Text.RegularExpressions;

namespace Haven.Application.Tests;

public sealed class GodotEmbeddedLaunchTests
{
    public static bool SupportedPlatform => OperatingSystem.IsLinux() || OperatingSystem.IsWindows();
    public static bool IsLinux => OperatingSystem.IsLinux();
    private static string Descriptor => OperatingSystem.IsLinux() ? "XID" : "HWND";

    [Fact(SkipUnless = nameof(SupportedPlatform), Skip = "Embedding supports X11 and Windows native child handles.")]
    public void Embedded_play_uses_the_supplied_child_and_pixel_size_without_a_shell_or_editor()
    {
        using var fixture = new Fixture();
        var start = GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Run,
            new GodotEmbeddedWindow(12345, Descriptor, 900, 500));
        var expected = new List<string>
        { "--wid", "12345", "--windowed", "--single-window", "--resolution", "900x500", "--position", "-32000,-32000" };
        if (OperatingSystem.IsLinux()) expected.AddRange(["--display-driver", "x11"]);
        expected.AddRange(["--headless", "--path", fixture.Root]);
        Assert.Equal(expected, start.ArgumentList);
        Assert.False(start.UseShellExecute);
        Assert.True(start.RedirectStandardOutput);
        Assert.True(start.RedirectStandardError);
    }

    [Fact]
    public void Embedded_window_cannot_silently_be_used_for_headless_import()
    {
        using var fixture = new Fixture();
        Assert.Throws<ArgumentException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Check,
            new GodotEmbeddedWindow(12345, Descriptor, 640, 360)));
    }

    [Theory]
    [InlineData(0, 640, 360)]
    [InlineData(-1, 640, 360)]
    [InlineData(1, 0, 360)]
    [InlineData(1, 640, -1)]
    [InlineData(1, 8193, 360)]
    [InlineData(1, 640, 8193)]
    [InlineData(1, 8192, 8192)]
    public void Missing_or_unbounded_native_viewport_is_rejected(long handle, int width, int height)
    {
        using var fixture = new Fixture();
        Assert.Throws<InvalidDataException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Run,
            new GodotEmbeddedWindow((nint)handle, Descriptor, width, height)));
    }

    [Fact]
    public void Stub_or_unsupported_native_handle_has_no_external_window_fallback()
    {
        using var fixture = new Fixture();
        Assert.Throws<PlatformNotSupportedException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Run,
            new GodotEmbeddedWindow(12345, "STUB", 640, 360)));
    }

    [Fact]
    public void Existing_unembedded_check_call_keeps_its_original_arguments()
    {
        using var fixture = new Fixture();
        var start = GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Check);
        Assert.Equal(new[] { "--headless", "--import", "--path", fixture.Root }, start.ArgumentList);
    }

    [Fact]
    public async Task Embedded_play_refuses_to_start_without_an_attachment_handshake()
    {
        using var fixture = new Fixture();
        var runner = new GodotProcessRunner();
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(fixture.Executable, fixture.Root,
            GodotLaunchMode.Run, token: TestContext.Current.CancellationToken,
            embeddedWindow: new GodotEmbeddedWindow(12345, Descriptor, 640, 360)));
        Assert.False(runner.IsRunning);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Owned Linux process fixture; it does not launch a game window.")]
    public async Task Failed_attachment_stops_the_exact_owned_process_and_releases_the_runner()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.Executable, "#!/bin/sh\nprintf 'attachment fixture ready\\n'\nsleep 20\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(fixture.Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new GodotProcessRunner();
        GodotOwnedProcess? observed = null;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(fixture.Executable,
            fixture.Root, GodotLaunchMode.Run, token: TestContext.Current.CancellationToken,
            embeddedWindow: new GodotEmbeddedWindow(12345, "XID", 640, 360),
            ensureEmbeddedAsync: (identity, _) =>
            {
                observed = identity;
                throw new InvalidOperationException("Deliberate test attachment rejection.");
            }));
        Assert.NotNull(observed);
        Assert.True(observed.ProcessId > 0);
        Assert.True(observed.StartTimeUtcTicks > 0);
        Assert.Contains("Deliberate test attachment rejection", error.Message);
        Assert.False(runner.IsRunning);
        Assert.False(Directory.Exists("/proc/" + observed.ProcessId));
    }

    [Fact]
    public void Selected_scene_is_a_separate_project_resource_argument()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "scenes"));
        File.WriteAllText(Path.Combine(fixture.Root, "scenes", "selected scene.tscn"), "[gd_scene format=3]\n");
        var start = GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Run,
            sceneRelativePath: "scenes/selected scene.tscn");
        Assert.Equal(new[] { "--headless", "--path", fixture.Root, "res://scenes/selected scene.tscn" }, start.ArgumentList);
    }

    [Theory]
    [InlineData("../outside.tscn")]
    [InlineData("/outside.tscn")]
    [InlineData("res://inside.tscn")]
    [InlineData(".godot/imported.tscn")]
    [InlineData("script.gd")]
    public void Selected_scene_refuses_traversal_generated_paths_and_non_scene_sources(string path)
    {
        using var fixture = new Fixture();
        Assert.Throws<InvalidDataException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root,
            GodotLaunchMode.Run, sceneRelativePath: path));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Symlink admission is exercised on Linux.")]
    public void Selected_scene_refuses_linked_source()
    {
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Root, "real.tscn"), "[gd_scene format=3]\n");
        File.CreateSymbolicLink(Path.Combine(fixture.Root, "linked.tscn"), "real.tscn");
        Assert.Throws<IOException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root,
            GodotLaunchMode.Run, sceneRelativePath: "linked.tscn"));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "The real owned-process pause mechanism uses Linux pidfd signals.")]
    public async Task Pause_and_resume_change_actual_process_state_and_Stop_settles_a_paused_process()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.Executable, "#!/bin/sh\nprintf 'OWNED_PID:%s\\n' \"$$\"\nwhile :; do sleep 1; done\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(fixture.Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new GodotProcessRunner();
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        var running = runner.RunAsync(fixture.Executable, fixture.Root, GodotLaunchMode.Run,
            new ObservedOutput(text =>
            {
                var match = Regex.Match(text, @"OWNED_PID:(\d+)");
                if (match.Success) started.TrySetResult(int.Parse(match.Groups[1].Value));
            }), token);
        try
        {
            var pid = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var status = "/proc/" + pid + "/status";
            bool Stopped() => Regex.IsMatch(File.ReadAllText(status), @"(?m)^State:\s+T\s");
            Assert.True(runner.CanPause);
            Assert.True(runner.SetPaused(true));
            await UntilAsync(Stopped, token);
            Assert.True(runner.IsPaused);
            Assert.True(runner.SetPaused(false));
            await UntilAsync(() => !Stopped(), token);
            Assert.False(runner.IsPaused);
            Assert.True(runner.SetPaused(true));
            await UntilAsync(Stopped, token);
            runner.Stop();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(result.Stopped);
            Assert.False(runner.IsRunning);
            Assert.False(runner.IsPaused);
            Assert.False(runner.CanPause);
            Assert.False(runner.SetPaused(false));
            Assert.False(Directory.Exists("/proc/" + pid));
        }
        finally
        {
            runner.Stop();
            await running.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    private sealed class ObservedOutput(Action<string> receive) : IProgress<string>
    { public void Report(string value) => receive(value); }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Owned Linux process fixture; attachment is a controlled test callback.")]
    public async Task State_notifications_publish_attachment_readiness_and_survive_a_throwing_observer()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.Executable, "#!/bin/sh\nwhile :; do sleep 1; done\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(fixture.Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var token = TestContext.Current.CancellationToken;
        var runner = new GodotProcessRunner();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observerCalls = 0;
        runner.StateChanged += (_, _) => throw new InvalidOperationException("Deliberate observer fault.");
        runner.StateChanged += (_, _) =>
        {
            Interlocked.Increment(ref observerCalls);
            if (runner.CanPause) ready.TrySetResult();
            if (runner.IsPaused) paused.TrySetResult();
            if (!runner.IsRunning) idle.TrySetResult();
        };
        var running = runner.RunAsync(fixture.Executable, fixture.Root, GodotLaunchMode.Run, token: token,
            embeddedWindow: new GodotEmbeddedWindow(12345, "XID", 640, 360),
            ensureEmbeddedAsync: async (_, cancellation) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellation);
            });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(runner.CanPause);
            Assert.False(ready.Task.IsCompleted);
            release.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(runner.CanPause);
            Assert.True(runner.SetPaused(true));
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            runner.Stop();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(5), token);
            await idle.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(result.Stopped);
            Assert.False(runner.IsRunning);
            Assert.False(runner.CanPause);
            Assert.True(observerCalls >= 4);
        }
        finally
        {
            release.TrySetResult();
            runner.Stop();
            await running.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }
    private static async Task UntilAsync(Func<bool> condition, CancellationToken token)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("The actual owned process state did not change in time.");
            await Task.Delay(10, token);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-embedded-args-" + Guid.NewGuid().ToString("N"));
        public string Executable => Path.Combine(Root, "fake godot executable");
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n");
            File.WriteAllText(Executable, "Argument construction fixture only; never executed.");
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
