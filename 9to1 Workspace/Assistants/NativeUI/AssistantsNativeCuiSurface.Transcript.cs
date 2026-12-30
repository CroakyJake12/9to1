using System.ComponentModel;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat.Presentation;

namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>The shared transcript receives the actual immutable Assistant rows as repeat
/// items. Search, code actions and generated content still check the exact published rows.</summary>
public sealed partial class AssistantsNativeCuiSurface
{
    private ConversationTranscriptView? _transcript;
    public void ShowTranscriptDiagnostics(bool enabled) => _transcript?.ShowDiagnostics(enabled);
    private IReadOnlyList<AssistantMessagePresentation>? _lastRows;
    private bool _lastCanBranch;
    private long _lastGeneration = -1;

    private void OnTranscriptBindingChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (IsRetiring || _transcript is null || change.PropertyName is not
            (null or "" or "Messages" or "CanContinueConversationBranch")) return;
        var rows = _conversation.Messages;
        // A branch change refreshes the command state before its messages.
        // Publish only when both projections have the same original snapshot.
        if (!Bindings.TryGetValue("Messages", out var published) || !ReferenceEquals(published, rows)) return;
        var canBranch = Bindings.IsActionAvailable("assistants.branch.create") == true;
        var generation = PresentationGeneration;
        if (ReferenceEquals(_lastRows, rows) && generation == _lastGeneration && canBranch == _lastCanBranch) return;
        var data = _controller.Snapshot.Conversation;
        var conversation = _binding?.Conversation.Id;
        if (rows.Count > 0 && (conversation is null || data?.Conversation.Id != conversation)) return;

        var branchable = data?.Messages.Where(item => !item.IsCompacted &&
            item.Role is MessageRole.User or MessageRole.Assistant)
            .Select(item => (item.Id, item.Content)).ToHashSet() ?? [];
        var attachments = data?.Attachments.Where(file => file.ConversationId == conversation &&
            file.MessageId.HasValue && (file.BranchId is null || file.BranchId == _displayedBranch))
            .ToLookup(file => file.MessageId!.Value);
        var inputs = rows.Where(row => row.IsUser).Select(row => row.Id).ToHashSet();
        var messages = new List<ChatTranscriptMessage>(rows.Count);
        foreach (var row in rows)
        {
            var progress = row.Progress;
            var isLiveAssistant = !row.IsUser && progress.Active;
            var scope = !row.IsUser && conversation is { } cid && cid != Guid.Empty &&
                _displayedBranch is { } bid && bid != Guid.Empty && row.Id != Guid.Empty
                ? $"{cid:N}|{bid:N}|{row.Id:N}" : null;
            var original = branchable.Contains((row.Id, row.Content));
            messages.Add(new ChatTranscriptMessage(row.Id, row.IsUser ? MessageRole.User : MessageRole.Assistant,
                row.Content, row.RoleLabel, ModelByline: null, AvatarVisible: false, AvatarSource: null,
                IsStreaming: progress.Active, ProgressHistory: progress.History,
                StageIcon: isLiveAssistant ? progress.Symbol : null,
                StageText: isLiveAssistant ? progress.Current : null, Rate: progress.Rate,
                Attachments: attachments?[row.Id].Select(file => new ChatTranscriptAttachment(file.Id, file.OriginalName)).ToArray() ?? [],
                Citations: [], ToolActivities: row.Tools.Select(item => ChatTranscriptToolActivity.From(item, isLiveAssistant)).ToArray(),
                HasGeneratedContent: false,
                ShowCopy: false, CanCopy: false, ShowEdit: false, CanEdit: false,
                ShowReadAloud: false, CanReadAloud: false, ReadAloudTooltip: null,
                ShowRegenerate: false, CanRegenerate: false, ShowBranch: original, CanBranch: original && canBranch,
                ShowSources: false, CanSources: false, ShowDelete: false, CanDelete: false,
                ShowForget: false, CanForget: false)
            {
                OriginalRow = row,
                InlineChips = row.InlineChips,
                ActivityStatus = row.Activity,
                Usage = row.IsUser ? null : progress.Usage,
                SteeringNote = row.IsUser ? null : progress.SteeringNote,
                AssistantUpdates = !row.IsUser && conversation is { } owner &&
                    (row.Updates ?? progress.Updates) is { } batch && inputs.Contains(batch.UserMessageId)
                    ? batch.Display(owner, _displayedBranch, row.Id, row.Content) : null,
                ScopeKey = scope,
                ProgressSteps = !row.IsUser ? ChatTranscriptProgressStep.From(progress, canExpand: scope is not null) : [],
                ActiveStage = isLiveAssistant ? progress.ActiveStage : null
            });
        }
        _transcript.SetMessages(messages);
        _lastRows = rows;
        _lastCanBranch = canBranch;
        _lastGeneration = generation;
    }

    private ValueTask DispatchTranscriptActionAsync(ChatTranscriptActionRequest request)
    {
        if (IsRetiring || request.Action != ChatTranscriptAction.Branch ||
            request.OriginalRow is not AssistantMessagePresentation message || message.Id != request.MessageId ||
            !_conversation.IsCurrentMessage(_conversationTarget, message) ||
            !ReferenceEquals(message, Bindings.CurrentBranchMessage(message))) return ValueTask.CompletedTask;
        return Bindings.DispatchAsync("assistants.branch.create", message, _viewCancellation.Token);
    }
}
