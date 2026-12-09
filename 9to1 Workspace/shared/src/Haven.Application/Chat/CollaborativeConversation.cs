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

/// <summary>Durable snapshot: identities, roster, messages and private notes survive restarts and
/// inference-slot changes because none of them is keyed by slot/session.</summary>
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
    string? ShowAssistantAssistantChatLabel = "Show Assistant-Assistant Chat");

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
    private readonly Dictionary<string, List<string>> _assignments = new(StringComparer.Ordinal);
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
        foreach (var (id, tasks) in snapshot.AssignmentsByParticipant) _assignments[id] = tasks.ToList();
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
            return AppendLocked(new CollaborativeMessage(
                NextId(), ConversationId, UserAuthorId, CollaborativeMessageKind.User, content,
                directed, directedToAllAgents, true, ++_sequence, TaskId: taskId));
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
            if (!_assignments.TryGetValue(participantId, out var tasks)) _assignments[participantId] = tasks = [];
            if (!tasks.Contains(taskId)) tasks.Add(taskId);
            return AppendLocked(new CollaborativeMessage(NextId(), ConversationId, authorParticipantId,
                CollaborativeMessageKind.Assignment, description ?? $"Assigned task {taskId}",
                [participantId], false, true, ++_sequence, TaskId: taskId));
        }
    }

    /// <summary>Eligible recipients for a trigger: directed participants, or everyone when the
    /// user addresses all. Participants who already responded to this exact message are skipped.
    /// Relevance gating beyond direction is the executor's decline path — membership alone never
    /// forces a reply.</summary>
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
    public async Task<CollaborativeTurnOutcome> RunTurnAsync(
        string userContent,
        Func<CollaborativeRunRequest, CancellationToken, Task<CollaborativeReply?>> executor,
        IReadOnlySet<string>? conversationToolGrant = null,
        IEnumerable<string>? directedParticipantIds = null,
        bool directedToAllAgents = true,
        string? taskId = null,
        CancellationToken cancellationToken = default,
        Func<CollaborativeMessage, CancellationToken, Task>? onMessageCommitted = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        var trigger = PostUserMessage(userContent, directedParticipantIds, directedToAllAgents, taskId);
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
            var recipients = EligibleRecipients(trigger);
            if (recipients.Count == 0) break;
            using (var roundCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var tasks = recipients.Select(async participantId =>
                {
                    var request = BuildRequest(participantId, trigger, round, grant);
                    try { return (participantId, await executor(request, roundCts.Token).ConfigureAwait(false), false); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    { return (participantId, (CollaborativeReply?)null, true); }
                }).ToArray();
                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                for (var i = 0; i < results.Length; i++)
                {
                    var (participantId, reply, wasCancelled) = results[i];
                    if (wasCancelled) { cancelled.Add(participantId); continue; }
                    lock (_gate) _responded.Add((participantId, trigger.MessageId));
                    if (reply?.Content is null or { Length: 0 }) { declined.Add(participantId); continue; }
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
                    if (onMessageCommitted is not null) await onMessageCommitted(message, cancellationToken).ConfigureAwait(false);
                    if (repeated) stopped = true;
                }
                if (results.Length > 0 && results.All(r => r.Item2?.Content is null or { Length: 0 }))
                    break; // quiescence: nobody had anything to say
            }
            if (stopped) break;
            var last = newMessages.LastOrDefault(m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
            if (last is null) break;
            trigger = last;
        }
        return new(newMessages, responded, declined, cancelled, stopped, newMessages.Count(m => m.Kind != CollaborativeMessageKind.User));
    }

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
                _assignments.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value.ToArray()),
                MaximumRounds);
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
