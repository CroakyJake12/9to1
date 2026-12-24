using System.IO;
using Haven.Desktop.Services;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Verifies the Dulche20 owned-tracked background model-bootstrap pattern using the SAME
/// source-backed helper used in App production (App.RunOwnedSourceAsync) and the ACTUAL
/// DesktopOriginalWorkLifetime wrapper (Original.AwaitAsync) + owner Close/CollectRetained. Only a
/// qualified same-owner cooperative close cancellation (owner lifetime token) is normalized to benign;
/// unrelated OCE, genuine IOException and sibling stop/cleanup failures stay retained as exact causes.
/// These claim no native app/engine/model acceptance.</summary>
public sealed class AppOriginalPreviewBootstrapBackgroundLifetimeTests
{
    [Fact]
    public async Task Failed_initialization_has_opt_in_retirement_witness_only_after_actual_clean_stop_and_cleanup()
    {
        var stopped = false; var cleaned = false;
        var lifetime = new DesktopOriginalWorkLifetime(() => { stopped = true; return Task.CompletedTask; },
            () => { cleaned = true; return Task.CompletedTask; });
        var originalFailure = new IOException("initial read failed");
        var initialization = lifetime.RunAsync(_ => Task.FromException(originalFailure));
        await Assert.ThrowsAsync<IOException>(() => initialization);
        var close = lifetime.CloseAndDrainAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => close);
        Assert.True(stopped); Assert.True(cleaned);
        Assert.True(lifetime.CanRetireAfterFailedInitialization(initialization, close));
        Assert.False(lifetime.CanRetireAfterFailedInitialization(Task.CompletedTask, close));
        Assert.False(lifetime.CanRetireAfterFailedInitialization(initialization, Task.CompletedTask));
        Assert.True(initialization.IsFaulted); Assert.True(close.IsFaulted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_stop_or_cleanup_never_qualifies_historical_initialization_retirement(bool failStop)
    {
        var cleanupFailure = new IOException("resource cleanup failed");
        var lifetime = new DesktopOriginalWorkLifetime(
            () => failStop ? Task.FromException(cleanupFailure) : Task.CompletedTask,
            () => failStop ? Task.CompletedTask : Task.FromException(cleanupFailure));
        var initialization = lifetime.RunAsync(_ => Task.FromException(new IOException("startup")));
        await Assert.ThrowsAsync<IOException>(() => initialization);
        var close = lifetime.CloseAndDrainAsync(); await Assert.ThrowsAnyAsync<Exception>(() => close);
        Assert.False(lifetime.CanRetireAfterFailedInitialization(initialization, close));
    }

    [Fact]
    public async Task Independent_failed_operation_is_not_reclassified_as_initialization_diagnostics()
    {
        var lifetime = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        var initialization = lifetime.RunAsync(_ => Task.FromException(new IOException("startup")));
        await Assert.ThrowsAsync<IOException>(() => initialization);
        var other = lifetime.RunAsync(_ => Task.FromException(new IOException("independent write")));
        await Assert.ThrowsAsync<IOException>(() => other);
        var close = lifetime.CloseAndDrainAsync(); await Assert.ThrowsAnyAsync<Exception>(() => close);
        Assert.False(lifetime.CanRetireAfterFailedInitialization(initialization, close));
    }

    // SAME production wiring as BeginPreviewModelBootstrapBackground: background original + AwaitAsync + retain.
    private static Task RunBootstrapOriginalAsync(DesktopOriginalWorkLifetime owner, Func<CancellationToken, Task> start)
    {
        return owner.RunAsync(async original =>
        {
            try { await original.AwaitAsync(App.RunOwnedSourceAsync(original, start)); }
            catch (Exception failure) { original.Retain(failure); }
        });
    }

    [Fact]
    public async Task Background_model_readiness_does_not_block_home_and_same_owner_close_cancels_joins_raw_source_cleanly()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        var readinessStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? rawSource = null;

        // A genuine pending readiness operation that ends canceled under the owner lifetime token.
        Func<CancellationToken, Task> start = async token =>
        {
            var pending = Task.Delay(Timeout.Infinite, token);
            rawSource = pending;
            readinessStarted.SetResult();
            await pending;
        };

        var bootstrap = RunBootstrapOriginalAsync(owner, start);
        await readinessStarted.Task;
        Assert.False(bootstrap.IsCompleted); // readiness still held
        Assert.NotNull(rawSource);
        Assert.False(rawSource.IsCompleted);

        // Home startup completes independently while model readiness is held.
        var homeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var home = owner.RunAsync(async original =>
        {
            homeStarted.SetResult();
            await Task.Delay(20);
        });
        await homeStarted.Task;
        await home;

        var close = owner.CloseAndDrainAsync();
        await close;
        Assert.True(close.IsCompletedSuccessfully); // qualified same-owner cancel is NOT a fatal aggregate
        Assert.True(rawSource.IsCanceled);          // raw source actually ended canceled
        Assert.True(bootstrap.IsCompletedSuccessfully);
        Assert.True(home.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Background_bootstrap_genuine_failure_is_retained_and_rethrows_sole_exact_cause_at_close()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        var cause = new IOException("bundled model bootstrap failed");

        var bootstrap = RunBootstrapOriginalAsync(owner, _ => Task.FromException(cause));
        await bootstrap; // outer retain absorbs; the background original completes
        Assert.True(bootstrap.IsCompletedSuccessfully);

        // A sole non-cancellation cause is rethrown DIRECTLY (not wrapped in an AggregateException).
        var ex = await Assert.ThrowsAsync<IOException>(() => owner.CloseAndDrainAsync());
        Assert.Same(cause, ex);
    }

    [Fact]
    public async Task Background_bootstrap_unrelated_oc_e_stays_retained_as_exact_cause()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        using var foreign = new CancellationTokenSource();
        var foreignOce = new OperationCanceledException(foreign.Token); // NOT the owner token

        var bootstrap = RunBootstrapOriginalAsync(owner, _ => Task.FromException(foreignOce));
        await bootstrap;
        Assert.True(bootstrap.IsCompletedSuccessfully);

        // An unrelated OCE is NOT qualified as cooperative close, so it stays retained (single OCE wraps).
        var close = await Assert.ThrowsAsync<AggregateException>(() => owner.CloseAndDrainAsync());
        Assert.Contains(foreignOce, close.InnerExceptions);
    }

