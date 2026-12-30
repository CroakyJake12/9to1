using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

internal delegate Task<ChatToolRegisterPreview> InspectChatRegister(Conversation chat,
    ModelDescriptor model, ChatActionMode mode, ConversationApprovalSnapshot policy, CancellationToken token);

internal enum ChatOptionsDestination { Compaction, Permissions }

internal sealed record ChatOptionsLinks(Func<ChatOptionsDestination, Guid, Task, bool> OpenSettings,
    Func<Conversation, CancellationToken, Task<ChatCompactionPolicy>> ReadCompaction, InspectChatRegister? Inspect,
    Func<Task, bool>? OpenVoice = null);

internal interface IHostedOptionsSource
{
    HostedOptionsPort? OptionsPort { get; set; }
}

/// <summary>The actual opening receipt is the only target of a save.
/// Expected refusals finish the UI action and leave the draft untouched.</summary>
internal sealed record HostedOptionsPort(
    Func<ChatBranchOptions?> Observe,
    Func<ChatBranchOptions, ChatActionMode, GenerativeUiResponseMode, CancellationToken, Task<string?>> Save)
{
    internal Func<ChatOptionsDestination, ChatBranchOptions, Func<bool>, CancellationToken, Task<string?>>? OpenSettings { get; init; }
    internal Func<ChatBranchOptions, CancellationToken, Task<ChatCompactionPolicy?>>? ReadCompaction { get; init; }

    internal Func<bool>? OpenVoice { get; init; }
    internal Func<ChatBranchOptions, ModelDescriptor?>? ToolModel { get; init; }
    internal Func<ChatBranchOptions, ChatActionMode, ConversationApprovalSnapshot, CancellationToken,
        Task<ChatToolRegisterPreview>>? Inspect { get; init; }

    internal static HostedOptionsPort Create(Func<ChatBranchOptions?> observe,
        Func<ChatBranchOptions, ChatActionMode, GenerativeUiResponseMode, CancellationToken, Task<string?>> save,
        ChatBranchOptionsOwner owner, ChatComposerCuiView composer, ChatOptionsLinks? link,
        Func<ChatBranchOptions, ModelDescriptor?> selected)
    {
        async Task<ChatToolRegisterPreview> InspectAsync(ChatBranchOptions target, ChatActionMode mode,
            ConversationApprovalSnapshot policy, CancellationToken token)
        {
            var stale = ChatToolRegisterPreview.Unavailable("This chat changed. Reopen the register.");
            if (link?.Inspect is not { } inspect || !ReferenceEquals(target, observe())) return stale;
            if (policy.Level == ConversationApprovalLevel.BlockAllActions || RuntimeSafetyState.IsSafeMode)
                return ChatToolRegisterPreview.Unavailable("All actions are blocked. No tools will be offered.");
            if (mode == ChatActionMode.JustChat)
                return ChatToolRegisterPreview.Unavailable("This chat has tools turned off.");
            if (selected(target) is not { } model || !model.Supports(ToolCapability.Tools))
                return ChatToolRegisterPreview.Unavailable("Choose an available model with tool support to inspect its functions.");
            if (await AttemptAsync(() => owner.DemandCurrentAsync(target, token)) is not null) return stale;
            var result = await inspect(target.Conversation, model, mode, policy, token);
            if (await AttemptAsync(() => owner.DemandCurrentAsync(target, token)) is not null) return stale;
            return ReferenceEquals(target, observe()) && ReferenceEquals(model, selected(target)) ? result : stale;
        }

        async Task<ChatCompactionPolicy?> ReadAsync(ChatBranchOptions target, CancellationToken token)
        {
            if (link is null || !ReferenceEquals(target, observe())) return null;
            if (await AttemptAsync(() => owner.DemandCurrentAsync(target, token)) is not null) return null;
            var saved = await link.ReadCompaction(target.Conversation, token);
            return ReferenceEquals(target, observe()) ? saved : null;
        }

        async Task<string?> OpenAsync(ChatOptionsDestination destination, ChatBranchOptions target,
            Func<bool> current, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!current() || !ReferenceEquals(target, observe())) return "Reopen the original conversation.";
            var settlement = composer.CaptureOriginalActionSettlement();
            var issue = await AttemptAsync(() => owner.DemandCurrentAsync(target, token));
            if (issue is not null) return issue;
            token.ThrowIfCancellationRequested();
            if (!current() || !ReferenceEquals(target, observe()) || link is null ||
                !link.OpenSettings(destination, target.Conversation.Id, settlement)) return "Reopen the original chat before changing settings.";
            return null;
        }
        return new(observe, save)
        {
            OpenSettings = link is null ? null : OpenAsync,
            ReadCompaction = link is null ? null : ReadAsync,
            OpenVoice = link?.OpenVoice is { } open ? () => open(composer.CaptureOriginalActionSettlement()) : null,
            ToolModel = selected,
            Inspect = link?.Inspect is null ? null : InspectAsync
        };
    }

    internal static async Task<string?> AttemptAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (ConversationComposerOptionsConflictException error) { return error.Message; }
        catch (SpacesHistoryAuthorityRefusal) { return "Reopen the chat with the original profile before changing options."; }
    }
}

