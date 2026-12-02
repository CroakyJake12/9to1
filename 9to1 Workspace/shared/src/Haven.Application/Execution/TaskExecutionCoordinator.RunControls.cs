using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    private readonly object _runControlGate = new();
    private readonly ConditionalWeakTable<TaskRunInvocationCustody, OriginalRunControls> _originalRunControls = new();
    private sealed class OriginalRunControls
    {
        internal readonly Dictionary<TaskRunOriginalRunControlKind, OriginalRunControl> Requests = [];
    }
    private sealed class OriginalRunControl(TaskRunInvocationCustody original, CanonicalChatProcessProducer producer,
        TaskRunOriginalRunControlKind kind, TaskRunProcessStageCustody stage, Task<TaskRunOriginalRunControlResult> driver)
    {
        internal readonly TaskRunInvocationCustody Original = original;
        internal readonly CanonicalChatProcessProducer Producer = producer;
        internal readonly TaskRunOriginalRunControlKind Kind = kind;
        internal readonly TaskRunProcessStageCustody Stage = stage;
        internal readonly Task<TaskRunOriginalRunControlResult> Driver = driver;
        internal Task? OriginalClose;
        internal Task<TaskExecutionSnapshot>? OriginalCancellationWrite;
    }

    public Task<TaskRunOriginalRunControlAvailability> GetOriginalRunControlAvailabilityAsync(
        Guid taskId, Guid expectedExecutionId, CancellationToken cancellationToken) =>
        StartOriginalProcessStage("observe-original-run-controls", cancellationToken, async token =>
        {
            var stage = RequireOriginalProcessStage();
            var current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
            RequireRun(current, expectedExecutionId);
            if (TryGetOriginalRunControlSource(current) is null
                && await HasOriginalColdRunResumeBoundaryAsync(stage, current, token).ConfigureAwait(false))
                return new TaskRunOriginalRunControlAvailability(OriginalRunControlContext(current), false, false, false)
                { CanResumeColdOriginal = true };
            await ValidateOriginalProcessCommandAsync(current, "task:observe-original-controls", token).ConfigureAwait(false);
            current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
            RequireRun(current, expectedExecutionId);
            await ValidateOriginalProcessCommandAsync(current, "task:observe-original-controls", token).ConfigureAwait(false);
            var live = TryGetOriginalRunControlSource(current);
            var canWithdraw = live is not null && !IsOriginalPassEnding(live) && current.State is not (TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled);
            var canStopQueue = HasPendingOriginalQueuedWork(current);
            var canResumeCold = live is null && await HasOriginalColdRunResumeBoundaryAsync(stage, current, token).ConfigureAwait(false);
            return new TaskRunOriginalRunControlAvailability(OriginalRunControlContext(current), canWithdraw, canWithdraw || canStopQueue,
                live is not null && HasOriginalUnstartedRunResume(live, current))
            {
                CanEndPass = live is not null && HasOriginalEndPassBoundary(live, current, out _),
                CanResumeOriginalToolCheckpoint = live is not null && HasOriginalToolCheckpointRunResume(live, current),
                CanResumeColdOriginal = canResumeCold
            };
        });

    public Task<TaskRunOriginalRunControlResult> PauseOriginalRunAsync(
        Guid taskId, Guid expectedExecutionId, CancellationToken cancellationToken) =>
        StartOriginalRunControl(taskId, expectedExecutionId, TaskRunOriginalRunControlKind.Pause, cancellationToken);

    public Task<TaskRunOriginalRunControlResult> StopOriginalRunAsync(
        Guid taskId, Guid expectedExecutionId, CancellationToken cancellationToken) =>
        StartOriginalRunControl(taskId, expectedExecutionId, TaskRunOriginalRunControlKind.Stop, cancellationToken);

    private Task<TaskRunOriginalRunControlResult> StartOriginalRunControl(Guid taskId, Guid expectedExecutionId,
        TaskRunOriginalRunControlKind kind, CancellationToken cancellationToken)
    {
        // Pure synchronous preflight before an awaitable command can reenter its own source.
        CanonicalChatProcessProducer.DemandExternalOwnerJoin(this);
        TaskRunProcessProducerContext.DemandExternalJoin(this);
        return StartOriginalTerminalRunControlStage(kind == TaskRunOriginalRunControlKind.Pause ? "pause-original-run" : "stop-original-run",
            cancellationToken, token => ControlOriginalRunBodyAsync(taskId, expectedExecutionId, kind, token));
    }

    private async Task<TaskRunOriginalRunControlResult> ControlOriginalRunBodyAsync(Guid taskId, Guid expectedExecutionId,
        TaskRunOriginalRunControlKind kind, CancellationToken token)
    {
        var stage = RequireOriginalProcessStage();
        var current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
        RequireRun(current, expectedExecutionId);
        await ValidateOriginalProcessCommandAsync(current, kind == TaskRunOriginalRunControlKind.Pause ? "task:pause-original" : "task:stop-original", token).ConfigureAwait(false);
        if (kind == TaskRunOriginalRunControlKind.Stop && OriginalQueueOwner(current) is not null && current.Queue.Count != 0)
        {
            current = await FenceOriginalQueuedStopAsync(current, token).ConfigureAwait(false);
            if (current.State == TaskExecutionLifecycle.Completed)
                return await StopCompletedOriginalQueueAsync(current, token).ConfigureAwait(false);
        }
        var original = TryGetOriginalRunControlSource(current)
            ?? throw new InvalidOperationException("The SAME live original task input/producer is unavailable; durable IDs cannot create a stop or recovery witness.");
        DemandOriginalPassMayResume(original); // Terminal End Pass excludes all further run controls.
        var producer = original.OriginalProcessProducer!;
        producer.DemandExternalOriginalJoin();
        if (current.Attempts.LastOrDefault() is { State: TaskRunAttemptState.Admitted or TaskRunAttemptState.Running } attempt)
        {
            var issued = await stage.Await(() => GetIssuedAttemptAsync(taskId, expectedExecutionId, attempt.Id, token)).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The actual current original attempt owner is unavailable.");
            await stage.Await(() => issued.Lease.RevalidateAsync(token).AsTask()).ConfigureAwait(false);
        }
        current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
        RequireRun(current, expectedExecutionId);
        if (!ReferenceEquals(TryGetOriginalRunControlSource(current), original))
            throw new InvalidOperationException("The current original task/run owner changed during command authorization.");
        await ValidateOriginalProcessCommandAsync(current, kind == TaskRunOriginalRunControlKind.Pause ? "task:pause-original" : "task:stop-original", token).ConfigureAwait(false);
        OriginalRunControl request;
        OriginalRunControl? prior = null;
        lock (_runControlGate)
        {
            DemandOriginalPassMayResume(original);
            var controls = _originalRunControls.GetValue(original, static _ => new OriginalRunControls());
            if (controls.Requests.TryGetValue(kind, out var retained)) prior = retained;
            if (prior is not null) request = prior;
            else
            {
                if (controls.Requests.Values.Any(actual => !actual.Driver.IsCompleted))
                    throw new InvalidOperationException("The actual original task withdrawal is already pending; join it before another command.");
                var actualDriver = stage.ActualDriver as Task<TaskRunOriginalRunControlResult>
                    ?? throw new InvalidOperationException("The actual original run command driver was not published.");
                request = new(original, producer, kind, stage, actualDriver);
                controls.Requests.Add(kind, request);
            }
        }
        if (prior is not null)
        {
            if (!ReferenceEquals(prior.Original, original) || !ReferenceEquals(prior.Producer, producer) || prior.Kind != kind)
                throw new InvalidOperationException("Another original producer cannot replace this retained command.");
            if (prior.Driver.IsCompletedSuccessfully && prior.Driver.Result.State != current.State)
                throw new InvalidOperationException("The acknowledged task state changed after this original withdrawal command.");
            return await stage.Await(() => prior.Driver, owningCleanup: true).ConfigureAwait(false);
        }
        original.RetainAdditionalOriginal(kind == TaskRunOriginalRunControlKind.Pause ? "command.pause" : "command.stop", request.Driver);
        stage.OriginalResultClosed = () => producer.HasHealthyClosedOriginal;
        stage.OriginalResultJoin = producer.CloseAndSuspendOriginalRunProducerAsync;
        stage.Invoke(() => { producer.RequestOriginalRunWithdrawal(); return true; });
        // A canceled caller may withdraw its wait; it cannot manufacture cleanup success or
        // abort the already requested producer's actual stop/disposal and terminal write.
        request.OriginalClose = stage.Invoke(producer.CloseAndSuspendOriginalRunProducerAsync, owningCleanup: true);
        original.RetainAdditionalOriginal("command.original-producer-close", request.OriginalClose);
        await stage.Await(() => request.OriginalClose
            ?? throw new InvalidOperationException("No actual original producer close was published."), owningCleanup: true).ConfigureAwait(false);
        current = await stage.Await(() => repository.GetAsync(taskId, CancellationToken.None), owningCleanup: true).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original terminal task acknowledgment is unavailable.");
        RequireRun(current, expectedExecutionId);
        if (current.ContextId != original.OriginalBinding!.ContextId || current.OwnerBinding != original.OriginalBinding.OwnerBinding
            || !original.OwnedCleanupTerminal || !producer.HasHealthyClosedOriginal)
            throw new InvalidOperationException("The exact original producer and its cleanup have no terminal acknowledgment.");
        if (original.OriginalCompletion is { IsCompletedSuccessfully: true } completed && current.State == TaskExecutionLifecycle.Completed)
        {
            RequireCompletionBasis(completed.Result, current);
            return OriginalRunControlResult(kind, TaskRunOriginalRunControlDisposition.AlreadyCompletedByOriginal, current, original);
        }
        if (current.State != TaskExecutionLifecycle.Suspended || original.OriginalTerminalObservation is not { } terminal
            || terminal.TaskId != current.TaskId || terminal.ExecutionId != current.ExecutionId
            || terminal.RecoveryObservation?.ObservationId != original.ObservationId
            || current.RecoveryObservation?.ObservationId != original.ObservationId)
            throw new InvalidOperationException("The SAME original run has not acknowledged suspension after its actual cleanup.");
        if (kind == TaskRunOriginalRunControlKind.Stop)
        {
            // A guarded provider wrapper may have run only to publish its genuine Ask.
            // The private same-source refusal includes exact publication and full cleanup;
            // it cannot excuse an invoked attempt, unknown failure or copied permission DTO.
            // Other invoked work needs the SAME settled response/tool evidence as End Pass.
            var neverStarted = HasOriginalNeverStartedBinding(original, current) && !original.AttemptAdmissionInvoked
                && (!original.OriginalProviderInvocationInvoked || original.CanReturnPublishedPermissionRefusal(current))
                && current.Attempts.Count == 0 && current.Plan.Count == 0
                && current.CheckpointId is null && current.LastCheckpointActionId is null;
            HashSet<Guid> cancelledNodes = [];
            if (!neverStarted && !HasOriginalSettledPassBoundary(original, current, out cancelledNodes))
                throw new InvalidOperationException("The stop request completed, but invoked or accepted work needs original inspection before a cancelled task outcome.");
            OriginalPassEndingAdmission ending;
            lock (_runControlGate)
            lock (_invocationAdmissionGate)
            {
                if (IsOriginalPassEnding(original) || HasPendingOriginalContinuation(original, current.TaskId)
                    || !ReferenceEquals(TryGetOriginalRunControlSource(current), original)
                    || !_originalRunControls.TryGetValue(original, out var controls)
                    || !controls.Requests.TryGetValue(TaskRunOriginalRunControlKind.Stop, out var sameStop)
                    || !ReferenceEquals(sameStop, request) || !ReferenceEquals(request.Stage, stage)
                    || !ReferenceEquals(request.Driver, stage.ActualDriver) || !ReferenceEquals(request.Producer, producer)
                    || request.OriginalClose is not { IsCompletedSuccessfully: true } || !producer.HasHealthyClosedOriginal)
                    throw new InvalidOperationException("The original Stop has no unchanged acknowledged close or another continuation was admitted.");
                ending = new(TaskRunOriginalRunControlKind.Stop, OriginalRunControlContext(current), request.Driver);
                _endingOriginalPasses.Add(original, ending);
            }
            // A failed/unknown terminal write retains this same seal and raw write.
            // Neither Resume nor another command can infer a completed cancellation.
            stage.OriginalResultClosed = () => producer.HasHealthyClosedOriginal &&
                ending.TerminalWrite is null or { IsCompletedSuccessfully: true };
            stage.OriginalResultJoin = () => (Task?)ending.TerminalWrite ?? producer.CloseAndSuspendOriginalRunProducerAsync();
            await stage.Await(() => ValidateTaskCommandAsync(current, "task:cancel-after-original-close", CancellationToken.None), owningCleanup: true).ConfigureAwait(false);
            var refreshed = await stage.Await(() => repository.GetAsync(taskId, CancellationToken.None), owningCleanup: true).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The current suspended original is unavailable.");
            RequireRun(refreshed, expectedExecutionId);
            RequireCompletionBasis(current, refreshed);
            if (refreshed.State != TaskExecutionLifecycle.Suspended || refreshed.RecoveryObservation?.ObservationId != original.ObservationId)
                throw new InvalidOperationException("The original suspension changed before explicit stop acknowledgment.");
            await stage.Await(() => ValidateTaskCommandAsync(refreshed, "task:cancel-after-original-close", CancellationToken.None), owningCleanup: true).ConfigureAwait(false);
            request.OriginalCancellationWrite = stage.Invoke(() => ending.TerminalWrite = PersistAsync(refreshed with
            {
                State = TaskExecutionLifecycle.Cancelled,
                RecoveryHistory = refreshed.RecoveryHistory.Append(refreshed.RecoveryObservation!).ToArray(),
                RecoveryObservation = refreshed.RecoveryObservation! with { ReasonCode = "ORIGINAL_RUN_STOPPED_BY_USER" },
                Plan = refreshed.Plan.Select(node => cancelledNodes.Contains(node.ActionId)
                    ? node with { State = TaskPlanNodeState.Cancelled } : node).ToArray(),
                UpdatedAt = _time.GetUtcNow()
            }, CancellationToken.None, owningProcessCleanup: true), owningCleanup: true);
            current = await stage.Await(() => request.OriginalCancellationWrite
                ?? throw new InvalidOperationException("No actual cancellation write was published."), owningCleanup: true).ConfigureAwait(false);
            original.OriginalTerminalObservation = current;
            RetireOriginalWorkspaceWriteNoEffects(refreshed, current);
            return new(kind, TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose,
                OriginalRunControlContext(current), current.State, false, false);
        }
        return OriginalRunControlResult(kind, TaskRunOriginalRunControlDisposition.Suspended, current, original);
    }

    /// <summary>Acquires the existing same-input never-started continuation. Invoked or accepted
    /// work requires a different actual safe-boundary factory and is explicitly refused here.</summary>
    public Task<IAsyncEnumerable<ChatStreamEvent>> ResumeOriginalRunAsync(
        Guid taskId, Guid expectedExecutionId, CancellationToken cancellationToken)
    {
        CanonicalChatProcessProducer.DemandExternalOwnerJoin(this);
        TaskRunProcessProducerContext.DemandExternalJoin(this);
        return StartOriginalProcessStage("acquire-original-run-resume", cancellationToken,
            token => AcquireOriginalRunResumeBodyAsync(taskId, expectedExecutionId, token, cancellationToken));
    }

    private async Task<IAsyncEnumerable<ChatStreamEvent>> AcquireOriginalRunResumeBodyAsync(
        Guid taskId, Guid expectedExecutionId, CancellationToken token, CancellationToken originalCallerToken)
    {
        var stage = RequireOriginalProcessStage();
        var current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
        RequireRun(current, expectedExecutionId);
        await ValidateOriginalProcessCommandAsync(current, "task:acquire-original-run-resume", token).ConfigureAwait(false);
        var original = TryGetOriginalRunControlSource(current)
            ?? throw new InvalidOperationException("The original task input producer is unavailable; this task cannot be resumed through a replacement chat.");
        RequireOriginalNeverStarted(original, current);
        if (!HasOriginalUnstartedRunResume(original, current))
            throw new InvalidOperationException("The SAME actual source permission response must complete successfully before original continuation.");
        current = await RequireOriginalProcessSnapshotAsync(taskId, token).ConfigureAwait(false);
        RequireRun(current, expectedExecutionId);
        if (!ReferenceEquals(TryGetOriginalRunControlSource(current), original))
            throw new InvalidOperationException("The genuine original input/owner changed before continuation acquisition.");
        await ValidateOriginalProcessCommandAsync(current, "task:acquire-original-run-resume", token).ConfigureAwait(false);
        RequireOriginalNeverStarted(original, current);
        if (original.OriginalDelegatedChildLink is not null)
            throw new InvalidOperationException("A saved delegated child must use its SAME retained Agent Retry producer.");
        var sameChat = original.OriginalChatOwner ?? throw new InvalidOperationException("The actual original Chat producer is unavailable.");
        var actual = stage.Invoke(() => sameChat.ContinueUnstartedOriginalAsync(taskId, expectedExecutionId, originalCallerToken));
        var outer = actual as CanonicalChatProcessProducer
            ?? throw new InvalidOperationException("The original continuation was not published to the configured process custody owner.");
        stage.OriginalResultClosed = () => outer.HasHealthyClosedOriginal;
        stage.OriginalResultJoin = () => outer.ActualClose ?? outer.CloseAndSuspendOriginalProducerAsync();
        return actual;
    }

    private TaskRunInvocationCustody? TryGetOriginalRunControlSource(TaskExecutionSnapshot current)
    {
        if (!_originalInvocations.TryGetValue(current.TaskId, out var original)
            || !ReferenceEquals(original.Issuer, this) || !ReferenceEquals(original.OriginalSelf, original)
            || original.OriginalBinding is not { } binding || original.OriginalProcessProducer is null
            || binding.TaskId != current.TaskId || binding.ContextId != current.ContextId || binding.ExecutionId != current.ExecutionId
            || binding.OwnerBinding != current.OwnerBinding) return null;
        return original;
    }

    /// <summary>Observes a restorable durable boundary without consuming its journal claim.
    /// Availability is not permission: the start path independently claims the SAME entry
    /// and performs fresh domain, actor and provider admission.</summary>
    private async Task<bool> HasOriginalColdRunResumeBoundaryAsync(TaskRunProcessStageCustody stage,
        TaskExecutionSnapshot current, CancellationToken token, ChatSessionService? sameConfiguredChat = null)
    {
        if (current.State != TaskExecutionLifecycle.Suspended || current.RecoveryObservation is null
            || current.OwnerBinding is null || _coldRecoveryJournal is not { } journal
            || _coldRecoveryContext is not { } context
            || _admissionAuthority is not ITaskRunColdOwnerAuthority authority)
            return false;
        sameConfiguredChat ??= GetOriginalColdRecoveryChatSource(stage);
        if (sameConfiguredChat is null) return false;
        lock (_processProducerGate)
            if (_originalInvocations.ContainsKey(current.TaskId)) return false;
        if (!stage.Invoke(() => authority.HasOriginalColdRecoveryComposition(journal, context))) return false;

        async Task<ITaskRunColdJournalEntry?> ReadIssuedBoundaryAsync()
        {
            var operation = new AgentRuntimeOriginalCustody { OriginalProcessOwner = this };
            var read = operation.Start(async work =>
            {
                var entry = await work.AwaitAsync(() => journal.ReadOriginalAsync(current.TaskId, current.ExecutionId,
                    new TaskRunColdOriginalSourceScope(work), token)).ConfigureAwait(false);
                if (entry is not null && !journal.IsIssuedOriginalEntry(entry))
                    throw new UnauthorizedAccessException("The configured journal did not issue the cold resume observation.");
                return entry;
            });
            stage.RetainSource(read);
            return await stage.Await(() => read).ConfigureAwait(false);
        }

        var observed = await ReadIssuedBoundaryAsync().ConfigureAwait(false);
        if (observed is null) return false;
        var latest = await stage.Await(() => repository.GetAsync(current.TaskId, token)).ConfigureAwait(false);
        if (latest is null || System.Text.Json.JsonSerializer.Serialize(current)
            != System.Text.Json.JsonSerializer.Serialize(latest)) return false;
        try { TaskRunColdRecoveryBoundary.DemandRestorableBoundary(observed.Capsule, latest); }
        catch (InvalidOperationException) { return false; }

        // Ordinary live command validation ties AuthenticationRevision to the prior
        // process. Cold availability instead re-reads the SAME protected capsule, whose
        // journal validates the stable current native principal without granting effects.
        var confirmed = await ReadIssuedBoundaryAsync().ConfigureAwait(false);
        if (confirmed is null || System.Text.Json.JsonSerializer.Serialize(observed.Capsule)
            != System.Text.Json.JsonSerializer.Serialize(confirmed.Capsule)) return false;
        var final = await stage.Await(() => repository.GetAsync(current.TaskId, token)).ConfigureAwait(false);
        if (final is null || System.Text.Json.JsonSerializer.Serialize(latest)
            != System.Text.Json.JsonSerializer.Serialize(final)) return false;
        try { TaskRunColdRecoveryBoundary.DemandRestorableBoundary(confirmed.Capsule, final); }
        catch (InvalidOperationException) { return false; }
        lock (_processProducerGate)
            if (_originalInvocations.ContainsKey(current.TaskId)) return false;
        return stage.Invoke(() => authority.HasOriginalColdRecoveryComposition(journal, context));
    }

    private bool HasOriginalUnstartedRunResume(TaskRunInvocationCustody original, TaskExecutionSnapshot current)
    {
        if (IsOriginalPassEnding(original) || current.State != TaskExecutionLifecycle.Suspended || original.OriginalContinuationFactory is null
            || original.OriginalInputCurrentness is null || original.OriginalChatOwner is null
            || original.OriginalDelegatedChildLink is not null || original.AttemptAdmissionInvoked || original.OriginalProviderInvocationInvoked
            || current.Attempts.Count != 0 || !original.CanReturnPublishedPermissionRefusal(current)) return false;
        var (ask, publication, source) = original.RequireOriginalPublishedPermission();
        return (_unstartedPermissionSource is null || ReferenceEquals(_unstartedPermissionSource, source))
            && source.HasOriginalAllowedUnstartedResponse(ask, publication);
    }

    private TaskRunOriginalRunControlResult OriginalRunControlResult(TaskRunOriginalRunControlKind kind,
        TaskRunOriginalRunControlDisposition disposition, TaskExecutionSnapshot current, TaskRunInvocationCustody original) =>
        new(kind, disposition, OriginalRunControlContext(current), current.State, current.RecoveryObservation is not null,
            HasOriginalUnstartedRunResume(original, current))
        { CanResumeOriginalToolCheckpoint = HasOriginalToolCheckpointRunResume(original, current) };
    private static ProviderExecutionContext OriginalRunControlContext(TaskExecutionSnapshot current) =>
        new(current.TaskId, current.ContextId, current.ExecutionId, current.Attempts.LastOrDefault()?.Id, current.PersistenceRevision);
}
