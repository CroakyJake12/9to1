#if !ANDROID
using Avalonia.Threading;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Haven.Core;
using Haven.Application;
using HavenOS.Apps.Assistants.Contracts;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.NativeUI;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private ChatHavenScene? _conversation;
    private AssistantAvatarIcon? _portrait;
    private (HomeModelOutcomes Owner, Guid Tab)? _outcomeSession;

    internal void BindModelOutcomes(HomeModelOutcomes owner, Guid tab)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (tab == Guid.Empty || _outcomeSession != null || _surface != null)
            throw new InvalidOperationException("Bind the original Assistant tab before it initializes.");
        _outcomeSession = (owner, tab);
    }

    private ChatPermissionCardCuiView? _replyPermissionCard;
    private ChatPermissionPresentation? _replyPermission;

    private ChatPermissionPresentation? CurrentReplyPermission() =>
        !_window.IsCancellationRequested && !_work.IsRetiring && _surface is { } surface &&
        _replyPermission is { OwnerReceipt: AssistantOriginalConversationObservation owner } request &&
        surface.IsCurrentReply(owner) && _provider.GetService<RemediationCoordinator>()?.CanResume(request.RequestId) == true
            ? request : null;

    private void PresentReplyPermission(RemediationRequest? request)
    {
        Dispatcher.UIThread.VerifyAccess();
        _replyPermission = null;
        if (request is not null && ChatPermissionPresentation.IsInlinePermission(request) &&
            ChatPermissionPresentation.IsWaiting(request) && _surface is { IsRetiring: false } surface &&
            surface.Bindings.TryGetValue("OriginalChatStopInput", out var ticket) &&
            ticket is AssistantOriginalConversationObservation reply && surface.IsCurrentReply(reply))
        {
            var choices = request.AllowedActions.Where(action => action is "Allow Once" or "Deny" or "Approve once" or "Cancel").ToArray();
            if (choices.Length != 0)
                _replyPermission = new(request.Id, request.Title, request.Explanation, choices, true, reply);
        }
        _replyPermissionCard?.Refresh();
    }

    private async Task ResolveReplyPermissionAsync(ChatPermissionIntent intent, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(CurrentReplyPermission(), intent.Presentation) ||
            !intent.Presentation.Actions.Contains(intent.Action, StringComparer.Ordinal))
            throw new InvalidOperationException("This request is no longer active.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _window.Token);
        lifetime.Token.ThrowIfCancellationRequested();
        var coordinator = _provider.GetRequiredService<RemediationCoordinator>();
        PresentReplyPermission(null);
        await coordinator.ResolveActionAsync(intent.Presentation.RequestId, intent.Action, lifetime.Token);
    }

    private ChatHavenScene AttachConversation(AssistantsNativeCuiSurface surface)
    {
        if (_outcomeSession is { } session)
            surface.BindOutcomes(id => session.Owner.Read(_den.Actor, session.Tab, id),
                (id, choice) => session.Owner.Choose(_den.Actor, session.Tab, id, choice));
        if (_provider.GetService<UserPreferencesService>() is { } preferences)
            surface.Bindings.BindToolbarSelection(() => preferences.CurrentHomeModel(_den.Actor));
        var source = new AssistantComposer(this, surface);
        var binding = surface.Bindings;
        _portrait = new AssistantAvatarIcon(key => _portraits?.Resolve(key));
        surface.BindConversationFrame(transcript =>
        {
            var resolver = new ChatGenUiNativeControlResolver();
            var content = new ChatHavenScene.ConversationContent(source, transcript, _portrait, surface.ProfileComposerSlot,
                () => binding.DispatchAsync("assistants.workspace.toggle", binding.Snapshot.SelectedAssistant?.Identity, _window.Token),
                () => binding.CurrentTask is { State: TaskExecutionLifecycle.Running or TaskExecutionLifecycle.Suspended
                    or TaskExecutionLifecycle.WaitingSafeBoundary or TaskExecutionLifecycle.Blocked });
            var scene = _conversation = new ChatHavenScene(resolver, content: content);
            var display = _provider.GetService<ConversationLayoutService>();
            scene.BindContentWidth(display?.For(_den.Actor));
            scene.BindDiagnostics(display?.DiagnosticsFor(_den.Actor), binding.ShowComposerDiagnostics);
            scene.ComposerView.BindFileDrop(paths => surface.AttachDroppedFileAsync(paths.Single(), _window.Token), single: true);
            scene.BindScopedTaskSummary(() => binding.CurrentTask);
            scene.BindTaskWorkspaceNavigation(_ => binding.DispatchAsync("assistants.workspace.toggle",
                binding.Snapshot.SelectedAssistant?.Identity, _window.Token));
            var conversation = new HavenSceneControl(new HavenAvaloniaImageResolver(), resolver) { Root = scene.Root };
            var permissions = _replyPermissionCard = new ChatPermissionCardCuiView(
                new ChatPermissionCardBindings(CurrentReplyPermission, ResolveReplyPermissionAsync))
            {
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
            };
            surface.ConversationPermissionChanged += PresentReplyPermission;
            return new Avalonia.Controls.Grid { Children = { conversation, permissions } };
        });
        binding.ComposerChanged += RefreshComposer;
        return _conversation!;
    }

    private void RefreshComposer()
    {
        if (_work.IsRetiring || _surface is not { IsRetiring: false } surface || _conversation is not { } scene) return;
        var binding = surface.Bindings;
        string? Read(string key) => binding.TryGetValue(key, out var value) ? value as string : null;
        var owner = binding.Snapshot.SelectedAssistant;
        var conversation = binding.Snapshot.Conversation?.Conversation;
        if (conversation != null && _outcomeSession is { } session && binding.TryGetValue("ShowWork", out var show) && show is true)
            session.Owner.Bind(_den.Actor, session.Tab, conversation.Id);
        if (_portrait is not null) _portrait.Text = Read("SelectedAssistantAvatarKey");
        var title = owner?.Configuration.Name ?? "Assistant";
        if (conversation?.Title is { Length: > 0 } name && name != "Main") title += " · " + name;
        scene.ShowOwnerProfile(binding.ProfileVisible);
        // Keep any unsent follow-up visible if the task ends while the user is typing.
        scene.ComposerView.IsVisible = !binding.IsFinishedTask || binding.Prompt.Length != 0;
        scene.SetConversationHeader((owner?.Identity, conversation?.Id, binding.Snapshot.Conversation?.Draft?.BranchId),
            title, Read("SelectedModelLabel"));
        scene.SetStatus(Read("ReplyStopStatus") is { Length: > 0 } stop ? stop : Read("ComposerAvailability"));
        scene.ComposerView.RefreshSurface();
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
        private bool IsTask => !Bindings.ProfileVisible && Flag("ShowTaskComposer");
        private bool RunningTask => IsTask && Bindings.CurrentTask is { State: TaskExecutionLifecycle.Running or
            TaskExecutionLifecycle.WaitingSafeBoundary or TaskExecutionLifecycle.Blocked or TaskExecutionLifecycle.Suspended };
        private string SendCommand => Bindings.ProfileVisible
            ? ((surface.SelectedOutcome?.StartsTask() ??
                SpacesChatIntentRouting.ShouldRouteToCanonicalTask(Bindings.Prompt, ChatActionMode.AllowBasicActions, false))
                ? "assistants.profile.task" : "assistants.profile.send")
            : IsTask ? "assistants.task.start" : "assistants.send";
        public object? ActionIdentity => Live ? (surface.CurrentConversationBinding?.Conversation.Id,
            surface.PresentationGeneration, Bindings.Snapshot.Conversation?.Draft?.BranchId,
            Bindings.Snapshot.Work?.CanonicalTask?.ExecutionId) : null;
        public string Draft
        {
            get => Live ? Bindings.Prompt : string.Empty;
            set { if (!IsSafetyLocked && value != Bindings.Prompt) Bindings.TrySetValue("Prompt", value); }
        }
        public string Placeholder => Bindings.IsFinishedTask ? "Task ended" : RunningTask ? "Steer this task or queue a follow-up" :
            IsTask ? "Describe your task" : Bindings.Snapshot.SelectedAssistant is { } owner
                ? "Ask " + owner.Configuration.Name : "Ask anything";
        public bool IsSending => Bindings.IsResponding || RunningTask;
        public bool IsSafetyLocked => !Live || Bindings.StartingProfile || !Flag("CanEditPrompt");
        private string AttachCommand => Bindings.ProfileVisible ? "assistants.profile.attach" : "assistants.attachment.pick";
        public bool HasAdd => Can(AttachCommand);
        public bool HasSettings => false;
        public bool IsEditing => false;
        public bool HasSendAction => !IsTask || Bindings.CurrentTask is null;
        public bool IsPassPaused => Bindings.CurrentTask?.State == TaskExecutionLifecycle.Suspended;
        public bool CanSend => Can(SendCommand);
        public bool CanStop => Can("assistants.conversation.stop") || Can("assistants.task.stop");
        public bool CanPause => Can("assistants.pause");
        public bool CanResume => Can("assistants.resume");
        public bool HasQueueAction => RunningTask && !CanResume;
        public bool HasSteerAction => HasQueueAction;
        public bool CanQueue => Can("assistants.task.queue");
        public bool CanSteer => Can("assistants.task.steer");
        public IReadOnlyList<ChatComposerChip> Chips => Live && !Bindings.ProfileVisible ? Bindings.ComposerAttachments
            .Select(row => new ChatComposerChip(row.Id, row.Name, false)).ToArray() : [];

        private ValueTask Dispatch(string command, object? parameter = null) =>
            Can(command) ? Bindings.DispatchAsync(command, parameter, page._window.Token) : Unavailable();
        public ValueTask Send() => Dispatch(SendCommand);
        public ValueTask Add() => Dispatch(AttachCommand);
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
            if (!IsSafetyLocked) page._conversation?.Input.Format(command);
            return ValueTask.CompletedTask;
        }
        public ValueTask InsertEmoji(string emoji)
        {
            if (!IsSafetyLocked) page._conversation?.Input.InsertEmoji(emoji);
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