public sealed partial class ChatSpacePage
{
    internal void BindHostedOptions(ChatBranchOptionsOwner owner, ChatOptionsLinks? links = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        _controller.BindOriginalOptions(owner);
        var source = (ChatSpaceComposerSource)_composerView.Source;
        source.OptionsPort = HostedOptionsPort.Create(() => _controller.State.ThreadSettings?.Original,
            SaveHostedOptionsAsync, owner, _composerView, links, _controller.ObserveToolModel);
        if (_teamPolicy is not null) source.ConversationActions = new TeamPolicyOptions(this, owner, _teamPolicy);
    }

    private ConversationApprovalPolicyService? _teamPolicy;
    internal void SetApprovalOwner(ConversationApprovalPolicyService? policy) => _teamPolicy = policy;

    internal void ObserveTeamPolicy()
    {
        if (_composerView.Source.ConversationActions is TeamPolicyOptions options)
            options.ObserveIfChanged();
    }

    private sealed class TeamPolicyOptions(ChatSpacePage page, ChatBranchOptionsOwner owner,
        ConversationApprovalPolicyService policies) : IChatComposerConversationActions
    {
        private ChatBranchOptions? _observed;
        private ConversationApprovalSnapshot? _policy;
        private long _epoch;
        private ChatBranchOptions? Target => page._controller.State is
            { IsLoading: false, IsSafetyLocked: false, ThreadSettings.Original: { } original } ? original : null;

        public ChatComposerConversationOptions? Current => Target is not { } target ? null :
            new(false, false, "", false, "", "Saved with this conversation", true,
                ReferenceEquals(_observed, target) ? _policy : null,
                !page._controller.CanStopActiveResponse && !page._controller.State.Composer.IsSending);

        internal void ObserveIfChanged()
        {
            if (ReferenceEquals(Target, _observed) && _policy is not null) return;
            _observed = Target;
            _policy = null;
            if (_observed is not null) _ = RefreshAsync().AsTask();
        }

        public bool SupportsSavedApprovals => policies.DulchePolicy.CanManageSavedApprovals;

        public async ValueTask<SavedApprovalCounts?> ManageApprovals(ConversationApprovalSnapshot expected, SavedApprovalAction action)
        {
            if (Target is not { } target || Current is not { CanChangeApprovalPolicy: true } || expected != _policy ||
                page._hostedNavigation is not { IsCurrent: true } navigation) return null;
            SavedApprovalCounts? result = null;
            await page.RunHostedNavigationAsync(navigation, async (original, ct) =>
            {
                await original.AwaitAsync(HostedOptionsPort.AttemptAsync(async () =>
                {
                    var principal = await page.InvokeOriginalSource(() => owner.ReadApprovalOwnerAsync(target, ct));
                    original.DemandPublication();
                    if (!ReferenceEquals(Target, target) || Current is not { CanChangeApprovalPolicy: true } || expected != _policy) return;
                    result = await page.InvokeOriginalSource(() =>
                        policies.SavedApprovalsAsync(target.Conversation, expected, principal, action, ct));
                }));
            }, CancellationToken.None);
            return ReferenceEquals(Target, target) && expected == _policy && navigation.IsCurrent ? result : null;
        }

        public ValueTask RefreshAsync() => UpdateAsync(null, default);
        public ValueTask SetApprovalPolicy(ConversationApprovalSnapshot expected, ConversationApprovalLevel level) =>
            UpdateAsync(expected, level);

        private ValueTask UpdateAsync(ConversationApprovalSnapshot? expected, ConversationApprovalLevel level)
        {
            if (Target is not { } target || page._hostedNavigation is not { IsCurrent: true } navigation)
                return expected is null ? ValueTask.CompletedTask : ValueTask.FromException(new ConversationComposerOptionsConflictException());
            if (expected is not null && (Current is not { CanChangeApprovalPolicy: true } || expected != _policy))
                return ValueTask.FromException(new ConversationComposerOptionsConflictException());
            var epoch = Interlocked.Increment(ref _epoch);
            return new(page.RunHostedNavigationAsync(navigation, async (original, ct) =>
            {
                // A host can replace a route during an observation. Settle the
                // expected stale-read refusal inside the actual options operation.
                // Do not convert a failed durable policy write into a successful one.
                var conflict = await original.AwaitAsync(HostedOptionsPort.AttemptAsync(
                    () => page.InvokeOriginalSource(() => owner.DemandCurrentAsync(target, ct))));
                if (conflict is not null && expected is not null)
                    throw new ConversationComposerOptionsConflictException();
                var policy = conflict is not null ? null : await original.AwaitAsync(page.InvokeOriginalSource(() =>
                    expected is null ? policies.ReadAsync(target.Conversation, ct) :
                        policies.SetAsync(target.Conversation, expected, level, ct)));
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (epoch != Volatile.Read(ref _epoch) || !navigation.IsCurrent || !ReferenceEquals(target, Target)) return;
                    _observed = target;
                    _policy = policy;
                    page._composerView.RefreshSurface();
                }).GetTask());
            }, CancellationToken.None));
        }

        public ValueTask SetTemporary(bool temporary) => ValueTask.FromException(new NotSupportedException());
        public ValueTask CompactContext() => ValueTask.FromException(new NotSupportedException());
    }

    private async Task<string?> SaveHostedOptionsAsync(ChatBranchOptions target, ChatActionMode action,
        GenerativeUiResponseMode response, CancellationToken token)
    {
        if (_hostedNavigation is not { IsCurrent: true } navigation)
            return "Reopen the original Team chat before saving.";
        string? error = null;
        await RunHostedNavigationAsync(navigation, async (original, linked) =>
        {
            error = await original.AwaitAsync(HostedOptionsPort.AttemptAsync(
                () => InvokeOriginalSource<Task>(() => _controller.SaveThreadOptionsAsync(target, action, response, linked))));
            original.DemandPublication();
        }, token);
        return error;
    }
}

