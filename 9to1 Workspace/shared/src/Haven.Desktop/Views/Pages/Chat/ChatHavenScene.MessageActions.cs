using CakeOS.Cui.Runtime;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private readonly List<Guid> _messageOrder = [];
    private readonly Dictionary<Guid, ChatSceneMessage> _presentedMessages = [];
    private bool _hasSpeechOutput;
    private Guid? _readingId;

    internal void SetReadingState(bool available, Guid? active)
    {
        if (_disposed || _hasSpeechOutput == available && _readingId == active) return;
        _hasSpeechOutput = available;
        _readingId = active;
        RefreshMessageActionAvailability();
    }
    private bool _compactMessageActions;
    private double _messageScale = 1;

    private void RefreshMessageActionAvailability() => PublishTranscript();

    private void OnMessageActionLayoutObserved(object? sender, EventArgs args)
    {
        if (_disposed) return;
        var compact = Root.Bounds.Width > 0 && Root.Bounds.Width / Math.Max(.5, ToolsView.InterfaceScale) <= 640;
        if (compact != _compactMessageActions || _messageScale != ToolsView.InterfaceScale)
        {
            _messageScale = ToolsView.InterfaceScale;
            ResolveProblems.CommandScale = _messageScale;
            var size = 36d * _messageScale;
            ResolveProblems.SetValue(HavenProperties.Width, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.Height, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.MinHeight, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(size / 2)));
            _compactMessageActions = compact;
            TranscriptView?.SetCompactActions(compact);
            RefreshMessageActionAvailability();
        }
    }

    private bool CanRequestMessageAction(Guid messageId, ChatMessageAction action)
    {
        if (_disposed || !_presentedMessages.TryGetValue(messageId, out var message)) return false;
        if (_headerBindings.IsTemporary && action is ChatMessageAction.Edit or ChatMessageAction.Branch or
            ChatMessageAction.Regenerate or ChatMessageAction.Sources) return false;
        return action switch
        {
            ChatMessageAction.Copy => !string.IsNullOrWhiteSpace(message.Content),
            ChatMessageAction.ReadAloud => _hasSpeechOutput && message.Role == MessageRole.Assistant &&
                !message.IsStreaming && !string.IsNullOrWhiteSpace(message.Content),
            ChatMessageAction.Regenerate => message.Role == MessageRole.Assistant && message.AllowsSingleModelRetry &&
                !message.IsStreaming && !_safetyLocked && !_isSending && _modelAvailable,
            ChatMessageAction.Edit or ChatMessageAction.Delete => message.Role == MessageRole.User && !_safetyLocked && !_isSending,
            ChatMessageAction.Branch => message.Role is MessageRole.User or MessageRole.Assistant &&
                !message.IsStreaming && !_safetyLocked && !_isSending,
            ChatMessageAction.Sources => !message.IsStreaming,
            _ => false
        };
    }

    private ValueTask DispatchTranscriptActionAsync(ChatTranscriptActionRequest request)
    {
        if (request.Action == ChatTranscriptAction.ChooseModel)
        {
            // Selection is navigation only. A later, explicit Retry still follows the full send gate.
            if (!_disposed && !_modelAvailable && !_safetyLocked && !_isSending && !_headerBindings.IsTemporary &&
                _presentedMessages.TryGetValue(request.MessageId, out var row) &&
                row.Role == MessageRole.Assistant && row.AllowsSingleModelRetry && !row.IsStreaming)
                ManageLocalModelsRequested?.Invoke(this, EventArgs.Empty);
            return ValueTask.CompletedTask;
        }
        var action = request.Action switch
        {
            ChatTranscriptAction.Copy => ChatMessageAction.Copy,
            ChatTranscriptAction.Edit => ChatMessageAction.Edit,
            ChatTranscriptAction.ReadAloud => ChatMessageAction.ReadAloud,
            ChatTranscriptAction.Regenerate => ChatMessageAction.Regenerate,
            ChatTranscriptAction.Branch => ChatMessageAction.Branch,
            ChatTranscriptAction.Sources => ChatMessageAction.Sources,
            ChatTranscriptAction.Delete => ChatMessageAction.Delete,
            ChatTranscriptAction.Forget => ChatMessageAction.Forget,
            _ => (ChatMessageAction?)null
        };
        if (action is { } resolved) RequestMessageAction(request.MessageId, resolved);
        return ValueTask.CompletedTask;
    }

    private void OnTranscriptCodeActionRequested(object? sender, ChatTranscriptCodeActionRequest request)
    {
        if (_disposed || !_presentedMessages.ContainsKey(request.MessageId)) return;
        var action = request.Request.Action switch
        {
            CuiMarkdownCodeAction.Copy => Haven.UI.Components.MarkdownCodeAction.Copy,
            CuiMarkdownCodeAction.AskToRun => Haven.UI.Components.MarkdownCodeAction.AskToRun,
            _ => Haven.UI.Components.MarkdownCodeAction.AskToApply
        };
        MarkdownCodeActionRequested?.Invoke(this, new ChatMarkdownCodeActionRequest(
            request.MessageId,
            new Haven.UI.Components.MarkdownCodeActionRequest(action, request.Request.Language, request.Request.Code)));
    }

    private void RequestMessageAction(Guid messageId, ChatMessageAction action)
    {
        if (CanRequestMessageAction(messageId, action))
            MessageActionRequested?.Invoke(this, new ChatMessageActionRequest(messageId, action));
    }
}
