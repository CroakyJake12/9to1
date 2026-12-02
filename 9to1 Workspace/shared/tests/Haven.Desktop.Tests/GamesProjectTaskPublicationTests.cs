using Haven.Desktop.Services;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Real presentation-owner settlement, not a simulated Task/Run producer.
/// These cases qualify no model execution, project permission or native Home startup.</summary>
public sealed class GamesProjectTaskPublicationTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Publication_waits_for_its_actual_actor_admission_before_committing_once()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = NewGate(); var admission = NewGate();
        var owner = CreateOwner();
        var calls = 0; var publications = 0;
        var driver = owner.RunAsync(original => GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(
            original, actualToken =>
            {
                Assert.Equal(original.Token, actualToken);
                ++calls; entered.TrySetResult(); return admission.Task;
            }, () => ++publications));
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            Assert.Equal(1, calls); Assert.Equal(0, publications); Assert.False(driver.IsCompleted);
            admission.TrySetResult();
            await driver.WaitAsync(Bound, token);
            Assert.Equal(1, publications);
            await owner.CloseAndDrainAsync().WaitAsync(Bound, token);
            Assert.True(driver.IsCompletedSuccessfully);
        }
        finally { admission.TrySetResult(); await DrainAsync(owner, driver); }
    }

    [Fact]
    public async Task Retirement_before_event_admission_suppresses_the_callback_without_acquiring_actor_work()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = NewGate(); var release = NewGate();
        var owner = CreateOwner();
        var calls = 0; var publications = 0;
        var driver = owner.RunAsync(async original =>
        {
            entered.TrySetResult();
            await original.AwaitAsync(release.Task);
            await GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(original,
                _ => { ++calls; return Task.CompletedTask; }, () => ++publications);
        });
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            owner.RequestRetirement();
            var close = owner.CloseAndDrainAsync();
            Assert.False(close.IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(driver, close).WaitAsync(Bound, token);
            Assert.Equal(0, calls); Assert.Equal(0, publications);
            Assert.Same(close, owner.OriginalClose);
        }
        finally { release.TrySetResult(); await DrainAsync(owner, driver); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retirement_joins_held_actor_work_and_suppresses_late_publication(bool cancelWithOwnerToken)
    {
        var token = TestContext.Current.CancellationToken;
        var entered = NewGate(); var admission = NewGate();
        var cleanups = 0;
        var owner = new DesktopOriginalWorkLifetime(() => Task.CompletedTask,
            () => { ++cleanups; return Task.CompletedTask; });
        CancellationToken actorToken = default;
        var calls = 0; var publications = 0;
        var driver = owner.RunAsync(original => GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(
            original, actualToken =>
            {
                actorToken = actualToken; ++calls; entered.TrySetResult(); return admission.Task;
            }, () => ++publications));
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            owner.RequestRetirement();
            var close = owner.CloseAndDrainAsync();
            Assert.True(actorToken.IsCancellationRequested);
            Assert.False(driver.IsCompleted); Assert.False(close.IsCompleted); Assert.Equal(0, cleanups);
            if (cancelWithOwnerToken) admission.TrySetCanceled(actorToken);
            else admission.TrySetResult();

            await Task.WhenAll(driver, close).WaitAsync(Bound, token);

            Assert.Equal(1, calls); Assert.Equal(0, publications); Assert.Equal(1, cleanups);
            Assert.True(driver.IsCompletedSuccessfully); Assert.True(close.IsCompletedSuccessfully);
            Assert.Equal(cancelWithOwnerToken, admission.Task.IsCanceled);
        }
        finally { admission.TrySetResult(); await DrainAsync(owner, driver); }
    }

    [Theory]
    [InlineData("actor-refusal")]
    [InlineData("provider-io")]
    [InlineData("faulted-owner-cancellation")]
    [InlineData("foreign-cancellation")]
    public async Task Retirement_preserves_actual_actor_faults_and_foreign_cancellation(string failureKind)
    {
        var token = TestContext.Current.CancellationToken;
        using var foreign = new CancellationTokenSource(); foreign.Cancel();
        var entered = NewGate(); var admission = NewGate();
        var owner = CreateOwner();
        CancellationToken actorToken = default;
        var publications = 0;
        var driver = owner.RunAsync(original => GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(
            original, actualToken =>
            {
                actorToken = actualToken; entered.TrySetResult(); return admission.Task;
            }, () => ++publications));
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            owner.RequestRetirement();
            var close = owner.CloseAndDrainAsync();
            Assert.False(close.IsCompleted);
            Exception? expected = failureKind switch
            {
                "actor-refusal" => new UnauthorizedAccessException("The original actor changed."),
                "provider-io" => new IOException("The actual actor source failed."),
                "faulted-owner-cancellation" => new OperationCanceledException("Faulted source, not cooperative cancellation.", actorToken),
                "foreign-cancellation" => null,
                _ => throw new InvalidOperationException("Unknown fixture case.")
            };
            if (expected is null) admission.TrySetCanceled(foreign.Token);
            else admission.TrySetException(expected);

            var driverFailure = await Record.ExceptionAsync(() => driver.WaitAsync(Bound, token));
            var closeFailure = await Record.ExceptionAsync(() => close.WaitAsync(Bound, token));

            Assert.NotNull(driverFailure); Assert.NotNull(closeFailure);
            Assert.IsNotType<TimeoutException>(driverFailure); Assert.IsNotType<TimeoutException>(closeFailure);
            Assert.Equal(0, publications);
            if (expected is not null)
            {
                Assert.True(admission.Task.IsFaulted);
                Assert.Contains(Causes(driverFailure), cause => ReferenceEquals(cause, expected));
                Assert.Contains(Causes(closeFailure), cause => ReferenceEquals(cause, expected));
            }
            else
            {
                Assert.True(admission.Task.IsCanceled);
                Assert.Contains(Causes(driverFailure), cause => cause is OperationCanceledException cancellation
                    && cancellation.CancellationToken == foreign.Token);
                Assert.Contains(Causes(closeFailure), cause => cause is OperationCanceledException cancellation
                    && cancellation.CancellationToken == foreign.Token);
            }
        }
        finally { admission.TrySetResult(); await DrainAsync(owner, driver); }
    }

    [Fact]
    public async Task An_actor_refusal_before_returning_a_task_remains_the_same_original_failure()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = CreateOwner(); var publications = 0;
        var expected = new UnauthorizedAccessException("The original actor refused acquisition.");
        var driver = owner.RunAsync(original => GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(
            original, _ => throw expected, () => ++publications));
        try
        {
            Assert.Same(expected, await Record.ExceptionAsync(() => driver.WaitAsync(Bound, token)));
            Assert.Same(expected, await Record.ExceptionAsync(() => owner.CloseAndDrainAsync().WaitAsync(Bound, token)));
            Assert.Equal(0, publications);
        }
        finally { await DrainAsync(owner, driver); }
    }

    [Fact]
    public async Task A_publication_failure_after_successful_actor_admission_is_not_hidden_by_retirement()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = CreateOwner(); var calls = 0;
        var expected = new InvalidDataException("The actual producer acknowledged a different context.");
        var driver = owner.RunAsync(original => GamesOriginalProjectTaskSession.PublishOriginalEventWithinAdmissionAsync(
            original, _ => { ++calls; return Task.CompletedTask; }, () => throw expected));
        try
        {
            Assert.Same(expected, await Record.ExceptionAsync(() => driver.WaitAsync(Bound, token)));
            Assert.Same(expected, await Record.ExceptionAsync(() => owner.CloseAndDrainAsync().WaitAsync(Bound, token)));
            Assert.Equal(1, calls);
        }
        finally { await DrainAsync(owner, driver); }
    }

    [Fact]
    public async Task Acknowledgement_returns_while_the_exact_observation_driver_is_still_pending()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = CreateOwner(); var entered = NewGate(); var release = NewGate(); var acknowledgement = NewGate();
        var driver = owner.RunAsync(async original =>
        {
            entered.TrySetResult(); await original.AwaitAsync(release.Task);
        });
        var wait = GamesOriginalProjectTaskSession.AwaitOriginalAcknowledgementAsync(acknowledgement, driver);
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            Assert.False(wait.IsCompleted);
            acknowledgement.TrySetResult();
            await wait.WaitAsync(Bound, token);
            Assert.False(driver.IsCompleted);
            release.TrySetResult();
            await driver.WaitAsync(Bound, token);
            await owner.CloseAndDrainAsync().WaitAsync(Bound, token);
        }
        finally
        {
            acknowledgement.TrySetResult(); release.TrySetResult();
            await DrainAsync(owner, driver, wait);
        }
    }

    [Fact]
    public async Task Retirement_before_the_driver_body_settles_acknowledgement_with_the_same_retained_failure()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = CreateOwner(); var acknowledgement = NewGate(); var bodies = 0;
        // The actual owner publishes this driver before its start gate opens. Retirement
        // here is deterministic and prevents body entry without a fabricated Task/Run.
        var driver = owner.RunAsync(_ => { ++bodies; return Task.CompletedTask; }, _ => owner.RequestRetirement());
        var wait = GamesOriginalProjectTaskSession.AwaitOriginalAcknowledgementAsync(acknowledgement, driver);
        try
        {
            var driverFailure = await Record.ExceptionAsync(() => driver.WaitAsync(Bound, token));
            var waitFailure = await Record.ExceptionAsync(() => wait.WaitAsync(Bound, token));
            Assert.NotNull(driverFailure); Assert.IsNotType<TimeoutException>(waitFailure);
            Assert.Same(driverFailure, waitFailure);
            Assert.Equal(0, bodies); Assert.True(acknowledgement.Task.IsFaulted);
            var closeFailure = await Record.ExceptionAsync(() => owner.CloseAndDrainAsync().WaitAsync(Bound, token));
            Assert.NotNull(closeFailure); Assert.IsNotType<TimeoutException>(closeFailure);
        }
        finally
        {
            acknowledgement.TrySetResult(); await DrainAsync(owner, driver, wait);
        }
    }

    [Fact]
    public async Task A_terminal_driver_without_an_acknowledgement_reports_that_exact_missing_receipt()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = CreateOwner(); var acknowledgement = NewGate(); var bodies = 0;
        var driver = owner.RunAsync(_ => { ++bodies; return Task.CompletedTask; });
        var wait = GamesOriginalProjectTaskSession.AwaitOriginalAcknowledgementAsync(acknowledgement, driver);
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => wait.WaitAsync(Bound, token));
            Assert.Contains("ended without an acknowledgement", error.Message);
            Assert.Equal(1, bodies); Assert.True(driver.IsCompletedSuccessfully); Assert.True(acknowledgement.Task.IsFaulted);
            await owner.CloseAndDrainAsync().WaitAsync(Bound, token);
        }
        finally
        {
            acknowledgement.TrySetResult(); await DrainAsync(owner, driver, wait);
        }
    }

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static DesktopOriginalWorkLifetime CreateOwner() => new(() => Task.CompletedTask, () => Task.CompletedTask);

    private static IEnumerable<Exception> Causes(Exception failure)
    {
        yield return failure;
        if (failure is AggregateException group)
            foreach (var child in group.InnerExceptions)
                foreach (var cause in Causes(child)) yield return cause;
    }

    private static async Task DrainAsync(DesktopOriginalWorkLifetime owner, params Task[] actuals)
    {
        owner.RequestRetirement();
        foreach (var actual in actuals)
            _ = await Record.ExceptionAsync(() => actual.WaitAsync(Bound, CancellationToken.None));
        // Main assertions inspect every expected fault. This fallback still observes the
        // real cached close on early assertion failure without replacing that failure.
        _ = await Record.ExceptionAsync(() => owner.CloseAndDrainAsync().WaitAsync(Bound, CancellationToken.None));
    }
}