    [Fact]
    public async Task Stop_sibling_failure_during_close_cancel_remains_genuine()
    {
        var stopFailure = new InvalidOperationException("independent stop failed");
        var owner = new DesktopOriginalWorkLifetime(() => Task.FromException(stopFailure), () => Task.CompletedTask);

        // The bootstrap source is pending until close requests cancellation under the owner token (qualified),
        // while the independent stop sibling failure is genuine and must NOT be normalized away.
        var bootstrap = RunBootstrapOriginalAsync(owner, token => Task.Delay(Timeout.Infinite, token));

        // Initiate Close FIRST to request cancellation; the pending bootstrap then joins cleanly.
        var close = owner.CloseAndDrainAsync();
        await bootstrap;
        Assert.True(bootstrap.IsCompletedSuccessfully);

        // Sole non-cancellation sibling failure is rethrown directly; genuine failure is never normalized away.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => close);
        Assert.Same(stopFailure, ex);
    }

    [Fact]
    public async Task Faulted_raw_source_with_owner_oc_e_and_io_preserves_entire_sibling_set_at_close()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        var ioCause = new IOException("child cleanup failed after cancel");
        OperationCanceledException? ownerOce = null;

        // A FAULTED raw source carrying an owner-token OCE AND a sibling IOException must NOT be normalized.
        var bootstrap = RunBootstrapOriginalAsync(owner, token =>
        {
            ownerOce = new OperationCanceledException(token);
            return Task.FromException(new AggregateException(ownerOce, ioCause));
        });
        await bootstrap;
        Assert.True(bootstrap.IsCompletedSuccessfully);

        // The ENTIRE raw fault sibling set is preserved (never only the first `await` exception).
        var close = await Assert.ThrowsAsync<AggregateException>(() => owner.CloseAndDrainAsync());
        Assert.Equal(2, close.InnerExceptions.Count);
        Assert.Contains(ownerOce!, close.InnerExceptions);
        Assert.Contains(ioCause, close.InnerExceptions);
    }

    [Fact]
    public async Task Faulted_owner_token_oc_e_only_during_close_stays_faulted_genuine()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);

        // A FAULTED source (even carrying the owner-token OCE) is never accepted as raw-canceled.
        var bootstrap = RunBootstrapOriginalAsync(owner, token => Task.FromException(new OperationCanceledException(token)));
        await bootstrap;
        Assert.True(bootstrap.IsCompletedSuccessfully);

        // Single faulted OCE stays genuine (wrapped per lifetime semantics), not normalized to benign.
        var close = await Assert.ThrowsAsync<AggregateException>(() => owner.CloseAndDrainAsync());
        Assert.Single(close.InnerExceptions);
        Assert.IsType<OperationCanceledException>(close.InnerExceptions[0]);
    }

    [Fact]
    public async Task Owned_scope_cancellation_is_cooperative_but_foreign_cancellation_remains_retained()
    {
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        using var caller = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = owner.RunAsync(async original =>
        {
            using var scope = original.CreateOwnedLinkedScope(caller.Token);
            entered.SetResult();
            await original.AwaitAsync(Task.Delay(Timeout.InfiniteTimeSpan, scope.Token));
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        caller.Cancel();
        await operation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await owner.CloseAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var other = new DesktopOriginalWorkLifetime(() => Task.CompletedTask, () => Task.CompletedTask);
        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        var foreignTask = other.RunAsync(original => original.AwaitAsync(Task.FromCanceled(foreign.Token)));
        await Assert.ThrowsAnyAsync<Exception>(() => foreignTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AggregateException>(() => other.CloseAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }
}