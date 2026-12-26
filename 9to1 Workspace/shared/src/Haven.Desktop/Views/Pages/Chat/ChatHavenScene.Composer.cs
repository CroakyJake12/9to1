using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    /// <summary>
    /// Live data source bridging the shared CUI composer view to the real Haven Chat scene
    /// (queue-aware send, catalogue popup, chips, typed input). No state is cloned; the scene
    /// remains the single authority. Action methods execute the real operation and report the
    /// admitted lifetime through the returned ValueTask.
    /// </summary>
    internal sealed class HavenComposerSource : IChatComposerSource
    {
        private readonly ChatHavenScene _scene;
        internal IChatComposerTaskActions? TaskActions { get; set; }
        internal Func<object?>? ActionContextIdentity { get; set; }
        public object? ActionIdentity => ActionContextIdentity?.Invoke();
        public IChatComposerConversationActions? ConversationActions { get; internal set; }
        internal IChatComposerVoiceActions? VoiceActions { get; set; }
        internal Func<(Guid ConversationId, ModelDescriptor? Model)>? VoiceTarget { get; set; }
        public bool CanEnterVoice => VoiceTarget?.Invoke() is { Model: { } model } target &&
            VoiceActions?.CanEnter(target.ConversationId, model) == true;
        public ValueTask EnterVoice()
        {
            var owner = VoiceActions;
            var target = VoiceTarget?.Invoke();
            return target is { Model: { } model } actual && owner is not null && owner.CanEnter(actual.ConversationId, model)
                ? owner.Enter(actual.ConversationId, model)
                : ValueTask.FromException(new InvalidOperationException("The original conversation's Voice workflow is unavailable."));
        }
        private IChatComposerTaskActions? ActiveTask => TaskActions is { IsApplicable: true } actual ? actual : null;
        public HavenComposerSource(ChatHavenScene scene) => _scene = scene;

        public ChatActionMode ActionMode { get; set; } = ChatActionMode.AllowBasicActions;
        public GenerativeUiResponseMode ResponseMode { get; set; } = GenerativeUiResponseMode.Auto;
        public string Draft { get => _scene.Input.Text; set => _scene.Input.Text = value ?? string.Empty; }
        public string Placeholder { get; set; } = "Ask anything";
        public bool IsSending => _scene._isSending || ActiveTask?.IsRunning == true;
        public bool IsSafetyLocked => _scene._safetyLocked;
        public bool HasAdd { get; set; } = true;
        // The composer starts loading before the scene finishes constructing its Attach owner.
        public bool IsAttachOpen => _scene._addMenu?.IsOpen == true;
        public ValueTask CloseAttach() { if (IsAttachOpen) _scene.HideAddMenu(); return ValueTask.CompletedTask; }
        public bool CanStop => ActiveTask is { } task ? task.CanStop : _scene._isSending;
        public bool CanRefreshTaskControls => ActiveTask?.CanRefreshControls == true;
        public ValueTask RefreshTaskControls() => ActiveTask is { CanRefreshControls: true } task ? task.RefreshControls() :
            ValueTask.FromException(new InvalidOperationException("The original task controls are unavailable."));
        public bool HasSendAction => ActiveTask is null;
        public bool HasSteerAction => ActiveTask?.HasSteerAction == true;
        public bool HasQueueAction => ActiveTask is { } task ? task.HasQueueAction : _scene._isSending;
        public bool CanSteer => ActiveTask?.CanSteer == true;
        public bool CanPause => ActiveTask?.CanPause == true;
        public bool IsPassPaused => ActiveTask?.IsPassPaused == true;
        public bool CanEndPass => ActiveTask?.CanEndPass == true;
        public ValueTask EndPass() => ActiveTask is { CanEndPass: true } task ? task.EndPass() :
            ValueTask.FromException(new InvalidOperationException("The same paused pass cannot currently be ended safely."));
        public bool CanResume => ActiveTask?.CanResume == true;
        public bool HasSendModePreference => ActiveTask?.HasSendModePreference == true;
        public TaskFollowUpMode? PreferredSendMode => ActiveTask?.PreferredSendMode;
        // Enter must reach the send owner even when CanSend is false solely because no model
        // is available: the owner publishes its model-gate status and retains the draft.
        // Gating Enter on CanSend here made the shared view throw instead, and the CUI loader
        // masks that message behind a generic failure line.
        public bool CanSubmit => ActiveTask is { } task ? task.CanSubmit : CanSend || CanQueue
            || (!_scene._safetyLocked && !string.IsNullOrWhiteSpace(_scene.Input.Text));
        public ValueTask SetPreferredSendMode(TaskFollowUpMode mode) => ActiveTask is { } task ? task.SetPreferredSendMode(mode) :
            ValueTask.FromException(new InvalidOperationException("This conversation has no active task preference owner."));
        public ValueTask Queue() => ActiveTask is { } task ? task.Queue() : _scene.HandleComposerSendAsync();
        public ValueTask Submit(bool alternate) => ActiveTask is { } task ? task.Submit(alternate) : _scene.HandleComposerSendAsync();
        public void ExplainUnavailableSubmit()
        {
            if (string.IsNullOrWhiteSpace(Draft)) return;
            _scene.SetStatus(ActiveTask is { IsPassPaused: true } ? "Resume the task to continue. Your draft is still here." :
                ActiveTask is { HasSendModePreference: true } ? "Choose Steer or Queue beside the message." :
                "Sending is unavailable right now. Your draft is still here.");
        }
        public ValueTask Pause() => ActiveTask is { CanPause: true } task ? task.Pause() :
            ValueTask.FromException(new InvalidOperationException("This task has no supported original pause operation."));
        public ValueTask Resume() => ActiveTask is { CanResume: true } task ? task.Resume() :
            ValueTask.FromException(new InvalidOperationException("This task has no available original continuation."));
        public bool CanQueue => ActiveTask is { } task ? task.CanQueue :
            _scene._isSending && !_scene._safetyLocked && !string.IsNullOrWhiteSpace(_scene.Input.Text);
        public string StopAccessibleName => ActiveTask is null ? "Stop current response" : "Stop task";
        public string StopTooltip => ActiveTask is null ? "Stop the active response" : "Ask the owning service to stop this same task";
        public bool CanSend => ActiveTask is null && !_scene._safetyLocked &&
            (_scene._isSending || (_scene._modelAvailable &&
                (!string.IsNullOrWhiteSpace(_scene.Input.Text) || _scene.HasQueuedComposerMessages)));
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips { get; set; } = [];

        public ValueTask Send() => _scene.HandleComposerSendAsync();
        public ValueTask Steer() => ActiveTask is { CanSteer: true } task ? task.Steer() :
            ValueTask.FromException(new InvalidOperationException("There is no current task that can receive this instruction."));
        public ValueTask Stop()
        {
            if (ActiveTask is { } task) return task.CanStop ? task.Stop() :
                ValueTask.FromException(new InvalidOperationException("The current task cannot be stopped from this observation."));
            _scene.StopRequested?.Invoke(_scene, EventArgs.Empty); return ValueTask.CompletedTask;
        }
        public ValueTask Add() { _scene.ShowAddMenu(); return ValueTask.CompletedTask; }
        public ValueTask OpenSettings() { _scene.OpenComposerSettings(); return ValueTask.CompletedTask; }
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) { _scene.SelectComposerActionMode(mode); return ValueTask.CompletedTask; }
        public ValueTask SetResponseMode(string mode) { _scene.SelectComposerResponseMode(mode); return ValueTask.CompletedTask; }
        public ValueTask InvokeChip(string id) { _scene.AttachmentInvoked?.Invoke(_scene, id); return ValueTask.CompletedTask; }
        public ValueTask RemoveChip(string id) { _scene._attachmentRemoveRequested?.Invoke(_scene, id); return ValueTask.CompletedTask; }
        public ValueTask FormatSelection(string command) { _scene.FormatComposerSelection(command); return ValueTask.CompletedTask; }
        public ValueTask InsertEmoji(string emoji) { _scene.InsertComposerEmoji(emoji); return ValueTask.CompletedTask; }
        public ValueTask CancelEdit() => ValueTask.CompletedTask;
    }

    /// <summary>Formatting edits the current selection in the real CUI input using the actual
    /// selection endpoints, preserving forward/backward selection and the caret. An empty
    /// selection leaves the entire draft and caret unchanged.</summary>
    public void FormatComposerSelection(string command)
    {
        if (Input.SelectionLength <= 0) return;
        var start = Input.SelectionStart;
        var text = Input.Text;
        var selected = text.Substring(start, Input.SelectionLength);
        var wrapped = command switch
        {
            "Bold" => $"**{selected}**",
            "Italic" => $"_{selected}_",
            "Code" => $"`{selected}`",
            "Link" => $"[{selected}](url)",
            "Quote" => $"> {selected}",
            "Bullet" => $"- {selected}",
            "Strikethrough" => $"~~{selected}~~",
            _ => selected
        };
        if (string.Equals(wrapped, selected, StringComparison.Ordinal)) return;
        Input.Text = text.Remove(start, Input.SelectionLength).Insert(start, wrapped);
        Input.SetSelection(start, start + wrapped.Length);
    }

    /// <summary>Inserts a chosen emoji at the real caret, replacing any active selection and
    /// keeping focus in the composer input.</summary>
    public void InsertComposerEmoji(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return;
        var text = Input.Text ?? string.Empty;
        var start = Math.Clamp(Input.SelectionStart, 0, text.Length);
        var length = Math.Clamp(Input.SelectionLength, 0, text.Length - start);
        var next = text.Remove(start, length).Insert(start, emoji);
        Input.Text = next;
        Input.SetSelection(start + emoji.Length, start + emoji.Length);
        Input.Focus();
    }

    /// <summary>Emoji is inserted through the typed port (see <see cref="InsertComposerEmoji"/>);
    /// this legacy entry point remains only to keep the retired HUI surface out of presentation.</summary>
    public void OpenComposerEmoji() => Input.Focus();
}
