using Haven.Application;
using Haven.Infrastructure;
using Xunit;

namespace Haven.Core.Tests;

public sealed class RuntimeRecoveryLedgerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "9to1-recovery-ledger-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        RuntimeSafetyState.ResetForcedSafeModeForTests();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed class TestPaths(string dir) : IAppPaths
    {
        public string DataDirectory => dir;
        public string DatabasePath => Path.Combine(dir, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(dir, "browser");
        public string AttachmentsDirectory => Path.Combine(dir, "attachments");
        public string LogsDirectory => Path.Combine(dir, "logs");
        public string LegacyStatePath => Path.Combine(dir, "legacy.json");
    }

    private sealed class NoopDiagnostics : IProductionDiagnostics
    {
        public ValueTask WriteAsync(ReliabilitySeverity severity, string component, string eventName, string message,
            IReadOnlyDictionary<string, string>? data = null, string? correlationId = null,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public Task<IReadOnlyList<ReliabilityEvent>> ReadRecentAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReliabilityEvent>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Repeated_unclean_runs_with_active_operation_quarantine_only_implicated_target()
    {
        const string badTarget = "9to1://write/document/ade19f52-8145-4759-b4ea-05911b90b725";
        const string goodTarget = "https://example.org/";
        var paths = new TestPaths(_dir);
        var diagnostics = new NoopDiagnostics();

        // Run 1: healthy op completes, bad op is left active when process dies.
        var run1 = new RuntimeRecoveryLedger(paths, diagnostics);
        await run1.BeginRunAsync(previousRunUnclean: false);
        var okOp = await run1.BeginOperationAsync("tab-restore", goodTarget, "Example");
        await run1.CompleteOperationAsync(okOp);
        _ = await run1.BeginOperationAsync("tab-restore", badTarget, "9to1 Bug List");

        // Run 2: detects unclean run 1 -> 1 strike on badTarget (not quarantined yet).
        var run2 = new RuntimeRecoveryLedger(paths, diagnostics);
        await run2.BeginRunAsync(previousRunUnclean: true);
        Assert.False(run2.IsQuarantined(badTarget));
        Assert.False(run2.IsQuarantined(goodTarget));
        _ = await run2.BeginOperationAsync("tab-restore", badTarget, "9to1 Bug List");

        // Run 3: detects unclean run 2 -> 2 strikes -> badTarget quarantined, goodTarget unaffected.
        var run3 = new RuntimeRecoveryLedger(paths, diagnostics);
        var quarantined = await run3.BeginRunAsync(previousRunUnclean: true);
        Assert.True(run3.IsQuarantined(badTarget));
        Assert.False(run3.ShouldAllowAutoResume(badTarget));
        Assert.False(run3.IsQuarantined(goodTarget));
        Assert.True(run3.ShouldAllowAutoResume(goodTarget));
        Assert.Single(quarantined, q => q.Key == badTarget && q.FailureCount >= 2);

        // Manual reset clears quarantine cleanly.
        await run3.ResetQuarantineAsync(badTarget);
        Assert.False(run3.IsQuarantined(badTarget));
    }

    [Fact]
    public async Task Corrupt_ledger_file_is_quarantined_and_replaced_cleanly()
    {
        Directory.CreateDirectory(_dir);
        var ledgerPath = Path.Combine(_dir, "runtime-recovery.json");
        await File.WriteAllTextAsync(ledgerPath, "{ not valid json");

        var ledger = new RuntimeRecoveryLedger(new TestPaths(_dir), new NoopDiagnostics());
        var quarantined = await ledger.BeginRunAsync(previousRunUnclean: true);
        Assert.Empty(quarantined);
        Assert.Contains(Directory.GetFiles(_dir), f => Path.GetFileName(f).StartsWith("runtime-recovery.json.corrupt-", StringComparison.Ordinal));
    }

    [Fact]
    public void Bounded_circuit_breaker_opens_after_threshold_and_recovers_after_cooldown()
    {
        var breaker = new BoundedOperationCircuitBreaker(maxFailures: 2, window: TimeSpan.FromMinutes(10), cooldown: TimeSpan.FromMinutes(2));
        var t0 = DateTimeOffset.UtcNow;

        Assert.True(breaker.TryAllowAttempt(t0));
        Assert.False(breaker.RecordFailure(t0));
        Assert.True(breaker.TryAllowAttempt(t0.AddSeconds(1)));
        Assert.True(breaker.RecordFailure(t0.AddSeconds(2)));
        Assert.False(breaker.TryAllowAttempt(t0.AddSeconds(10)));
        Assert.True(breaker.TryAllowAttempt(t0.AddMinutes(3)));
        breaker.RecordSuccess();
        Assert.True(breaker.TryAllowAttempt(t0.AddMinutes(3).AddSeconds(1)));
    }

    [Fact]
    public void Forced_safe_mode_cannot_be_cleared_by_automatic_disable()
    {
        try
        {
            RuntimeSafetyState.EnableForcedSafeMode("CLI --safe-mode");
            Assert.True(RuntimeSafetyState.IsSafeMode);
            Assert.True(RuntimeSafetyState.IsForcedSafeMode);
            RuntimeSafetyState.DisableSafeMode();
            Assert.True(RuntimeSafetyState.IsSafeMode);
        }
        finally
        {
            RuntimeSafetyState.ResetForcedSafeModeForTests();
        }
    }
}
