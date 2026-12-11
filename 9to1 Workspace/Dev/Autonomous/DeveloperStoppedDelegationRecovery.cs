using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>Explicit pins for recovery of one stopped, uncompleted advisory delegation.</summary>
public sealed record DeveloperStoppedDelegationRecoveryRequest(
    DeveloperBlockedTaskReworkRequest TaskPins,
    string ExpectedMissionSnapshotSha256,
    string ExpectedEventsFileSha256,
    string ExpectedStoppedRunId,
    long ExpectedStopEventSequence,
    string ExpectedStopEventSha256,
    long ExpectedFailureEventSequence,
    string ExpectedFailureEventSha256,
    int ExpectedAssistantMessageIndex,
    string ExpectedAssistantMessageSha256)
{
    public static string ComputeMissionSnapshotSha256(DeveloperAutonomousMission mission) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            mission, DeveloperAutonomousMissionStore.JsonOptions)));

    public static string ComputeEventSha256(DeveloperMissionEvent value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            value, DeveloperAutonomousMissionStore.JsonOptions)));

    /// <summary>
    /// Streams the complete canonical event file, retaining only its final four
    /// records. Unlike the UI tail reader, malformed or noncontiguous history is
    /// never skipped. The exact file hash binds bytes as well as parsed fields.
    /// </summary>
    public static DeveloperDelegationEventTail ReadEventTail(string missionDirectory)
    {
        var path = Path.Combine(missionDirectory, "events.jsonl");
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null)
            throw new InvalidDataException("Delegation recovery requires the retained regular event file.");
        static string Hash(string selected)
        {
            using var input = new FileStream(selected, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexStringLower(SHA256.HashData(input));
        }
        var before = Hash(path);
        var strict = new JsonSerializerOptions(DeveloperAutonomousMissionStore.JsonOptions)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        var tail = new Queue<DeveloperMissionEvent>();
        long count = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The canonical event history contains a non-object record.");
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!keys.Add(property.Name))
                    throw new InvalidDataException("The canonical event history contains duplicate fields.");
            var value = JsonSerializer.Deserialize<DeveloperMissionEvent>(line, strict)
                ?? throw new InvalidDataException("The canonical event history contains a null record.");
            if (value.Sequence != ++count || string.IsNullOrWhiteSpace(value.Kind) || value.Message is null)
                throw new InvalidDataException("The canonical event history is incomplete or out of sequence.");
            tail.Enqueue(value);
            if (tail.Count > 4) tail.Dequeue();
        }
        if (Hash(path) != before || new FileInfo(path).LinkTarget is not null)
            throw new InvalidOperationException("The canonical event history changed during recovery inspection.");
        return new(before, count, tail.ToArray());
    }
}

public sealed record DeveloperDelegationEventTail(
    string Sha256, long Count, IReadOnlyList<DeveloperMissionEvent> Tail);

/// <summary>
/// Prepared evidence retains the entire failed mission. Its existence does not
/// prove recovery: the paused checkpoint and final event establish admission.
/// </summary>
public sealed record DeveloperStoppedDelegationRecoveryReceipt(
    string RecoveryId,
    string MissionId,
    string TaskId,
    DeveloperAutonomousMission PreviousMission,
    DeveloperStoppedDelegationRecoveryRequest Request,
    string CapturedDiffSha256,
    string VerificationReceiptSha256,
    DateTimeOffset PreparedAt);

