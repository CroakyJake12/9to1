using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Spaces.Chat.Presentation;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed record AssistantMessagePresentation(Guid Id, string RoleLabel, string Content,
    string Thinking = "", string Activity = "") : IChatTranscriptRow
{
    public bool IsUser { get; init; }
    public IReadOnlyList<ChatInlineChip> InlineChips { get; init; } = [];
    public ChatResponseProgress Progress { get; init; }
    public IReadOnlyList<ToolActivity> Tools { get; init; } = [];
    public ChatAssistantUpdates? Updates { get; init; }
    public bool HasThinking => Thinking.Length != 0;
    public bool HasActivity => Activity.Length != 0;
}

/// <summary>Canonical message/event projection only. Targets reject stale rendering and grant no authority.</summary>
public sealed partial class AssistantConversationPresentation
{
    private readonly List<AssistantMessagePresentation> _messages = [];
    private readonly Dictionary<Guid, int> _messageIndices = [];
    private MessageSnapshot? _publishedMessages;
    private Target? _target;
    private ChatProgressClock? _progress;
    private Guid? _progressMessage;

    internal bool RefreshProgress(Target target, bool end = false)
    {
        if (!ReferenceEquals(target, _target) || _progressMessage is not { } id ||
            !_messageIndices.TryGetValue(id, out var index)) return false;
        var row = _messages[index];
        var next = end ? default : _progress?.Read(row.Id, row.Content) ?? row.Progress;
        if (end) { _progress = null; _progressMessage = null; }
        var activity = end && row.Activity == "Waiting for an authorized approval." ? string.Empty : row.Activity;
        if (row.Progress == next && row.Activity == activity) return false;
        Upsert(row with { Progress = next, Activity = activity });
        return true;
    }


    // Repeated reads of unchanged presentation state share one immutable snapshot.
    // A later delta invalidates this reference; already published snapshots never change.
    public IReadOnlyList<AssistantMessagePresentation> Messages => _publishedMessages ??= new(_messages);

    public Target Bind(AssistantConversationData data, bool includeCompacted = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        _target = new(data.Conversation.Id);
        _progress = null;
        _progressMessage = null;
        _messages.Clear();
        _messageIndices.Clear();
        _publishedMessages = null;
        foreach (var message in data.Messages.Where(message => includeCompacted || !message.IsCompacted))
        {
            if (message.ConversationId != data.Conversation.Id)
                throw new InvalidDataException("A message differs from the actual displayed conversation.");
            // Preserve the existing first-match update semantics if malformed source
            // data repeats an ID; the keyed renderer still owns duplicate-key refusal.
            _messageIndices.TryAdd(message.Id, _messages.Count);
            var row = Project(message, data.RecoveredTools);
            _messages.Add(message.IsCompacted
                ? row with { Activity = "Earlier message · summarized for model context." }
                : row);
        }
        return _target;
    }

    public void Clear()
    {
        _target = null;
        _progress = null;
        _progressMessage = null;
        _messages.Clear();
        _messageIndices.Clear();
        _publishedMessages = null;
    }

    public bool Apply(Target target, ChatStreamEvent observed)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(observed);
        if (!ReferenceEquals(target, _target)) return false;
        if (observed.Message is { } message)
        {
            if (message.ConversationId != target.ConversationId)
                throw new InvalidDataException("The observed message belongs to another canonical conversation.");
            if (_progressMessage == message.Id) { _progressMessage = null; _progress = null; }
            Upsert(Project(message)); return true;
        }
        if (observed.MessageId is not { } id) return false;
        var current = _messageIndices.TryGetValue(id, out var index)
            ? _messages[index]
            : new AssistantMessagePresentation(id, observed.Agent ?? "Assistant", "");
        if (observed.Kind == ChatStreamEventKind.AssistantStarted)
        {
            _progressMessage = id;
            _progress = observed.DisplayProgress;
        }
        var replacement = observed.Kind switch
        {
            ChatStreamEventKind.AssistantStarted => current with
            { RoleLabel = observed.Agent ?? "Assistant", Progress = new(null, "🧠", "Thinking") { ActiveStage = ChatExecutionStage.Thinking } },
            ChatStreamEventKind.AssistantDelta => current with { Content = current.Content + observed.Delta,
                Progress = new(null, "✍️", "Writing") { ActiveStage = ChatExecutionStage.Generating } },
            // Reasoning deltas are signals. Only the producer's public stage
            // and duration are display data.
            ChatStreamEventKind.ThinkingDelta => current with { Progress = new(null, "🧠", "Thinking") { ActiveStage = ChatExecutionStage.Thinking } },
            ChatStreamEventKind.ToolActivity when observed.ToolActivity is { } activity && !current.IsUser => current with
            {
                Activity = string.Empty,
                Tools = ChatTranscriptMetadata.MergeToolActivity(current.Tools, activity)
            },
            ChatStreamEventKind.AssistantUpdate when observed.Updates is { } note && !current.IsUser &&
                note.MessageId == id && note.OperationId == observed.ProgressOperation &&
                current.Progress.LiveOperation == note.OperationId => current with { Updates = note },
            ChatStreamEventKind.PermissionRequired => current with { Activity = "Waiting for an authorized approval." },
            _ => null
        };
        if (replacement is null) return false;
        if (id == _progressMessage && _progress != null)
            replacement = replacement with { Progress = _progress.Read(id, replacement.Content) };
        Upsert(replacement); return true;
    }

    private void Upsert(AssistantMessagePresentation message)
    {
        if (_messageIndices.TryGetValue(message.Id, out var index)) _messages[index] = message;
        else
        {
            _messageIndices.Add(message.Id, _messages.Count);
            _messages.Add(message);
        }
        _publishedMessages = null;
    }

    private static AssistantMessagePresentation Project(ChatMessage message, RecoveredToolActivities? recovered = null) => new(message.Id,
        message.Role == MessageRole.User ? "You" : message.AgentName ?? message.Role.ToString(), message.Content)
        {
            IsUser = message.Role == MessageRole.User,
            InlineChips = ChatInlineInput.Read(message),
            Tools = recovered?.For(message) ?? ChatTranscriptMetadata.ReadToolActivities(message),
            Progress = message.Role == MessageRole.Assistant ? ChatResponseProgress.For(message) : default
        };

    // Membership belongs to these exact copied rows, never to the mutable current
    // projection or an ID/value match. CUI can resolve every row without rescanning
    // the entire transcript for each property while stale/foreign rows still refuse.
    internal sealed class MessageSnapshot : IReadOnlyList<AssistantMessagePresentation>
    {
        private readonly AssistantMessagePresentation[] _items;
        private readonly HashSet<AssistantMessagePresentation> _members;

        internal MessageSnapshot(List<AssistantMessagePresentation> messages)
        {
            _items = messages.ToArray();
            _members = new(_items, ReferenceEqualityComparer.Instance);
        }

        public int Count => _items.Length;
        public AssistantMessagePresentation this[int index] => _items[index];
        internal bool ContainsReference(object item) => item is AssistantMessagePresentation message && _members.Contains(message);
        public IEnumerator<AssistantMessagePresentation> GetEnumerator() => ((IEnumerable<AssistantMessagePresentation>)_items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }

    public sealed class Target
    {
        internal Target(Guid conversationId) => ConversationId = conversationId;
        public Guid ConversationId { get; }
    }
}
