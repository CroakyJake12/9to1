using HavenOS.Apps.Dev;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>ED-BUILD-LIVE-001..003 first slice: coalesced guarded build intent, stable revision ordering, current diagnostics, failure preserving
/// the last valid preview, manual/paused behaviour and concurrent-build prevention. No process execution is performed by the coordinator.</summary>
public sealed class DeveloperLiveReloadCoordinatorTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Root = Guid.NewGuid();

    private static DeveloperLiveReloadConfiguration Config(int threshold = 3) => new(Project, "target-1", "local", "dotnet-sdk", "cui-adapter", Root, threshold, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(2));
    private static DeveloperLiveReloadChange Change(long revision, int units = 1) => new(revision, units);

    [Fact]
    public void BelowThresholdQueuesWithoutBuilding()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 3));
        var intent = coordinator.RecordChange(Change(1));
        Assert.Equal(DeveloperLiveReloadDecision.Queued, intent.Decision);
        Assert.Equal(DeveloperLiveReloadStatus.Queued, coordinator.Status);
    }

    [Fact]
    public void CrossingThresholdCoalescesIntoOneBuildOfNewestRevision()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 3));
        coordinator.RecordChange(Change(1));
        coordinator.RecordChange(Change(2));
        var intent = coordinator.RecordChange(Change(4, units: 1)); // threshold reached at revision 4

        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, intent.Decision);
        Assert.Equal(4, intent.BuildRevision);
        Assert.Equal(4, coordinator.BuildingRevision);
    }

    [Fact]
    public void ConcurrentBuildIsPreventedAndCoalesces()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, coordinator.RecordChange(Change(1)).Decision);
        // A second change while a build is in flight must not start another build; it coalesces.
        var second = coordinator.RecordChange(Change(2));
        Assert.Equal(DeveloperLiveReloadDecision.Queued, second.Decision);
        Assert.Equal(1, coordinator.BuildingRevision); // still building revision 1's slot until result applied
        Assert.Equal(2, coordinator.PendingRevision);
        Assert.Equal(DeveloperLiveReloadStatus.Compiling, coordinator.Status);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void StaleResultNeverOverwritesNewerState()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.RecordChange(Change(5)); // building revision 5
        // A late result for an older revision is ignored.
        coordinator.ApplyBuildResult(new DeveloperBuildResult(4, true, []));
        Assert.Equal(5, coordinator.BuildingRevision);
        Assert.Null(coordinator.LastRunningRevision);

        coordinator.ApplyBuildResult(new DeveloperBuildResult(5, true, []));
        Assert.Equal(5, coordinator.LastRunningRevision);
    }

    [Fact]
    public void FailurePreservesLastValidPreviewAndMarksStale()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.RecordChange(Change(1));
        coordinator.ApplyBuildResult(new DeveloperBuildResult(1, true, []));
        Assert.Equal(DeveloperLiveReloadStatus.Running, coordinator.Status);

        // A newer authored change then a failing build keeps the last valid preview and marks it stale.
        coordinator.RecordChange(Change(2));
        coordinator.ApplyBuildResult(new DeveloperBuildResult(2, false, [new DeveloperDiagnostic("cui", "error", "bad", "CS0001", null, null, 3, 1, 3, 9)]));

        Assert.Equal(DeveloperLiveReloadStatus.Failed, coordinator.Status);
        Assert.NotNull(coordinator.LastValidPreview);
        Assert.Equal(1, coordinator.LastValidPreview!.SourceRevision);
        Assert.True(coordinator.IsPreviewStale);
    }

    [Fact]
    public void ManualModeWaitsForExplicitBuild()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.SetMode(DeveloperLiveReloadMode.Manual);
        Assert.Equal(DeveloperLiveReloadDecision.Queued, coordinator.RecordChange(Change(1)).Decision);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));

        var build = coordinator.BuildNow();
        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, build.Decision);
        Assert.Equal(1, build.BuildRevision);
    }

    [Fact]
    public void PausedModeQueuesWithoutBuilding()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.SetMode(DeveloperLiveReloadMode.Paused);
        Assert.Equal(DeveloperLiveReloadDecision.Paused, coordinator.RecordChange(Change(1)).Decision);
        Assert.Equal(DeveloperLiveReloadStatus.Paused, coordinator.Status);
        Assert.Equal(DeveloperLiveReloadDecision.Paused, coordinator.BuildNow().Decision);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
        Assert.Null(coordinator.BuildingRevision);
    }

    [Fact]
    public void CancellationRetainsLastValidPreview()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.RecordChange(Change(1));
        coordinator.ApplyBuildResult(new DeveloperBuildResult(1, true, []));
        coordinator.RecordChange(Change(2)); // building revision 2
        coordinator.CancelBuild();

        Assert.Null(coordinator.BuildingRevision);
        Assert.Equal(DeveloperLiveReloadStatus.Queued, coordinator.Status);
        Assert.Equal(2, coordinator.PendingRevision);
        Assert.True(coordinator.AutomaticRetryBlocked);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
        Assert.Equal(1, coordinator.LastValidPreview!.SourceRevision);
        Assert.Equal(2, coordinator.BuildNow().BuildRevision);
    }

    [Fact]
    public void DebounceAndMaximumWaitGateTheBuild()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(new DeveloperLiveReloadConfiguration(Project, "t", "local", "sdk", "a", Root, 100, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1)));
        // Below threshold; nothing to build yet.
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5)));
        coordinator.RecordChange(Change(1));
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(50))); // within debounce
        Assert.True(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(250))); // debounce elapsed
        // Continuous editing can keep the quiet interval short, but must not reset the pending batch's maximum age.
        coordinator.RecordChange(Change(2));
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(999)));
        Assert.True(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void OlderOrEqualRevisionIsSuperseded()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        coordinator.RecordChange(Change(3));
        Assert.Equal(DeveloperLiveReloadDecision.Superseded, coordinator.RecordChange(Change(2)).Decision);
    }

    [Fact]
    public void InvalidConfigurationAndChangeAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => new DeveloperLiveReloadConfiguration(Guid.Empty, "t", "local", "sdk", "a", Root, 1, TimeSpan.Zero, TimeSpan.Zero).Capture());
        Assert.Throws<InvalidDataException>(() => new DeveloperLiveReloadConfiguration(Project, "t", "local", "sdk", "a", Root, 0, TimeSpan.Zero, TimeSpan.Zero).Capture());
        Assert.Throws<InvalidDataException>(() => new DeveloperLiveReloadChange(0, 1).Capture());
    }

    [Fact]
    public void CompletedRevisionCannotBeBuiltAgainWithoutNewSource()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var build = coordinator.RecordChange(Change(1));
        coordinator.ApplyBuildResult(build.AttemptId!.Value, new DeveloperBuildResult(1, true, []));

        Assert.Null(coordinator.PendingRevision);
        Assert.Null(coordinator.BuildingAttemptId);
        Assert.Equal(DeveloperLiveReloadDecision.Idle, coordinator.BuildNow().Decision);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
        Assert.Equal(DeveloperLiveReloadStatus.Running, coordinator.Status);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void OnlyTheExactInFlightRevisionCanComplete(long reportedRevision)
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var build = coordinator.RecordChange(Change(5));

        // The legacy completion remains exact-revision scoped as well as the production attempt overload.
        coordinator.ApplyBuildResult(new DeveloperBuildResult(reportedRevision, true, []));
        coordinator.ApplyBuildResult(build.AttemptId!.Value, new DeveloperBuildResult(reportedRevision, false, []));

        Assert.Equal(5, coordinator.BuildingRevision);
        Assert.Equal(build.AttemptId, coordinator.BuildingAttemptId);
        Assert.Equal(DeveloperLiveReloadStatus.Compiling, coordinator.Status);
        Assert.Null(coordinator.LastValidPreview);
        Assert.Null(coordinator.LastBuildResult);
    }

    [Fact]
    public void CancelledSameRevisionCompletionCannotSettleItsRetry()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var cancelled = coordinator.RecordChange(Change(1));
        coordinator.CancelBuild(cancelled.AttemptId!.Value);
        var retry = coordinator.BuildNow();
        Assert.NotEqual(cancelled.AttemptId, retry.AttemptId);

        coordinator.ApplyBuildResult(cancelled.AttemptId!.Value, new DeveloperBuildResult(1, true, []));
        coordinator.CancelBuild(cancelled.AttemptId!.Value);
        Assert.Equal(retry.AttemptId, coordinator.BuildingAttemptId);
        Assert.Null(coordinator.LastValidPreview);

        coordinator.ApplyBuildResult(retry.AttemptId!.Value, new DeveloperBuildResult(1, true, []));
        Assert.Equal(1, coordinator.LastRunningRevision);
        Assert.Null(coordinator.BuildingRevision);
    }

    [Fact]
    public void FailedRevisionWaitsForExplicitRetryAndRetainsItsDiagnostics()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var failed = coordinator.RecordChange(Change(1));
        var diagnostic = new DeveloperDiagnostic("cui", "error", "bad", "CS0001", null, null, 3, 1, 3, 9);
        coordinator.ApplyBuildResult(failed.AttemptId!.Value, new DeveloperBuildResult(1, false, [diagnostic]));

        Assert.Equal(1, coordinator.PendingRevision);
        Assert.True(coordinator.AutomaticRetryBlocked);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromDays(1), TimeSpan.FromDays(1)));
        Assert.Equal(diagnostic, Assert.Single(coordinator.LastBuildResult!.Diagnostics));
        coordinator.SetMode(DeveloperLiveReloadMode.Manual);
        coordinator.SetMode(DeveloperLiveReloadMode.Automatic);
        Assert.Equal(DeveloperLiveReloadStatus.Failed, coordinator.Status);
        Assert.True(coordinator.AutomaticRetryBlocked);

        var retry = coordinator.BuildNow();
        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, retry.Decision);
        Assert.False(coordinator.AutomaticRetryBlocked);
        Assert.NotEqual(failed.AttemptId, retry.AttemptId);
        coordinator.ApplyBuildResult(failed.AttemptId!.Value, new DeveloperBuildResult(1, true, []));
        Assert.Equal(retry.AttemptId, coordinator.BuildingAttemptId);
        coordinator.ApplyBuildResult(retry.AttemptId!.Value, new DeveloperBuildResult(1, true, []));
        Assert.Equal(DeveloperLiveReloadStatus.Running, coordinator.Status);
    }

    [Fact]
    public void FreshSourceAfterFailureCanBuildAutomatically()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var failed = coordinator.RecordChange(Change(1));
        coordinator.ApplyBuildResult(failed.AttemptId!.Value, new DeveloperBuildResult(1, false, []));

        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, coordinator.RecordChange(Change(2)).Decision);
        Assert.Equal(2, coordinator.BuildingRevision);
        Assert.False(coordinator.AutomaticRetryBlocked);
    }

    [Fact]
    public void FailureDoesNotDiscardANewerPendingSource()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var first = coordinator.RecordChange(Change(1));
        coordinator.RecordChange(Change(2, units: 0));
        coordinator.ApplyBuildResult(first.AttemptId!.Value, new DeveloperBuildResult(1, false, []));

        Assert.Equal(2, coordinator.PendingRevision);
        Assert.False(coordinator.AutomaticRetryBlocked);
        Assert.Equal(DeveloperLiveReloadStatus.Queued, coordinator.Status);
        Assert.True(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250)));
        Assert.Equal(2, coordinator.BuildNow().BuildRevision);
    }

    [Fact]
    public void CancellationDoesNotAutomaticallyRestartAlreadyQueuedSource()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var first = coordinator.RecordChange(Change(1));
        coordinator.RecordChange(Change(2));
        coordinator.CancelBuild(first.AttemptId!.Value);

        Assert.Equal(2, coordinator.PendingRevision);
        Assert.True(coordinator.AutomaticRetryBlocked);
        Assert.False(coordinator.ShouldBuildNow(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
        // A new source event deliberately releases the stopped batch's automatic hold.
        Assert.Equal(DeveloperLiveReloadDecision.BuildNow, coordinator.RecordChange(Change(3)).Decision);
        Assert.Equal(3, coordinator.BuildingRevision);
    }

    [Fact]
    public void ZeroUnitRevisionStillBuildsAndSurvivesAnOlderCompletion()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var first = coordinator.RecordChange(Change(1));
        coordinator.RecordChange(Change(2, units: 0));
        coordinator.ApplyBuildResult(first.AttemptId!.Value, new DeveloperBuildResult(1, true, []));

        Assert.Equal(2, coordinator.PendingRevision);
        Assert.Equal(DeveloperLiveReloadStatus.Queued, coordinator.Status);
        Assert.True(coordinator.IsPreviewStale);
        Assert.True(coordinator.ShouldBuildNow(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250)));
        var next = coordinator.BuildNow();
        Assert.Equal(2, next.BuildRevision);
        coordinator.ApplyBuildResult(next.AttemptId!.Value, new DeveloperBuildResult(2, true, []));
        Assert.False(coordinator.IsPreviewStale);
        Assert.Null(coordinator.PendingRevision);
    }

    [Fact]
    public void ModeChangesPreserveActualInFlightAndCompletedState()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: 1));
        var build = coordinator.RecordChange(Change(1));
        coordinator.SetMode(DeveloperLiveReloadMode.Manual);
        Assert.Equal(DeveloperLiveReloadStatus.Compiling, coordinator.Status);
        coordinator.SetMode(DeveloperLiveReloadMode.Paused);
        Assert.Equal(DeveloperLiveReloadStatus.Compiling, coordinator.Status);
        Assert.Equal(build.AttemptId, coordinator.BuildingAttemptId);

        coordinator.ApplyBuildResult(build.AttemptId!.Value, new DeveloperBuildResult(1, true, []));
        Assert.Equal(DeveloperLiveReloadStatus.Paused, coordinator.Status);
        coordinator.SetMode(DeveloperLiveReloadMode.Automatic);
        Assert.Equal(DeveloperLiveReloadStatus.Running, coordinator.Status);
        Assert.Equal(DeveloperLiveReloadDecision.Idle, coordinator.BuildNow().Decision);
    }

    [Fact]
    public void LargeEditCountsSaturateWithoutOverflowAndResumeAtThreshold()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config(threshold: int.MaxValue));
        coordinator.SetMode(DeveloperLiveReloadMode.Manual);
        coordinator.RecordChange(Change(1, int.MaxValue - 1));
        coordinator.RecordChange(Change(2, 10));
        coordinator.RecordChange(Change(3, int.MaxValue));
        coordinator.SetMode(DeveloperLiveReloadMode.Automatic);

        Assert.True(coordinator.ShouldBuildNow(TimeSpan.Zero, TimeSpan.Zero));
        Assert.Equal(3, coordinator.BuildNow().BuildRevision);
    }

    [Fact]
    public void InvalidModeAndClockAgesAreRejectedWithoutChangingState()
    {
        var coordinator = new DeveloperLiveReloadCoordinator(Config());
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.SetMode((DeveloperLiveReloadMode)99));
        Assert.Equal(DeveloperLiveReloadMode.Automatic, coordinator.Mode);
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.ShouldBuildNow(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.ShouldBuildNow(TimeSpan.Zero, TimeSpan.FromTicks(-1)));
        Assert.Equal(DeveloperLiveReloadStatus.Watching, coordinator.Status);
    }
}
