using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat.Presentation;

/// <summary>
/// Typed CUI binding and action owner for <c>UI/Chat/ChatTranscript.cui</c>.
/// Preserves reference-equality repeat indexing, per-occurrence scoped progress disclosures,
/// and closed admission checks so stale buttons or retired scenes cannot dispatch.
/// </summary>
internal sealed class ChatTranscriptBindings :
    ICuiBindingContext, ICuiRepeatItemBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, INotifyPropertyChanged
{
    private const string ToggleProgressStepCommand = "chat.transcript.toggle-progress-step";
    private const string ToggleOutputCommand = "chat.transcript.toggle-output";
    private readonly Dictionary<Guid, bool> _outputChoices = [];
    private bool OutputExpanded(ChatTranscriptToolActivity activity) =>
        _outputChoices.GetValueOrDefault(activity.Id, activity.IsRunning);
    private const string ToggleHistory = "chat.transcript.toggle-history";
    private readonly HashSet<(Guid Message, string? Scope)> _history = [];
    private const string ReviewDelete = "chat.transcript.delete";
    private const string CancelDelete = "chat.transcript.cancel-delete";
    private const string ConfirmDelete = "chat.transcript.confirm-delete";

    // A message ID can be visible on multiple branches. Bind consent to the
    // exact published row and one opening of its inline confirmation.
    private sealed class DeleteReview(IChatTranscriptRow source, ChatTranscriptMessage message)
    {
        public IChatTranscriptRow Source { get; } = source;
        public ChatTranscriptMessage Message { get; } = message;
    }
    private DeleteReview? _deleteReview;

    private static readonly IReadOnlyDictionary<string, ChatTranscriptAction> ActionCommands =
        new Dictionary<string, ChatTranscriptAction>(StringComparer.Ordinal)
        {
            ["chat.transcript.copy"] = ChatTranscriptAction.Copy,
            ["chat.transcript.edit"] = ChatTranscriptAction.Edit,
            ["chat.transcript.read-aloud"] = ChatTranscriptAction.ReadAloud,
            ["chat.transcript.regenerate"] = ChatTranscriptAction.Regenerate,
            ["chat.transcript.choose-model"] = ChatTranscriptAction.ChooseModel,
            ["chat.transcript.branch"] = ChatTranscriptAction.Branch,
            ["chat.transcript.sources"] = ChatTranscriptAction.Sources,
            ["chat.transcript.forget"] = ChatTranscriptAction.Forget
        };

    private bool _diagnostics;

    internal void SetDiagnostics(bool enabled)
    {
        if (_retired || _diagnostics == enabled) return;
        _diagnostics = enabled;
        NotifyAll();
    }

    // Keep the full public record. Filter only the presentation of short,
    // successful internal steps, never failures or active questions.
    private sealed class Timeline(ProgressStepItem[] all)
    {
        internal ProgressStepItem[] All { get; } = all;
        internal ProgressStepItem[] Standard { get; } = all.Where(item =>
            item.Step.IsActive || !item.Step.Succeeded || item.Step.Stage is null ||
            item.Step.Milliseconds is null or >= 1000).ToArray();
    }

    private sealed class ProgressStepItem(string toggleKey, bool canToggle, ChatTranscriptProgressStep step)
    {
        internal readonly string ToggleKey = toggleKey;
        internal readonly bool CanToggle = canToggle;
        internal readonly ChatTranscriptProgressStep Step = step;
    }

    private readonly Func<ChatTranscriptActionRequest, ValueTask> _dispatch;
    private readonly Dictionary<Guid, ChatTranscriptMessage> _byId = [];
    private readonly Dictionary<Guid, Timeline> _stepsByMessage = [];
    private readonly Dictionary<string, ProgressStepItem> _stepsByToggleKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedProgressSteps = new(StringComparer.Ordinal);
    private Dictionary<IChatTranscriptRow, ChatTranscriptMessage> _messages = new(ReferenceEqualityComparer.Instance);
    private HashSet<ProgressStepItem> _stepItems = new(ReferenceEqualityComparer.Instance);
    private HashSet<ChatTranscriptAttachment> _attachments = new(ReferenceEqualityComparer.Instance);
    private HashSet<ChatTranscriptCitation> _citations = new(ReferenceEqualityComparer.Instance);
    private HashSet<ChatTranscriptToolActivity> _activities = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<IChatTranscriptRow> _published = [];
    private readonly bool _embedded;
    internal const double DefaultContentMaxWidth = 736d;
    private double _contentMaxWidth = DefaultContentMaxWidth;
    private double _readingInset = 108d;
    private bool _compactActions;
    private bool _retired;

    internal ChatTranscriptBindings(Func<ChatTranscriptActionRequest, ValueTask> dispatch, bool embedded = false)
    {
        _embedded = embedded;
        if (embedded) _readingInset = 0;
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetMessages(IReadOnlyList<ChatTranscriptMessage> messages)
    {
        if (_retired) return;
        var nextMessages = new Dictionary<IChatTranscriptRow, ChatTranscriptMessage>(ReferenceEqualityComparer.Instance);
        var rows = new List<IChatTranscriptRow>(messages.Count);
        foreach (var message in messages)
        {
            var source = message.OriginalRow ?? message;
            if (source.Id != message.Id || source.Content != message.Content || !nextMessages.TryAdd(source, message))
                throw new InvalidOperationException("The original message does not match this transcript row.");
            rows.Add(source);
        }
        var nextStepItems = new HashSet<ProgressStepItem>(ReferenceEqualityComparer.Instance);
        var nextAttachments = new HashSet<ChatTranscriptAttachment>(ReferenceEqualityComparer.Instance);
        var nextCitations = new HashSet<ChatTranscriptCitation>(ReferenceEqualityComparer.Instance);
        var nextActivities = new HashSet<ChatTranscriptToolActivity>(ReferenceEqualityComparer.Instance);
        _byId.Clear();
        _stepsByMessage.Clear();
        _stepsByToggleKey.Clear();
        foreach (var message in messages)
        {
            _byId[message.Id] = message;
            nextAttachments.UnionWith(message.Attachments);
            nextCitations.UnionWith(message.Citations);
            nextActivities.UnionWith(message.ToolActivities);
            if (message.ProgressSteps.Count > 0)
            {
                var scope = !string.IsNullOrWhiteSpace(message.ScopeKey) ? message.ScopeKey : $"msg:{message.Id:N}";
                var items = new ProgressStepItem[message.ProgressSteps.Count];
                for (var i = 0; i < message.ProgressSteps.Count; i++)
                {
                    var step = message.ProgressSteps[i];
                    var canToggle = step.CanExpand && !string.IsNullOrWhiteSpace(step.Detail);
                    var itemKey = canToggle
                        ? $"{scope}|{step.Id}"
                        : $"readonly:{message.Id:N}:{i}:{step.Id}";
                    var item = new ProgressStepItem(itemKey, canToggle, step);
                    items[i] = item;
                    nextStepItems.Add(item);
                    if (canToggle) _stepsByToggleKey[itemKey] = item;
                }
                _stepsByMessage[message.Id] = new Timeline(items);
            }
        }
        _history.RemoveWhere(key => !_byId.TryGetValue(key.Message, out var row) || row.ScopeKey != key.Scope);
        // Prune only keys that are no longer in the live published set; surviving steps retain
        // their exact monotonic OccurrenceKey even across repeated titles and 128-entry rollover.
        _expandedProgressSteps.RemoveWhere(key => !_stepsByToggleKey.ContainsKey(key));

        _deleteReview = null;
        _messages = nextMessages;
        _stepItems = nextStepItems;
        _attachments = nextAttachments;
        _citations = nextCitations;
        var liveActivities = nextActivities.Select(item => item.Id).ToHashSet();
        foreach (var id in _outputChoices.Keys.Where(id => !liveActivities.Contains(id)).ToArray())
            _outputChoices.Remove(id);
        _activities = nextActivities;
        _published = rows.AsReadOnly();
        // Rebind the keyed list before evaluating its children. A broad
        // notification would first ask about rows from the previous snapshot,
        // whose actions and metadata are intentionally no longer accessible.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Messages"));
    }

    internal void SetContentMaxWidth(double maxWidth)
    {
        if (_retired || maxWidth <= 0 || Math.Abs(_contentMaxWidth - maxWidth) < 0.5) return;
        _contentMaxWidth = maxWidth;
        // The column and every existing message width depend on this preference.
        NotifyAll();
    }

    internal void SetReadingInset(double height)
    {
        if (_retired || height < 0 || Math.Abs(_readingInset - height) < 0.5) return;
        _readingInset = height;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("ReadingInset"));
    }

    internal void SetCompactActions(bool compact)
    {
        if (_retired || _compactActions == compact) return;
        _compactActions = compact;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("ActionHeight"));
    }

    internal void Retire()
    {
        if (_retired) return;
        _retired = true;
        _deleteReview = null;
        _published = [];
        _byId.Clear();
        _stepsByMessage.Clear();
        _stepsByToggleKey.Clear();
        _messages.Clear();
        _stepItems.Clear();
        _attachments.Clear();
        _citations.Clear();
        _activities.Clear();
        _outputChoices.Clear();
        _expandedProgressSteps.Clear();
        _history.Clear();
        NotifyAll();
    }

    public bool TryGetValue(string path, out object? value)
    {
        switch (path)
        {
            case "Messages": value = _published; return true;
            case "OwnsScroll": value = !_embedded; return true;
            case "ContentMaxWidth": value = _contentMaxWidth; return true;
            case "ReadingInset": value = _readingInset; return true;
            case "ActionHeight": value = _compactActions ? 44d : 30d; return true;
            default: value = null; return false;
        }
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        if (_retired) return false;

        if (item is IChatTranscriptRow original && _messages.TryGetValue(original, out var message))
        {
            var isUser = message.Role == MessageRole.User;
            var layout = new global::Haven.UI.ConversationMessageLayout(isUser);
            var timeline = _stepsByMessage.GetValueOrDefault(message.Id);
            var progressSteps = (_diagnostics ? timeline?.All : timeline?.Standard) ?? [];
            var history = _history.Contains((message.Id, message.ScopeKey));
            var legacyHistory = timeline is null && !string.IsNullOrWhiteSpace(message.ProgressHistory);
            var hasLiveStage = !string.IsNullOrWhiteSpace(message.StageText);
            var hasStandaloneLiveStage = hasLiveStage && !progressSteps.Any(item => item.Step.IsActive);
            var liveStageIconSource = StageIconSource(message.ActiveStage);
            var hasTools = message.ToolActivities.Count > 0;
            var hasHistory = progressSteps.Length > 0 || legacyHistory || hasTools;

            value = path switch
            {
                "Id" => message.Id,
                "RowKey" => message.IsSessionOnly ? $"session:{message.Id:D}" : message.Id.ToString("D"),
                "IdText" => message.Id.ToString("N"),
                "IsUser" => isUser,
                "IsAssistant" => !isUser,
                "AccessibleLabel" => $"{message.SpeakerLabel} message",
                "IdentityAlignment" => layout.ActionAlignment,
                // Reserve the measured line width for responses. Shrinking
                // mixed font runs to their ink bounds can wrap the final word
                // during arrange after the last line's height was measured.
                "MessageAlignment" => isUser ? layout.MessageAlignment : "Stretch",
                "BubbleAlignment" => isUser ? "Right" : "Stretch",
                "ActionAlignment" => layout.ActionAlignment,
                "ActionsAccessibleName" => isUser ? "Your message actions" : "Response actions",
                "MessageMaxWidth" => isUser ? Math.Max(220d, _contentMaxWidth * 0.82d) : _contentMaxWidth,
                "ContentPadding" => layout.Padding,
                "SpeakerLabel" => message.SpeakerLabel,
                "HasModelByline" => !string.IsNullOrWhiteSpace(message.ModelByline),
                "ModelByline" => message.ModelByline ?? string.Empty,
                "AvatarVisible" => message.AvatarVisible && !string.IsNullOrWhiteSpace(message.AvatarSource),
                "AvatarSource" => message.AvatarSource ?? string.Empty,
                "Content" => message.Content,
                "HasInlineItems" => isUser && message.InlineChips.Count > 0,
                "InlineBody" when isUser && message.InlineChips.Count > 0 => new CuiInlineText(
                    message.Content, message.InlineChips.Select(item =>
                        new CuiInlinePill(item.Position.Offset, item.Label, item.Icon)).ToArray(),
                    static (key, ink) => NineToOne.Web.BrowserCanonicalIcons.DrawCatalogIcon(key, ink)),
                "HasSteeringNote" => message.Role == MessageRole.Assistant && !string.IsNullOrWhiteSpace(message.SteeringNote),
                "SteeringNote" => message.SteeringNote ?? string.Empty,
                "HasAssistantUpdates" => message.Role == MessageRole.Assistant && !string.IsNullOrEmpty(message.AssistantUpdates),
                "AssistantUpdates" => message.AssistantUpdates ?? string.Empty,
                "HasActivityStatus" => !string.IsNullOrWhiteSpace(message.ActivityStatus),
                "ActivityStatus" => message.ActivityStatus ?? string.Empty,
                "HasProgressHistory" => hasHistory,
                "HistoryExpanded" => history,
                "HistoryIcon" => history ? "icon:chevron-down" : "icon:chevron-right",
                "HistoryLabel" => HistoryLabel(progressSteps, message.ToolActivities),
                "HasProgressSteps" => history && progressSteps.Length > 0,
                "ProgressSteps" => history ? progressSteps : Array.Empty<ProgressStepItem>(),
                "HasLegacyProgressHistory" => history && legacyHistory,
                "ProgressHistory" => message.ProgressHistory ?? string.Empty,
                "HasLiveStage" => hasLiveStage,
                "HasStandaloneLiveStage" => hasStandaloneLiveStage,
                "HasStageIcon" => !string.IsNullOrWhiteSpace(message.StageIcon),
                "StageIcon" => message.StageIcon ?? string.Empty,
                "HasLiveStageIconSource" => liveStageIconSource.Length > 0,
                "LiveStageIconSource" => liveStageIconSource,
                "StageText" => message.StageText ?? string.Empty,
                "HasGeneratedContent" => message.HasGeneratedContent,
                "HasAttachments" => OtherAttachments(message).Count > 0,
                "Attachments" => OtherAttachments(message),
                "HasCitations" => message.Citations.Count > 0,
                "Citations" => message.Citations,
                "ActivityExpanded" => history && hasTools,
                "ToolActivities" => message.ToolActivities,
                "ShowCopy" => message.ShowCopy,
                "CanCopy" => message.CanCopy,
                "ShowEdit" => message.ShowEdit,
                "CanEdit" => message.CanEdit,
                "ShowReadAloud" => message.ShowReadAloud,
                "CanReadAloud" => message.CanReadAloud,
                "ReadAloudTooltip" => message.ReadAloudTooltip ?? "Read aloud",
                "ReadIcon" => message.ReadingAloud ? "icon:stop" : "icon:volume",
                "ReadLabel" => message.ReadingAloud ? "Stop" : "Read",
                "OfferModelChoice" => message.OfferModelChoice,
                "ShowRegenerate" => message.ShowRegenerate,
                "CanRegenerate" => message.CanRegenerate,
                "ShowBranch" => message.ShowBranch,
                "CanBranch" => message.CanBranch,
                "ShowSources" => message.ShowSources,
                "CanSources" => message.CanSources,
                "ShowDelete" => message.ShowDelete,
                "CanDelete" => message.CanDelete,
                "DeleteReviewLabel" => ReferenceEquals(_deleteReview?.Source, original)
                    ? "Dismiss deletion confirmation" : "Review message deletion",
                "ReviewingDelete" => ReferenceEquals(_deleteReview?.Source, original),
                "DeleteReview" => ReferenceEquals(_deleteReview?.Source, original) ? _deleteReview : null,
                "ShowForget" => message.ShowForget,
                "CanForget" => message.CanForget,
                "HasUsage" => _diagnostics && message.Usage is not null,
                "Usage" => _diagnostics ? message.Usage?.Display ?? string.Empty : string.Empty,
                "HasRate" => _diagnostics && !string.IsNullOrWhiteSpace(message.Rate),
                "Rate" => _diagnostics ? message.Rate ?? string.Empty : string.Empty,
                _ => null
            };
            return value is not null || path == "DeleteReview";
        }

        if (item is ProgressStepItem stepItem && _stepItems.Contains(stepItem))
        {
            var step = stepItem.Step;
            var hasDetail = !string.IsNullOrWhiteSpace(step.Detail);
            var canToggle = stepItem.CanToggle;
            var expanded = canToggle && _expandedProgressSteps.Contains(stepItem.ToggleKey);
            var iconSource = StageIconSource(step.Stage);
            value = path switch
            {
                "Id" => stepItem.ToggleKey,
                "ToggleKey" => stepItem.ToggleKey,
                "HasIcon" => !string.IsNullOrWhiteSpace(step.Icon),
                "Icon" => step.Icon,
                "HasIconSource" => iconSource.Length > 0,
                "IconSource" => iconSource,
                "Title" => StepTitle(step),
                "HasDetail" => hasDetail,
                "CanToggle" => canToggle,
                "Detail" => step.Detail,
                "Expanded" => expanded,
                "ChevronIcon" => expanded ? "icon:chevron-down" : "icon:chevron-right",
                "AccessibleName" => (expanded ? "Collapse " : "Expand ") + StepTitle(step),
                _ => null
            };
            return value is not null;
        }

        if (item is ChatTranscriptAttachment attachment && _attachments.Contains(attachment))
        {
            value = path switch
            {
                "Id" => attachment.Id,
                "OriginalName" => attachment.OriginalName,
                _ => null
            };
            return value is not null;
        }

        if (item is ChatTranscriptCitation citation && _citations.Contains(citation))
        {
            value = path switch
            {
                "Number" => citation.Number,
                "NumberLabel" => $"[{citation.Number}]",
                "Title" => citation.Title,
                "Source" => citation.Source,
                _ => null
            };
            return value is not null;
        }

        if (item is ChatTranscriptToolActivity activity && _activities.Contains(activity))
        {
            value = path switch
            {
                "Id" => activity.Id,
                "Status" => activity.Status,
                "HasArguments" => !string.IsNullOrWhiteSpace(activity.Arguments) && activity.Arguments != "{}",
                "Arguments" => activity.Arguments ?? string.Empty,
                "HasPermission" => !string.IsNullOrWhiteSpace(activity.Permission),
                "Permission" => activity.Permission ?? string.Empty,
                "HasOutput" => !string.IsNullOrWhiteSpace(activity.Output) || !string.IsNullOrWhiteSpace(activity.Artifact),
                "OutputLabel" => OutputExpanded(activity) ? "Hide output" : "Show output",
                "OutputExpanded" => OutputExpanded(activity),
                "Output" => activity.Output ?? string.Empty,
                "HasArtifact" => !string.IsNullOrWhiteSpace(activity.Artifact),
                "Artifact" => activity.Artifact ?? string.Empty,
                "Title" => activity.Title,
                "HasMeta" => !string.IsNullOrWhiteSpace(activity.Meta),
                "Meta" => activity.Meta,
                "HasDetail" => !string.IsNullOrWhiteSpace(activity.Detail),
                "Detail" => activity.Detail,
                "AccessibleLabel" => $"{activity.Status}: {activity.Title}",
                _ => null
            };
            return value is not null;
        }

        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command)
    {
        if (command is CancelDelete or ConfirmDelete) return !_retired && _deleteReview is not null;
        if (command is ToggleHistory or ToggleProgressStepCommand or ToggleOutputCommand or ReviewDelete || ActionCommands.ContainsKey(command))
            return !_retired;
        return null;
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (_retired) return ValueTask.CompletedTask;

        if (command == ToggleOutputCommand)
        {
            if (parameter is not ChatTranscriptToolActivity activity || !_activities.Contains(activity))
                return ValueTask.CompletedTask;
            _outputChoices[activity.Id] = !OutputExpanded(activity);
            NotifyAll();
            return ValueTask.CompletedTask;
        }

        if (command == ToggleHistory)
        {
            if (parameter is not IChatTranscriptRow source || !_messages.TryGetValue(source, out var current) ||
                current.ProgressSteps.Count == 0 && current.ToolActivities.Count == 0 &&
                string.IsNullOrWhiteSpace(current.ProgressHistory)) return ValueTask.CompletedTask;
            var key = (current.Id, current.ScopeKey);
            if (!_history.Add(key)) _history.Remove(key);
            NotifyAll();
            return ValueTask.CompletedTask;
        }

        if (command == ToggleProgressStepCommand)
        {
            if (parameter is not string toggleKey ||
                !_stepsByToggleKey.TryGetValue(toggleKey, out var stepItem) ||
                !stepItem.CanToggle ||
                string.IsNullOrWhiteSpace(stepItem.Step.Detail))
                return ValueTask.CompletedTask;
            if (!_expandedProgressSteps.Add(toggleKey)) _expandedProgressSteps.Remove(toggleKey);
            NotifyAll();
            return ValueTask.CompletedTask;
        }

        if (command == ReviewDelete)
        {
            if (parameter is not IChatTranscriptRow source || !_messages.TryGetValue(source, out var row) ||
                !IsAllowed(row, ChatTranscriptAction.Delete)) return ValueTask.CompletedTask;
            // Keep the trigger focusable. Tab reaches Cancel, and a second
            // press of the trigger can only dismiss the review.
            _deleteReview = ReferenceEquals(_deleteReview?.Source, source) ? null : new(source, row);
            NotifyAll();
            return ValueTask.CompletedTask;
        }

        if (command is CancelDelete or ConfirmDelete)
        {
            if (parameter is not DeleteReview review || !ReferenceEquals(review, _deleteReview))
                return ValueTask.CompletedTask;
            var publication = _messages;
            _deleteReview = null;
            NotifyAll();
            if (command != ConfirmDelete || cancellationToken.IsCancellationRequested || _retired ||
                !ReferenceEquals(publication, _messages) || !_messages.TryGetValue(review.Source, out var row) ||
                !ReferenceEquals(row, review.Message) || row.Id != review.Source.Id ||
                row.Content != review.Source.Content || !IsAllowed(row, ChatTranscriptAction.Delete))
                return ValueTask.CompletedTask;
            return _dispatch(new(row.Id, ChatTranscriptAction.Delete) { OriginalRow = review.Source });
        }

        if (command == "chat.transcript.branch")
        {
            if (parameter is not IChatTranscriptRow source || !_messages.TryGetValue(source, out var row) ||
                !IsAllowed(row, ChatTranscriptAction.Branch)) return ValueTask.CompletedTask;
            return _dispatch(new(row.Id, ChatTranscriptAction.Branch) { OriginalRow = source });
        }

        if (parameter is not Guid messageId || !_byId.TryGetValue(messageId, out var message))
            return ValueTask.CompletedTask;

        if (!ActionCommands.TryGetValue(command, out var action) || !IsAllowed(message, action))
            return ValueTask.CompletedTask;

        return _dispatch(new ChatTranscriptActionRequest(messageId, action));
    }

    private static bool IsAllowed(ChatTranscriptMessage message, ChatTranscriptAction action) => action switch
    {
        ChatTranscriptAction.Copy => message.ShowCopy && message.CanCopy,
        ChatTranscriptAction.Edit => message.ShowEdit && message.CanEdit,
        ChatTranscriptAction.ReadAloud => message.ShowReadAloud && message.CanReadAloud,
        ChatTranscriptAction.Regenerate => message.ShowRegenerate && message.CanRegenerate,
        ChatTranscriptAction.ChooseModel => message.OfferModelChoice,
        ChatTranscriptAction.Branch => message.ShowBranch && message.CanBranch,
        ChatTranscriptAction.Sources => message.ShowSources && message.CanSources,
        ChatTranscriptAction.Delete => message.ShowDelete && message.CanDelete,
        ChatTranscriptAction.Forget => message.ShowForget && message.CanForget,
        _ => false
    };

    private static IReadOnlyList<ChatTranscriptAttachment> OtherAttachments(ChatTranscriptMessage message)
    {
        if (message.Role != MessageRole.User || message.InlineChips.Count == 0 || message.Attachments.Count == 0)
            return message.Attachments;
        return message.Attachments.Where(file => !message.InlineChips.Any(item =>
            item.Position.Kind == "attachment" && item.Position.Id == file.Id)).ToArray();
    }

    private string StepTitle(ChatTranscriptProgressStep step)
    {
        if (_diagnostics) return step.Title;
        // Participants report stage changes independently. A sampled
        // in-progress duration can be stale until their next update.
        if (step.IsActive && step.Stage is not null && step.Milliseconds is not null)
        {
            var duration = step.Title.LastIndexOf(" · ", StringComparison.Ordinal);
            if (duration > 0) return step.Title[..duration];
        }
        return step.Milliseconds is < 1000 && step.Title.EndsWith(" · 0s", StringComparison.Ordinal)
            ? step.Title[..^5] : step.Title;
    }

    private string HistoryLabel(ProgressStepItem[] steps, IReadOnlyList<ChatTranscriptToolActivity> tools)
    {
        var active = Array.FindLast(steps, row => row.Step.IsActive);
        var result = active is not null ? StepTitle(active.Step) :
            steps.Any(row => !row.Step.Succeeded) ? "Review failed activity" : "Activity";
        if (tools.Count != 0) return result + " · " + FormatActivityOutcome(tools);
        if (active is not null || steps.Length == 0) return result;
        return result + (steps.Length == 1 ? " · 1 step" : $" · {steps.Length} steps");
    }

    private static string FormatActivityOutcome(IReadOnlyList<ChatTranscriptToolActivity> activities)
    {
        var parts = new List<string> { activities.Count == 1 ? "1 tool call" : $"{activities.Count} tool calls" };
        var running = activities.Count(item => item.IsRunning);
        if (running > 0) parts.Add($"{running} running");
        var unconfirmed = activities.Count(item => item.IsUnconfirmed);
        if (unconfirmed > 0) parts.Add($"{unconfirmed} unconfirmed");
        var stopped = activities.Count(item => item.WasStopped);
        if (stopped > 0) parts.Add($"{stopped} stopped");
        var failed = activities.Count(item => !item.IsRunning && !item.IsUnconfirmed && !item.WasStopped && !item.Succeeded);
        var deferred = activities.Count(item => item.HasDeferredInvocations);
        if (failed > 0) parts.Add($"{failed} failed");
        if (deferred > 0) parts.Add(deferred == 1 ? "1 follow-up registered" : $"{deferred} follow-ups registered");
        return string.Join(" · ", parts);
    }

    private static string StageIconSource(ChatExecutionStage? stage) => stage switch
    {
        ChatExecutionStage.Thinking => "icon:sparkles",
        ChatExecutionStage.LoadingContext => "icon:book",
        ChatExecutionStage.LoadingModel => "icon:cpu",
        ChatExecutionStage.Searching => "icon:search",
        ChatExecutionStage.Browsing => "icon:globe",
        ChatExecutionStage.InspectingCode => "icon:file-code",
        ChatExecutionStage.EditingFiles => "icon:code",
        ChatExecutionStage.Testing => "icon:test",
        ChatExecutionStage.Generating => "icon:pen",
        ChatExecutionStage.WaitingForApproval or ChatExecutionStage.WaitingForAnswer => "icon:pause",
        ChatExecutionStage.Speaking => "icon:volume",
        ChatExecutionStage.Recovering or ChatExecutionStage.RunningTool => "icon:tools",
        ChatExecutionStage.RunningCommand => "icon:terminal",
        ChatExecutionStage.Preparing or ChatExecutionStage.SelectingCapabilities => "icon:monitor",
        _ => string.Empty
    };

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
