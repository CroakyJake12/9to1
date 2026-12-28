using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    private const int MaxSendQueue = 8;
    private sealed record Submission(View View, ChatSpaceTurnRequest Request, ChatSpaceComposer Composer, ConversationDraftWriteOwner? DraftOwner);
    private sealed class TurnQueue
    {
        public Queue<Submission> Pending { get; } = new();
        public Dictionary<Guid, ChatSpaceMessage> Overlay { get; } = [];
        public bool AcceptProgress;
        public CancellationTokenSource? ActiveCancellation;
        public bool HasActiveItem;
        public bool StopRequested;
    }
    private readonly Dictionary<Guid, TurnQueue> _turns = [];
    private sealed class InlineProgress(Action<ChatStreamEvent> report) : IProgress<ChatStreamEvent>
    { public void Report(ChatStreamEvent value) => report(value); }

    public async Task SendAsync(CancellationToken cancellationToken = default)
    {
        if (State.Composer.IsEditing && State.Composer.EditingMessageId is { } editId)
        { await ConfirmEditAsync(editId, cancellationToken).ConfigureAwait(false); return; }
        var ensured = await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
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
                if (string.IsNullOrWhiteSpace(composer.Draft) && composer.Attachments.Count == 0) return state;
                var model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(composer.SelectedModelName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Choose an available model before sending.");
                var id = state.Conversation.Id;
                if (!_turns.TryGetValue(id, out queue)) { queue = new(); _turns.Add(id, queue); start = true; }
                if (queue.StopRequested) throw new InvalidOperationException("Wait for the stopping response to settle before sending.");
                if (queue.Pending.Count >= MaxSendQueue) throw new InvalidOperationException($"Message queue is full ({MaxSendQueue}).");
                submission = new(view, new(_conversations[id], composer.Draft.Trim(), model,
                    composer.Attachments.Select(item => item.Id).ToArray(), _threadSettings.ActionMode, _threadSettings.ResponseMode, BranchId: view.BranchId),
                    composer, CaptureDraftOwner(view));
                _composerVersion++;
                queue.Pending.Enqueue(submission);
                return state with { Composer = composer with { Draft = string.Empty, Attachments = [], IsSending = true },
                    Status = new(start ? "Sending message" : "Message queued for this conversation", ChatSpaceStatusTone.Progress, true) };
            }, view);
            if (submission is null || queue is null) return;
            if (start) await RunQueueAsync(queue, submission.Request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
    }

    /// <summary>Sends the current composer draft as one collaborative (Multi-Agent/Team) turn
    /// through the canonical backend. The collaboration roster/routing stays in
    /// <see cref="CollaborativeConversation"/>; this controller applies the same composer,
    /// safety, mutation and dual-model gates as an ordinary send, clears the draft only once
    /// the turn is admitted, registers the turn in the existing per-conversation queue so Stop
    /// works, and refreshes from the canonical repository so exactly the persisted attributed
    /// messages appear. Composer attachments are refused rather than silently dropped; tool
    /// execution follows the request's grant/action-mode context through backend and executor.</summary>
    public async Task<CollaborativeTurnOutcome?> SendCollaborativeAsync(CollaborativeConversation collaboration,
        IEnumerable<string>? directedParticipantIds = null, bool directedToAllAgents = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collaboration);
        if (State.Composer.IsEditing)
            throw new InvalidOperationException("Finish editing the current message before sending a team turn.");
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
                if (_mutations.Contains(state.Conversation.Id)) throw new InvalidOperationException("Wait for the current conversation action to finish before sending.");
                if (_dualModel.IsActive) throw new NotSupportedException("Dual-model execution cannot be combined with a collaborative turn on this surface yet.");
                if (!string.Equals(collaboration.ConversationId, state.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The collaborative roster does not belong to the open conversation.");
                var composer = state.Composer;
                if (string.IsNullOrWhiteSpace(composer.Draft)) return state;
                if (composer.Attachments.Count > 0)
                    throw new InvalidOperationException("Collaborative team turns are text-only right now; remove attachments or send an ordinary message.");
                var model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(composer.SelectedModelName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Choose an available model before sending.");
                request = new ChatSpaceCollaborativeTurnRequest(_conversations[state.Conversation.Id], composer.Draft.Trim(), model,
                    directedParticipantIds?.ToArray(), directedToAllAgents, view.BranchId,
                    ToolGrant: CollaborativeToolGrant(collaboration), ActionMode: _threadSettings.ActionMode);
                _composerVersion++;
                return state with { Composer = composer with { Draft = string.Empty, IsSending = true },
                    Status = new("Sending team message", ChatSpaceStatusTone.Progress, true) };
            }, view);
            if (request is null) return null;
            conversationId = request.Conversation.Id;
            lock (_gate)
            {
                if (_turns.ContainsKey(conversationId))
                    throw new InvalidOperationException("Wait for the current response to finish before sending a team turn.");
                queue = new TurnQueue { HasActiveItem = true };
                _turns.Add(conversationId, queue);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); throw; }

        using var activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate) queue!.ActiveCancellation = activeCancellation;
        try
        {
            var outcome = await _backend.SendCollaborativeAsync(request, collaboration, null, activeCancellation.Token).ConfigureAwait(false);
            // Retire the queue before refreshing so the loaded state is not stuck at IsSending.
            lock (_gate) RemoveQueue(conversationId, queue!);
            await RefreshAsync(view, "Team response complete", activeCancellation.Token).ConfigureAwait(false);
            return outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The turn may have persisted its user message before failing; never silently
            // restore the draft for replay. Surface the failure and refresh to the truth.
            Change(state => state with { Composer = state.Composer with { IsSending = false },
                Status = new("Team turn failed; check the conversation before retrying. " + exception.Message, ChatSpaceStatusTone.Error, true) }, view);
            try { await RefreshAsync(view, "Team turn failed", CancellationToken.None).ConfigureAwait(false); } catch { /* keep the failure status above */ }
            return null;
        }
        finally
        {
            if (queue is not null) lock (_gate) RemoveQueue(conversationId, queue);
        }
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
                var model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(state.Composer.SelectedModelName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Choose an available model before executing an assignment.");
                request = new ChatSpaceCollaborativeTurnRequest(_conversations[state.Conversation.Id], next.Description, model,
                    null, false, view.BranchId,
                    ToolGrant: CollaborativeToolGrant(collaboration), ActionMode: _threadSettings.ActionMode);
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
            var outcome = await _backend.ExecuteAssignmentAsync(request!, collaboration, next.TaskId, next.ParticipantId,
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
                var model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(state.Composer.SelectedModelName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Choose an available model before executing a procedure.");
                var prompt = graph.TopologicalOrder()[0].Description;
                request = new ChatSpaceCollaborativeTurnRequest(_conversations[state.Conversation.Id], prompt, model,
                    null, false, view.BranchId,
                    ToolGrant: CollaborativeToolGrant(collaboration), ActionMode: _threadSettings.ActionMode);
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
            var outcome = await _backend.ExecuteProcedureAsync(request!, collaboration, graph,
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

    private async Task RunQueueAsync(TurnQueue queue, Guid conversationId, CancellationToken token)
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
                // A queued operation must not erase text composed after its admission.
                await SaveCurrentDraftAsync(item.View, operationToken).ConfigureAwait(false);
                var originalRequest = item.Request with { InputAccepted = (message, _) =>
                {
                    if (message.ConversationId != conversationId || message.Role != MessageRole.User)
                        throw new InvalidOperationException("The accepted input does not belong to this submitted conversation.");
                    Interlocked.Exchange(ref acceptedUserInput, message);
                    Interlocked.Exchange(ref inputAccepted, 1);
                    return Task.CompletedTask;
                } };
                await _backend.SendAsync(originalRequest, new InlineProgress(value =>
                {
                    if (value.Kind == ChatStreamEventKind.PreflightFailed)
                        terminalRefusal = "Capability check failed. " + string.Join("; ", value.PreflightResult?.Missing.Select(requirement => requirement.Reason) ?? []);
                    // PermissionRequired is a non-terminal inline card. Stream publishes it while
                    // the original tool call remains pending for the user's approval action.
                    Stream(queue, item, value);
                }), operationToken).ConfigureAwait(false);
                if (terminalRefusal is not null) throw new InvalidOperationException(terminalRefusal);
                acknowledged = true;
                lock (_gate) queue.AcceptProgress = false;
                bool finished;
                lock (_gate)
                {
                    finished = queue.Pending.Count == 0;
                    if (finished) RemoveQueue(conversationId, queue);
                }
                await RefreshAsync(item.View, finished ? "Response complete" : "Sending queued message", operationToken).ConfigureAwait(false);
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
                var text = string.Join("\n\n", recovered.Select(value => value.Composer.Draft).Where(value => value.Length > 0));
                var attachments = recovered.SelectMany(value => value.Composer.Attachments).DistinctBy(value => value.Id).ToArray();
                ChatSpaceMessage[] partialMessagesToPersist = hasAcceptedInput && !acknowledged && exception is OperationCanceledException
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
                            toolActivities = partial.ToolActivities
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
                var failureTone = exception is OperationCanceledException && !acknowledged && partialPersistenceFailure is null
                    ? ChatSpaceStatusTone.Neutral
                    : ChatSpaceStatusTone.Error;
                Change(state =>
                {
                    var composer = state.Composer;
                    _composerVersion++;
                    // Cancellation can arrive after one or more streamed deltas. Do not
                    // leave that visible partial reply looking like a live response once
                    // the queue has been retired; retain its text and expose the actual
                    // stopped state instead of silently discarding the activity witness.
                    if (exception is OperationCanceledException)
                    {
                        foreach (var (messageId, message) in queue.Overlay.ToArray())
                            if (message.Role == MessageRole.Assistant && message.IsStreaming)
                            {
                                queue.Overlay[messageId] = message with
                                { IsStreaming = false, ProgressLabel = message.Content.Length > 0
                                    ? explicitlyStopped ? "Stopped · partial response" : "Interrupted · partial response"
                                    : explicitlyStopped ? "Stopped" : "Interrupted" };
                            }
                        if (state.Conversation is { } current && current.Id == conversationId)
                        {
                            var messages = current.Messages.Select(message => queue.Overlay.GetValueOrDefault(message.Id) ?? message).ToList();
                            messages.AddRange(queue.Overlay.Values.Where(message => !current.Messages.Any(existing => existing.Id == message.Id)));
                            state = state with { Conversation = current with { Messages = messages } };
                        }
                    }
                    return state with { Composer = composer with
                        { Draft = string.IsNullOrEmpty(text) ? composer.Draft : string.IsNullOrEmpty(composer.Draft) ? text : composer.Draft + "\n\n" + text,
                          Attachments = composer.Attachments.Concat(attachments).DistinctBy(value => value.Id).ToArray(), IsSending = _turns.ContainsKey(conversationId) },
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
                        ? saved.Composer : item.Composer with { Draft = string.Empty, Attachments = [] };
                    var retained = previous with
                    {
                        Draft = string.IsNullOrEmpty(previous.Draft) ? text : previous.Draft + "\n\n" + text,
                        Attachments = previous.Attachments.Concat(attachments).DistinctBy(value => value.Id).ToArray()
                    };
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
            if (value.Kind is ChatStreamEventKind.UserMessage or ChatStreamEventKind.AssistantCompleted && value.Message is { } message)
            {
                if (message.ConversationId != conversation.Id) return state;
                overlay[message.Id] = new(message.Id, message.Role, message.Content,
                    message.Role == MessageRole.User ? "You" : message.AgentName ?? "Haven",
                    message.CreatedAt.LocalDateTime.ToString("g"), message.ModelName, [], [], [], message.Role == MessageRole.Assistant);
            }
            else if (value.Kind == ChatStreamEventKind.AssistantStarted && value.MessageId is { } started)
                overlay[started] = new(started, MessageRole.Assistant, string.Empty, value.Agent ?? "Haven", "Now", value.Model,
                    [], [], [], false, IsStreaming: true, ProgressLabel: "Preparing response…");
            else if (value.MessageId is { } id && overlay.TryGetValue(id, out var current))
                overlay[id] = value.Kind switch
                {
                    ChatStreamEventKind.AssistantDelta => current with { Content = current.Content + value.Delta, ProgressLabel = "Writing response…" },
                    ChatStreamEventKind.ThinkingDelta => current with { Thinking = (current.Thinking ?? string.Empty) + value.Thinking, ProgressLabel = "Reasoning…" },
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
                !_submittedPermissionRequests.Contains(request.Id))
                permissionCard = new ChatSpacePermissionCard(request.Id, assistantId, request.Title, request.Explanation,
                    Array.AsReadOnly(request.AllowedActions.ToArray()),
                    _remediations is not null &&
                    (request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended));
            else if (value.Kind == ChatStreamEventKind.AssistantCompleted && value.Message?.Id == permissionCard?.AssistantMessageId)
                permissionCard = null;
            return state with
            {
                Conversation = conversation with { Messages = merged },
                Status = new(status, ChatSpaceStatusTone.Progress, false),
                PermissionCard = permissionCard
            };
        }, submission.View);
    }
}
