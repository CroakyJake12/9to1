using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class OriginalNativeColdProjectCompositionTests
{
    // These regressions exercise the real Home/Files/SQLite input issuer. Callback
    // observation is not native rendering or a productive model/Task claim.
    [FilesDeveloperOriginalDirectorySetupProducerTests.LinuxDirectoryFact]
    public Task Games_initial_project_read_presents_its_exact_pending_request_and_joins_the_actual_callback()
        => WithClosedInput(async rig =>
        {
            var entered = GamesReviewSignal(); var release = GamesReviewSignal();
            var calls = 0; string? requestId = null; AuthenticatedResourceActor? actor = null;
            CancellationToken presentationToken = default;
            try
            {
                var preparation = rig.Source.PrepareOriginalProjectInputWithinSourceAsync(
                    rig.Conversation, rig.Container, rig.Exact.ProjectContext!, body => body(), rig.Retain, rig.Token,
                    (id, current, token) =>
                    {
                        Interlocked.Increment(ref calls); requestId = id; actor = current; presentationToken = token;
                        entered.TrySetResult(); return release.Task;
                    });
                rig.Retain(preparation);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), rig.Token);
                Assert.Equal(1, calls); Assert.NotNull(requestId); Assert.NotNull(actor);
                Assert.True(presentationToken.CanBeCanceled); Assert.False(presentationToken.IsCancellationRequested);
                var snapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token);
                var request = Assert.Single(snapshot.PendingRequests, value => value.RequestId == requestId);
                Assert.Equal(HomeColdProjectReadReconciliation.ReadAction, request.Scope.ActionName);
                Assert.Equal("dev", request.Scope.TargetAppId); Assert.False(request.Scope.IncludesAllObjects);
                Assert.Equal("dev.project.current", Assert.Single(request.Scope.Objects).ObjectType);
                Assert.Equal(actor, request.Impact.ResourceBinding?.OriginalActor);
                Assert.Equal(actor, await rig.Home.Profiles.GetCurrentAsync(rig.Token));
                Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                Assert.Empty(snapshot.Grants); Assert.False(preparation.IsCompleted);

                // An actual Home decision cannot skip the still-owned presenter task.
                var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
                Assert.True((await rig.Home.Permissions.AcknowledgePromptDisplayedAsync(request.RequestId, digest, rig.Token)).Succeeded);
                Assert.True((await rig.Home.Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept,
                    cancellationToken: rig.Token)).Succeeded);
                rig.ApprovedRequestIds.Add(request.RequestId);
                Assert.Equal(requestId, Assert.Single(rig.ApprovedRequestIds));
                Assert.False(preparation.IsCompleted);
                release.TrySetResult();
                var input = await preparation.WaitAsync(TimeSpan.FromSeconds(10), rig.Token);
                Assert.Same(rig.Conversation, input.OriginalConversation);
                Assert.Same(rig.Container, input.OriginalContainer);
                Assert.Same(preparation, input.OriginalPreparation);
                Assert.True(rig.Source.IsIssuedOriginalProjectInput(input));
                Assert.Equal(actor, input.OriginalIdentity.OriginalHomeResourceActor);
                Assert.Equal(1, calls);
            }
            finally { release.TrySetResult(); }
        });

    [FilesDeveloperOriginalDirectorySetupProducerTests.LinuxDirectoryFact]
    public Task Games_project_read_does_not_present_a_foreign_container_scope()
        => WithClosedInput(async rig =>
        {
            var calls = 0;
            var foreign = rig.Container with { Id = Guid.NewGuid() };
            var preparation = rig.Source.PrepareOriginalProjectInputWithinSourceAsync(
                rig.Conversation, foreign, rig.Exact.ProjectContext!, body => body(), rig.Retain, rig.Token,
                (_, _, _) => { Interlocked.Increment(ref calls); return Task.CompletedTask; });
            rig.Retain(preparation);
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => preparation);
            rig.KeepExpected(preparation, failure);
            Assert.True(preparation.IsFaulted); Assert.Equal(0, calls);
            var snapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token);
            Assert.DoesNotContain(snapshot.PendingRequests,
                request => request.Scope.ActionName == HomeColdProjectReadReconciliation.ReadAction);
            Assert.Empty(snapshot.Grants);
        });

    [FilesDeveloperOriginalDirectorySetupProducerTests.LinuxDirectoryFact]
    public Task Games_retired_project_source_cannot_publish_a_new_review()
        => WithClosedInput(async rig =>
        {
            var calls = 0;
            rig.Source.RequestOriginalRetirement();
            Assert.Throws<ObjectDisposedException>(() =>
            {
                _ = rig.Source.PrepareOriginalProjectInputWithinSourceAsync(
                    rig.Conversation, rig.Container, rig.Exact.ProjectContext!, body => body(), rig.Retain, rig.Token,
                    (_, _, _) => { Interlocked.Increment(ref calls); return Task.CompletedTask; });
            });
            Assert.Equal(0, calls);
            var snapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token);
            Assert.DoesNotContain(snapshot.PendingRequests,
                request => request.Scope.ActionName == HomeColdProjectReadReconciliation.ReadAction);
            Assert.Empty(snapshot.Grants);
        });

    [FilesDeveloperOriginalDirectorySetupProducerTests.LinuxDirectoryFact]
    public Task Games_retirement_cancels_the_presenter_token_and_joins_its_already_acquired_task()
        => WithClosedInput(async rig =>
        {
            var entered = GamesReviewSignal(); var release = GamesReviewSignal(); var cancelled = GamesReviewSignal();
            CancellationTokenRegistration observedStop = default;
            var calls = 0;
            try
            {
                var preparation = rig.Source.PrepareOriginalProjectInputWithinSourceAsync(
                    rig.Conversation, rig.Container, rig.Exact.ProjectContext!, body => body(), rig.Retain, rig.Token,
                    (_, _, token) =>
                    {
                        Interlocked.Increment(ref calls);
                        observedStop = token.Register(() => cancelled.TrySetResult());
                        entered.TrySetResult(); return release.Task;
                    });
                rig.Retain(preparation);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), rig.Token);
                rig.Source.RequestOriginalRetirement();
                var close = rig.Source.CloseAndDrainOriginalAsync(); rig.Retain(close);
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), rig.Token);
                Assert.False(release.Task.IsCompleted); Assert.False(preparation.IsCompleted); Assert.False(close.IsCompleted);
                release.TrySetResult();
                var failure = await Assert.ThrowsAnyAsync<Exception>(() => preparation);
                rig.KeepExpected(preparation, failure);
                var retirement = await Assert.ThrowsAnyAsync<Exception>(() => close);
                rig.KeepExpected(close, retirement);
                Assert.Equal(1, calls);
                Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).Grants);
            }
            finally
            {
                release.TrySetResult();
                // The enclosing real rig independently joins every retained driver.
                // Never leave its held callback blocking that cleanup after an assertion.
                observedStop.Dispose();
            }
        });

    [FilesDeveloperOriginalDirectorySetupProducerTests.LinuxDirectoryFact]
    public Task Games_presenter_scope_failure_retains_the_exact_raw_task_before_refusing_input()
        => WithClosedInput(async rig =>
        {
            var entered = GamesReviewSignal(); var release = GamesReviewSignal();
            var injected = new InvalidOperationException("Fixture caller retired after actual presenter acquisition.");
            var failed = 0;
            void Scope(Action body)
            {
                body();
                if (entered.Task.IsCompleted && Interlocked.CompareExchange(ref failed, 1, 0) == 0)
                    throw injected;
            }
            try
            {
                var preparation = rig.Source.PrepareOriginalProjectInputWithinSourceAsync(
                    rig.Conversation, rig.Container, rig.Exact.ProjectContext!, Scope, rig.Retain, rig.Token,
                    (_, _, _) => { entered.TrySetResult(); return release.Task; });
                rig.Retain(preparation);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), rig.Token);
                Assert.False(preparation.IsCompleted);
                release.TrySetResult();
                var failure = await Assert.ThrowsAnyAsync<Exception>(() => preparation);
                rig.KeepExpected(preparation, failure);
                Assert.Contains(ClosedInputLeaves(preparation.Exception ?? failure), cause => ReferenceEquals(cause, injected));
                Assert.True(preparation.IsFaulted); Assert.False(preparation.IsCanceled);
                Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).Grants);
            }
            finally { release.TrySetResult(); }
        });

    private static TaskCompletionSource GamesReviewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
