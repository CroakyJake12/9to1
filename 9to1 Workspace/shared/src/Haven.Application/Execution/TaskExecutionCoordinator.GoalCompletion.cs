using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    public Task<TaskExecutionSnapshot> VerifyGoalCompletionAsync(
        Guid taskId, string completionEvidence, CancellationToken cancellationToken) =>
        VerifyGoalCompletionAsync(taskId, completionEvidence, hasRemainingRequiredWork: false, cancellationToken);

    public Task<TaskExecutionSnapshot> VerifyGoalCompletionAsync(
        Guid taskId, string completionEvidence, bool hasRemainingRequiredWork, CancellationToken cancellationToken) =>
        VerifyGoalCompletionCoreAsync(taskId, completionEvidence, hasRemainingRequiredWork, cancellationToken);

    public Task<TaskExecutionSnapshot> VerifyCompletionAsync(
        Guid taskId, string completionEvidence, CancellationToken cancellationToken) =>
        VerifyGoalCompletionCoreAsync(taskId, completionEvidence, false, cancellationToken);

    public Task<TaskExecutionSnapshot> CompleteGoalAsync(
        Guid taskId, string completionEvidence, CancellationToken cancellationToken) =>
        VerifyGoalCompletionCoreAsync(taskId, completionEvidence, false, cancellationToken);

    public Task<TaskExecutionSnapshot> CompleteGoalVerifiedAsync(
        Guid taskId, string completionEvidence, CancellationToken cancellationToken) =>
        VerifyGoalCompletionCoreAsync(taskId, completionEvidence, false, cancellationToken);

    private async Task<TaskExecutionSnapshot> VerifyGoalCompletionCoreAsync(
        Guid taskId, string completionEvidence, bool hasRemainingRequiredWork, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(completionEvidence))
            throw new ArgumentException("Completion evidence is required.", nameof(completionEvidence));
        if (hasRemainingRequiredWork)
            throw new InvalidOperationException("Remaining required future work prevents verified Goal completion.");

        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:goal:verify-completion", cancellationToken).ConfigureAwait(false);
        if (snapshot.State is TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed)
            throw new InvalidOperationException("A cancelled or failed Goal cannot be verified as complete.");
        if (snapshot.State == TaskExecutionLifecycle.Completed && !string.IsNullOrWhiteSpace(snapshot.GoalCompletionEvidence))
            return snapshot;

        var updated = snapshot with
        {
            State = TaskExecutionLifecycle.Completed,
            GoalCompletionEvidence = completionEvidence.Trim(),
            UpdatedAt = _time.GetUtcNow()
        };
        return await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    public Task<TaskExecutionSnapshot> RequestGoalBlockerReviewAsync(
        Guid taskId, string workingAgent, string reviewerAgent, string blocker, string attemptedApproaches,
        GoalBlockerReviewFinding finding, string? reviewerEvidence, CancellationToken cancellationToken) =>
        RequestGoalBlockerReviewCoreAsync(taskId, workingAgent, reviewerAgent, blocker, attemptedApproaches,
            finding, reviewerEvidence, cancellationToken);

    public Task<TaskExecutionSnapshot> RequestIndependentGoalBlockerReviewAsync(
        Guid taskId, string workingAgent, string reviewerAgent, string blocker, string attemptedApproaches,
        GoalBlockerReviewFinding finding, string? reviewerEvidence, CancellationToken cancellationToken) =>
        RequestGoalBlockerReviewCoreAsync(taskId, workingAgent, reviewerAgent, blocker, attemptedApproaches,
            finding, reviewerEvidence, cancellationToken);

    public Task<TaskExecutionSnapshot> RequestIndependentReviewAsync(
        Guid taskId, string workingAgent, string reviewerAgent, string blocker, string attemptedApproaches,
        GoalBlockerReviewFinding finding, string? reviewerEvidence, CancellationToken cancellationToken) =>
        RequestGoalBlockerReviewCoreAsync(taskId, workingAgent, reviewerAgent, blocker, attemptedApproaches,
            finding, reviewerEvidence, cancellationToken);

    private async Task<TaskExecutionSnapshot> RequestGoalBlockerReviewCoreAsync(
        Guid taskId, string workingAgent, string reviewerAgent, string blocker, string attemptedApproaches,
        GoalBlockerReviewFinding finding, string? reviewerEvidence, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workingAgent)) throw new ArgumentException("A working agent is required.", nameof(workingAgent));
        if (string.IsNullOrWhiteSpace(reviewerAgent)) throw new ArgumentException("A reviewer agent is required.", nameof(reviewerAgent));
        if (string.Equals(workingAgent.Trim(), reviewerAgent.Trim(), StringComparison.Ordinal))
            throw new InvalidOperationException("The working agent cannot approve its own incomplete Goal stop.");
        if (string.IsNullOrWhiteSpace(blocker)) throw new ArgumentException("A blocker is required.", nameof(blocker));

        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:goal:blocker-review", cancellationToken).ConfigureAwait(false);
        if (snapshot.State is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled)
            throw new InvalidOperationException("A completed or cancelled Goal cannot request blocker review.");

        var review = new GoalBlockerReview(
            Guid.NewGuid(),
            workingAgent.Trim(),
            reviewerAgent.Trim(),
            blocker.Trim(),
            attemptedApproaches?.Trim() ?? string.Empty,
            finding,
            string.IsNullOrWhiteSpace(reviewerEvidence) ? null : reviewerEvidence.Trim(),
            _time.GetUtcNow(),
            _time.GetUtcNow());

        var state = finding == GoalBlockerReviewFinding.GenuineBlocker
            ? TaskExecutionLifecycle.Blocked
            : TaskExecutionLifecycle.Running;

        var updated = snapshot with
        {
            State = state,
            GoalBlockerReview = review,
            UpdatedAt = _time.GetUtcNow()
        };
        return await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    public Task<TaskExecutionSnapshot> ContinueGoalAsync(Guid taskId, CancellationToken cancellationToken) =>
        ContinueGoalCoreAsync(taskId, cancellationToken);

    public Task<TaskExecutionSnapshot> ResumeGoalAsync(Guid taskId, CancellationToken cancellationToken) =>
        ContinueGoalCoreAsync(taskId, cancellationToken);

    public Task<TaskExecutionSnapshot> ContinueGoalTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        ContinueGoalCoreAsync(taskId, cancellationToken);

    // Goal subagent work uses the existing canonical delegation owner. The mentor/admission
    // authority remains responsible for resource-aware allocation; no fixed worker count is imposed.
    public Task<TaskRunDelegationIntentAcknowledgment> CreateGoalSubagentAsync(
        TaskRunAttemptAdmission parent, string requestKey, string originalRequestDigest, string objective,
        IReadOnlyCollection<string>? requestedPermissionScopes, CancellationToken cancellationToken) =>
        RegisterOriginalDelegationIntentAsync(parent, requestKey, originalRequestDigest, objective,
            requestedPermissionScopes, cancellationToken);

    public Task<TaskRunDelegationIntentAcknowledgment> AllocateGoalSubagentAsync(
        TaskRunAttemptAdmission parent, string requestKey, string originalRequestDigest, string objective,
        IReadOnlyCollection<string>? requestedPermissionScopes, CancellationToken cancellationToken) =>
        RegisterOriginalDelegationIntentAsync(parent, requestKey, originalRequestDigest, objective,
            requestedPermissionScopes, cancellationToken);

    public Task<TaskRunDelegationIntentAcknowledgment> DelegateGoalSubagentAsync(
        TaskRunAttemptAdmission parent, string requestKey, string originalRequestDigest, string objective,
        IReadOnlyCollection<string>? requestedPermissionScopes, CancellationToken cancellationToken) =>
        RegisterOriginalDelegationIntentAsync(parent, requestKey, originalRequestDigest, objective,
            requestedPermissionScopes, cancellationToken);

    private async Task<TaskExecutionSnapshot> ContinueGoalCoreAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var snapshot = await RequireAsync(taskId, cancellationToken).ConfigureAwait(false);
        await ValidateTaskCommandAsync(snapshot, "task:goal:continue", cancellationToken).ConfigureAwait(false);
        if (snapshot.State == TaskExecutionLifecycle.Completed)
            throw new InvalidOperationException("A completed Goal cannot be continued.");
        if (snapshot.GoalBlockerReview?.Finding == GoalBlockerReviewFinding.GenuineBlocker &&
            snapshot.State == TaskExecutionLifecycle.Blocked)
            throw new InvalidOperationException("A genuine independently reviewed blocker must be resolved before continuation.");

        var updated = snapshot.State == TaskExecutionLifecycle.Suspended
            ? snapshot with { State = TaskExecutionLifecycle.Running, UpdatedAt = _time.GetUtcNow() }
            : snapshot with { UpdatedAt = _time.GetUtcNow() };
        return await PersistAsync(updated, cancellationToken).ConfigureAwait(false);
    }
}