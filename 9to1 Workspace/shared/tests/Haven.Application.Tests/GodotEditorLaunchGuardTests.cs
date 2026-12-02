using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotEditorLaunchGuardTests
{
    public static bool IsLinux => OperatingSystem.IsLinux();

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1 editor guard " + Guid.NewGuid().ToString("N"));
        public string Executable => Path.Combine(Root, "canary engine");
        public string Canary => Executable + ".launched";
        public string Project => Path.Combine(Root, "project.godot");
        public byte[] OriginalProject { get; }

        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Project, "config_version=5\n");
            OriginalProject = File.ReadAllBytes(Project);
            File.WriteAllText(Executable, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$0.launched\"\nprintf 'NINETOONE_ENGINE_CANARY\\n'\nexit 0\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public void AssertNoLaunch()
        {
            Assert.False(File.Exists(Canary));
            Assert.Equal(OriginalProject, File.ReadAllBytes(Project));
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Legacy_editor_prepare_never_returns_an_executable_command(bool withNativeWindow)
    {
        using var fixture = new Fixture();
        var window = withNativeWindow ? new GodotEmbeddedWindow(12345, "XID", 640, 360) : null;
        Assert.Throws<NotSupportedException>(() =>
            GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Editor, window));
        fixture.AssertNoLaunch();
    }

    [Fact]
    public async Task Legacy_editor_entry_points_refuse_before_accessing_unadmitted_paths()
    {
        var runner = new GodotProcessRunner();
        const string unadmitted = "not-a-selected-local-path";
        Assert.Throws<NotSupportedException>(() => GodotProcessRunner.Prepare(unadmitted, unadmitted, GodotLaunchMode.Editor));
        Assert.Throws<NotSupportedException>(() => runner.OpenEditor(unadmitted, unadmitted));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            runner.RunAsync(unadmitted, unadmitted, GodotLaunchMode.Editor, token: TestContext.Current.CancellationToken));
        Assert.False(runner.IsRunning);
        Assert.False(runner.CanPause);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Real Linux executable canary; this is not a Godot engine or desktop qualification.")]
    public async Task Executable_canary_stays_unlaunched_for_editor_while_headless_check_and_runtime_still_execute()
    {
        using var fixture = new Fixture();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var runner = new GodotProcessRunner();
        try
        {
            // Establish that this exact executable really starts and writes the canary.
            var check = await runner.RunAsync(fixture.Executable, fixture.Root, GodotLaunchMode.Check, token: deadline.Token);
            Assert.Equal(0, check.ExitCode);
            Assert.False(check.Stopped);
            Assert.Contains("NINETOONE_ENGINE_CANARY", check.Output, StringComparison.Ordinal);
            Assert.Equal(["--headless", "--import", "--path", fixture.Root], File.ReadAllLines(fixture.Canary));
            Assert.False(runner.IsRunning);
            File.Delete(fixture.Canary);

            var stateEvents = 0;
            var attachmentCalls = 0;
            runner.StateChanged += (_, _) => stateEvents++;
            Assert.Throws<NotSupportedException>(() => runner.OpenEditor(fixture.Executable, fixture.Root));
            Assert.Throws<NotSupportedException>(() => GodotProcessRunner.Prepare(fixture.Executable, fixture.Root, GodotLaunchMode.Editor));
            var error = await Assert.ThrowsAsync<NotSupportedException>(() => runner.RunAsync(fixture.Executable, fixture.Root,
                GodotLaunchMode.Editor, token: deadline.Token, embeddedWindow: new GodotEmbeddedWindow(12345, "XID", 640, 360),
                ensureEmbeddedAsync: (_, _) => { attachmentCalls++; return Task.CompletedTask; }));
            Assert.Contains("native Games views", error.Message, StringComparison.Ordinal);
            Assert.Equal(0, stateEvents);
            Assert.Equal(0, attachmentCalls);
            Assert.False(runner.IsRunning);
            fixture.AssertNoLaunch();

            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                runner.RunAsync(fixture.Executable, fixture.Root, GodotLaunchMode.Run, token: cancelled.Token));
            fixture.AssertNoLaunch();

            var play = await runner.RunAsync(fixture.Executable, fixture.Root, GodotLaunchMode.Run, token: deadline.Token);
            Assert.Equal(0, play.ExitCode);
            Assert.False(play.Stopped);
            Assert.Contains("NINETOONE_ENGINE_CANARY", play.Output, StringComparison.Ordinal);
            Assert.Equal(["--headless", "--path", fixture.Root], File.ReadAllLines(fixture.Canary));
            Assert.False(runner.IsRunning);
            Assert.Equal(fixture.OriginalProject, File.ReadAllBytes(fixture.Project));
        }
        finally { runner.Stop(); }
    }
}