public sealed partial class NewChatPage
{
    private ChatBranchOptionsOwner? _chatOptionsOwner;
    private ChatBranchOptions? _chatOptions;
    // Some older hosts have no Home options owner. Remember only an actual
    // no-row observation. It cannot bind controls or authorise an action.
    private (OriginalConversationTarget Target, ChatBranchOptions Source)? _legacyTaskOrigin;

    internal void BindHostedOptions(ChatBranchOptionsOwner owner, ChatOptionsLinks? links = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        _chatOptionsOwner = owner;
        _scene.ComposerSource.OptionsPort = HostedOptionsPort.Create(CurrentHostedOptions, SaveHostedOptionsAsync,
            owner, _scene.ComposerView, links,
            target => OwnsHostedOptions(target) && CanUseSelectedModel && !IsSending ? _selectedModel : null);
    }

    private ChatBranchOptions? CurrentHostedOptions()
    {
        if (_chatOptions is not { } current || _conversation.Id != current.Conversation.Id ||
            _conversation.IsTemporary || !UsesSharedPersistedChatSnapshot(_conversation)) return null;
        // A fork or regeneration may change the draft owner while keeping
        // the same conversation and page. Never rebind a stale menu by ID.
        lock (_originalDraftGate)
            return _originalDraftBranches.TryGetValue(_conversation.Id, out var shown) &&
                current.Branch.Id == shown ? current : null;
    }

