using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Haven.Application;

/// <summary>User-facing visibility of assistant-to-assistant chat in a Team/Multi-Agent
/// conversation (SPUI-160). Presentation only: it never disables coordination, deletes the
/// authoritative history, or hides safety/permission events.</summary>
public enum AssistantAssistantChatVisibility { All = 0, Relevant = 1, None = 2 }

/// <summary>How a shared conversation coordinates its participants (SPUI-157). Dulche-style
/// automatic coordination needs no permanent leader; a designated leader proposes assignments
/// while this coordinator still enforces routing, scope intersection and bounds.</summary>
public enum CollaborativeCoordinationMode { Automatic = 0, DesignatedLeader = 1 }

public enum CollaborativeMessageKind
{
    User = 0,
    AssistantToUser = 1,
    AssistantToAssistant = 2,
    Assignment = 3,
    ApprovalRequest = 4,
    Safety = 5,
    TaskResult = 6,
    System = 7,
}

/// <summary>One permanent participant in a Multi-Agent Chat or persistent Assistant Team.
/// Identity is the stable <see cref="ParticipantId"/>; display name, inference slot and model
/// routing may change without changing who authored a message (SPC-043). The same underlying
/// model may serve many participants concurrently — each keeps distinct instructions, memory
/// scope, role and tool permissions.</summary>
public sealed record CollaborativeParticipant(
    string ParticipantId,
    string DisplayName,
    string Role,
    string Instructions,
    string MemoryScopeId,
    IReadOnlySet<string> ToolPermissions,
    string? ModelId = null,
    bool CanMessageAgents = true,
    string? Responsibility = null)
{
    public static CollaborativeParticipant Create(string participantId, string displayName, string role,
        string instructions, string memoryScopeId, IEnumerable<string>? toolPermissions = null,
        string? modelId = null, bool canMessageAgents = true, string? responsibility = null)
    {
        if (string.IsNullOrWhiteSpace(participantId)) throw new ArgumentException("Participant identity is required.", nameof(participantId));
        if (string.IsNullOrWhiteSpace(memoryScopeId)) throw new ArgumentException("A private memory scope is required per participant.", nameof(memoryScopeId));
        return new(participantId.Trim(), displayName ?? "", role ?? "", instructions ?? "", memoryScopeId.Trim(),
            (toolPermissions ?? []).ToImmutableHashSet(StringComparer.Ordinal), modelId, canMessageAgents, responsibility);
    }
}

/// <summary>One immutable-authored message in the shared durable log. The coordinator stamps
/// <see cref="AuthorParticipantId"/> from the actual run that produced the reply; an executor
/// cannot forge another participant's authorship or a completion claim.</summary>
public sealed record CollaborativeMessage(
    string MessageId,
    string ConversationId,
    string AuthorParticipantId,
    CollaborativeMessageKind Kind,
    string Content,
    IReadOnlyList<string> DirectedParticipantIds,
    bool DirectedToAllAgents,
    bool Relevant,
    long Sequence,
    string? InReplyToMessageId = null,
    string? TaskId = null);

/// <summary>A run request issued by the coordinator to one participant's executor. The context
/// snapshot contains only messages eligible for that participant plus their own private notes —
/// never another participant's private memory (SPUI-161, SPC-043).</summary>
public sealed record CollaborativeRunRequest(
    string RunId,
    string ConversationId,
    string ParticipantId,
    string TriggerMessageId,
    int Round,
    IReadOnlyList<CollaborativeMessage> EligibleContext,
    IReadOnlyList<string> PrivateNotes,
    IReadOnlySet<string> EffectiveToolPermissions,
    string? TaskId = null);

/// <summary>Executor verdict for one participant run. <see cref="Reply"/> null means the
/// participant legitimately declines (relevance gating, SPUI-158) — no message is fabricated.</summary>
public sealed record CollaborativeReply(string? Content, IReadOnlyList<string>? DirectedParticipantIds = null,
    bool DirectedToAllAgents = false, bool Relevant = false, bool CompletedTask = false);

public sealed record CollaborativeTurnOutcome(
    IReadOnlyList<CollaborativeMessage> NewMessages,
    IReadOnlyList<string> RespondedParticipantIds,
    IReadOnlyList<string> DeclinedParticipantIds,
    IReadOnlyList<string> CancelledParticipantIds,
    bool StoppedForNoProgress,
    int RoundsUsed);

/// <summary>Supervisor-visible lifecycle of one assignment (s4.C.a.ii.6.e/f procedure-graph
/// supervision): assigned by the user or designated leader, begun by the supervisor before
/// dispatch, completed only with the assignee's own task reply as evidence, declined by the
/// assignee, or blocked because a procedure dependency did not complete.</summary>
public enum CollaborativeAssignmentState { Assigned = 0, Running = 1, Completed = 2, Declined = 3, Blocked = 4 }

/// <summary>One step of a procedure graph: an assignment (task + assignee participant) plus the
/// steps that must complete before it may run. Step ids are graph-local; task ids reference the
/// coordinator assignments created with <see cref="CollaborativeConversation.AssignTask"/>.</summary>
public sealed record CollaborativeProcedureStep(
    string StepId,
    string TaskId,
    string ParticipantId,
    string Description,
    IReadOnlyList<string>? DependsOnStepIds = null);

