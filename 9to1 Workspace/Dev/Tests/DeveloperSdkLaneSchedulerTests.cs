using System.Diagnostics;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>
/// Native SDK lane scheduler: bounded cross-instance admission, per-tree
/// exclusivity, measured-memory deferral, priority fairness, and cleanup.
/// Linux-only (flock semantics), matching the guarded-runner reliability tests.
/// </summary>
public sealed class DeveloperSdkLaneSchedulerTests
{
    private static DeveloperSdkLaneScheduler Scheduler(string stateDir, int maxSlots = 8, Func<long?>? mem = null) =>
        new(new DeveloperSdkLaneSchedulerOptions
        {
            MaxSlots = maxSlots,
            GuardMiB = 8192,
            ReservePerSlotMiB = 4096,
            StateDirectory = stateDir,
            LegacyLockPath = Path.Combine(stateDir, "legacy-nonexistent.lock"),
            MemAvailableMiBProvider = mem ?? (() => 1_000_000),
        });

    private sealed class TempTree : IDisposable
    {
        public string State { get; } = Directory.CreateTempSubdirectory("sdk-lanes-").FullName;
        public string TreeA { get; } = Directory.CreateTempSubdirectory("sdk-tree-a-").FullName;
        public string TreeB { get; } = Directory.CreateTempSubdirectory("sdk-tree-b-").FullName;
        public string TreeC { get; } = Directory.CreateTempSubdirectory("sdk-tree-c-").FullName;
        public void Dispose()
        {
            foreach (var p in new[] { State, TreeA, TreeB, TreeC })
            {
                try { Directory.Delete(p, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void CanonicalLegacyPathIsNotACustomTreeLock()
    {
        var standard = Path.Combine(Path.GetTempPath(), "9to1-sdk.lock");
        Assert.False(DeveloperGuardedCommandRunner.IsCustomSdkLockPath(standard, standard));
        Assert.False(DeveloperGuardedCommandRunner.IsCustomSdkLockPath(null, standard));
        Assert.True(DeveloperGuardedCommandRunner.IsCustomSdkLockPath(standard + ".custom", standard));
    }

    [Fact]
    public async Task BoundedSlotsDeferThenAdmitAfterRelease()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        var scheduler = Scheduler(fx.State, maxSlots: 2);
        await using var leaseA = await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));
        await using var leaseB = await scheduler.AcquireAsync(fx.TreeB, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));

        var deferred = await Assert.ThrowsAsync<DeveloperSdkLaneDeferredException>(() =>
            scheduler.AcquireAsync(fx.TreeC, DeveloperSdkLanePriority.Normal, TimeSpan.FromMilliseconds(400)));
        Assert.Contains("occupied", deferred.Reason, StringComparison.OrdinalIgnoreCase);

        await leaseA.DisposeAsync();
        await using var leaseC = await scheduler.AcquireAsync(fx.TreeC, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SameTreeIsExclusiveAcrossSchedulerInstances()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        var first = Scheduler(fx.State);
        var second = Scheduler(fx.State);
        await using var lease = await first.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));

        var deferred = await Assert.ThrowsAsync<DeveloperSdkLaneDeferredException>(() =>
            second.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromMilliseconds(400)));
        Assert.Contains("worktree", deferred.Reason, StringComparison.OrdinalIgnoreCase);

        await lease.DisposeAsync();
        await using var retry = await second.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task InsufficientMeasuredMemoryDefersWithoutAdmission()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        long availableMiB = 100; // below guard 8192 + reserve 4096
        var scheduler = Scheduler(fx.State, mem: () => availableMiB);

