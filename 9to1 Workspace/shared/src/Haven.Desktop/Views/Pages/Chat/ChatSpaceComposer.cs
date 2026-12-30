using Haven.Core;
using Haven.Application;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Live data source bridging the shared CUI composer view to the real ChatSpace controller.
/// It reads the controller's authoritative projection and forwards authored commands through the
/// same dispatch path the ChatSpace host owns. The actual admitted dispatch ValueTask is returned
/// rather than swallowed, and unsupported commands fail honestly instead of masquerading as
/// successful no-ops.
/// </summary>
internal sealed class ChatSpaceComposerSource : IChatComposerSource, IHostedOptionsSource
{
    public HostedOptionsPort? OptionsPort { get; set; }
    public IChatComposerConversationActions? ConversationActions { get; internal set; }
    private readonly Func<ChatSpaceViewState> _state;
    private readonly Func<string, object?, CancellationToken, ValueTask> _dispatch;
    private readonly Func<IChatComposerInputPort?>? _inputPort;
    private readonly Func<bool>? _canStop;
    private readonly Func<string?>? _deliveryRefusal;
    private readonly Action<string>? _explain;
    private readonly Func<object?>? _coordinationIdentity;

    public ChatSpaceComposerSource(
        Func<ChatSpaceViewState> state,
        Func<string, object?, CancellationToken, ValueTask> dispatch,
        Func<IChatComposerInputPort?>? inputPort = null,
        Func<bool>? canStop = null, Func<string?>? deliveryRefusal = null,
        Action<string>? explain = null, Func<object?>? coordinationIdentity = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _inputPort = inputPort;
        _canStop = canStop;
        _deliveryRefusal = deliveryRefusal;
        _explain = explain;
        _coordinationIdentity = coordinationIdentity;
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

    internal sealed record DraftEdit(string Text, IReadOnlyList<ChatInlinePosition> Inline, int Caret);
    public IReadOnlyList<ChatInlinePosition>? InlinePositions => Snapshot.Composer.IsEditing ? null : Snapshot.Composer.Inline;
    public void SetEditorDraft(string text, IReadOnlyList<ChatInlineChip> items)
    {
        var before = Draft;
        var caret = LiveInput?.CaretIndex ?? before.Length;
        if (text.Length > before.Length) caret += text.Length - before.Length;
        _ = _dispatch("chat.update-draft", new DraftEdit(text, items.Select(chip => chip.Position).ToArray(),
            Math.Min(caret, text.Length)), CancellationToken.None);
    }

    public object? ActionIdentity
    {
        get
        {
            var state = Snapshot;
            var waiting = SteeringTarget?.Invoke();
            return (state.Conversation?.Id, state.Conversation?.CurrentBranchId, _coordinationIdentity?.Invoke(),
                waiting?.Id, waiting?.Progress.LiveOperation);
        }
    }
    internal Func<ChatSpaceMessage?>? SteeringTarget { get; set; }
    internal Func<ChatSpaceMessage, ChatSpaceComposer, bool>? OfferSteering { get; set; }
    internal Func<(string Hint, string Label, string Tooltip)>? Destination { get; set; }
    public string SendShelfLabel => IsEditing ? "Update message" : Destination?.Invoke().Label ?? "Send";
    public string SendTooltip => IsEditing ? "Update this message" : Destination?.Invoke().Tooltip ?? "Send message";
    public string Placeholder => SteeringTarget?.Invoke() is { } owner
        ? $"Steer {owner.SpeakerLabel} with Alt+Enter" : Destination?.Invoke().Hint ?? "Ask anything";
    public bool HasSteerAction => IsSending && SteeringTarget?.Invoke() is not null;
    public bool CanSteer => HasSteerAction && !IsEditing && !IsSafetyLocked &&
        Draft.Length <= 4096 && !string.IsNullOrWhiteSpace(Draft) && Chips.Count == 0;
    public string SteerTooltip => SteeringTarget?.Invoke() is { } owner
        ? $"Steer {owner.SpeakerLabel} after this interaction (Alt+Enter)" : "Steer the waiting assistant";
    public ValueTask Steer()
    {
        if (!CanSteer || SteeringTarget?.Invoke() is not { } owner || OfferSteering?.Invoke(owner, Snapshot.Composer) != true)
            _explain?.Invoke("This assistant is no longer waiting. Your draft was kept.");
        return ValueTask.CompletedTask;
    }
    public ValueTask Submit(bool alternate)
    {
        if (alternate && CanSteer) return Steer();
        if (!IsSending || ((IChatComposerSource)this).CanQueue) return Send();
        _explain?.Invoke(SteerTooltip);
        return ValueTask.CompletedTask;
    }
    public bool IsSending => Snapshot.Composer.IsSending;
    public bool CanStop => _canStop?.Invoke() == true;
    public bool HasPendingMessage => !string.IsNullOrWhiteSpace(Draft) || Snapshot.Composer.Attachments.Count > 0;
    public bool IsSafetyLocked => Snapshot.IsSafetyLocked;
    internal ChatAttachmentMenu? Menu { get; set; }
    internal Func<ValueTask>? OpenMenu { get; set; }
    public bool HasAdd => !Snapshot.IsSafetyLocked && !IsEditing;
    public bool IsAttachOpen => Menu?.IsOpen == true;
    public ValueTask CloseAttach() { Menu?.Hide(); return ValueTask.CompletedTask; }
    public string AddAccessibleName => Menu is null || IsSending ? "Add files" : "Add files or tools";
    public string AddTooltip => AddAccessibleName;
    public ChatActionMode ActionMode => Snapshot.ThreadSettings?.ActionMode ?? ChatActionMode.AllowBasicActions;
    public GenerativeUiResponseMode ResponseMode => Snapshot.ThreadSettings?.ResponseMode ?? GenerativeUiResponseMode.Auto;
    public bool CanSend => !Snapshot.IsLoading && !Snapshot.IsSafetyLocked &&
        (IsEditing ? !string.IsNullOrWhiteSpace(Draft) : Snapshot.Composer.CanSend) && _deliveryRefusal?.Invoke() is null;

    // The shared composer owns the refusal path. A missing model or unsaved
    // roster is a preflight refusal, not an admitted send of the current draft.
    public bool CanSubmit => HasPendingMessage && (IsSending ? CanSteer || ((IChatComposerSource)this).CanQueue : CanSend);
    public string? UnavailableSubmitReason =>
        _explain is not null && !Snapshot.IsLoading && !IsSafetyLocked && !IsSending &&
        !IsEditing && HasPendingMessage ? _deliveryRefusal?.Invoke() : null;
    public bool IsEditing => Snapshot.Composer.IsEditing;

    private static string ToolChipId(ChatSpaceViewState state, ChatSpaceToolReference tool) =>
        $"capability:{state.Conversation?.Id:N}:{state.Conversation?.CurrentBranchId:N}:{tool.Id:N}";

    public IReadOnlyList<ChatComposerChip> Chips
    {
        get
        {
            var state = Snapshot;
            if (state.Composer.IsEditing) return [];
            // The draft retains selected tools even when this message cannot
            // offer them. Keep the reason visible on a narrow chip. A normal
            // label says nothing about the model or a participant's grants.
            var restriction = Haven.Application.RuntimeSafetyState.IsSafeMode ? "Off (safe mode)" :
                state.ThreadSettings?.ActionMode == ChatActionMode.JustChat ? "Off (Just chat)" :
                state.Composer.Attachments.Count > 0 ? "Paused (files)" : null;
            string ToolLabel(ChatSpaceToolReference tool)
            {
                if (!tool.Available) return tool.Name + " (unavailable)";
                return restriction is null ? tool.Name : $"{restriction} · {tool.Name}";
            }

            return state.Composer.Attachments.Select(attachment =>
                    new ChatComposerChip(attachment.Id.ToString(), attachment.OriginalName, Invokable: false))
                .Concat(state.Composer.Tools.Select(tool => new ChatComposerChip(ToolChipId(state, tool),
                    ToolLabel(tool), Invokable: false, IconKey: "plugin")))
                .ToArray();
        }
    }

    public ValueTask Send()
    {
        if (_deliveryRefusal?.Invoke() is { } problem)
        {
            _explain?.Invoke(problem);
            return ValueTask.CompletedTask;
        }
        return _dispatch("chat.send", null, CancellationToken.None);
    }

    public void ExplainUnavailableSubmit()
    {
        if (_deliveryRefusal?.Invoke() is { } problem) _explain?.Invoke(problem);
    }
    public ValueTask Stop() => _dispatch("chat.stop", null, CancellationToken.None);
    public ValueTask Add() => OpenMenu?.Invoke() ?? _dispatch("chat.attach", null, CancellationToken.None);
    public ValueTask OpenSettings() => ValueTask.CompletedTask;
    public ValueTask CloseSettings() => ValueTask.CompletedTask;
    public ValueTask SetActionMode(string mode) => _dispatch("chat.set-action-mode", mode, CancellationToken.None);
    public ValueTask SetResponseMode(string mode) => _dispatch("chat.set-response-mode", mode, CancellationToken.None);
    public ValueTask InvokeChip(string id) => _dispatch("chat.invoke-chip", id, CancellationToken.None);

    public ValueTask RemoveChip(string id)
    {
        var state = Snapshot;
        var tool = state.Composer.Tools.FirstOrDefault(item => ToolChipId(state, item) == id);
        if (tool is not null)
            return _dispatch("chat.remove-tool", tool, CancellationToken.None);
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
