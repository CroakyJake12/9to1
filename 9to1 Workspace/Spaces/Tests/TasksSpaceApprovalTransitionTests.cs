using Haven.Core;
using HavenOS.Apps.Spaces.Tasks;
using Xunit;

namespace HavenOS.Apps.Spaces.Tests;

public sealed class TasksSpaceApprovalTransitionTests
{
    private static readonly DateTimeOffset Created = DateTimeOffset.Parse("2026-11-25T12:00:00Z");
    private static readonly DateTimeOffset Requested = Created.AddMinutes(1);
    private static readonly DateTimeOffset Decided = Requested.AddMinutes(1);

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void Unknown_decision_does_not_settle_pending_approval(int rawDecision)
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);

        Assert.Throws<ArgumentOutOfRangeException>(() => TasksSpaceStateMachine.ApplyApprovalOutcome(
            waiting, new(approval.Id, (TasksApprovalDecision)rawDecision, "unknown", Decided), Decided));

        Assert.Equal(TasksAgentJobState.WaitingForApproval, waiting.State);
        Assert.Equal(Requested, waiting.UpdatedAt);
        Assert.Same(approval, Assert.Single(waiting.Approvals));
        Assert.Equal(TasksApprovalState.Pending, approval.State);
        Assert.Null(approval.DecidedAt);
        Assert.Null(approval.DecisionReason);
    }

    [Theory]
    [InlineData(TasksApprovalDecision.Approve, TasksAgentJobState.Running, TasksApprovalState.Approved)]
    [InlineData(TasksApprovalDecision.Deny, TasksAgentJobState.Blocked, TasksApprovalState.Denied)]
    public void Explicit_decision_settles_exact_approval_once(
        TasksApprovalDecision decision, TasksAgentJobState expectedJob, TasksApprovalState expectedApproval)
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);
        var outcome = new TasksApprovalOutcome(approval.Id, decision, "observed decision", Decided);

        var settled = TasksSpaceStateMachine.ApplyApprovalOutcome(waiting, outcome, Decided);

        Assert.Equal(waiting.Id, settled.Id);
        Assert.Equal(waiting.RuntimeRunId, settled.RuntimeRunId);
        Assert.Equal(expectedJob, settled.State);
        var actual = Assert.Single(settled.Approvals);
        Assert.Equal(approval.Id, actual.Id);
        Assert.Equal(approval.JobId, actual.JobId);
        Assert.Equal(expectedApproval, actual.State);
        Assert.Equal(Decided, actual.DecidedAt);
        Assert.Equal("observed decision", actual.DecisionReason);
        Assert.Throws<InvalidOperationException>(() =>
            TasksSpaceStateMachine.ApplyApprovalOutcome(settled, outcome, Decided));
    }

    [Fact]
    public void ExpireApproval_transitions_pending_approval_to_expired_and_job_to_blocked()
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);

        var expired = TasksSpaceStateMachine.ExpireApproval(waiting, approval.Id, "Timed out waiting for approval", Decided);

        Assert.Equal(waiting.Id, expired.Id);
        Assert.Equal(TasksAgentJobState.Blocked, expired.State);
        Assert.Equal("Blocked because approval expired", expired.ProgressLabel);
        Assert.Equal(Decided, expired.UpdatedAt);
        var actual = Assert.Single(expired.Approvals);
        Assert.Equal(approval.Id, actual.Id);
        Assert.Equal(TasksApprovalState.Expired, actual.State);
        Assert.Equal(Decided, actual.DecidedAt);
        Assert.Equal("Timed out waiting for approval", actual.DecisionReason);
    }

    [Fact]
    public void ExpireApproval_leaves_other_approvals_unchanged()
    {
        var running = new TasksAgentJob(Guid.NewGuid(), Guid.NewGuid(), "Agent", "Work",
            TasksAgentJobState.Running, 10, "Running", [], [], Guid.NewGuid(), null,
            Created, Created, null);
        var approval1 = new TasksApproval(Guid.NewGuid(), running.Id, "files.write", "Write a file",
            CapabilityRiskClass.Consequential, TasksApprovalState.Pending, Requested, null, null);
        var approval2 = new TasksApproval(Guid.NewGuid(), running.Id, "net.access", "Network access",
            CapabilityRiskClass.Consequential, TasksApprovalState.Pending, Requested, null, null);
        var waiting = running with { Approvals = [approval1, approval2], State = TasksAgentJobState.WaitingForApproval };

        var expired = TasksSpaceStateMachine.ExpireApproval(waiting, approval1.Id, "Timed out", Decided);

        Assert.Equal(TasksAgentJobState.Blocked, expired.State);
        Assert.Equal(2, expired.Approvals.Count);
        var first = expired.Approvals.First(a => a.Id == approval1.Id);
        Assert.Equal(TasksApprovalState.Expired, first.State);
        Assert.Equal(Decided, first.DecidedAt);
        var second = expired.Approvals.First(a => a.Id == approval2.Id);
        Assert.Equal(TasksApprovalState.Pending, second.State);
        Assert.Null(second.DecidedAt);
        Assert.Null(second.DecisionReason);
    }

    [Fact]
    public void ExpireApproval_rejects_non_waiting_for_approval_job()
    {
        var running = new TasksAgentJob(Guid.NewGuid(), Guid.NewGuid(), "Agent", "Work",
            TasksAgentJobState.Running, 10, "Running", [], [], Guid.NewGuid(), null,
            Created, Created, null);

        Assert.Throws<InvalidOperationException>(() =>
            TasksSpaceStateMachine.ExpireApproval(running, Guid.NewGuid(), "reason", Decided));
    }

    [Fact]
    public void ExpireApproval_throws_key_not_found_for_missing_approval()
    {
        var waiting = WaitingJob();

        Assert.Throws<KeyNotFoundException>(() =>
            TasksSpaceStateMachine.ExpireApproval(waiting, Guid.NewGuid(), "reason", Decided));
    }

    [Fact]
    public void ExpireApproval_throws_invalid_operation_for_non_pending_approval()
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);
        var outcome = new TasksApprovalOutcome(approval.Id, TasksApprovalDecision.Approve, "approved", Decided);
        var settled = TasksSpaceStateMachine.ApplyApprovalOutcome(waiting, outcome, Decided);

        Assert.Throws<InvalidOperationException>(() =>
            TasksSpaceStateMachine.ExpireApproval(settled, approval.Id, "reason", Decided));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ExpireApproval_rejects_blank_reason(string? reason)
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);

        Assert.Throws<ArgumentException>(() =>
            TasksSpaceStateMachine.ExpireApproval(waiting, approval.Id, reason!, Decided));
    }

    [Fact]
    public void Cancel_settles_pending_approvals_as_expired()
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);

        var cancelled = TasksSpaceStateMachine.Cancel(waiting, Decided);

        Assert.Equal(TasksAgentJobState.Cancelled, cancelled.State);
        Assert.Equal(Decided, cancelled.UpdatedAt);
        Assert.Equal(Decided, cancelled.CompletedAt);
        var actual = Assert.Single(cancelled.Approvals);
        Assert.Equal(approval.Id, actual.Id);
        Assert.Equal(TasksApprovalState.Expired, actual.State);
        Assert.Equal(Decided, actual.DecidedAt);
        Assert.Equal("Job cancelled before approval was decided.", actual.DecisionReason);
    }

    [Fact]
    public void Fail_settles_pending_approvals_as_expired()
    {
        var waiting = WaitingJob();
        var approval = Assert.Single(waiting.Approvals);

        var failed = TasksSpaceStateMachine.Fail(waiting, "Something went wrong", Decided);

        Assert.Equal(TasksAgentJobState.Failed, failed.State);
        Assert.Equal(Decided, failed.UpdatedAt);
        Assert.Equal(Decided, failed.CompletedAt);
        var actual = Assert.Single(failed.Approvals);
        Assert.Equal(approval.Id, actual.Id);
        Assert.Equal(TasksApprovalState.Expired, actual.State);
        Assert.Equal(Decided, actual.DecidedAt);
        Assert.Equal("Job failed before approval was decided.", actual.DecisionReason);
    }

    [Fact]
    public void Cancel_preserves_already_decided_approvals()
    {
        var running = new TasksAgentJob(Guid.NewGuid(), Guid.NewGuid(), "Agent", "Work",
            TasksAgentJobState.Running, 10, "Running", [], [], Guid.NewGuid(), null,
            Created, Created, null);
        var pendingApproval = new TasksApproval(Guid.NewGuid(), running.Id, "files.write", "Write a file",
            CapabilityRiskClass.Consequential, TasksApprovalState.Pending, Requested, null, null);
        var approvedApproval = new TasksApproval(Guid.NewGuid(), running.Id, "net.access", "Network access",
            CapabilityRiskClass.Consequential, TasksApprovalState.Approved, Requested, Requested.AddMinutes(1), "Approved by user");
        var deniedApproval = new TasksApproval(Guid.NewGuid(), running.Id, "shell.exec", "Shell access",
            CapabilityRiskClass.Consequential, TasksApprovalState.Denied, Requested, Requested.AddMinutes(1), "Denied by user");
        var waiting = running with { Approvals = [pendingApproval, approvedApproval, deniedApproval], State = TasksAgentJobState.WaitingForApproval };

        var cancelled = TasksSpaceStateMachine.Cancel(waiting, Decided);

        Assert.Equal(TasksAgentJobState.Cancelled, cancelled.State);
        Assert.Equal(3, cancelled.Approvals.Count);
        var pending = cancelled.Approvals.First(a => a.Id == pendingApproval.Id);
        Assert.Equal(TasksApprovalState.Expired, pending.State);
        Assert.Equal(Decided, pending.DecidedAt);
        Assert.Equal("Job cancelled before approval was decided.", pending.DecisionReason);
        var approved = cancelled.Approvals.First(a => a.Id == approvedApproval.Id);
        Assert.Equal(TasksApprovalState.Approved, approved.State);
        Assert.Equal(Requested.AddMinutes(1), approved.DecidedAt);
        Assert.Equal("Approved by user", approved.DecisionReason);
        var denied = cancelled.Approvals.First(a => a.Id == deniedApproval.Id);
        Assert.Equal(TasksApprovalState.Denied, denied.State);
        Assert.Equal(Requested.AddMinutes(1), denied.DecidedAt);
        Assert.Equal("Denied by user", denied.DecisionReason);
    }

    [Fact]
    public void Fail_preserves_already_decided_approvals()
    {
        var running = new TasksAgentJob(Guid.NewGuid(), Guid.NewGuid(), "Agent", "Work",
            TasksAgentJobState.Running, 10, "Running", [], [], Guid.NewGuid(), null,
            Created, Created, null);
        var pendingApproval = new TasksApproval(Guid.NewGuid(), running.Id, "files.write", "Write a file",
            CapabilityRiskClass.Consequential, TasksApprovalState.Pending, Requested, null, null);
        var approvedApproval = new TasksApproval(Guid.NewGuid(), running.Id, "net.access", "Network access",
            CapabilityRiskClass.Consequential, TasksApprovalState.Approved, Requested, Requested.AddMinutes(1), "Approved by user");
        var deniedApproval = new TasksApproval(Guid.NewGuid(), running.Id, "shell.exec", "Shell access",
            CapabilityRiskClass.Consequential, TasksApprovalState.Denied, Requested, Requested.AddMinutes(1), "Denied by user");
        var waiting = running with { Approvals = [pendingApproval, approvedApproval, deniedApproval], State = TasksAgentJobState.WaitingForApproval };

        var failed = TasksSpaceStateMachine.Fail(waiting, "Something went wrong", Decided);

        Assert.Equal(TasksAgentJobState.Failed, failed.State);
        Assert.Equal(3, failed.Approvals.Count);
        var pending = failed.Approvals.First(a => a.Id == pendingApproval.Id);
        Assert.Equal(TasksApprovalState.Expired, pending.State);
        Assert.Equal(Decided, pending.DecidedAt);
        Assert.Equal("Job failed before approval was decided.", pending.DecisionReason);
        var approved = failed.Approvals.First(a => a.Id == approvedApproval.Id);
        Assert.Equal(TasksApprovalState.Approved, approved.State);
        Assert.Equal(Requested.AddMinutes(1), approved.DecidedAt);
        Assert.Equal("Approved by user", approved.DecisionReason);
        var denied = failed.Approvals.First(a => a.Id == deniedApproval.Id);
        Assert.Equal(TasksApprovalState.Denied, denied.State);
        Assert.Equal(Requested.AddMinutes(1), denied.DecidedAt);
        Assert.Equal("Denied by user", denied.DecisionReason);
    }

    [Fact]
    public void Cancel_leaves_no_dangling_pending_approvals()
    {
        var waiting = WaitingJob();

        var cancelled = TasksSpaceStateMachine.Cancel(waiting, Decided);

        Assert.All(cancelled.Approvals, a => Assert.NotEqual(TasksApprovalState.Pending, a.State));
    }

    [Fact]
    public void Fail_leaves_no_dangling_pending_approvals()
    {
        var waiting = WaitingJob();

        var failed = TasksSpaceStateMachine.Fail(waiting, "Something went wrong", Decided);

        Assert.All(failed.Approvals, a => Assert.NotEqual(TasksApprovalState.Pending, a.State));
    }

    private static TasksAgentJob WaitingJob()
    {
        var running = new TasksAgentJob(Guid.NewGuid(), Guid.NewGuid(), "Agent", "Work",
            TasksAgentJobState.Running, 10, "Running", [], [], Guid.NewGuid(), null,
            Created, Created, null);
        var approval = new TasksApproval(Guid.NewGuid(), running.Id, "files.write", "Write a file",
            CapabilityRiskClass.Consequential, TasksApprovalState.Pending, Requested, null, null);
        return TasksSpaceStateMachine.RequestApproval(running, approval, Requested);
    }
}