/// <summary>An ordered multi-step procedure over collaborative assignments. Validation is
/// structural only (distinct steps, known dependencies, acyclic); roster/assignment existence
/// is checked by the executing supervisor before any step runs.</summary>
public sealed record CollaborativeProcedureGraph(IReadOnlyList<CollaborativeProcedureStep> Steps)
{
    /// <summary>Returns steps in dependency order (stable for independent steps) or throws
    /// <see cref="ArgumentException"/> for an empty graph, duplicate step ids, unknown or
    /// cyclic dependencies.</summary>
    public IReadOnlyList<CollaborativeProcedureStep> TopologicalOrder()
    {
        if (Steps is null || Steps.Count == 0)
            throw new ArgumentException("A procedure graph needs at least one step.", nameof(Steps));
        var byId = new Dictionary<string, CollaborativeProcedureStep>(StringComparer.Ordinal);
        foreach (var step in Steps)
        {
            if (string.IsNullOrWhiteSpace(step.StepId) || string.IsNullOrWhiteSpace(step.TaskId)
                || string.IsNullOrWhiteSpace(step.ParticipantId))
                throw new ArgumentException("Every procedure step needs a step id, task id and participant id.", nameof(Steps));
            if (!byId.TryAdd(step.StepId, step))
                throw new ArgumentException($"Duplicate procedure step id '{step.StepId}'.", nameof(Steps));
        }
        var ordered = new List<CollaborativeProcedureStep>();
        var remaining = Steps.ToList();
        var completed = new HashSet<string>(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(step =>
                (step.DependsOnStepIds ?? []).All(dep => completed.Contains(dep)));
            if (next is null)
            {
                var unknown = remaining
                    .SelectMany(step => step.DependsOnStepIds ?? [])
                    .FirstOrDefault(dep => !byId.ContainsKey(dep));
                throw new ArgumentException(unknown is not null
                    ? $"Procedure step depends on unknown step '{unknown}'."
                    : "Procedure graph dependencies are cyclic.", nameof(Steps));
            }
            ordered.Add(next);
            completed.Add(next.StepId);
            remaining.Remove(next);
        }
        return ordered;
    }
}

/// <summary>Immutable assignment record. Completion always carries the evidence message id of
/// the assignee's own reply — an executor or supervisor cannot forge completion without it.</summary>
public sealed record CollaborativeAssignmentRecord(
    string TaskId,
    string ParticipantId,
    string AuthorParticipantId,
    string Description,
    CollaborativeAssignmentState State,
    long Sequence,
    string? EvidenceMessageId = null,
    string? DeclineReason = null);

/// <summary>Durable snapshot: identities, roster, messages and private notes survive restarts and
/// inference-slot changes because none of them is keyed by slot/session. When
/// <paramref name="AssignmentRecords"/> is present it is the authoritative assignment state
/// (s4.C.a.ii.6.f: node state, assignment identity, evidence and committed effects survive
/// interruption); <paramref name="AssignmentsByParticipant"/> remains for legacy snapshots
/// that predate verbatim records and are restored by derivation.</summary>
public sealed record CollaborativeConversationSnapshot(
    string ConversationId,
    CollaborativeCoordinationMode CoordinationMode,
    string? LeaderParticipantId,
    AssistantAssistantChatVisibility AssistantAssistantVisibility,
    IReadOnlyList<CollaborativeParticipant> Participants,
    IReadOnlyList<CollaborativeMessage> Messages,
    IReadOnlyDictionary<string, IReadOnlyList<string>> PrivateNotesByParticipant,
    IReadOnlyDictionary<string, IReadOnlyList<string>> AssignmentsByParticipant,
    int MaximumRounds,
    string? ShowAssistantAssistantChatLabel = "Show Assistant-Assistant Chat",
    IReadOnlyList<CollaborativeAssignmentRecord>? AssignmentRecords = null);