        var deferred = await Assert.ThrowsAsync<DeveloperSdkLaneDeferredException>(() =>
            scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Priority, TimeSpan.FromMilliseconds(400)));
        Assert.Contains("memory headroom", deferred.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fx.State, "tickets"), "*.json"));

        availableMiB = 1_000_000;
        await using var lease = await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Priority, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PriorityTicketIsAdmittedBeforeEarlierNormalTicket()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        var scheduler = Scheduler(fx.State, maxSlots: 1);
        await using var holder = await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));

        var normal = scheduler.AcquireAsync(fx.TreeB, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(10));
        await Task.Delay(350);
        var priority = scheduler.AcquireAsync(fx.TreeC, DeveloperSdkLanePriority.Priority, TimeSpan.FromSeconds(10));
        await Task.Delay(350);

        await holder.DisposeAsync();
        var first = await Task.WhenAny(priority, normal).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(priority, first);
        await using var priorityLease = await priority;
        await priorityLease.DisposeAsync();
        await using var normalLease = await normal;
    }

    [Fact]
    public async Task CancellationAndDisposeLeaveNoTickets()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        var scheduler = Scheduler(fx.State, maxSlots: 1);
        await using var holder = await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scheduler.AcquireAsync(fx.TreeB, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(10), cancellationToken: cts.Token));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(fx.State, "tickets"), "*.json"));

        await holder.DisposeAsync();
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fx.State, "tickets"), "*.json"));
    }

    /// <summary>
    /// Owner bridge (1348): real concurrent shell/native admission. The Python broker
    /// (shell lanes) and this C# scheduler (native host) share one state directory, so
    /// a shell-held tree defers native admission and vice versa — no duplicate build
    /// of the same tree through either entry point.
    /// </summary>
    [Fact]
    public async Task ShellBrokerAndNativeSchedulerExcludeSameTree()
    {
        if (!OperatingSystem.IsLinux()) return;
        var brokerScript = FindRepoBrokerScript();
        var python = FindOnPath("python3");
        if (brokerScript is null || python is null) return; // transitional tooling unavailable on this host

        using var fx = new TempTree();
        var scheduler = Scheduler(fx.State);

        // Phase 1: shell broker holds TreeA -> native defers same tree, admits other tree.
        var broker = StartBroker(python, brokerScript, fx.State, fx.TreeA, timeoutSeconds: 10, childTimeoutSeconds: 120, "/bin/sleep", "60");
        try
        {
            await WaitForShellAdmissionAsync(fx.State, fx.TreeA);
            var deferred = await Assert.ThrowsAsync<DeveloperSdkLaneDeferredException>(() =>
                scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromMilliseconds(800)));
            Assert.Contains("worktree", deferred.Reason, StringComparison.OrdinalIgnoreCase);
            await using var otherTree = await scheduler.AcquireAsync(fx.TreeB, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));
        }
        finally
        {
            try { broker.Kill(entireProcessTree: true); } catch { }
            try { await broker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            broker.Dispose();
        }

        // Native admission succeeds for the same tree once the shell holder is gone.
        await using (await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5)))
        {
        }
        Assert.DoesNotContain(EnumerateTickets(fx.State), t => t.Slot > 0);

        // Phase 2: native holds TreeA -> shell broker defers with exit 75.
        await using var nativeLease = await scheduler.AcquireAsync(fx.TreeA, DeveloperSdkLanePriority.Normal, TimeSpan.FromSeconds(5));
        var shell = StartBroker(python, brokerScript, fx.State, fx.TreeA, timeoutSeconds: 1, childTimeoutSeconds: 30, "/bin/echo", "SHOULD_NOT_RUN");
        // The broker reports waiting/admission deferral on stderr.
        var output = await shell.StandardError.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30));
        await shell.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(75, shell.ExitCode);
        Assert.Contains("deferred", output, StringComparison.OrdinalIgnoreCase);
        shell.Dispose();
    }

    private static string? FindRepoBrokerScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 16 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "eng", "development", "sdk_lane_broker.py");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? FindOnPath(string fileName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(part, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static Process StartBroker(string python, string script, string stateDir, string treeRoot,
        double timeoutSeconds, int childTimeoutSeconds, params string[] childCommand)
    {
        var psi = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("--state-dir"); psi.ArgumentList.Add(stateDir);
        psi.ArgumentList.Add("--tree-root"); psi.ArgumentList.Add(treeRoot);
        psi.ArgumentList.Add("--guard-mib"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("--reserve-mib"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("--floor-mib"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("--priority"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("--timeout"); psi.ArgumentList.Add(timeoutSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--child-timeout"); psi.ArgumentList.Add(childTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--");
        foreach (var arg in childCommand) psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start shell broker.");
    }

    private static async Task WaitForShellAdmissionAsync(string stateDir, string treeRoot)
    {
        var key = DeveloperSdkLaneScheduler.ComputeTreeKey(treeRoot);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (EnumerateTickets(stateDir).Any(t => t.Slot > 0 && t.TreeKey == key))
                return;
            await Task.Delay(200);
        }
        throw new TimeoutException($"Shell broker never admitted {treeRoot}.");
    }

    private static IReadOnlyList<DeveloperSdkLaneScheduler.LaneTicket> EnumerateTickets(string stateDir)
    {
        var ticketsDir = Path.Combine(stateDir, "tickets");
        if (!Directory.Exists(ticketsDir)) return [];
        var result = new List<DeveloperSdkLaneScheduler.LaneTicket>();
        foreach (var path in Directory.EnumerateFiles(ticketsDir, "*.json"))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                result.Add(new DeveloperSdkLaneScheduler.LaneTicket(
                    root.GetProperty("id").GetString()!,
                    root.GetProperty("tree_key").GetString()!,
                    root.GetProperty("tree_root").GetString()!,
                    root.GetProperty("pid").GetInt32(),
                    root.GetProperty("priority").GetInt32(),
                    root.GetProperty("enqueued_unix_ms").GetInt64(),
                    root.GetProperty("slot").GetInt32()));
            }
            catch { }
        }
        return result;
    }

    [Fact]
    public async Task GuardedRunnerReturnsDeferredReceiptWithoutLaunchingChild()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fx = new TempTree();
        var root = Directory.CreateTempSubdirectory("guarded-deferred-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Directory.CreateDirectory(Path.Combine(root, "tests"));
            File.WriteAllText(Path.Combine(root, "src", "Fake.csproj"), "<Project />\n");
            File.WriteAllText(Path.Combine(root, "tests", "Fake.Tests.csproj"), "<Project />\n");
            var marker = Path.Combine(root, "launched.txt");
            var script = Path.Combine(root, "fake-dotnet.sh");
            File.WriteAllText(script,
                "#!/bin/sh\n" +
                $"echo launched >> '{marker}'\n" +
                "printf 'Failed: 0, Passed: 2, Skipped: 1\\n'\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var scheduler = Scheduler(fx.State, mem: () => 10);
            var runner = new DeveloperGuardedCommandRunner(TimeSpan.FromMilliseconds(600), scheduler);
            var options = new DeveloperAutonomousMissionOptions
            {
                RepositoryRoot = root,
                DotNetExecutable = script,
                MemoryFloorMiB = 1,
                DiskFloorGiB = 1,
                CommandTimeoutSeconds = 30,
                SdkLanePriority = DeveloperSdkLanePriority.Priority,
            };

            var result = await runner.VerifyAsync(
                root, "src/Fake.csproj", "tests/Fake.Tests.csproj", null,
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", options);

            Assert.False(result.BuildSucceeded);
            Assert.Equal(124, result.BuildExitCode);
            Assert.Contains("[SDK SCHEDULER] Deferred", result.CombinedOutput, StringComparison.Ordinal);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
