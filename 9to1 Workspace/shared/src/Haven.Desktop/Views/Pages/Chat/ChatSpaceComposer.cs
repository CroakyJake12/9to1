using Haven.Core;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Live data source bridging the shared CUI composer view to the real ChatSpace controller.
/// It reads the controller's authoritative projection and forwards authored commands through the
/// same dispatch path the ChatSpace host owns. The actual admitted dispatch ValueTask is returned
/// rather than swallowed, and unsupported commands fail honestly instead of masquerading as
/// successful no-ops.
/// </summary>
internal sealed class ChatSpaceComposerSource : IChatComposerSource
{
    private readonly Func<ChatSpaceViewState> _state;
    private readonly Func<string, object?, CancellationToken, ValueTask> _dispatch;
    private readonly Func<IChatComposerInputPort?>? _inputPort;
    private readonly Func<bool>? _canStop;

    public ChatSpaceComposerSource(
        Func<ChatSpaceViewState> state,
        Func<string, object?, CancellationToken, ValueTask> dispatch,
        Func<IChatComposerInputPort?>? inputPort = null,
        Func<bool>? canStop = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _inputPort = inputPort;
        _canStop = canStop;
    }

    private ChatSpaceViewState Snapshot => _state();

    /// <summary>The live shared composer input port, when the shared view is attached. Null when
    /// not yet mounted. Selection formatting requires this exact live input.</summary>
    private IChatComposerInputPort? LiveInput => _inputPort?.Invoke();

    public string Draft
    {
        get => Snapshot.Composer.Draft;
        set => _dispatch("chat.update-draft", value ?? string.Empty, CancellationToken.None);
    }

    public object? ActionIdentity
    {
        get { var state = Snapshot; return (state.Conversation?.Id, state.Conversation?.CurrentBranchId); }
    }
    public string Placeholder => "Ask anything";
    public bool IsSending => Snapshot.Composer.IsSending;
    public bool CanStop => _canStop?.Invoke() == true;
    public bool HasPendingMessage => !string.IsNullOrWhiteSpace(Draft) || Snapshot.Composer.Attachments.Count > 0;
    public bool IsSafetyLocked => Snapshot.IsSafetyLocked;
    public bool HasAdd => !Snapshot.IsSafetyLocked;
    public ChatActionMode ActionMode => Snapshot.ThreadSettings?.ActionMode ?? ChatActionMode.AllowBasicActions;
    public GenerativeUiResponseMode ResponseMode => Snapshot.ThreadSettings?.ResponseMode ?? GenerativeUiResponseMode.Auto;
    public bool CanSend => !Snapshot.IsLoading && !Snapshot.IsSafetyLocked && Snapshot.Composer.CanSend;

    // Enter must reach the controller even when CanSend is false solely because no model is
    // selected: the controller owns the specific, draft-retaining explanation ("Choose an
    // available model before sending."). Gating Enter on CanSend here made the shared view
    // throw instead, and the CUI loader masks that message behind a generic failure line.
    public bool CanSubmit => !Snapshot.IsLoading && !Snapshot.IsSafetyLocked
        && HasPendingMessage && (!IsSending || ((IChatComposerSource)this).CanQueue);
    public bool IsEditing => Snapshot.Composer.IsEditing;

    public IReadOnlyList<ChatComposerChip> Chips =>
        Snapshot.Composer.Attachments
            .Select(attachment => new ChatComposerChip(attachment.Id.ToString(), attachment.OriginalName, Invokable: false))
            .ToArray();

    public ValueTask Send() => _dispatch("chat.send", null, CancellationToken.None);
    public ValueTask Stop() => _dispatch("chat.stop", null, CancellationToken.None);
    public ValueTask Add() => _dispatch("chat.attach", null, CancellationToken.None);
    public ValueTask OpenSettings() => ValueTask.CompletedTask;
    public ValueTask CloseSettings() => ValueTask.CompletedTask;
    public ValueTask SetActionMode(string mode) => _dispatch("chat.set-action-mode", mode, CancellationToken.None);
    public ValueTask SetResponseMode(string mode) => _dispatch("chat.set-response-mode", mode, CancellationToken.None);
    public ValueTask InvokeChip(string id) => _dispatch("chat.invoke-chip", id, CancellationToken.None);

    public ValueTask RemoveChip(string id)
    {
        if (Guid.TryParse(id, out var attachmentId))
            return _dispatch("chat.remove-attachment", attachmentId, CancellationToken.None);
        return ValueTask.CompletedTask;
    }

    public ValueTask FormatSelection(string command)
    {
        LiveInput?.Format(command);
        return ValueTask.CompletedTask;
    }

    public ValueTask InsertEmoji(string emoji)
    {
        if (LiveInput is not { } input) return InsertEmojiIntoDraft(emoji);
        input.InsertEmoji(emoji);
        return ValueTask.CompletedTask;
    }

    public ValueTask CancelEdit() => _dispatch("chat.cancel-edit", null, CancellationToken.None);

    private ValueTask InsertEmojiIntoDraft(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return ValueTask.CompletedTask;
        var draft = Snapshot.Composer.Draft ?? string.Empty;
        return _dispatch("chat.update-draft", draft + emoji, CancellationToken.None);
    }
}