/// <summary>
/// Event-driven coordination for Multi-Agent Chat and persistent Assistant Teams over ONE shared
/// durable conversation. Posting a message computes eligible recipients (directed mentions,
/// @all, assignments); agents run in parallel through the caller-supplied executor; replies are
/// stamped with immutable author identity by this coordinator. Agent-to-agent exchanges are
/// bounded by rounds and by no-progress detection (repeated identical content hash stops the
/// chain), and one participant's cancellation never cancels siblings. This type owns routing,
/// scope intersection and visibility projection only — task/run execution, permissions and
/// storage remain with the canonical TaskRun/Dulche and Spaces owners, which consume these
/// snapshots; tool permissions here are narrowed by intersection with the conversation grant,
/// never widened.
/// </summary>
public sealed class CollaborativeConversation
{
    public const string UserAuthorId = "user";
    private readonly object _gate = new();
    private readonly List<CollaborativeMessage> _messages = [];
    private readonly Dictionary<string, CollaborativeParticipant> _participants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _privateNotes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ParticipantId, string TaskId), CollaborativeAssignmentRecord> _assignments = [];
    private readonly HashSet<(string ParticipantId, string MessageId)> _responded = [];
    private long _sequence;
    private string? _lastAgentContentHash;

    public CollaborativeConversation(string conversationId,
        IEnumerable<CollaborativeParticipant> participants,
        CollaborativeCoordinationMode coordinationMode = CollaborativeCoordinationMode.Automatic,
        string? leaderParticipantId = null,
        AssistantAssistantChatVisibility assistantAssistantVisibility = AssistantAssistantChatVisibility.Relevant,
        int maximumRounds = 8)
    {
        if (string.IsNullOrWhiteSpace(conversationId)) throw new ArgumentException("Conversation identity is required.", nameof(conversationId));
        if (maximumRounds < 1) throw new ArgumentOutOfRangeException(nameof(maximumRounds));
        ConversationId = conversationId.Trim();
        MaximumRounds = maximumRounds;
        CoordinationMode = coordinationMode;
        AssistantAssistantVisibility = assistantAssistantVisibility;
        foreach (var participant in participants ?? throw new ArgumentNullException(nameof(participants)))
        {
            if (!_participants.TryAdd(participant.ParticipantId, participant))
                throw new ArgumentException($"Duplicate participant identity '{participant.ParticipantId}'.", nameof(participants));
        }
        if (_participants.Count == 0) throw new ArgumentException("A collaborative conversation needs at least one participant.", nameof(participants));
        if (coordinationMode == CollaborativeCoordinationMode.DesignatedLeader)
        {
            if (string.IsNullOrWhiteSpace(leaderParticipantId) || !_participants.ContainsKey(leaderParticipantId))
                throw new ArgumentException("Designated-leader mode requires an eligible roster leader.", nameof(leaderParticipantId));
        }
        LeaderParticipantId = coordinationMode == CollaborativeCoordinationMode.DesignatedLeader ? leaderParticipantId : null;
    }

    private CollaborativeConversation(CollaborativeConversationSnapshot snapshot)
    {
        ConversationId = snapshot.ConversationId;
        MaximumRounds = snapshot.MaximumRounds;
        CoordinationMode = snapshot.CoordinationMode;
        LeaderParticipantId = snapshot.LeaderParticipantId;
        AssistantAssistantVisibility = snapshot.AssistantAssistantVisibility;
        foreach (var p in snapshot.Participants) _participants[p.ParticipantId] = p;
        foreach (var m in snapshot.Messages)
        {
            _messages.Add(m);
            if (m.Sequence > _sequence) _sequence = m.Sequence;
            if (m.AuthorParticipantId != UserAuthorId) _responded.Add((m.AuthorParticipantId, m.InReplyToMessageId ?? m.MessageId));
        }
        foreach (var (id, notes) in snapshot.PrivateNotesByParticipant) _privateNotes[id] = notes.ToList();
        if (snapshot.AssignmentRecords is not null)
        {
            // Verbatim restore (s4.C.a.ii.6.f): Running/Declined/Blocked, decline and block
            // reasons, authorship and completion evidence are preserved exactly. Deriving
            // state from messages alone would resurrect a declined or blocked assignment as
            // Assigned (inviting a replay) and could attach the wrong TaskResult as evidence
            // when a task produced more than one reply.
            foreach (var record in snapshot.AssignmentRecords)
            {
                if (record is null || string.IsNullOrWhiteSpace(record.ParticipantId)
                    || string.IsNullOrWhiteSpace(record.TaskId))
                    throw new ArgumentException("Snapshot assignment records need a participant and task id.", nameof(snapshot));
                if (!_participants.ContainsKey(record.ParticipantId))
                    throw new ArgumentException(
                        $"Snapshot assignment for unknown participant '{record.ParticipantId}'.", nameof(snapshot));
                if (record.State == CollaborativeAssignmentState.Completed
                    && string.IsNullOrWhiteSpace(record.EvidenceMessageId))
                    throw new ArgumentException(
                        $"Snapshot assignment '{record.TaskId}' is Completed without evidence; refusing to restore a forged completion.",
                        nameof(snapshot));
                if (!_assignments.TryAdd((record.ParticipantId, record.TaskId), record))
                    throw new ArgumentException(
                        $"Duplicate snapshot assignment '{record.TaskId}' for participant '{record.ParticipantId}'.",
                        nameof(snapshot));
            }
            var lastAgentRestored = _messages.LastOrDefault(m => m.Kind is CollaborativeMessageKind.AssistantToAssistant or CollaborativeMessageKind.AssistantToUser);
            _lastAgentContentHash = lastAgentRestored is null ? null : ContentHash(lastAgentRestored.Content);
            return;
        }
        foreach (var (participantId, tasks) in snapshot.AssignmentsByParticipant)
        {
            foreach (var taskId in tasks)
            {
                var assignmentMessage = _messages.LastOrDefault(m =>
                    m.Kind == CollaborativeMessageKind.Assignment && m.TaskId == taskId
                    && m.DirectedParticipantIds.Contains(participantId));
                var evidence = _messages.LastOrDefault(m =>
                    m.Kind == CollaborativeMessageKind.TaskResult && m.TaskId == taskId
                    && m.AuthorParticipantId == participantId);
                _assignments[(participantId, taskId)] = new CollaborativeAssignmentRecord(
                    taskId, participantId, assignmentMessage?.AuthorParticipantId ?? UserAuthorId,
                    assignmentMessage?.Content ?? $"Assigned task {taskId}",
                    evidence is null ? CollaborativeAssignmentState.Assigned : CollaborativeAssignmentState.Completed,
                    assignmentMessage?.Sequence ?? 0, evidence?.MessageId);
            }
        }
        var lastAgent = _messages.LastOrDefault(m => m.Kind is CollaborativeMessageKind.AssistantToAssistant or CollaborativeMessageKind.AssistantToUser);
        _lastAgentContentHash = lastAgent is null ? null : ContentHash(lastAgent.Content);
    }

    public string ConversationId { get; }
    public int MaximumRounds { get; }
    public CollaborativeCoordinationMode CoordinationMode { get; private set; }
    public string? LeaderParticipantId { get; private set; }
    public AssistantAssistantChatVisibility AssistantAssistantVisibility { get; private set; }

    public IReadOnlyList<CollaborativeParticipant> Participants
    { get { lock (_gate) return _participants.Values.ToArray(); } }

    public IReadOnlyList<CollaborativeMessage> Messages
    { get { lock (_gate) return _messages.ToArray(); } }

    /// <summary>Changes presentation visibility only; history and audit are untouched (SPUI-160).</summary>
    public void SetAssistantAssistantVisibility(AssistantAssistantChatVisibility value)
    { lock (_gate) AssistantAssistantVisibility = value; }

    /// <summary>Switching coordination mode preserves roster, messages, assignments and checkpoints.</summary>
    public void SetCoordinationMode(CollaborativeCoordinationMode mode, string? leaderParticipantId = null)
    {
        lock (_gate)
        {
            if (mode == CollaborativeCoordinationMode.DesignatedLeader &&
                (string.IsNullOrWhiteSpace(leaderParticipantId) || !_participants.ContainsKey(leaderParticipantId)))
                throw new ArgumentException("Designated-leader mode requires an eligible roster leader.", nameof(leaderParticipantId));
            CoordinationMode = mode;
            LeaderParticipantId = mode == CollaborativeCoordinationMode.DesignatedLeader ? leaderParticipantId : null;
        }
    }

    public CollaborativeMessage PostUserMessage(string content, IEnumerable<string>? directedParticipantIds = null,
        bool directedToAllAgents = true, string? taskId = null)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("Message content is required.", nameof(content));
        lock (_gate)
        {
            var directed = ValidateDirected(directedParticipantIds, allowSelf: false);
            // Low-level historical/post-only API keeps its existing requested
            // delivery shape. Actual executable user turns are admitted by
            // PostTurnUserMessage with canonical current coordination mode.
            return AppendUserMessageLocked(content, directed, directedToAllAgents, taskId);
        }
    }

    private CollaborativeMessage AppendUserMessageLocked(string content, IReadOnlyList<string> directed,
        bool directedToAllAgents, string? taskId) =>
        AppendLocked(new CollaborativeMessage(
            NextId(), ConversationId, UserAuthorId, CollaborativeMessageKind.User, content,
            Array.AsReadOnly(directed.ToArray()), directedToAllAgents, true, ++_sequence, TaskId: taskId));

    /// <summary>
    /// Resolve the executable turn once, atomically with the actual user message.
    /// Never trust a UI mode hint to widen the admitted recipients, and never
    /// reinterpret the same committed message if the roster presentation changes.
    /// </summary>
    private CollaborativeMessage PostTurnUserMessage(string content, IEnumerable<string>? directedParticipantIds,
        bool directedToAllAgents, string? taskId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("Message content is required.", nameof(content));
        cancellationToken.ThrowIfCancellationRequested();
        // Freeze external enumerables before the coordinator lock so no caller
        // callback can change this turn's recipient identity during admission.
        var requested = directedParticipantIds?.ToArray() ?? [];
        if (requested.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Every explicit participant identity must be non-empty.", nameof(directedParticipantIds));

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CoordinationMode is not (CollaborativeCoordinationMode.Automatic or CollaborativeCoordinationMode.DesignatedLeader))
                throw new InvalidOperationException("The saved collaborative coordination mode is unavailable.");

            var directed = ValidateDirected(requested, allowSelf: false);
            if (CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader)
            {
                // A disabled/removed/invalid saved coordinator cannot quietly
                // degrade a Swarm turn to Automatic fan-out, including on
                // legacy restored snapshots. Explicit workers still require a
                // valid roster and coordinator selection.
                var lead = LeaderParticipantId;
                if (string.IsNullOrWhiteSpace(lead) || !_participants.ContainsKey(lead))
                    throw new InvalidOperationException("The saved lead coordinator is unavailable. Choose an eligible lead or explicitly switch to Team mode before sending.");

                if (directed.Count == 0 && directedToAllAgents)
                    directed = [lead];
            }

            // Non-empty explicit directed IDs are exact, even if a legacy
            // caller left its optional broadcast flag at true. Automatic's
            // ordinary undirected default remains all eligible participants.
            // An explicitly no-recipient executable request must not produce
            // a user message or a model side effect.
            var broadcast = directed.Count == 0 && directedToAllAgents;
            if (directed.Count == 0 && !broadcast)
                throw new InvalidOperationException("The collaborative turn has no admitted recipient.");
            cancellationToken.ThrowIfCancellationRequested();
            return AppendUserMessageLocked(content, directed, broadcast, taskId);
        }
    }

    /// <summary>Records a private note visible only to that participant's future context.</summary>
    public void AddPrivateNote(string participantId, string note)
    {
        lock (_gate)
        {
            RequireParticipantLocked(participantId);
            if (string.IsNullOrWhiteSpace(note)) throw new ArgumentException("Note content is required.", nameof(note));
            if (!_privateNotes.TryGetValue(participantId, out var notes)) _privateNotes[participantId] = notes = [];
            notes.Add(note);
        }
    }

    /// <summary>
    /// Assigns a canonical task reference to a participant. In designated-leader mode only the
    /// leader (or the user) may assign; in automatic mode the coordinator accepts assignment by
    /// role — the assignee must be on the roster. Assignment never widens tool permissions.
    /// </summary>
    public CollaborativeMessage AssignTask(string taskId, string participantId, string authorParticipantId,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(taskId)) throw new ArgumentException("Task identity is required.", nameof(taskId));
        lock (_gate)
        {
            RequireParticipantLocked(participantId);
            if (authorParticipantId != UserAuthorId)
            {
                RequireParticipantLocked(authorParticipantId);
                if (CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader && authorParticipantId != LeaderParticipantId)
                    throw new InvalidOperationException("Only the designated leader may assign work in leader mode.");
            }
            var text = description ?? $"Assigned task {taskId}";
            // NextId() reads _sequence + 1, so it must be evaluated before ++_sequence.
            var message = new CollaborativeMessage(NextId(), ConversationId, authorParticipantId,
                CollaborativeMessageKind.Assignment, text,
                [participantId], false, true, ++_sequence, TaskId: taskId);
            // Re-assigning an already-tracked task records the new direction message but never
            // resets its supervisor state (a completed assignment stays completed with evidence).
            _assignments.TryAdd((participantId, taskId), new CollaborativeAssignmentRecord(
                taskId, participantId, authorParticipantId, text,
                CollaborativeAssignmentState.Assigned, message.Sequence));
            return AppendLocked(message);
        }
    }

    /// <summary>Assignment records for one participant in assignment order.</summary>
    public IReadOnlyList<CollaborativeAssignmentRecord> AssignmentsFor(string participantId)
    {
        lock (_gate)
        {
            RequireParticipantLocked(participantId);
            return _assignments.Values
                .Where(record => record.ParticipantId == participantId)
                .OrderBy(record => record.Sequence)
                .ToArray();
        }
    }

    /// <summary>Supervisor dispatch gate: Assigned/Declined records move to Running (a decline
    /// may be explicitly retried); Running is idempotent so a crashed dispatch can resume;
    /// Completed refuses — its evidence already closed the assignment.</summary>
    public CollaborativeAssignmentRecord BeginAssignmentExecution(string taskId, string participantId)
    {
        lock (_gate)
        {
            var record = RequireAssignmentLocked(taskId, participantId);
            switch (record.State)
            {
                case CollaborativeAssignmentState.Completed:
                    throw new InvalidOperationException(
                        $"Task '{taskId}' for participant '{participantId}' already completed with evidence '{record.EvidenceMessageId}'; refusing to re-execute it.");
                case CollaborativeAssignmentState.Running:
                    return record;
                default:
                    var running = record with { State = CollaborativeAssignmentState.Running, DeclineReason = null };
                    _assignments[(participantId, taskId)] = running;
                    return running;
            }
        }
    }

    /// <summary>Completes an assignment only from Running and only when the evidence is the
    /// assignee's own reply message for this task — completion cannot be forged by the
    /// supervisor or another participant.</summary>
    public CollaborativeAssignmentRecord CompleteAssignmentExecution(string taskId, string participantId, string evidenceMessageId)
    {
        lock (_gate)
        {
            var record = RequireAssignmentLocked(taskId, participantId);
            if (record.State != CollaborativeAssignmentState.Running)
                throw new InvalidOperationException(
                    $"Task '{taskId}' for participant '{participantId}' is {record.State}, not Running; completion requires a begun execution with evidence.");
            var evidence = _messages.FirstOrDefault(m => m.MessageId == evidenceMessageId);
            if (evidence is null || evidence.AuthorParticipantId != participantId || evidence.TaskId != taskId)
                throw new InvalidOperationException(
                    "Assignment completion requires the assignee's own reply message for this task as evidence.");
            var completed = record with
            {
                State = CollaborativeAssignmentState.Completed,
                EvidenceMessageId = evidence.MessageId,
                DeclineReason = null,
            };
            _assignments[(participantId, taskId)] = completed;
            return completed;
        }
    }

    /// <summary>Records that the assignee declined (or produced no reply for) this execution.</summary>
    public CollaborativeAssignmentRecord DeclineAssignmentExecution(string taskId, string participantId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A decline reason is required.", nameof(reason));
        lock (_gate)
        {
            var record = RequireAssignmentLocked(taskId, participantId);
            if (record.State == CollaborativeAssignmentState.Completed)
                throw new InvalidOperationException(
                    $"Task '{taskId}' for participant '{participantId}' already completed; it cannot be declined afterwards.");
            var declined = record with { State = CollaborativeAssignmentState.Declined, DeclineReason = reason.Trim() };
            _assignments[(participantId, taskId)] = declined;
            return declined;
        }
    }

    /// <summary>Marks an assignment blocked because a procedure dependency did not complete.
    /// Only an Assigned (never begun) assignment can be blocked; Completed is terminal.</summary>
    public CollaborativeAssignmentRecord BlockAssignmentExecution(string taskId, string participantId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A block reason is required.", nameof(reason));
        lock (_gate)
        {
            var record = RequireAssignmentLocked(taskId, participantId);
            if (record.State != CollaborativeAssignmentState.Assigned)
                throw new InvalidOperationException(
                    $"Task '{taskId}' for participant '{participantId}' is {record.State}; only an Assigned assignment can be blocked.");
            var blocked = record with { State = CollaborativeAssignmentState.Blocked, DeclineReason = reason.Trim() };
            _assignments[(participantId, taskId)] = blocked;
            return blocked;
        }
    }

    /// <summary>Appends the assignee's execution reply as a TaskResult message directed back to
    /// the assigner (or undirected when the user assigned). This message id is the completion
    /// evidence the supervisor presents to <see cref="CompleteAssignmentExecution"/>.</summary>
    public CollaborativeMessage AppendAssignmentReply(string participantId, string content, string triggerMessageId, string taskId)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("Reply content is required.", nameof(content));
        lock (_gate)
        {
            RequireParticipantLocked(participantId);
            var trigger = _messages.FirstOrDefault(m => m.MessageId == triggerMessageId)
                ?? throw new ArgumentException($"Unknown trigger message '{triggerMessageId}'.", nameof(triggerMessageId));
            IReadOnlyList<string> directed = trigger.AuthorParticipantId == UserAuthorId
                ? [] : [trigger.AuthorParticipantId];
            return AppendLocked(new CollaborativeMessage(NextId(), ConversationId, participantId,
                CollaborativeMessageKind.TaskResult, content.Trim(), directed, false, true,
                ++_sequence, trigger.MessageId, taskId));
        }
    }

    /// <summary>Builds the supervisor's run request for one assignment: the latest assignment
    /// message is the trigger, context/notes follow the same eligibility rules as ordinary
    /// turns, and tool permissions are the participant ∩ grant intersection.</summary>
    public CollaborativeRunRequest AssignmentRequest(string taskId, string participantId,
        IReadOnlySet<string>? conversationGrant = null)
    {
        lock (_gate)
        {
            RequireAssignmentLocked(taskId, participantId);
            var assignment = _messages.LastOrDefault(m =>
                m.Kind == CollaborativeMessageKind.Assignment && m.TaskId == taskId
                && m.DirectedParticipantIds.Contains(participantId))
                ?? throw new InvalidOperationException(
                    $"Participant '{participantId}' has no assignment message for task '{taskId}'.");
            return BuildRequest(participantId, assignment, 1, conversationGrant);
        }
    }

    private CollaborativeAssignmentRecord RequireAssignmentLocked(string taskId, string participantId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) throw new ArgumentException("Task identity is required.", nameof(taskId));
        RequireParticipantLocked(participantId);
        return _assignments.TryGetValue((participantId, taskId), out var record)
            ? record
            : throw new ArgumentException($"Participant '{participantId}' has no assignment for task '{taskId}'.", nameof(taskId));
    }

    /// <summary>Eligible recipients for a trigger: directed participants, or everyone when the
    /// user addresses all. Participants who already responded to this exact message are skipped.
    /// Agent-authored broadcasts (@all) additionally pass through
    /// <see cref="CollaborativeRelevanceClassifier"/>: only participants with an assignment,
    /// mention, or topical match are dispatched. Membership alone never forces a reply —
    /// the executor's decline path still applies to dispatched participants.</summary>
    public IReadOnlyList<string> EligibleRecipients(CollaborativeMessage trigger)
    {
        lock (_gate)
        {
            var eligible = new List<string>();
            foreach (var participant in _participants.Values)
            {
                if (participant.ParticipantId == trigger.AuthorParticipantId) continue;
                if (_responded.Contains((participant.ParticipantId, trigger.MessageId))) continue;
                var directed = trigger.DirectedToAllAgents || trigger.DirectedParticipantIds.Contains(participant.ParticipantId);
                if (!directed) continue;
                // Agent-to-agent delivery requires the sender's explicit authorisation to message agents.
                if (trigger.AuthorParticipantId != UserAuthorId
                    && _participants.TryGetValue(trigger.AuthorParticipantId, out var author)
                    && !author.CanMessageAgents)
                    continue;
                // Relevance gating beyond directed delivery: an agent broadcasting to all
                // agents only reaches participants whose assignment, mention, or topical
                // domain matches the content — user broadcasts and directed messages are
                // never gated. Skipped participants are simply not dispatched (no decline
                // is recorded for work that was never relevant to them).
                if (trigger.AuthorParticipantId != UserAuthorId && trigger.DirectedToAllAgents
                    && !CollaborativeRelevanceClassifier.Classify(
                        participant, trigger, AssignmentsFor(participant.ParticipantId)).Relevant)
                    continue;
                eligible.Add(participant.ParticipantId);
            }
            return eligible;
        }
    }

    /// <summary>Context snapshot for one participant: their instructions are applied by the caller;
    /// here we return only shared messages eligible for them (user messages, messages directed to
    /// them/all, their own messages, assignments to them) plus their private notes separately.</summary>
    public (IReadOnlyList<CollaborativeMessage> Context, IReadOnlyList<string> PrivateNotes) ContextFor(string participantId)
    {
        lock (_gate)
        {
            RequireParticipantLocked(participantId);
            var context = _messages.Where(m =>
                m.AuthorParticipantId == participantId
                || m.Kind == CollaborativeMessageKind.User
                || m.DirectedToAllAgents
                || m.DirectedParticipantIds.Contains(participantId)
                || m.Kind == CollaborativeMessageKind.AssistantToUser && m.DirectedParticipantIds.Count == 0).ToArray();
            var notes = _privateNotes.TryGetValue(participantId, out var n) ? n.ToArray() : [];
            return (context, notes);
        }
    }

    /// <summary>
    /// Runs one user turn event-driven: post, dispatch to eligible participants in parallel, collect
    /// replies (stamped with the running participant's identity), then dispatch follow-up rounds for
    /// agent-directed replies until quiescence, the round bound, or no-progress detection. Each
    /// participant receives the intersection of its own permissions and the conversation grant.
    /// Cancelling one participant's run records that participant as cancelled; siblings complete.
    /// </summary>
    public Task<CollaborativeTurnOutcome> RunTurnAsync(
        string userContent,
        Func<CollaborativeRunRequest, CancellationToken, Task<CollaborativeReply?>> executor,
        IReadOnlySet<string>? conversationToolGrant = null,
        IEnumerable<string>? directedParticipantIds = null,
        bool directedToAllAgents = true,
        string? taskId = null,
        CancellationToken cancellationToken = default,
        Func<CollaborativeMessage, CancellationToken, Task>? onMessageCommitted = null) =>
        RunTurnCoreAsync(userContent, executor, conversationToolGrant, directedParticipantIds,
            directedToAllAgents, taskId, cancellationToken, onMessageCommitted, keepCompletedChatReplies: false);

    internal async Task<CollaborativeTurnOutcome> RunTurnCoreAsync(
        string userContent,
        Func<CollaborativeRunRequest, CancellationToken, Task<CollaborativeReply?>> executor,
        IReadOnlySet<string>? conversationToolGrant, IEnumerable<string>? directedParticipantIds,
        bool directedToAllAgents, string? taskId, CancellationToken cancellationToken,
        Func<CollaborativeMessage, CancellationToken, Task>? onMessageCommitted, bool keepCompletedChatReplies)
    {
        ArgumentNullException.ThrowIfNull(executor);
        var trigger = PostTurnUserMessage(userContent, directedParticipantIds, directedToAllAgents, taskId, cancellationToken);
        // Canonical owners (e.g. ChatSessionService) persist each committed message in order
        // through this callback; the coordinator itself never writes storage directly.
        if (onMessageCommitted is not null) await onMessageCommitted(trigger, cancellationToken).ConfigureAwait(false);
        var newMessages = new List<CollaborativeMessage> { trigger };
        var responded = new List<string>();
        var declined = new List<string>();
        var cancelled = new List<string>();
        var stopped = false;
        var grant = conversationToolGrant;

        for (var round = 1; round <= MaximumRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recipients = EligibleRecipients(trigger);
            if (recipients.Count == 0) break;
            using (var roundCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var tasks = recipients.Select(async participantId =>
                {
                    var request = BuildRequest(participantId, trigger, round, grant);
                    try
                    {
                        roundCts.Token.ThrowIfCancellationRequested();
                        return (participantId, await executor(request, roundCts.Token).ConfigureAwait(false), false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    { return (participantId, (CollaborativeReply?)null, true); }
                }).ToArray();
                var roundTask = Task.WhenAll(tasks);
                AggregateException? providerFailure = null;
                try { await roundTask.ConfigureAwait(false); }
                catch (Exception) when (keepCompletedChatReplies && onMessageCommitted is not null &&
                    taskId is null && round == 1 && !cancellationToken.IsCancellationRequested &&
                    roundTask.Exception is { } errors && IsTransportFailure(errors))
                {
                    // A listed provider may go offline during a parallel turn.
                    // Only the other participants' completed user-facing replies
                    // can pass through the normal, branch-bound writer.
                    providerFailure = errors;
                }
                foreach (var task in tasks)
                {
                    if (!task.IsCompletedSuccessfully) continue;
                    var (participantId, reply, wasCancelled) = task.Result;
                    if (wasCancelled) { cancelled.Add(participantId); continue; }
                    lock (_gate) _responded.Add((participantId, trigger.MessageId));
                    if (reply?.Content is null or { Length: 0 }) { declined.Add(participantId); continue; }
                    if (providerFailure is not null &&
                        (reply.DirectedToAllAgents || reply.DirectedParticipantIds is { Count: > 0 })) continue;
                    responded.Add(participantId);
                    var kind = reply.DirectedParticipantIds is { Count: > 0 } || reply.DirectedToAllAgents
                        ? CollaborativeMessageKind.AssistantToAssistant
                        : CollaborativeMessageKind.AssistantToUser;
                    var hash = ContentHash(reply.Content);
                    bool repeated;
                    lock (_gate)
                    {
                        repeated = _lastAgentContentHash is not null && _lastAgentContentHash == hash
                            && kind == CollaborativeMessageKind.AssistantToAssistant;
                        _lastAgentContentHash = hash;
                    }
                    var message = AppendReply(participantId, kind, reply, trigger, taskId);
                    newMessages.Add(message);
                    if (onMessageCommitted is not null)
                    {
                        try { await onMessageCommitted(message, cancellationToken).ConfigureAwait(false); }
                        catch (Exception persistenceFailure) when (providerFailure is not null)
                        {
                            throw new AggregateException(providerFailure, persistenceFailure);
                        }
                    }
                    if (repeated) stopped = true;
                }
                // Never turn a failed provider into a decline, a successful
                // turn, or an instruction to start another round.
                if (providerFailure is not null) throw providerFailure;
                if (tasks.Length > 0 && tasks.All(task => task.Result.Item2?.Content is null or { Length: 0 }))
                    break; // quiescence: nobody had anything to say
            }
            if (stopped) break;
            var last = newMessages.LastOrDefault(m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
            if (last is null) break;
            trigger = last;
        }
        return new(newMessages, responded, declined, cancelled, stopped, newMessages.Count(m => m.Kind != CollaborativeMessageKind.User));
    }

    // Scope, permission, storage and unknown failures must still abort the
    // round. Only transport faults from participant execution qualify.
    private static bool IsTransportFailure(Exception cause) => cause switch
    {
        System.Net.Http.HttpRequestException or TimeoutException => true,
        AggregateException group => group.InnerExceptions.Count > 0 && group.InnerExceptions.All(IsTransportFailure),
        _ => false
    };

    /// <summary>User-facing projection. All: every shared message. Relevant: user messages,
    /// assistant-to-user messages, relevant assistant-to-assistant messages, assignments,
    /// approvals and safety events. None: assistant-to-assistant conversation omitted entirely,
    /// while individually attributed user-facing messages and safety/approval records remain.
    /// The full log stays in <see cref="Messages"/> for audit in every mode.</summary>
    public IReadOnlyList<CollaborativeMessage> VisibleMessages()
    {
        lock (_gate)
        {
            return _messages.Where(m => AssistantAssistantVisibility switch
            {
                AssistantAssistantChatVisibility.All => true,
                AssistantAssistantChatVisibility.Relevant =>
                    m.Kind != CollaborativeMessageKind.AssistantToAssistant || m.Relevant,
                _ => m.Kind != CollaborativeMessageKind.AssistantToAssistant,
            }).ToArray();
        }
    }

    public CollaborativeConversationSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new(ConversationId, CoordinationMode, LeaderParticipantId, AssistantAssistantVisibility,
                _participants.Values.ToArray(), _messages.ToArray(),
                _privateNotes.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value.ToArray()),
                _assignments.Values
                    .GroupBy(record => record.ParticipantId)
                    .ToDictionary(group => group.Key,
                        group => (IReadOnlyList<string>)group.OrderBy(record => record.Sequence).Select(record => record.TaskId).ToArray()),
                MaximumRounds,
                AssignmentRecords: _assignments.Values
                    .OrderBy(record => record.Sequence)
                    .ThenBy(record => record.ParticipantId, StringComparer.Ordinal)
                    .ThenBy(record => record.TaskId, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    public static CollaborativeConversation Restore(CollaborativeConversationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        // Identities are restored verbatim; no inference slot/session is involved, so a restored
        // conversation continues under the same participant IDs on any executor/slot.
        return new CollaborativeConversation(snapshot);
    }

    private CollaborativeRunRequest BuildRequest(string participantId, CollaborativeMessage trigger, int round,
        IReadOnlySet<string>? conversationGrant)
    {
        var (context, notes) = ContextFor(participantId);
        CollaborativeParticipant participant;
        lock (_gate) participant = _participants[participantId];
        var effectiveTools = conversationGrant is null
            ? participant.ToolPermissions
            : participant.ToolPermissions.Where(conversationGrant.Contains).ToImmutableHashSet(StringComparer.Ordinal);
        return new($"run:{participantId}:{trigger.MessageId}:{round}", ConversationId, participantId,
            trigger.MessageId, round, context, notes, effectiveTools, trigger.TaskId);
    }

    private CollaborativeMessage AppendReply(string authorParticipantId, CollaborativeMessageKind kind,
        CollaborativeReply reply, CollaborativeMessage trigger, string? taskId)
    {
        lock (_gate)
        {
            var directed = kind == CollaborativeMessageKind.AssistantToAssistant
                ? ValidateDirected(reply.DirectedParticipantIds, allowSelf: true, author: authorParticipantId)
                : [];
            var message = new CollaborativeMessage(NextId(), ConversationId, authorParticipantId, kind,
                reply.Content!, directed, kind == CollaborativeMessageKind.AssistantToAssistant && reply.DirectedToAllAgents,
                reply.Relevant, ++_sequence, trigger.MessageId, taskId);
            return AppendLocked(message);
        }
    }

    private CollaborativeMessage AppendLocked(CollaborativeMessage message)
    {
        _messages.Add(message);
        return message;
    }

    private string NextId()
    {
        lock (_gate) return $"msg:{ConversationId}:{_sequence + 1}";
    }

    private IReadOnlyList<string> ValidateDirected(IEnumerable<string>? directed, bool allowSelf, string? author = null)
    {
        if (directed is null) return [];
        var result = new List<string>();
        foreach (var id in directed)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (id == author && !allowSelf) continue;
            RequireParticipantLocked(id);
            if (!result.Contains(id)) result.Add(id);
        }
        return result;
    }

    private void RequireParticipantLocked(string participantId)
    {
        if (string.IsNullOrWhiteSpace(participantId) || !_participants.ContainsKey(participantId))
            throw new ArgumentException($"Unknown participant '{participantId}'.", nameof(participantId));
    }

    private static string ContentHash(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.Trim())));
}