public sealed partial class DeveloperAutonomousMissionEngine
{
    /// <summary>
    /// Recovers only a verified candidate whose last worker action was an advisory
    /// delegate request that the retained runtime explicitly stopped without an
    /// accepted result. This is an inert, explicit operator transition, not a
    /// general Failed-state resume or a retry of a completed side effect.
    /// </summary>
    public async Task<DeveloperStoppedDelegationRecoveryReceipt> RecoverStoppedDelegationAsync(
        string existingMissionId, DeveloperStoppedDelegationRecoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.TaskPins);
        var pins = request.TaskPins;
        ArgumentException.ThrowIfNullOrWhiteSpace(pins.Reason);
        if (pins.Reason.Length > 4000)
            throw new ArgumentException("The explicit recovery reason is too long.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ExpectedStoppedRunId)
            || request.ExpectedStoppedRunId.Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not '-' and not '_' and not '.' and not ':'))
            throw new ArgumentException("Select the exact retained stopped run identity.", nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_disposed || _explicitReworkInProgress || _missionLease is not null || _mission is not null
                || _activeLoop is { IsCompleted: false } || _completionCts is not null)
                throw new InvalidOperationException("Stopped-delegation recovery requires a fresh, quiescent engine.");
            _explicitReworkInProgress = true;
        }
        IDisposable? pendingLease = null;
        try
        {
            pendingLease = _store.AcquireMissionLease(existingMissionId);
            var saved = _store.LoadMission(existingMissionId)
                ?? throw new KeyNotFoundException("The retained failed mission does not exist.");
            var task = saved.ActiveTask;
            if (saved.State != DeveloperAutonomousMissionState.Failed || task is null
                || task.State != DeveloperMissionTaskState.Verifying || task.Review is not null
                || task.Integration is not null || task.NoProgressReview is not null
                || saved.ActiveDulcheRunId is not null || saved.CompletionStopUnconfirmed
                || saved.ResourceAdmissionDeferral is not null || task.TurnCount < 0 || task.IdleTurns < 0)
                throw new InvalidOperationException("Only a settled, verified candidate with an unfinished advisory delegation can be recovered.");
            DemandReworkConfigurationBinding(saved);
            DemandTaskInvocationPolicy(task);
            if (task.TaskId != pins.TaskId || task.TurnCount != pins.ExpectedTurnCount
                || task.BaseRevision != pins.ExpectedBaseRevision || saved.CurrentRevision != pins.ExpectedCurrentRevision
                || task.DiffSha256 != pins.ExpectedDiffSha256 || saved.TranscriptChainHead != pins.ExpectedHistoryChainHead
                || DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task) != pins.ExpectedTaskSnapshotSha256
                || DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(saved.RepositoryRoot, saved.InvocationPolicy)
                    != pins.ExpectedInvocationPolicySha256
                || DeveloperStoppedDelegationRecoveryRequest.ComputeMissionSnapshotSha256(saved) != request.ExpectedMissionSnapshotSha256)
                throw new InvalidOperationException("The reviewed failed mission, task, revision, diff, history or policy changed.");
            if (!MatchesVerification(task.Verification, task.DiffSha256, task.BuildProject, task.TestProject, task.TestFilter)
                || task.RecordIds.Count == 0 || saved.CompletedTasks.Any(item => item.TaskId == task.TaskId)
                || task.RecordIds.Any(id => saved.CompletedRecordIds.Contains(id, StringComparer.Ordinal)))
                throw new InvalidOperationException("Recovery must retain a successful matching verification and unfinished requirements.");
            // The retained Store version historically omits JSON null records.
            // This recovery boundary must independently refuse such holes without
            // modifying the model-owned Store implementation being qualified.
            var transcriptPath = Path.Combine(_store.GetMissionDirectory(existingMissionId), "transcript.jsonl");
            static string FileSha(string path)
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Convert.ToHexStringLower(SHA256.HashData(input));
            }
            var transcriptSha = FileSha(transcriptPath);
            var strictRecordCount = 0;
            foreach (var line in File.ReadLines(transcriptPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Recovery requires every canonical transcript record to be an object.");
                strictRecordCount++;
            }
            if (!_store.VerifyTranscriptIntegrity(existingMissionId, out var integrityError))
                throw new InvalidDataException("The retained transcript failed verification: " + integrityError);
            var history = _store.ReadTranscript(existingMissionId);
            var last = history.LastOrDefault();
            if (strictRecordCount != history.Count || history.Count != saved.TranscriptCount
                || FileSha(transcriptPath) != transcriptSha || last is null || last.ChainSha256 != saved.TranscriptChainHead
                || last.Role != "assistant" || last.Index != request.ExpectedAssistantMessageIndex
                || last.Sha256 != request.ExpectedAssistantMessageSha256)
                throw new InvalidDataException("The exact unfinished assistant action is no longer the canonical transcript tail.");
            var (action, parseError) = ParseJsonAction(last.Content);
            if (parseError is not null || action?["op"]?.ToString() != "delegate")
                throw new InvalidOperationException("Only an unfinished advisory delegate action is eligible; completed or mutating actions cannot be replayed.");

            var missionDirectory = _store.GetMissionDirectory(existingMissionId);
            var eventTail = DeveloperStoppedDelegationRecoveryRequest.ReadEventTail(missionDirectory);
            if (eventTail.Sha256 != request.ExpectedEventsFileSha256 || eventTail.Tail.Count != 4)
                throw new InvalidDataException("The reviewed complete event history changed.");
            var bindingEvent = eventTail.Tail[0];
            var start = eventTail.Tail[1];
            var stop = eventTail.Tail[2];
            var failure = eventTail.Tail[3];
            var supervisor = saved.SupervisorModelId ?? saved.WorkerModelId;
            if (bindingEvent.Kind != "worker_completion_received" || bindingEvent.TaskId != task.TaskId
                || start.Kind != "delegation_started" || start.TaskId != task.TaskId || start.ModelId != supervisor
                || stop.Kind != "model_run_stop_confirmed" || stop.Sequence != request.ExpectedStopEventSequence
                || stop.Message != $"Dulche confirmed stopping owned run '{request.ExpectedStoppedRunId}'."
                || failure.Kind != "mission_error" || failure.TaskId != task.TaskId
                || failure.Sequence != request.ExpectedFailureEventSequence || failure.Sequence != eventTail.Count
                || failure.Message != saved.LastError || string.IsNullOrWhiteSpace(saved.LastError)
                || last.Timestamp > start.Timestamp || start.Timestamp > stop.Timestamp || stop.Timestamp > failure.Timestamp
                || DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(stop) != request.ExpectedStopEventSha256
                || DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(failure) != request.ExpectedFailureEventSha256)
                throw new InvalidDataException("The final events do not prove the exact delegation was stopped before accepting any result or later effect.");
            var binding = JsonSerializer.Deserialize<DeveloperWorkerCompletionBinding>(bindingEvent.Details ?? "null",
                DeveloperAutonomousMissionStore.JsonOptions);
            if (binding is null || binding.Schema != "9to1.worker-completion-binding/v1"
                || binding.MissionId != existingMissionId || binding.TaskId != task.TaskId || !binding.ParsedJsonObject
                || binding.AssistantMessageIndex != last.Index || binding.AssistantMessageSha256 != last.Sha256
                || binding.AssistantChainSha256 != last.ChainSha256
                || binding.RequestedModelId != saved.WorkerModelId
                || binding.ContentSha256 != DeveloperAutonomousMissionStore.Sha256Hex(last.Content))
                throw new InvalidDataException("The unfinished delegate request lacks its exact canonical completion binding.");
            if (saved.DelegatedRuns.Any(run => run.DulcheRunId == request.ExpectedStoppedRunId))
                throw new InvalidOperationException("A retained delegated result already claims this stopped run; inspect it instead of replaying.");

            if (string.IsNullOrWhiteSpace(task.WorktreePath) || string.IsNullOrWhiteSpace(task.BaseRevision))
                throw new InvalidOperationException("The retained candidate worktree or base identity is absent.");
            var worktree = Path.GetFullPath(task.WorktreePath);
            await DeveloperAutonomousWorkspaceTools.ValidateRetainedWorktreeAsync(saved.RepositoryRoot, worktree,
                task.CurrentRevision ?? task.BaseRevision, cancellationToken).ConfigureAwait(false);
            var integrationHead = await DeveloperAutonomousWorkspaceTools.RunGitAsync(saved.RepositoryRoot,
                ["rev-parse", "--verify", "refs/heads/" + saved.IntegrationBranch + "^{commit}"], 30, cancellationToken).ConfigureAwait(false);
            var expectedIntegrationHead = await DeveloperAutonomousWorkspaceTools.RunGitAsync(saved.RepositoryRoot,
                ["rev-parse", "--verify", saved.CurrentRevision + "^{commit}"], 30, cancellationToken).ConfigureAwait(false);
            if (integrationHead != expectedIntegrationHead)
                throw new InvalidOperationException("The integration branch changed after the reviewed failure.");
            var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree, cancellationToken).ConfigureAwait(false);
            if (diff.DiffSha256 != pins.ExpectedDiffSha256)
                throw new InvalidOperationException("The verified candidate changed after the reviewed failure.");
            var allowed = task.AllowedSourcePaths.Concat(task.AllowedTestPaths).ToArray();
            var tracked = await DeveloperAutonomousWorkspaceTools.RunGitAsync(worktree,
                ["diff", "--no-renames", "--name-only", "-z", "HEAD", "--"], 30, cancellationToken).ConfigureAwait(false);
            foreach (var path in diff.ChangedPaths.Concat(tracked.Split('\0', StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal))
            {
                DeveloperAutonomousWorkspaceTools.ValidateTaskWritePath(worktree, path, allowed);
                DemandInvocationWritePath(task, path);
            }
            var verificationPath = Path.Combine(missionDirectory, "receipts", TaskReceiptName(task, "verify") + ".json");
            var verificationBytes = File.ReadAllBytes(verificationPath);
            var verification = JsonSerializer.Deserialize<DeveloperBuildVerificationReport>(verificationBytes, DeveloperAutonomousMissionStore.JsonOptions);
            if (JsonSerializer.Serialize(verification, DeveloperAutonomousMissionStore.JsonOptions)
                != JsonSerializer.Serialize(task.Verification, DeveloperAutonomousMissionStore.JsonOptions))
                throw new InvalidDataException("The original verification receipt does not match the retained successful task verification.");
            if (DeveloperStoppedDelegationRecoveryRequest.ComputeMissionSnapshotSha256(_store.LoadMission(existingMissionId)!)
                    != request.ExpectedMissionSnapshotSha256
                || FileSha(transcriptPath) != transcriptSha
                || DeveloperStoppedDelegationRecoveryRequest.ReadEventTail(missionDirectory).Sha256 != eventTail.Sha256)
                throw new InvalidOperationException("The failed mission or canonical events changed during validation.");
            cancellationToken.ThrowIfCancellationRequested();

            var recoveryId = "delegation-recovery-" + Guid.NewGuid().ToString("N");
            var receipt = new DeveloperStoppedDelegationRecoveryReceipt(recoveryId, existingMissionId, task.TaskId, saved,
                request, diff.DiffSha256, Convert.ToHexStringLower(SHA256.HashData(verificationBytes)), DateTimeOffset.UtcNow);
            _store.SaveReceipt(existingMissionId, recoveryId, receipt);
            lock (_gate)
            {
                _mission = saved;
                _missionLease = pendingLease;
                pendingLease = null;
            }
            var intent = AppendTranscript("user", $"EXPLICIT STOPPED-DELEGATION RECOVERY for {task.TaskId} ({recoveryId}).\n"
                + $"The exact advisory run {request.ExpectedStoppedRunId} was stopped without an accepted result. "
                + $"Retain the same candidate, successful verification, worktree, permissions and all {task.TurnCount} cumulative turns.\n"
                + $"Reason: {pins.Reason.Trim()}\n"
                + "This restores paused work only. It does not complete the delegation, approve review or integration, or authorize replay of completed effects.");
            cancellationToken.ThrowIfCancellationRequested();
            var checkpoint = new DeveloperMissionCheckpoint("cp-" + recoveryId, existingMissionId, task.TaskId,
                DeveloperAutonomousMissionState.Paused, task.BaseRevision, saved.CurrentRevision, diff.DiffSha256,
                diff.ChangedPaths, intent.Index + 1, intent.ChainSha256, saved.LastPromptTokens,
                "stopped_delegation_recovery_prepared", "Prepared paused recovery; the matching paused checkpoint and final event establish admission.",
                DateTimeOffset.UtcNow, worktree);
            _store.SaveCheckpoint(checkpoint);
            cancellationToken.ThrowIfCancellationRequested();
            var current = RequireMission();
            SetMission(current with
            {
                State = DeveloperAutonomousMissionState.Paused, ActiveTask = task, LastError = null,
                Checkpoints = current.Checkpoints.Append(checkpoint).ToArray(), UpdatedAt = DateTimeOffset.UtcNow
            }, persist: true);
            RecordEvent("stopped_delegation_recovered", $"Restored paused task {task.TaskId} after the exact stopped advisory run; cumulative turns remain {task.TurnCount}.",
                task.TaskId, details: recoveryId);
            return receipt;
        }
        finally
        {
            pendingLease?.Dispose();
            lock (_gate) _explicitReworkInProgress = false;
        }
    }
}
