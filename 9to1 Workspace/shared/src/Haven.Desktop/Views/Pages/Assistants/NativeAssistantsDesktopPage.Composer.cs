#if !ANDROID
using Avalonia.Threading;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.NativeUI;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private ChatComposerCuiView? _composer;

    private ChatComposerCuiView AttachConversationComposer(AssistantsNativeCuiSurface surface)
    {
        var editor = _composer = ChatComposerCuiView.CreateDeferred(new AssistantComposer(this, surface));
        surface.BindConversationComposer(editor);
        surface.Bindings.ComposerChanged += RefreshComposer;
        return editor;
    }

    private void RefreshComposer()
    {
        if (!_work.IsRetiring && _surface is { IsRetiring: false })
            _composer?.RefreshSurface();
    }

    // The Assistant owns the draft, branch and operations. The shared composer owns
    // only their presentation, the real text selection and the submission shortcut.
    private sealed class AssistantComposer(NativeAssistantsDesktopPage page, AssistantsNativeCuiSurface surface)
        : IChatComposerSource
    {
        private AssistantsCuiBindings Bindings => surface.Bindings;
        private bool Live => !page._work.IsRetiring && !page._window.IsCancellationRequested &&
            ReferenceEquals(page._surface, surface) && surface.CurrentConversationBinding is { } binding &&
            surface.IsPresentationCurrent(binding, surface.PresentationGeneration) && Flag("ShowWork");
        private bool Flag(string name) => Bindings.TryGetValue(name, out var value) && value is true;
        private bool Can(string command) => Live && Bindings.IsActionAvailable(command) == true;
        private bool IsTask => Flag("ShowTaskComposer");
        private bool RunningTask => IsTask && Bindings.Snapshot.Work?.Controls is not null;
        private string SendCommand => IsTask ? "assistants.task.start" : "assistants.send";
        public object? ActionIdentity => Live ? (surface.CurrentConversationBinding?.Conversation.Id,
            surface.PresentationGeneration, Bindings.Snapshot.Conversation?.Draft?.BranchId,
            Bindings.Snapshot.Work?.CanonicalTask?.ExecutionId) : null;
        public string Draft
        {
            get => Live ? Bindings.Prompt : string.Empty;
            set { if (!IsSafetyLocked && value != Bindings.Prompt) Bindings.TrySetValue("Prompt", value); }
        }
        public string Placeholder => RunningTask ? "Steer this task or queue a follow-up" :
            IsTask ? "Describe your task" : "Ask anything";
        public bool IsSending => Bindings.IsResponding || RunningTask;
        public bool IsSafetyLocked => !Live || !Flag("CanEditPrompt");
        public bool HasAdd => Can("assistants.attachment.pick");
        public bool HasSettings => false;
        public bool IsEditing => false;
        public bool HasSendAction => !RunningTask;
        public bool CanSend => Can(SendCommand);
        public bool CanStop => Can("assistants.conversation.stop") || Can("assistants.task.stop");
        public bool CanPause => Can("assistants.pause");
        public bool CanResume => Can("assistants.resume");
        public bool HasQueueAction => RunningTask && !CanResume;
        public bool HasSteerAction => HasQueueAction;
        public bool CanQueue => Can("assistants.task.queue");
        public bool CanSteer => Can("assistants.task.steer");
        public IReadOnlyList<ChatComposerChip> Chips => Live ? Bindings.ComposerAttachments
            .Select(row => new ChatComposerChip(row.Id, row.Name, false)).ToArray() : [];

        private ValueTask Dispatch(string command, object? parameter = null) =>
            Can(command) ? Bindings.DispatchAsync(command, parameter, page._window.Token) : Unavailable();
        public ValueTask Send() => Dispatch(SendCommand);
        public ValueTask Add() => Dispatch("assistants.attachment.pick");
        public ValueTask Steer() => Dispatch("assistants.task.steer");
        public ValueTask Queue() => Dispatch("assistants.task.queue");
        public ValueTask Pause() => Dispatch("assistants.pause");
        public ValueTask Resume() => Dispatch("assistants.resume");
        public ValueTask Stop()
        {
            if (Can("assistants.conversation.stop") && Bindings.TryGetValue("OriginalChatStopInput", out var reply))
                return Dispatch("assistants.conversation.stop", reply);
            return Dispatch("assistants.task.stop");
        }
        public ValueTask RemoveChip(string id)
        {
            var row = Bindings.ComposerAttachments.SingleOrDefault(item => item.Id == id);
            return row is null ? Unavailable() : Dispatch("assistants.attachment.detach", row);
        }
        public ValueTask FormatSelection(string command)
        {
            if (!IsSafetyLocked) page._composer?.Input.Format(command);
            return ValueTask.CompletedTask;
        }
        public ValueTask InsertEmoji(string emoji)
        {
            if (!IsSafetyLocked) page._composer?.Input.InsertEmoji(emoji);
            return ValueTask.CompletedTask;
        }
        public ValueTask OpenSettings() => Unavailable();
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => Unavailable();
        public ValueTask SetResponseMode(string mode) => Unavailable();
        public ValueTask InvokeChip(string id) => Unavailable();
        public ValueTask CancelEdit() => Unavailable();
        private static ValueTask Unavailable() => ValueTask.FromException(
            new InvalidOperationException("This action is unavailable in the current conversation."));
    }
}
#endif
