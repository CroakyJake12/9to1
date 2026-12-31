using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    private const int MaxSendQueue = 8;
    private sealed record TeamSubmission(CollaborativeConversation Roster, ChatCoordinationSnapshot Coordination,
        IReadOnlyList<string>? Recipients, bool Broadcast)
    {
        public CollaborativeTurnOutcome? Outcome { get; set; }
    }

    private sealed record Submission(View View, ChatSpaceTurnRequest Request, ChatSpaceComposer Composer,
        ConversationDraftWriteOwner? DraftOwner, TeamSubmission? Team = null);
    private sealed record PendingSteer(ChatTurnSteering Turn, Guid Receipt, long Revision, ChatSpaceComposer Draft);

    private sealed class TurnQueue
    {
        public Queue<Submission> Pending { get; } = new();
        public Dictionary<Guid, ChatSpaceMessage> Overlay { get; } = [];
        public Dictionary<Guid, ChatTurnSteering> Participants { get; } = [];
        public PendingSteer? Steering;
        public bool AcceptProgress;
        public CancellationTokenSource? ActiveCancellation;
        public bool HasActiveItem;
        public bool StopRequested;
    }
    private readonly Dictionary<Guid, TurnQueue> _turns = [];
    private sealed class InlineProgress(Action<ChatStreamEvent> report) : IProgress<ChatStreamEvent>
    { public void Report(ChatStreamEvent value) => report(value); }

    public Task SendAsync(CancellationToken cancellationToken = default) => SubmitAsync(null, cancellationToken, null);

    public Task SendFromOriginalAsync(Action<Action> originalSource, CancellationToken token) =>
        SubmitAsync(null, token, originalSource ?? throw new ArgumentNullException(nameof(originalSource)));

    /// <summary>Capture routing before clearing the draft. Ordinary and team turns
    /// share the same input, attachment, stop, permission and recovery path.</summary>
    public Task<CollaborativeTurnOutcome?> SendCollaborativeAsync(CollaborativeConversation collaboration,
        IEnumerable<string>? directedParticipantIds = null, bool directedToAllAgents = true,
        CancellationToken cancellationToken = default) =>
        SubmitTeamAsync(collaboration, directedParticipantIds, directedToAllAgents, null, cancellationToken, null);

    public Task<CollaborativeTurnOutcome?> SendCollaborativeFromOriginalAsync(CollaborativeConversation collaboration,
        IEnumerable<string>? directedParticipantIds, bool directedToAllAgents, Action<Action> originalSource,
        CancellationToken token, ChatCoordinationSnapshot? displayed = null) =>
        SubmitTeamAsync(collaboration, directedParticipantIds, directedToAllAgents,
            originalSource ?? throw new ArgumentNullException(nameof(originalSource)), token, displayed);

    private async Task<CollaborativeTurnOutcome?> SubmitTeamAsync(CollaborativeConversation collaboration,
        IEnumerable<string>? directedParticipantIds, bool directedToAllAgents, Action<Action>? originalSource,
        CancellationToken cancellationToken, ChatCoordinationSnapshot? displayed)
    {
        ArgumentNullException.ThrowIfNull(collaboration);
        var originalView = CurrentView();
        var input = State.Composer;
        if (input.IsEditing)
            throw new InvalidOperationException("Finish editing the current message before sending a team turn.");
        var recipients = directedParticipantIds?.ToArray();
        try
        {
            var coordination = await ReadCoordinationAsync(cancellationToken).ConfigureAwait(false);
            displayed?.DemandSameRevision(coordination);
            coordination.DemandRoster(collaboration);
            var team = new TeamSubmission(collaboration, coordination, recipients, directedToAllAgents);
            await SubmitAsync(team, cancellationToken, originalSource, originalView, input).ConfigureAwait(false);
            return team.Outcome;
        }
        catch (InvalidOperationException refusal)
        {
            Fail(refusal, originalView);
            return null;
        }
    }

    private async Task SubmitAsync(TeamSubmission? team, CancellationToken cancellationToken, Action<Action>? originalSource,
        View? expectedView = null, ChatSpaceComposer? expectedInput = null)
    {
        if (State.Composer.IsEditing && State.Composer.EditingMessageId is { } editId)
        {
            if (team is not null) throw new InvalidOperationException("Finish editing before sending a team turn.");
            await ConfirmEditAsync(editId, cancellationToken).ConfigureAwait(false);
            return;
        }
        var ensured = expectedView ?? await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
        if (ensured is not { } view) return;
        TurnQueue? queue = null; Submission? submission = null; var start = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Change(state =>
            {
                if (state.IsLoading || state.Conversation is null) throw new InvalidOperationException("Wait for the conversation to finish opening.");
                if (state.IsSafetyLocked) throw new InvalidOperationException("This conversation is safety-locked. Copy and delete remain available.");
                if (_mutations.Contains(state.Conversation.Id)) throw new InvalidOperationException("Wait for the current conversation action to finish before sending.");
                if (_dualModel.IsActive) throw new NotSupportedException("Dual-model execution requires canonical conversation persistence and is not available on this CUI surface yet.");
                var composer = state.Composer;
                if (expectedInput is not null && !ReferenceEquals(composer, expectedInput))
                    throw new InvalidOperationException("The draft or recipients changed. Check the message before sending.");
                if (string.IsNullOrWhiteSpace(composer.Draft) && composer.Attachments.Count == 0) return state;
                var model = SelectedModel(composer)
                    ?? throw new InvalidOperationException("Choose an available model before sending.");
                var id = state.Conversation.Id;
                if (team is not null)
                {
                    if (string.IsNullOrWhiteSpace(composer.Draft))
                        throw new InvalidOperationException("Add a message so the team knows what to do with the attachment.");
                    if (team.Coordination.Conversation.Id != id || team.Coordination.BranchId != view.BranchId)
                        throw new InvalidOperationException("The active branch changed. Check the roster and send again.");
                    if (_turns.ContainsKey(id))
                        throw new InvalidOperationException("Wait for the current response before sending a team turn.");
                }
                if (!_turns.TryGetValue(id, out queue)) { queue = new(); _turns.Add(id, queue); start = true; }
                if (queue.StopRequested) throw new InvalidOperationException("Wait for the stopping response to settle before sending.");
                if (queue.Pending.Count >= MaxSendQueue) throw new InvalidOperationException($"Message queue is full ({MaxSendQueue}).");
                submission = new(view, new(_conversations[id], composer.Draft.Trim(), model,
                    composer.Attachments.Select(item => item.Id).ToArray(), CurrentSettings.ActionMode, CurrentSettings.ResponseMode, BranchId: view.BranchId)
                    { Options = CurrentSettings.Original, InlineInput = CaptureInline(composer) },
                    composer, CaptureDraftOwner(view), team);
                _composerVersion++;
                queue.Pending.Enqueue(submission);
                // The exact sender retains its own references while the live
                // composer accepts a different message.
                return state with { Composer = composer with
                    { Draft = string.Empty, Attachments = [], Tools = [], Inline = [], IsSending = true },
                    Status = new(start ? "Sending message" : "Message queued for this conversation", ChatSpaceStatusTone.Progress, true) };
            }, view);
            if (submission is null || queue is null) return;
            // Only the original drain survives for every queued item. Never retain a
            // callback from a later queueing gesture which has already returned.
            if (start) await RunQueueAsync(queue, submission.Request.Conversation.Id, cancellationToken, originalSource).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
    }

    /// <summary>Conversation-level tool grant for collaborative execution: the union of roster
    /// permissions. The coordinator still intersects per participant, so the union widens
    /// nobody — it only stops the conversation cap from hiding a participant's own tools.</summary>
    private static IReadOnlySet<string>? CollaborativeToolGrant(CollaborativeConversation collaboration)
    {
        var grant = new HashSet<string>(
            collaboration.Participants.SelectMany(participant => participant.ToolPermissions), StringComparer.Ordinal);
        return grant.Count == 0 ? null : grant;
    }

    /// <summary>Executes the next waiting supervised assignment (oldest Assigned record across
    /// the roster) through the canonical backend, with the same conversation gates and turn
    /// queue as a collaborative send. Returns null with an explanatory status when no
    /// assignment is waiting; the draft is never touched.</summary>
    public async Task<CollaborativeAssignmentOutcome?> ExecuteNextAssignmentAsync(CollaborativeConversation collaboration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collaboration);
        var ensured = await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
        if (ensured is not { } view) return null;
        var next = collaboration.Participants
            .SelectMany(participant => collaboration.AssignmentsFor(participant.ParticipantId))
            .Where(record => record.State == CollaborativeAssignmentState.Assigned)
            .OrderBy(record => record.Sequence)
            .FirstOrDefault();
        if (next is null)
        {
            Change(state => state with
            {
                Status = new("No assigned team tasks are waiting.", ChatSpaceStatusTone.Neutral, true),
            }, view);
            return null;
        }
        ChatSpaceCollaborativeTurnRequest? request = null;
        TurnQueue? queue = null;
        var conversationId = Guid.Empty;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Change(state =>
            {
                if (state.IsLoading || state.Conversation is null) throw new InvalidOperationException("Wait for the conversation to finish opening.");
                if (state.IsSafetyLocked) throw new InvalidOperationException("This conversation is safety-locked. Copy and delete remain available.");
                if (_mutations.Contains(state.Conversation.Id)) throw new InvalidOperationException("Wait for the current conversation action to finish before executing an assignment.");
                if (_dualModel.IsActive) throw new NotSupportedException("Dual-model execution cannot be combined with assignment execution on this surface yet.");
                if (!string.Equals(collaboration.ConversationId, state.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The collaborative roster does not belong to the open conversation.");
                var model = SelectedModel(state.Composer)
                    ?? throw new InvalidOperationException("Choose an available model before executing an assignment.");
                request = new ChatSpaceCollaborativeTurnRequest(_conversations[state.Conversation.Id], next.Description, model,
                    null, false, view.BranchId,
                    ToolGrant: CollaborativeToolGrant(collaboration), ActionMode: CurrentSettings.ActionMode)
                    { Options = CurrentSettings.Original };
                return state with { Composer = state.Composer with { IsSending = true },
                    Status = new("Executing assigned team task", ChatSpaceStatusTone.Progress, true) };
            }, view);
            conversationId = request!.Conversation.Id;
            lock (_gate)
            {
                if (_turns.ContainsKey(conversationId))
                    throw new InvalidOperationException("Wait for the current response to finish before executing an assignment.");
                queue = new TurnQueue { HasActiveItem = true };
                _turns.Add(conversationId, queue);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); throw; }

        using var activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate) queue!.ActiveCancellation = activeCancellation;
        try
        {
            await CheckTurnOptionsAsync(request!.Options, activeCancellation.Token).ConfigureAwait(false);
            var outcome = await _backend.ExecuteAssignmentAsync(request, collaboration, next.TaskId, next.ParticipantId,
                null, activeCancellation.Token).ConfigureAwait(false);
            lock (_gate) RemoveQueue(conversationId, queue!);
            await RefreshAsync(view,
                outcome.State == CollaborativeAssignmentState.Completed ? "Assignment completed" : "Assignment declined",
                activeCancellation.Token).ConfigureAwait(false);
            return outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Change(state => state with { Composer = state.Composer with { IsSending = false },
                Status = new("Assignment execution failed; the assignment remains available to retry. " + exception.Message, ChatSpaceStatusTone.Error, true) }, view);
            try { await RefreshAsync(view, "Assignment execution failed", CancellationToken.None).ConfigureAwait(false); } catch { /* keep the failure status above */ }
            return null;
        }
        finally
        {
            if (queue is not null) lock (_gate) RemoveQueue(conversationId, queue);
        }
    }

    /// <summary>Executes a whole procedure graph through the canonical backend with the same
    /// conversation gates and turn queue as an assignment execution. The graph is validated
    /// and sequenced by the service (per-step evidence-bound completion, downstream blocking
    /// on the first incomplete step); this controller only admits, queues, and refreshes.</summary>
    public async Task<CollaborativeProcedureOutcome?> ExecuteProcedureAsync(CollaborativeConversation collaboration,
        CollaborativeProcedureGraph graph, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(graph);
        var ensured = await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
        if (ensured is not { } view) return null;
        ChatSpaceCollaborativeTurnRequest? request = null;
        TurnQueue? queue = null;
        var conversationId = Guid.Empty;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Change(state =>
            {
                if (state.IsLoading || state.Conversation is null) throw new InvalidOperationException("Wait for the conversation to finish opening.");
                if (state.IsSafetyLocked) throw new InvalidOperationException("This conversation is safety-locked. Copy and delete remain available.");
                if (_mutations.Contains(state.Conversation.Id)) throw new InvalidOperationException("Wait for the current conversation action to finish before executing a procedure.");
                if (_dualModel.IsActive) throw new NotSupportedException("Dual-model execution cannot be combined with procedure execution on this surface yet.");
                if (!string.Equals(collaboration.ConversationId, state.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The collaborative roster does not belong to the open conversation.");
                var model = SelectedModel(state.Composer)
                    ?? throw new InvalidOperationException("Choose an available model before executing a procedure.");
                var prompt = graph.TopologicalOrder()[0].Description;
                request = new ChatSpaceCollaborativeTurnRequest(_conversations[state.Conversation.Id], prompt, model,
                    null, false, view.BranchId,
                    ToolGrant: CollaborativeToolGrant(collaboration), ActionMode: CurrentSettings.ActionMode)
                    { Options = CurrentSettings.Original };
                return state with { Composer = state.Composer with { IsSending = true },
                    Status = new("Executing procedure", ChatSpaceStatusTone.Progress, true) };
            }, view);
            conversationId = request!.Conversation.Id;
            lock (_gate)
            {
                if (_turns.ContainsKey(conversationId))
                    throw new InvalidOperationException("Wait for the current response to finish before executing a procedure.");
                queue = new TurnQueue { HasActiveItem = true };
                _turns.Add(conversationId, queue);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); throw; }

        using var activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate) queue!.ActiveCancellation = activeCancellation;
        try
        {
            await CheckTurnOptionsAsync(request!.Options, activeCancellation.Token).ConfigureAwait(false);
            var outcome = await _backend.ExecuteProcedureAsync(request, collaboration, graph,
                null, activeCancellation.Token).ConfigureAwait(false);
            lock (_gate) RemoveQueue(conversationId, queue!);
            await RefreshAsync(view,
                outcome.Completed ? "Procedure completed" : $"Procedure stopped: {outcome.Reason}",
                activeCancellation.Token).ConfigureAwait(false);
            return outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Change(state => state with { Composer = state.Composer with { IsSending = false },
                Status = new("Procedure execution failed; steps already completed remain recorded. " + exception.Message, ChatSpaceStatusTone.Error, true) }, view);
            try { await RefreshAsync(view, "Procedure execution failed", CancellationToken.None).ConfigureAwait(false); } catch { /* keep the failure status above */ }
            return null;
        }
        finally
        {
            if (queue is not null) lock (_gate) RemoveQueue(conversationId, queue);
        }
    }

    /// <summary>Builds a linear procedure from every waiting (Assigned) assignment on the
    /// roster — oldest first, each step depending on the previous — and executes it. With
    /// nothing waiting this is an explicit no-op status, never a fabricated procedure.</summary>
    public async Task<CollaborativeProcedureOutcome?> ExecuteWaitingProcedureAsync(CollaborativeConversation collaboration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collaboration);
        var waiting = collaboration.Participants
            .SelectMany(participant => collaboration.AssignmentsFor(participant.ParticipantId))
            .Where(record => record.State == CollaborativeAssignmentState.Assigned)
            .OrderBy(record => record.Sequence)
            .ToArray();
        if (waiting.Length == 0)
        {
            var ensured = await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
            if (ensured is { } view)
                Change(state => state with
                {
                    Status = new("No assigned team tasks are waiting.", ChatSpaceStatusTone.Neutral, true),
                }, view);
            return null;
        }
        var steps = waiting.Select((record, index) => new CollaborativeProcedureStep(
            $"s{index + 1}", record.TaskId, record.ParticipantId, record.Description,
            index == 0 ? null : [$"s{index}"])).ToArray();
        return await ExecuteProcedureAsync(collaboration, new CollaborativeProcedureGraph(steps), cancellationToken)
            .ConfigureAwait(false);
    }

    // The active question/permission card supplies the exact reply. The UI
    // cannot steer by participant name or broadcast a draft to the whole roster.
    private bool WaitingParticipant(ChatSpaceMessage displayed, out TurnQueue queue, out ChatTurnSteering turn)
    {
        queue = null!;
        turn = null!;
        if (_state.IsSafetyLocked || _state.IsLoading || !_state.Composer.IsSending ||
            _state.Conversation is not { } chat || !_turns.TryGetValue(chat.Id, out var active) ||
            !active.AcceptProgress || active.StopRequested || active.Steering is not null ||
            !active.Overlay.TryGetValue(displayed.Id, out var row) || !ReferenceEquals(displayed, row) ||
            !row.IsStreaming || row.Progress.ActiveStage is not (ChatExecutionStage.WaitingForAnswer or ChatExecutionStage.WaitingForApproval) ||
            !active.Participants.TryGetValue(row.Id, out var candidate) ||
            candidate.Conversation != chat.Id || candidate.Branch != chat.CurrentBranchId ||
            candidate.Reply != row.Id || candidate.Operation != row.Progress.LiveOperation ||
            !candidate.CanAccept) return false;
        queue = active;
        turn = candidate;
        return true;
    }

    public bool CanSteerParticipant(ChatSpaceMessage displayed)
    {
        lock (_gate) return WaitingParticipant(displayed, out _, out _);
    }

    public bool TrySteerParticipant(ChatSpaceMessage displayed, ChatSpaceComposer draft)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_state.Composer, draft) || draft.IsEditing || draft.Inline.Count != 0 ||
                draft.Attachments.Count != 0 || draft.Tools.Count != 0 ||
                !WaitingParticipant(displayed, out var queue, out var turn) ||
                turn.Offer(draft.Draft) is not { } receipt) return false;
            queue.Steering = new(turn, receipt, _composerVersion, draft);
            return true;
        }
    }

    /// <summary>Requests cancellation of the active operation in the current conversation.</summary>
    public bool StopActiveResponse()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            if (_state.Conversation is not { } conversation || !_turns.TryGetValue(conversation.Id, out var queue)) return false;
            if (queue.StopRequested) return false;
            active = queue.ActiveCancellation;
            if (active is null)
            {
                if (!queue.HasActiveItem && queue.Pending.Count == 0) return false;
                queue.StopRequested = true;
                return true;
            }
            if (active.IsCancellationRequested) return false;
            queue.StopRequested = true;
        }
        try { active.Cancel(); return true; }
        catch (ObjectDisposedException) { return false; }
    }

    public bool CanStopActiveResponse
    {
        get
        {
            lock (_gate)
            {
                if (_state.Conversation is not { } conversation || !_turns.TryGetValue(conversation.Id, out var queue)) return false;
                if (queue.StopRequested) return false;
                return queue.ActiveCancellation is { } active
                    ? !active.IsCancellationRequested
                    : queue.HasActiveItem || queue.Pending.Count > 0;
            }
        }
    }

    private async Task RunQueueAsync(TurnQueue queue, Guid conversationId, CancellationToken token, Action<Action>? originalSource)
    {
        while (true)
        {
            Submission item;
            lock (_gate)
            {
                if (queue.Pending.Count == 0) { RemoveQueue(conversationId, queue); return; }
                item = queue.Pending.Dequeue(); queue.Overlay.Clear(); queue.AcceptProgress = true; queue.HasActiveItem = true;
            }
            using var activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool stopRequested;
            lock (_gate)
            {
                queue.ActiveCancellation = activeCancellation;
                stopRequested = queue.StopRequested;
                queue.StopRequested = false;
            }
            var operationToken = activeCancellation.Token;
            var acknowledged = false;
            var inputAccepted = 0;
            ChatMessage? acceptedUserInput = null;
            string? terminalRefusal = null;
            try
            {
                if (stopRequested) activeCancellation.Cancel();
                // Selected tools are revalidated against the actual saved draft.
                // Keep the submitted snapshot until its input is acknowledged.
                if (item.DraftOwner is { } owner && item.Composer.Tools.Count != 0)
                    await SaveDraftSnapshotAsync(conversationId, owner.BranchId, item.Composer, operationToken, owner)
                        .ConfigureAwait(false);
                else await SaveCurrentDraftAsync(item.View, operationToken).ConfigureAwait(false);
                await CheckTurnOptionsAsync(item.Request.Options, operationToken).ConfigureAwait(false);
                var originalRequest = item.Request with { OriginalSource = originalSource, InputAccepted = (message, _) =>
                {
                    if (message.ConversationId != conversationId || message.Role != MessageRole.User)
                        throw new InvalidOperationException("The accepted input does not belong to this submitted conversation.");
                    Interlocked.Exchange(ref acceptedUserInput, message);
                    Interlocked.Exchange(ref inputAccepted, 1);
                    return item.Composer.Tools.Count == 0 ? Task.CompletedTask :
                        SaveCurrentDraftAsync(item.View, CancellationToken.None);
                } };
                var progress = new InlineProgress(value =>
                {
                    if (value.Kind == ChatStreamEventKind.PreflightFailed)
                        terminalRefusal = "Capability check failed. " + string.Join("; ", value.PreflightResult?.Missing.Select(requirement => requirement.Reason) ?? []);
                    if (value.Kind == ChatStreamEventKind.AssistantUpdate &&
                        (operationToken.IsCancellationRequested || value.Updates is not { } update ||
                            Volatile.Read(ref acceptedUserInput)?.Id != update.UserMessageId)) return;
                    // PermissionRequired is a non-terminal inline card. Stream publishes it while
                    // the original tool call remains pending for the user's approval action.
                    Stream(queue, item, value);
                });
                if (item.Team is { } team)
                {
                    var request = new ChatSpaceCollaborativeTurnRequest(originalRequest.Conversation, originalRequest.Prompt,
                        originalRequest.Model, team.Recipients, team.Broadcast, originalRequest.BranchId,
                        // Only the current authenticated roster can resolve inherited permissions.
                        ActionMode: originalRequest.ActionMode)
                    {
                        OriginalSource = originalSource, Coordination = team.Coordination, Options = originalRequest.Options,
                        QuestionSurface = QuestionSurface,
                        InlineInput = originalRequest.InlineInput,
                        SelectedTools = item.Composer.Tools, AttachmentIds = originalRequest.AttachmentIds,
                        InputAccepted = originalRequest.InputAccepted
                    };
                    team.Outcome = await _backend.SendCollaborativeAsync(request, team.Roster, progress,
                        operationToken).ConfigureAwait(false);
                }
                else await _backend.SendAsync(originalRequest, progress, operationToken).ConfigureAwait(false);
                if (terminalRefusal is not null) throw new InvalidOperationException(terminalRefusal);
                acknowledged = true;
                lock (_gate) queue.AcceptProgress = false;
                bool finished;
                lock (_gate)
                {
                    finished = queue.Pending.Count == 0;
                    if (finished) RemoveQueue(conversationId, queue);
                }
                var status = !finished ? "Sending queued message" : item.Team?.Outcome switch
                {
                    { CancelledParticipantIds.Count: > 0 } => "Some assistants stopped before replying.",
                    { StoppedForNoProgress: true } => "The team stopped after repeated replies.",
                    { RespondedParticipantIds.Count: 0 } => "No assistant responded to this message.",
                    { DeclinedParticipantIds.Count: > 0 } => "Some assistants declined this message.",
                    _ => "Response complete"
                };
                await RefreshAsync(item.View, status, operationToken).ConfigureAwait(false);
                await SaveCurrentDraftAsync(item.View, operationToken).ConfigureAwait(false);
                if (finished) return;
            }
            catch (Exception exception)
            {
                Submission[] pending;
                lock (_gate)
                { queue.AcceptProgress = false; pending = queue.Pending.ToArray(); queue.Pending.Clear(); RemoveQueue(conversationId, queue); }
                // Recover all admitted text; never overwrite a draft edited since admission.
                // Once execution acknowledged, a later presentation/read failure cannot make
                // that completed request eligible for recovery and accidental replay.
                var hasAcceptedInput = Volatile.Read(ref inputAccepted) != 0;
                var explicitlyStopped = exception is OperationCanceledException && activeCancellation.IsCancellationRequested && !token.IsCancellationRequested;
                var recovered = acknowledged || hasAcceptedInput ? pending : new[] { item }.Concat(pending).ToArray();
                // Multi-author progress cannot be saved as an ordinary single-model
                // response. Its branch writer owns each actual attributed reply.
                ChatSpaceMessage[] partialMessagesToPersist = item.Team is null && hasAcceptedInput && !acknowledged && exception is OperationCanceledException
                    ? queue.Overlay.Values.Where(message => message.Role == MessageRole.Assistant && message.IsStreaming &&
                        !string.IsNullOrWhiteSpace(message.Content)).ToArray()
                    : [];
                Exception? partialPersistenceFailure = null;
                foreach (var partial in partialMessagesToPersist)
                {
                    try
                    {
                        // This marks the durable message only. The ordinary Chat path has
                        // no canonical resumable RequestID/checkpoint here, so this must
                        // never be interpreted as permission to offer Resume.
                        var metadata = JsonSerializer.Serialize(new
                        {
                            responseState = explicitlyStopped ? "Stopped" : "Interrupted",
                            isPartial = true,
                            toolActivities = partial.ToolActivities.Where(item => !item.IsRunning)
                        });
                        var saved = new ChatMessage(partial.Id, conversationId, MessageRole.Assistant, partial.Content,
                            partial.SpeakerLabel, partial.ModelName, metadata, DateTimeOffset.UtcNow);
                        await _backend.PersistStoppedPartialAsync(conversationId,
                            item.View.BranchId ?? throw new InvalidOperationException("The stopped response has no canonical branch."),
                            Volatile.Read(ref acceptedUserInput) ?? throw new InvalidOperationException("The canonical accepted user input is unavailable."),
                            saved, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception persistFailure)
                    {
                        partialPersistenceFailure = persistFailure;
                        break;
                    }
                }
                var failureStatus = acknowledged
                    ? "The response completed, but its view could not refresh. " + exception.Message
                    : exception is OperationCanceledException && partialMessagesToPersist.Length > 0
                        ? partialPersistenceFailure is null
                            ? hasAcceptedInput
                                ? (explicitlyStopped ? "Response stopped." : "Response interrupted.") + " Its partial text was saved in this conversation. The accepted user message remains saved and will not be replayed automatically."
                                : (explicitlyStopped ? "Response stopped." : "Response interrupted.") + " Its partial text was saved in this conversation; draft content was recovered. Review before resending."
                            : hasAcceptedInput
                                ? (explicitlyStopped ? "Response stopped." : "Response interrupted.") + " Partial text remains visible here but could not be saved. The accepted user message remains saved and will not be replayed automatically. Storage error: " + partialPersistenceFailure.Message
                                : (explicitlyStopped ? "Response stopped" : "Response interrupted") + ", but its partial text could not be saved. It remains visible here; draft content was recovered. Storage error: " + partialPersistenceFailure.Message
                        : exception is OperationCanceledException && explicitlyStopped && hasAcceptedInput
                            ? "Response stopped. The accepted user message remains saved; no partial reply was available to retain. It will not be replayed automatically."
                        : exception is OperationCanceledException && explicitlyStopped
                            ? "Response stopped before the user input was accepted; its draft content was recovered."
                        : hasAcceptedInput
                            ? "Your message was saved, but the response did not complete. Review the conversation before retrying. " + exception.Message
                            : exception is OperationCanceledException
                                ? "Sending interrupted. Draft content was recovered; review the conversation before resending."
                                : exception.Message;
                if (item.Team is not null && exception is not OperationCanceledException)
                {
                    // Participant exceptions can contain provider diagnostics or
                    // details of other work. Describe only the confirmed state.
                    failureStatus = acknowledged
                        ? "The response finished. Reopen the chat to refresh it."
                        : hasAcceptedInput
                            ? "Your message was saved. Some replies did not finish. Check the conversation before sending again."
                            : exception switch
                            {
                                ConversationDraftConflictException => "The draft changed in another view. Review both versions before sending.",
                                UnauthorizedAccessException => "Check this chat’s permissions before sending again.",
                                System.Net.Http.HttpRequestException => "Check the model connection before sending again.",
                                _ => "Couldn’t send this message. Review the members and their models, then try again."
                            };
                }
                if (item.Team is not null && hasAcceptedInput && !acknowledged && !token.IsCancellationRequested)
                {
                    // A failed participant does not undo the input or a
                    // sibling's completed reply. Restore their actual title,
                    // attachments and authorship from the current branch.
                    try { await RefreshAsync(item.View, failureStatus, token).ConfigureAwait(false); }
                    catch (Exception refreshFailure) when (refreshFailure is not OperationCanceledException)
                    {
                        failureStatus += " Reopen this chat to check its saved messages.";
                    }
                }
                var failureTone = exception is OperationCanceledException && !acknowledged && partialPersistenceFailure is null
                    ? ChatSpaceStatusTone.Neutral
                    : ChatSpaceStatusTone.Error;
                Change(state =>
                {
                    var composer = state.Composer;
                    _composerVersion++;
                    // A provider fault can end a stream as well as Stop. Retire
                    // only the failed submission's overlays and permission card.
                    if (!acknowledged && !_turns.ContainsKey(conversationId))
                    {
                        if (state.PermissionCard is { } pendingCard &&
                            _remediations?.CanResume(pendingCard.RequestId) != true)
                            state = state with { PermissionCard = null };
                        foreach (var (messageId, message) in queue.Overlay.ToArray())
                            if (message.Role == MessageRole.Assistant && message.IsStreaming)
                            {
                                queue.Overlay[messageId] = message with
                                { IsStreaming = false, Progress = default, ProgressLabel = message.Content.Length > 0
                                    ? explicitlyStopped ? "Stopped · partial response" : "Interrupted · partial response"
                                    : explicitlyStopped ? "Stopped" : "Interrupted" };
                            }
                        if (state.Conversation is { } current && current.Id == conversationId)
                        {
                            var messages = current.Messages.Select(message =>
                                message.IsStreaming ? queue.Overlay.GetValueOrDefault(message.Id) ?? message : message).ToList();
                            // Refresh can restore a completed sibling while
                            // an earlier interrupted row has no storage entry.
                            // Insert missing rows ahead of their next sibling,
                            // preserving every persisted row and its order.
                            var insertAt = messages.Count;
                            foreach (var pendingRow in queue.Overlay.Values.Reverse())
                            {
                                var present = messages.FindLastIndex(row => row.Id == pendingRow.Id);
                                if (present >= 0) insertAt = present;
                                else messages.Insert(insertAt, pendingRow);
                            }
                            state = state with { Conversation = current with { Messages = messages } };
                        }
                    }
                    return state with { Composer = RecoverInline(composer, recovered) with
                        { IsSending = _turns.ContainsKey(conversationId) },
                        Status = new(failureStatus, failureTone, true) };
                }, item.View);
                bool current; lock (_gate) current = Matches(item.View);
                if (current)
                {
                    // A real CAS refusal already proves this original baseline is
                    // stale. Keep the recovered live input and do not retry it.
                    if (exception is not ConversationDraftConflictException)
                        try { await SaveCurrentDraftAsync(item.View, CancellationToken.None).ConfigureAwait(false); }
                        catch (ConversationDraftConflictException conflict) { Fail(conflict, item.View); }
                }
                else if (recovered.Length > 0)
                {
                    ChatSpaceComposer previous;
                    lock (_gate) previous = _draftWrites.TryGetValue((conversationId, item.View.BranchId), out var saved) &&
                        ReferenceEquals(saved.Owner, item.DraftOwner)
                        ? saved.Composer : item.Composer with { Draft = "", Attachments = [], Inline = [], Tools = [] };
                    var retained = recovered.Any(value => ReferenceEquals(value.Composer, previous))
                        ? previous : RecoverInline(previous, recovered);
                    bool conflict = exception is ConversationDraftConflictException;
                    if (!conflict)
                        try { await SaveDraftSnapshotAsync(conversationId, item.View.BranchId, retained,
                            CancellationToken.None, item.DraftOwner).ConfigureAwait(false); }
                        catch (ConversationDraftConflictException) { conflict = true; }
                    if (conflict && item.DraftOwner is { } originalOwner)
                        lock (_gate) _conflictedRecoveryDrafts[(conversationId, item.View.BranchId)] =
                            new(retained, originalOwner, retained.Draft);
                }
                if (exception is OperationCanceledException && token.IsCancellationRequested) throw;
                return;
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(queue.ActiveCancellation, activeCancellation)) queue.ActiveCancellation = null;
                    queue.HasActiveItem = false;
                }
            }
        }
    }
    private void RemoveQueue(Guid conversationId, TurnQueue queue)
    {
        if (_turns.TryGetValue(conversationId, out var actual) && ReferenceEquals(actual, queue))
            _turns.Remove(conversationId);
    }
    private void Stream(TurnQueue queue, Submission submission, ChatStreamEvent value)
    {
        Change(state =>
        {
            if (!queue.AcceptProgress || state.Conversation is not { } conversation) return state;
            var overlay = queue.Overlay;
            if (submission.Team is { } roster && value.Steering is { } steeringTurn &&
                steeringTurn.Reply == value.MessageId && steeringTurn.Operation == value.ProgressOperation &&
                steeringTurn.Conversation == conversation.Id && steeringTurn.Branch == conversation.CurrentBranchId &&
                roster.Coordination.BranchId == steeringTurn.Branch &&
                overlay.TryGetValue(steeringTurn.Input, out var inputRow) && inputRow.Role == MessageRole.User &&
                overlay.TryGetValue(steeringTurn.Reply, out var replyRow) && replyRow.IsStreaming &&
                replyRow.Progress.LiveOperation == steeringTurn.Operation)
            {
                if (value.Kind == ChatStreamEventKind.StageChanged)
                    queue.Participants[steeringTurn.Reply] = steeringTurn;
                if (value.Kind == ChatStreamEventKind.SteeringAccepted && queue.Steering is { } pendingSteer &&
                    ReferenceEquals(pendingSteer.Turn, steeringTurn) && value.SteeringReceipt == pendingSteer.Receipt)
                {
                    queue.Steering = null;
                    // The model, not the click, accepted this text. Never
                    // consume a later edit, even an identical replacement.
                    if (pendingSteer.Revision == _composerVersion && ReferenceEquals(state.Composer, pendingSteer.Draft))
                    {
                        _composerVersion++;
                        state = state with { Composer = state.Composer with { Draft = string.Empty } };
                    }
                }
            }
            if (value.Kind is ChatStreamEventKind.UserMessage or ChatStreamEventKind.AssistantCompleted && value.Message is { } message)
            {
                if (message.ConversationId != conversation.Id) return state;
                overlay[message.Id] = new(message.Id, message.Role, message.Content,
                    message.Role == MessageRole.User ? "You" : message.AgentName ?? "Haven",
                    message.CreatedAt.LocalDateTime.ToString("g"), message.ModelName, [], [],
                    ChatTranscriptMetadata.ReadToolActivities(message), message.Role == MessageRole.Assistant && submission.Team is null,
                    CanEdit: message.Role == MessageRole.User)
                {
                    InlineChips = ChatInlineInput.Read(message),
                    Progress = message.Role == MessageRole.Assistant ? ChatResponseProgress.For(message) : default
                };
                if (value.Kind == ChatStreamEventKind.UserMessage && message.Role == MessageRole.User &&
                    submission.Team is not null && value.QueuedTeamReplies is { } replies)
                {
                    // Each actual start and storage receipt replaces its own
                    // pending row by ID. A queue position is never a reply.
                    foreach (var slot in replies)
                        overlay.TryAdd(slot.Id, new(slot.Id, MessageRole.Assistant, "", slot.Member, "Now", slot.Model,
                            [], [], [], false, IsStreaming: true, ProgressLabel: "Waiting to start")
                        { IsUncommitted = true });
                }
            }
            else if (value.Kind == ChatStreamEventKind.AssistantStarted && value.MessageId is { } started)
                overlay[started] = new(started, MessageRole.Assistant, string.Empty, value.Agent ?? "Haven", "Now", value.Model,
                    [], [], [], false, IsStreaming: true, ProgressLabel: "Preparing response…")
                { IsUncommitted = submission.Team is not null, Progress = value.DisplayProgress?.Read(started, string.Empty) ?? default };
            else if (value.Kind == ChatStreamEventKind.AssistantUpdate)
            {
                if (value.Updates is not { } updates || value.MessageId != updates.MessageId ||
                    value.ProgressOperation != updates.OperationId ||
                    !updates.Matches(conversation.Id, conversation.CurrentBranchId, updates.MessageId) ||
                    !overlay.TryGetValue(updates.MessageId, out var pending) || !pending.IsStreaming ||
                    pending.Role != MessageRole.Assistant || pending.Progress.LiveOperation != updates.OperationId ||
                    !overlay.TryGetValue(updates.UserMessageId, out var input) || input.Role != MessageRole.User)
                    return state;
                if (submission.Team is { } team)
                {
                    if (updates.ParticipantId is not { } participant ||
                        team.Coordination.BranchId != conversation.CurrentBranchId ||
                        team.Coordination.Roster?.ParticipantIds.Contains(participant, StringComparer.Ordinal) != true)
                        return state;
                }
                else if (updates.ParticipantId is not null) return state;
                overlay[pending.Id] = pending with { Progress = pending.Progress with { Updates = updates } };
            }
            else if (value.MessageId is { } id && overlay.TryGetValue(id, out var current))
                overlay[id] = value.Kind switch
                {
                    ChatStreamEventKind.AssistantDelta => current with { Content = current.Content + value.Delta, ProgressLabel = "Writing response…" },
                    // Only the producer’s public stage belongs in the transcript.
                    ChatStreamEventKind.ThinkingDelta => current with { ProgressLabel = "Thinking…" },
                    ChatStreamEventKind.StageChanged when value.DisplayProgress is { } clock =>
                        current with { Progress = clock.Read(id, current.Content) with
                            { Updates = current.Progress.Updates?.OperationId == value.ProgressOperation ? current.Progress.Updates : null } },
                    ChatStreamEventKind.ToolActivity when value.ToolActivity is { } activity => current with
                        { ToolActivities = ChatTranscriptMetadata.MergeToolActivity(current.ToolActivities, activity), ProgressLabel = activity.Title },
                    _ => current
                };
            var merged = conversation.Messages.Select(message => overlay.GetValueOrDefault(message.Id) ?? message).ToList();
            merged.AddRange(overlay.Values.Where(message => !conversation.Messages.Any(existing => existing.Id == message.Id)));
            var status = value.Kind == ChatStreamEventKind.PermissionRequired ? "Permission required for the next action."
                : value.Kind == ChatStreamEventKind.PreflightFailed ? "The request could not pass capability checks." : "Receiving response";
            // This is the non-canonical inline Chat observation only. Canonical Task
            // permission reviews retain their own source-bound owner and may not enter here.
            var permissionCard = state.PermissionCard;
            if (value.Kind == ChatStreamEventKind.PermissionRequired && value.CanonicalTaskContext is null &&
                value.MessageId is { } assistantId && assistantId != Guid.Empty &&
                value.PermissionRequest is { } request && request.Id != Guid.Empty &&
                (request.Type is RemediationType.PermissionRequest or RemediationType.Confirmation) &&
                !_submittedPermissionRequests.Contains(request.Id) && _remediations?.CanResume(request.Id) == true)
                permissionCard = new ChatSpacePermissionCard(request.Id, assistantId, request.Title, request.Explanation,
                    Array.AsReadOnly(request.AllowedActions.ToArray()),
                    _remediations is not null &&
                    (request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended));
            else if (permissionCard is not null &&
                (_remediations?.CanResume(permissionCard.RequestId) != true ||
                 value.Kind == ChatStreamEventKind.AssistantCompleted && value.Message?.Id == permissionCard.AssistantMessageId))
                permissionCard = null;
            return state with
            {
                Conversation = conversation with { Messages = merged },
                Status = new(permissionCard is null ? status : "Permission required for the next action.",
                    ChatSpaceStatusTone.Progress, false),
                PermissionCard = permissionCard
            };
        }, submission.View);
    }
}
