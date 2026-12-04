using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 s4.C.b.i.4–6 application state: a retained request, per-session outcomes and
/// durable attempt history. No runtime session is invented; the source must report it.</summary>
public sealed class HomeModelApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);

    private static HomeModelApplicationRequest Request(int tokens = 16_000, int attempt = 1) =>
        new("profile-a", "model-key", "chat", tokens, "scope:chat", attempt);

    private static HomeModelApplicationSession[] Sessions() =>
    [
        new("session-1", "Design chat", HomeModelApplicationSessionState.Applying, 8_192),
        new("session-2", "Review chat", HomeModelApplicationSessionState.Applying, null),
        new("session-3", "Build chat", HomeModelApplicationSessionState.Applying, 32_768)
    ];

    [Fact]
    public void Apply_refuses_without_a_real_affected_session_and_never_invents_a_scope()
    {
        var none = HomeModelApplicationEditor.Begin(Request(), [], Now);
        Assert.False(none.Succeeded);
        Assert.Null(none.Attempt);
        Assert.Equal("ApplicationSessionsUnavailable", none.Code);
        Assert.Contains("No connected inference runtime", none.Explanation);

        var zero = HomeModelApplicationEditor.Begin(Request(tokens: 0), Sessions(), Now);
        Assert.False(zero.Succeeded);
        Assert.Equal("ApplicationTokensInvalid", zero.Code);

        var duplicate = HomeModelApplicationEditor.Begin(Request(), [Sessions()[0], Sessions()[0]], Now);
        Assert.False(duplicate.Succeeded);
        Assert.Equal("ApplicationSessionsUnavailable", duplicate.Code);
    }

    [Fact]
    public void Outcomes_are_recorded_per_session_and_a_failure_never_inherits_an_allocation()
    {
        var begun = HomeModelApplicationEditor.Begin(Request(), Sessions(), Now);
        Assert.True(begun.Succeeded);
        Assert.Equal(HomeModelApplicationPhase.Validating, begun.Attempt!.Phase);
        Assert.All(begun.Attempt.Sessions, session =>
            Assert.Equal(HomeModelApplicationSessionState.Validating, session.State));

        var applying = HomeModelApplicationEditor.Advance(begun.Attempt);
        Assert.True(applying.Succeeded);
        Assert.Equal(HomeModelApplicationPhase.Applying, applying.Attempt!.Phase);

        var first = HomeModelApplicationEditor.Acknowledge(applying.Attempt, "session-1", succeeded: true,
            confirmedTokens: 16_000);
        Assert.True(first.Succeeded);
        Assert.Equal(HomeModelApplicationPhase.Applying, first.Attempt!.Phase);
        Assert.Equal(16_000, first.Attempt.Sessions[0].ConfirmedTokens);

        // A failed second session keeps its last known null allocation: it must not copy session 1's 16K.
        var second = HomeModelApplicationEditor.Acknowledge(first.Attempt, "session-2", succeeded: false,
            confirmedTokens: 16_000);
        Assert.True(second.Succeeded);
        Assert.Equal(HomeModelApplicationSessionState.Failed, second.Attempt!.Sessions[1].State);
        Assert.Null(second.Attempt.Sessions[1].ConfirmedTokens);

        var completed = HomeModelApplicationEditor.Complete(second.Attempt);
        Assert.True(completed.Succeeded);
        Assert.Equal(HomeModelApplicationPhase.Partial, completed.Attempt!.Phase);
        Assert.Equal(HomeModelApplicationSessionState.Succeeded, completed.Attempt.Sessions[0].State);
        Assert.Equal(HomeModelApplicationSessionState.Failed, completed.Attempt.Sessions[1].State);
        Assert.Equal(HomeModelApplicationSessionState.Unresolved, completed.Attempt.Sessions[2].State);
        Assert.Contains("Review chat: Failed (allocation unknown)", completed.Explanation);
        Assert.Contains("Design chat: Succeeded (16,000 tokens)", completed.Explanation);
    }

    [Fact]
    public void A_successful_acknowledgement_requires_the_session_confirmed_allocation()
    {
        var begun = HomeModelApplicationEditor.Begin(Request(), Sessions(), Now);
        var applying = HomeModelApplicationEditor.Advance(begun.Attempt!);
        var refused = HomeModelApplicationEditor.Acknowledge(applying.Attempt!, "session-1", succeeded: true,
            confirmedTokens: null);

        Assert.False(refused.Succeeded);
        Assert.Equal("ApplicationOutcomeUnconfirmed", refused.Code);
        Assert.Null(refused.Attempt);
    }

    [Fact]
    public void Retry_targets_only_unresolved_sessions_and_preserves_confirmed_allocations()
    {
        var begun = HomeModelApplicationEditor.Begin(Request(), Sessions(), Now);
        var applying = HomeModelApplicationEditor.Advance(begun.Attempt!);
        var first = HomeModelApplicationEditor.Acknowledge(applying.Attempt!, "session-1", succeeded: true,
            confirmedTokens: 16_000);
        var completed = HomeModelApplicationEditor.Complete(first.Attempt!);
        Assert.Equal(HomeModelApplicationPhase.Partial, completed.Attempt!.Phase);

        var retry = HomeModelApplicationEditor.RetryUnresolved(completed.Attempt, Now.AddMinutes(1));
        Assert.True(retry.Succeeded);
        Assert.Equal(2, retry.Attempt!.Request.AttemptNumber);
        Assert.Equal(2, retry.Attempt.Revision);
        Assert.Equal(HomeModelApplicationSessionState.Succeeded, retry.Attempt.Sessions[0].State);
        Assert.Equal(16_000, retry.Attempt.Sessions[0].ConfirmedTokens);
        Assert.Equal(HomeModelApplicationSessionState.Validating, retry.Attempt.Sessions[1].State);
        Assert.Equal(HomeModelApplicationSessionState.Validating, retry.Attempt.Sessions[2].State);

        var unavailable = HomeModelApplicationEditor.RetryUnresolved(
            retry.Attempt with { Phase = HomeModelApplicationPhase.Succeeded }, Now);
        Assert.False(unavailable.Succeeded);
        Assert.Equal("ApplicationRetryUnavailable", unavailable.Code);
    }

    [Fact]
    public async Task Attempt_history_is_durable_across_store_instances_and_stale_or_invalid_writes_are_refused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-application-{Guid.NewGuid():N}.json");
        try
        {
            var first = HomeModelApplicationEditor.Begin(Request(), Sessions(), Now);
            var repository = new HomeModelApplicationRepository(new FileHomeCoreStateStore(path));
            Assert.NotNull(await repository.AppendAsync("profile-a", "model-key", first.Attempt!, CancellationToken.None));
            var applying = HomeModelApplicationEditor.Advance(first.Attempt!);
            var acknowledged = HomeModelApplicationEditor.Acknowledge(applying.Attempt!, "session-1",
                succeeded: true, confirmedTokens: 16_000);
            var partial = HomeModelApplicationEditor.Complete(acknowledged.Attempt!);
            Assert.NotNull(await repository.AppendAsync("profile-a", "model-key", partial.Attempt!,
                CancellationToken.None));

            var reopened = new HomeModelApplicationRepository(new FileHomeCoreStateStore(path));
            var history = await reopened.ListAsync("profile-a", "model-key", CancellationToken.None);
            Assert.Single(history);
            Assert.Equal(HomeModelApplicationPhase.Partial, history[0].Phase);

            var retry = HomeModelApplicationEditor.RetryUnresolved(partial.Attempt!, Now.AddMinutes(1));
            Assert.NotNull(await reopened.AppendAsync("profile-a", "model-key", retry.Attempt!,
                CancellationToken.None));
            var retried = await reopened.ListAsync("profile-a", "model-key", CancellationToken.None);
            Assert.Equal(2, retried.Count);
            Assert.Equal(2, retried[0].Request.AttemptNumber);
            Assert.Equal(new[] { 2, 1 }, retried.Select(item => item.Request.AttemptNumber));

            var otherProfile = HomeModelApplicationEditor.Begin(
                Request() with { ProfileId = "profile-b" }, Sessions(), Now);
            Assert.Null(await reopened.AppendAsync("profile-a", "model-key", otherProfile.Attempt!,
                CancellationToken.None));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
