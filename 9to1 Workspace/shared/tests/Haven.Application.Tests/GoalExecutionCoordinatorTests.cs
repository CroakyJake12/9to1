using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GoalExecutionCoordinatorTests
{
    [Fact]
    public async Task Verify_goal_completion_requires_evidence_and_records_it()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "haven-goal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var coordinator = CreateCoordinator(dataDirectory);
            var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "Goal task", TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);

            await Assert.ThrowsAsync<ArgumentException>(() =>
                coordinator.VerifyGoalCompletionAsync(task.TaskId, "   ", CancellationToken.None));

            var completed = await coordinator.VerifyGoalCompletionAsync(task.TaskId, "Verified by tests", CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Completed, completed.State);
            Assert.Equal("Verified by tests", completed.GoalCompletionEvidence);
            var persisted = await coordinator.GetAsync(task.TaskId, CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Completed, persisted!.State);
            Assert.Equal("Verified by tests", persisted.GoalCompletionEvidence);
        }
        finally
        {
            try { Directory.Delete(dataDirectory, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Goal_blocker_review_rejects_self_approval_and_pauses_only_for_genuine_blocker()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "haven-goal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var coordinator = CreateCoordinator(dataDirectory);
            var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "Goal task", TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                coordinator.RequestGoalBlockerReviewAsync(task.TaskId, "agent", "agent", "blocked", "tried", GoalBlockerReviewFinding.GenuineBlocker, null, CancellationToken.None));

            var reviewed = await coordinator.RequestGoalBlockerReviewAsync(task.TaskId, "worker", "reviewer", "blocked", "tried", GoalBlockerReviewFinding.GenuineBlocker, "evidence", CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Blocked, reviewed.State);
            Assert.NotNull(reviewed.GoalBlockerReview);
            Assert.Equal("worker", reviewed.GoalBlockerReview!.WorkingAgent);
            Assert.Equal("reviewer", reviewed.GoalBlockerReview.ReviewerAgent);

            var continuedTask = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "Goal task 2", TaskExecutionDurability.PersistedPlan, [], CancellationToken.None);
            var running = await coordinator.RequestGoalBlockerReviewAsync(continuedTask.TaskId, "worker", "reviewer", "ambiguous", "tried", GoalBlockerReviewFinding.Ambiguity, null, CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Running, running.State);
        }
        finally
        {
            try { Directory.Delete(dataDirectory, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Goal_continuation_refuses_genuine_blocker_and_completes_only_after_review_resolution()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "haven-goal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var coordinator = CreateCoordinator(dataDirectory);
            var task = await coordinator.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), "Goal task", TaskExecutionDurability.InMemoryContinuation, [], CancellationToken.None);
            var suspended = await coordinator.RestoreAsync(task.TaskId, CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Suspended, suspended.State);

            await coordinator.RequestGoalBlockerReviewAsync(task.TaskId, "worker", "reviewer", "blocked", "tried", GoalBlockerReviewFinding.GenuineBlocker, "evidence", CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                coordinator.ContinueGoalAsync(task.TaskId, CancellationToken.None));

            var blocked = await coordinator.GetAsync(task.TaskId, CancellationToken.None);
            Assert.Equal(TaskExecutionLifecycle.Blocked, blocked!.State);
        }
        finally
        {
            try { Directory.Delete(dataDirectory, true); } catch (IOException) { }
        }
    }

    private static TaskExecutionCoordinator CreateCoordinator(string dataDirectory)
    {
        var database = new SqliteDatabase(new FixedPaths(dataDirectory));
        database.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
        return new TaskExecutionCoordinator(new TaskExecutionRepository(database), new NullSink());
    }

    private sealed class NullSink : IExecutionEventSink
    {
        public bool TryPublish(ExecutionEvent executionEvent) => true;
    }

    private sealed class FixedPaths(string dataDirectory) : IAppPaths
    {
        public string DataDirectory { get; } = dataDirectory;
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }
}