    internal bool OwnsHostedOptions(ChatBranchOptions expected) =>
        !IsSafetyLocked && ReferenceEquals(CurrentHostedOptions(), expected);

    internal void RetireSessionActionOverride()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_chatActionModeOverride != ChatActionMode.AllowAllActions) return;
        _chatActionModeOverride = CurrentHostedOptions()?.Saved.ActionMode;
        RefreshResponseControls();
    }

    private void RestoreHostedOptions(ConversationPresentationSnapshot original)
    {
        _chatOptions = _chatOptionsOwner?.Read(original);
        _legacyTaskOrigin = _chatOptionsOwner is null && original.CanonicalBranchSequence &&
            original.ComposerOptions is { } saved &&
            saved == ConversationComposerOptions.Initial(original.Conversation.Id, original.CurrentBranch.Id)
            ? (CaptureOriginalConversationTarget(), new ChatBranchOptions(original.Conversation, original.CurrentBranch, saved))
            : null;
        if (_chatOptions is not { } target) return;
        _chatActionModeOverride = target.Saved.ActionMode;
        _chatGenerativeUiResponseModeOverride = target.Saved.ResponseMode;
        RefreshResponseControls();
    }

    private sealed record ChatTaskOrigin(Func<bool> IsCurrent,
        Func<CancellationToken, Task>? VerifySaved);

    // Capture before the first asynchronous Home check. A Task gets a new
    // identity, so the usual saved Chat message transaction will never see
    // the branch we are about to leave.
    private ChatTaskOrigin? CaptureChatTaskOrigin(Conversation chat, long generation,
        string instruction, ModelOutcome? outcome, ChatBranchOptions? displayed)
    {
        var target = new OriginalConversationTarget(chat.Id, generation);
        var owner = _chatOptionsOwner;
        var source = owner is null
            ? _legacyTaskOrigin is { } legacy && legacy.Target == target ? legacy.Source : null
            : displayed;
        var unpublished = _unpublishedFreshChat.TryGetValue(chat.Id, out var lifecycle);
        var writes = Volatile.Read(ref _originalDraftWriteVersion);
        var captured = CaptureOriginalDraftTransition();
        var input = captured.Outgoing;
        var model = _selectedModel;
        var mode = EffectiveChatActionMode;
        var queue = _scene.QueuedComposerMessages;
        var attachments = _taskAttachments.Snapshot();
        var chips = BuildAttachmentChips();
        var work = WorkContext;
        var detached = WorkContextDetached;
        var references = _appReferences.ToArray();
        Task? pending;
        lock (_originalDraftGate) pending = _originalDraftChain;

        bool IsCurrent()
        {
            if (!RequireChatOriginal().IsPublicationCurrent || target != CaptureOriginalConversationTarget() ||
                !ReferenceEquals(chat, _conversation) || !ReferenceEquals(owner, _chatOptionsOwner) ||
                !ReferenceEquals(model, _selectedModel) || _readOutcome?.Invoke(chat.Id) != outcome ||
                chat.IsArchived || IsSafetyLocked || _isSending || _choosingFiles || _dual is { IsActive: true } ||
                Volatile.Read(ref _temporarySaveInProgress) != 0 || Volatile.Read(ref _originalDraftDetachInFlight) != 0 ||
                mode == ChatActionMode.JustChat || mode != EffectiveChatActionMode ||
                string.IsNullOrWhiteSpace(instruction) || captured.ComposerText.Trim() != instruction ||
                input.Target.Id != chat.Id || !_scene.QueuedComposerMessages.SequenceEqual(queue) ||
                WorkContext != work || WorkContextDetached != detached || !_appReferences.SequenceEqual(references) ||
                !BuildAttachmentChips().SequenceEqual(chips)) return false;
            var active = _taskAttachments.Snapshot();
            if (!active.Apps.SequenceEqual(attachments.Apps) || !active.Files.SequenceEqual(attachments.Files) ||
                !active.Capabilities.SequenceEqual(attachments.Capabilities) ||
                !active.ExplicitAppIds.SetEquals(attachments.ExplicitAppIds)) return false;
            var live = CaptureOriginalDraftTransition();
            if (live.Revision != captured.Revision || live.ComposerText != captured.ComposerText ||
                !ReferenceEquals(live.Outgoing.Target, input.Target) || live.Outgoing.BranchId != input.BranchId ||
                !ReferenceEquals(live.Outgoing.WriteOwner, input.WriteOwner) || !live.Outgoing.HasSameInputAs(input) ||
                Volatile.Read(ref _originalDraftWriteVersion) != writes) return false;

            if (unpublished)
                return !HasStarted && live.Outgoing.LocallyMinted &&
                    _unpublishedFreshChat.TryGetValue(chat.Id, out var now) && now == FreshChatOwnership.Eligible;
            if (!HasSavedConversationRoute || !CanUseSelectedModel) return false;
            if (owner is not null) return source is not null && OwnsHostedOptions(source);
            return mode == ChatActionMode.AllowBasicActions && _legacyTaskOrigin is { } current &&
                current.Target == target && ReferenceEquals(source, current.Source);
        }

        // The unpublished lifecycle is the only route with no saved read.
        // A just-published chat without a restored receipt must be reopened.
        if (unpublished)
            return lifecycle == FreshChatOwnership.Eligible && source is null && input.LocallyMinted
                ? new(IsCurrent, null) : null;
        if (source is null || source.Conversation.Id != chat.Id || source.Branch.Id != input.BranchId ||
            input.WriteOwner is not { } writer || !UsesExactOriginalDraftWrite(chat) ||
            _conversations is not IChatTaskOriginReader reader) return null;

        async Task VerifySavedAsync(CancellationToken token)
        {
            // Join only work already admitted. Do not flush, import or adopt
            // another view's newer draft as the baseline for this one.
            if (pending is not null) await pending;
            if (!IsCurrent()) throw new ConversationComposerOptionsConflictException();
            lock (_originalDraftGate)
                if (_originalDraftQueued is { Conflict: not null } changed && ReferenceEquals(writer, changed.WriteOwner))
                    throw new ConversationComposerOptionsConflictException();
            await reader.DemandCurrentTaskOriginAsync(chat, source.Branch, source.Saved, writer, token);
            // The ordinary send already checked this exact owner and receipt
            // before this probe. Check them again after the read.
            if (owner is not null) await owner.DemandCurrentAsync(source, token);
        }
        return new(IsCurrent, VerifySavedAsync);
    }

    private Task<string?> SaveHostedOptionsAsync(ChatBranchOptions expected, ChatActionMode action,
        GenerativeUiResponseMode response, CancellationToken token)
    {
        if (_chatOptionsOwner is not { } owner || IsSending || !OwnsHostedOptions(expected))
            return Task.FromResult<string?>("The chat changed. Reopen its options before saving.");
        if (HasAdmittedOriginalSend())
            return Task.FromResult<string?>("Wait for the response to finish before saving.");
        var target = CaptureOriginalConversationTarget();
        return RunChatOriginalAsync<string?>(() => HostedOptionsPort.AttemptAsync(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(RequireChatOriginal().Token, token);
            var updated = await owner.SaveAsync(expected, action, response, linked.Token);
            DemandOriginalChatCurrent();
            if (target != CaptureOriginalConversationTarget() || !OwnsHostedOptions(expected))
                throw new ConversationComposerOptionsConflictException();
            _chatOptions = updated;
            _chatActionModeOverride = action;
            _chatGenerativeUiResponseModeOverride = updated.Saved.ResponseMode;
            RefreshResponseControls();
        }));
    }
}
