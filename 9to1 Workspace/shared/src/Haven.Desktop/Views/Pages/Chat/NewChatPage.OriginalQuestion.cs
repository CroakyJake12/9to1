using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed class OriginalQuestionHostBinding(OriginalSpaceRequestPolicySource source, SpacesBrowseAppContentSession host)
    {
        internal OriginalSpaceRequestPolicySource Source { get; } = source;
        internal SpacesBrowseAppContentSession Host { get; } = host;
    }

    private OriginalQuestionHostBinding? _originalQuestionHost;
    private OriginalQuestionSendRegistration? _originalQuestionSend;
    private ChatQuestionPresentation? _inlineQuestionPresentation;

    internal void BindOriginalQuestionHost(OriginalSpaceRequestPolicySource source, SpacesBrowseAppContentSession host)
    {
        Dispatcher.UIThread.VerifyAccess();
        var binding = new OriginalQuestionHostBinding(source, host);
        var previous = Interlocked.CompareExchange(ref _originalQuestionHost, binding, null);
        if (previous is not null && (!ReferenceEquals(previous.Source, source) || !ReferenceEquals(previous.Host, host)))
            throw new InvalidOperationException("The original question's native Spaces host cannot be replaced.");
    }

    /// <summary>Transient per-Send identity. Only the real bound native page
    /// registers its exact original input; only one Application original can
    /// claim it. Neither the registration nor a receipt is a question/answer.</summary>
    internal sealed class OriginalQuestionSendRegistration(NewChatPage page, OriginalSpaceRequestPolicySource source,
        SpacesBrowseAppContentSession host, PersistedChatInputIntent input, Guid conversationId, long generation,
        NewChatOriginalWorkLifetime.Original nativeOriginal, CancellationTokenSource cancellation)
        : IOriginalChatQuestionNativeInput
    {
        private readonly object _gate = new();
        private ChatOrdinaryOriginalInvocation? _applicationOriginal;
        private PersistedChatInputReceipt? _committed;
        private OriginalQuestionNativeAdmission? _admission;
        private bool _retired;

        internal NewChatPage Page { get; } = page;
        internal OriginalSpaceRequestPolicySource Source { get; } = source;
        internal SpacesBrowseAppContentSession Host { get; } = host;
        internal PersistedChatInputIntent Input { get; } = input;
        internal Guid ConversationId { get; } = conversationId;
        internal long Generation { get; } = generation;
        internal NewChatOriginalWorkLifetime.Original NativeOriginal { get; } = nativeOriginal;
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal CancellationToken BusinessToken { get; } = cancellation.Token;
        internal OriginalQuestionNativeAdmission? Admission { get { lock (_gate) return _admission; } }

        internal bool CanRegister(OriginalSpaceRequestPolicySource sameSource) =>
            ReferenceEquals(Source, sameSource) && ReferenceEquals(Page._originalWork.Executing, NativeOriginal)
            && Page.IsOriginalQuestionSendCurrent(this);

        internal bool TryClaim(OriginalSpaceRequestPolicySource sameSource, PersistedChatInputIntent sameInput,
            ChatOrdinaryOriginalInvocation original, CancellationToken originalBusiness)
        {
            if (!ReferenceEquals(Input, sameInput) || originalBusiness != BusinessToken ||
                !CanRegister(sameSource)) return false;
            lock (_gate)
            {
                if (_retired || _applicationOriginal is not null || originalBusiness.IsCancellationRequested) return false;
                _applicationOriginal = original;
                return true;
            }
        }

        internal bool Owns(OriginalSpaceRequestPolicySource sameSource, ChatOrdinaryOriginalInvocation original)
        {
            lock (_gate) return ReferenceEquals(Source, sameSource) && ReferenceEquals(_applicationOriginal, original);
        }

        internal void RecordCommitted(PersistedChatInputReceipt exact)
        {
            lock (_gate)
            {
                if (_retired) return;
                if (_applicationOriginal is null || _committed is not null ||
                    exact.Conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false,
                        IsArchived: false, ContainerId: null, LessonId: null } conversation || conversation.Id != ConversationId ||
                    conversation.SpaceId != SpaceRegistry.ChatSpaceId || exact.BranchId != Input.BranchId ||
                    exact.TurnId == Guid.Empty || exact.Message.ConversationId != ConversationId ||
                    exact.Message.Role != MessageRole.User || exact.Message.Id == Guid.Empty || exact.AttachmentIds.Count != 0)
                {
                    // This feature is optional. Never alter the accepted normal
                    // input/draft because a question witness was not available.
                    _retired = true;
                    return;
                }
                _committed = exact;
            }
        }

        internal bool HasCommitted(PersistedChatInputReceipt exact)
        {
            lock (_gate) return !_retired && _applicationOriginal is not null && ReferenceEquals(_committed, exact);
        }

        internal bool TryAdmit(OriginalQuestionNativeAdmission admission)
        {
            lock (_gate)
            {
                if (_retired || _admission is not null || !ReferenceEquals(_committed, admission.Receipt)) return false;
                _admission = admission;
                return true;
            }
        }

        internal void Retire()
        {
            OriginalQuestionNativeAdmission? admission;
            lock (_gate) { _retired = true; admission = _admission; }
            admission?.Withdraw();
        }
    }

    internal sealed class OriginalQuestionNativeAdmission(OriginalQuestionSendRegistration registration,
        PersistedChatInputReceipt receipt, Guid operationId, Guid assistantMessageId,
        SpacesBrowseAppContentSession.OriginalQuestionHostObservation host,
        ChatPermissionCardCuiView.QuestionSceneObservation scene) : IOriginalChatQuestionNativeAdmission
    {
        private readonly TaskCompletionSource _withdrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal OriginalQuestionSendRegistration Registration { get; } = registration;
        internal PersistedChatInputReceipt Receipt { get; } = receipt;
        internal Guid OperationId { get; } = operationId;
        internal Guid AssistantMessageId { get; } = assistantMessageId;
        internal SpacesBrowseAppContentSession.OriginalQuestionHostObservation Host { get; } = host;
        internal ChatPermissionCardCuiView.QuestionSceneObservation Scene { get; } = scene;
        internal OriginalChatQuestionPresentationCapability? Capability { get; private set; }
        internal ChatQuestionPresentation? Presentation { get; private set; }
        public long PresentationGeneration => Registration.Generation;
        public Task Withdrawn => _withdrawn.Task;

        internal void BindPresentation(OriginalChatQuestionPresentationCapability capability, ChatQuestionPresentation presentation)
        {
            if (Capability is not null || Presentation is not null || Withdrawn.IsCompleted)
                throw new InvalidOperationException("The original question presentation cannot be rebound.");
            Capability = capability;
            Presentation = presentation;
        }

        internal void Withdraw() => _withdrawn.TrySetResult();
    }

    private bool IsOriginalQuestionSendCurrent(OriginalQuestionSendRegistration registration)
    {
        var host = Volatile.Read(ref _originalQuestionHost);
        var target = CaptureOriginalConversationTarget();
        return !_disposed && !_originalWork.IsRetiring && !SavedOrganisationPending && _isSending &&
            ReferenceEquals(registration.Page, this) && ReferenceEquals(Volatile.Read(ref _originalQuestionSend), registration) &&
            host is not null && ReferenceEquals(host.Source, registration.Source) && ReferenceEquals(host.Host, registration.Host) &&
            target.ConversationId == registration.ConversationId && target.Generation == registration.Generation &&
            ReferenceEquals(Volatile.Read(ref _sendCancellation), registration.Cancellation) &&
            !registration.BusinessToken.IsCancellationRequested && registration.NativeOriginal.IsOwnedBy(_originalWork) &&
            registration.NativeOriginal.IsPublicationCurrent && registration.NativeOriginal.HasLiveWork;
    }

    private OriginalQuestionSendRegistration? RegisterOriginalQuestionSend(PersistedChatInputIntent? input,
        CancellationTokenSource? cancellation, NewChatOriginalWorkLifetime.Original nativeOriginal)
    {
        var host = Volatile.Read(ref _originalQuestionHost);
        var target = CaptureOriginalConversationTarget();
        if (host is null || cancellation is null || input is null || input.AttachmentIds.Count != 0 ||
            input.Conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false,
                IsArchived: false, ContainerId: null, LessonId: null } conversation ||
            conversation.SpaceId != SpaceRegistry.ChatSpaceId || conversation.Id != target.ConversationId)
            return null;

        var registration = new OriginalQuestionSendRegistration(this, host.Source, host.Host, input,
            target.ConversationId, target.Generation, nativeOriginal, cancellation);
        if (Interlocked.CompareExchange(ref _originalQuestionSend, registration, null) is not null) return null;
        if (host.Source.RegisterOriginalQuestionInput(registration)) return registration;
        Interlocked.CompareExchange(ref _originalQuestionSend, null, registration);
        registration.Retire();
        return null;
    }

    private bool IsOriginalQuestionReplyCurrent(OriginalQuestionSendRegistration registration,
        PersistedChatInputReceipt receipt, Guid operationId, Guid assistantMessageId)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOriginalQuestionSendCurrent(registration) || !registration.HasCommitted(receipt) ||
            operationId == Guid.Empty || assistantMessageId == Guid.Empty ||
            !_streamingMessages.Contains(assistantMessageId) ||
            !_progressOperations.TryGetValue(assistantMessageId, out var operation) || operation != operationId ||
            CurrentInlinePermission() is not null ||
            !_messages.Any(message => message.Id == receipt.Message.Id && message.ConversationId == registration.ConversationId &&
                message.Role == MessageRole.User))
            return false;
        var reply = _messages.FirstOrDefault(message => message.Id == assistantMessageId);
        return reply is not null && DisplayedProgressOwner(reply) is { } displayed &&
            displayed.Conversation == registration.ConversationId && displayed.Branch == receipt.BranchId &&
            displayed.Generation == registration.Generation;
    }

    private bool IsOriginalQuestionAdmissionCurrent(OriginalQuestionNativeAdmission admission, bool requirePresented)
    {
        Dispatcher.UIThread.VerifyAccess();
        var registration = admission.Registration;
        return !admission.Withdrawn.IsCompleted && ReferenceEquals(registration.Admission, admission) &&
            IsOriginalQuestionReplyCurrent(registration, admission.Receipt, admission.OperationId, admission.AssistantMessageId) &&
            registration.Host.IsOriginalQuestionHostProjectionCurrent(admission.Host) &&
            _inlinePermissionCard.IsReadyQuestionScene(admission.Scene) &&
            (!requirePresented || admission.Capability is { } capability && admission.Presentation is { } presentation &&
                ReferenceEquals(_inlineQuestionPresentation, presentation) &&
                ReferenceEquals(presentation.Observation, capability.Observation) &&
                ReferenceEquals(presentation.OwnerReceipt, admission));
    }

    internal Task<IOriginalChatQuestionNativeAdmission?> CaptureOriginalQuestionAdmissionAsync(
        OriginalQuestionSendRegistration registration, PersistedChatInputReceipt sameReceipt,
        Guid operationId, Guid assistantMessageId, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<Task<IOriginalChatQuestionNativeAdmission?>>(async () =>
        {
            if (token.IsCancellationRequested || registration.Admission is not null ||
                !IsOriginalQuestionReplyCurrent(registration, sameReceipt, operationId, assistantMessageId) ||
                _inlinePermissionCard.CaptureReadyQuestionScene() is not { } scene)
                return null;
            var host = await registration.Host.CaptureOriginalQuestionHostAsync(this, token);
            Dispatcher.UIThread.VerifyAccess();
            if (host is null || token.IsCancellationRequested ||
                !IsOriginalQuestionReplyCurrent(registration, sameReceipt, operationId, assistantMessageId) ||
                !registration.Host.IsOriginalQuestionHostProjectionCurrent(host) || !_inlinePermissionCard.IsReadyQuestionScene(scene))
                return null;
            var admission = new OriginalQuestionNativeAdmission(registration, sameReceipt, operationId, assistantMessageId, host, scene);
            if (!registration.TryAdmit(admission)) return null;
            if (token.IsCancellationRequested || !IsOriginalQuestionAdmissionCurrent(admission, requirePresented: false))
            {
                admission.Withdraw();
                return null;
            }
            return admission;
        }).GetTask().Unwrap();

    private OriginalQuestionNativeAdmission RequireOriginalQuestionAdmission(OriginalQuestionSendRegistration registration,
        IOriginalChatQuestionNativeAdmission sameAdmission)
    {
        if (sameAdmission is not OriginalQuestionNativeAdmission actual || !ReferenceEquals(actual.Registration, registration)
            || !ReferenceEquals(registration.Page, this) || !ReferenceEquals(registration.Admission, actual))
            throw new InvalidOperationException("The native question admission belongs to another original.");
        return actual;
    }

    private async Task<bool> ValidateOriginalQuestionAdmissionCoreAsync(OriginalQuestionNativeAdmission actual,
        bool requirePresented, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (token.IsCancellationRequested || !IsOriginalQuestionAdmissionCurrent(actual, requirePresented)) return false;
        var current = await actual.Registration.Host.IsOriginalQuestionHostCurrentAsync(actual.Host, token);
        Dispatcher.UIThread.VerifyAccess();
        return current && !token.IsCancellationRequested && IsOriginalQuestionAdmissionCurrent(actual, requirePresented);
    }

    internal Task<OriginalChatQuestionNativeDisposition> ValidateOriginalQuestionAdmissionAsync(
        OriginalQuestionSendRegistration registration, IOriginalChatQuestionNativeAdmission sameAdmission, bool requirePresented,
        CancellationToken token)
    {
        var actual = RequireOriginalQuestionAdmission(registration, sameAdmission);
        return Dispatcher.UIThread.InvokeAsync<Task<OriginalChatQuestionNativeDisposition>>(async () =>
            await ValidateOriginalQuestionAdmissionCoreAsync(actual, requirePresented, token)
                ? OriginalChatQuestionNativeDisposition.Current : OriginalChatQuestionNativeDisposition.Unavailable).GetTask().Unwrap();
    }

    internal Task<OriginalChatQuestionNativeDisposition> PresentOriginalQuestionAdmissionAsync(
        OriginalQuestionSendRegistration registration, IOriginalChatQuestionNativeAdmission sameAdmission,
        OriginalChatQuestionPresentationCapability capability, CancellationToken token)
    {
        var actual = RequireOriginalQuestionAdmission(registration, sameAdmission);
        var receipt = actual.Receipt;
        var observed = capability.Observation;
        if (observed.PresentationGeneration != registration.Generation || observed.OperationId != actual.OperationId ||
            observed.Origin != new RemediationUserChoiceOrigin(SpaceRegistry.ChatSpaceId, registration.ConversationId,
                receipt.BranchId, receipt.TurnId, receipt.Message.Id, actual.AssistantMessageId))
            throw new InvalidOperationException("This question does not belong to the original native input and turn.");
        return Dispatcher.UIThread.InvokeAsync<Task<OriginalChatQuestionNativeDisposition>>(async () =>
        {
            if (!await ValidateOriginalQuestionAdmissionCoreAsync(actual, requirePresented: false, token))
                return OriginalChatQuestionNativeDisposition.Unavailable;
            var published = false;
            registration.NativeOriginal.RunAcceptedPublicationCallback(() =>
            {
                if (token.IsCancellationRequested || !IsOriginalQuestionAdmissionCurrent(actual, requirePresented: false) ||
                    actual.Presentation is not null || _inlineQuestionPresentation is not null) return;
                var presentation = new ChatQuestionPresentation(observed, actual, canRespond: true);
                actual.BindPresentation(capability, presentation);
                _inlineQuestionPresentation = presentation;
                _inlinePermissionCard.Refresh();
                published = _inlinePermissionCard.IsVisible && IsOriginalQuestionAdmissionCurrent(actual, requirePresented: true);
                if (!published) ReleaseOriginalQuestionProjection(actual);
            });
            if (published && (token.IsCancellationRequested || !IsOriginalQuestionAdmissionCurrent(actual, requirePresented: true)))
            {
                ReleaseOriginalQuestionProjection(actual);
                published = false;
            }
            return published ? OriginalChatQuestionNativeDisposition.Current : OriginalChatQuestionNativeDisposition.Unavailable;
        }).GetTask().Unwrap();
    }

    private ChatQuestionPresentation? CurrentInlineQuestion()
    {
        // Default/alternate pages have no native question source or publication.
        // A non-UI projection read cannot publish or withdraw native state.
        if (!Dispatcher.UIThread.CheckAccess() ||
            _inlineQuestionPresentation is not { OwnerReceipt: OriginalQuestionNativeAdmission admission } presentation) return null;
        if (IsOriginalQuestionAdmissionCurrent(admission, requirePresented: true)) return presentation;
        admission.Withdraw();
        return null;
    }

    private Task<ChatQuestionResolution> ResolveInlineQuestionAsync(ChatQuestionDecisionIntent intent, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (intent.Presentation.OwnerReceipt is not OriginalQuestionNativeAdmission admission ||
            !ReferenceEquals(CurrentInlineQuestion(), intent.Presentation) || admission.Capability is not { } capability ||
            token.IsCancellationRequested) return Task.FromResult(ChatQuestionResolution.RefusedBeforeCommit());
        var target = new OriginalConversationTarget(admission.Registration.ConversationId, admission.Registration.Generation);
        return _originalWork.RunAsync(async commandOwner =>
        {
            BindOriginalConversationTarget(commandOwner, target);
            if (!commandOwner.IsPublicationCurrent) return ChatQuestionResolution.RefusedBeforeCommit();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, commandOwner.Token);
            var current = await commandOwner.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                !linked.Token.IsCancellationRequested && commandOwner.IsPublicationCurrent &&
                ReferenceEquals(CurrentInlineQuestion(), intent.Presentation)).GetTask()).ConfigureAwait(false);
            if (!current || linked.Token.IsCancellationRequested || !commandOwner.IsPublicationCurrent)
                return ChatQuestionResolution.RefusedBeforeCommit();

            // The actual Application capability also enrolls this SAME decision
            // under the original Send. Do not use the permission resolver/ID or
            // reclassify an unknown failure as a retryable refusal.
            var actual = intent.Cancel
                ? capability.CancelAsync(intent.Presentation.Observation, admission, linked.Token)
                : intent.Option is { } option
                    ? capability.SubmitOptionAsync(intent.Presentation.Observation, admission, option, linked.Token)
                    : capability.SubmitWrittenAsync(intent.Presentation.Observation, admission,
                        intent.WrittenText ?? throw new InvalidOperationException("The original question answer is missing."), linked.Token);
            var decision = await commandOwner.AwaitAsync(actual).ConfigureAwait(false);
            if (!ReferenceEquals(decision.Observation, intent.Presentation.Observation))
                throw new InvalidOperationException("The original question decision returned another observation.");
            if (decision.Disposition == OriginalChatQuestionDecisionDisposition.RefusedBeforeCommit)
                return ChatQuestionResolution.RefusedBeforeCommit();
            if (decision.Disposition != (intent.Cancel ? OriginalChatQuestionDecisionDisposition.Cancelled : OriginalChatQuestionDecisionDisposition.Received))
                throw new InvalidOperationException("The original question decision was not acknowledged.");
            return ChatQuestionResolution.Acknowledged(decision);
        });
    }

    // Readonly original stream events cannot display an arbitrary question or
    // mutate another reply. The actual capability was mounted by the original
    // native source above; terminal observations retire only this same row.
    private bool TryApplyOriginalQuestionStreamEvent(ChatStreamEvent actual, out bool terminalWithoutAnswer)
    {
        Dispatcher.UIThread.VerifyAccess();
        terminalWithoutAnswer = false;
        if (actual.OriginalQuestion is not { } observed ||
            Volatile.Read(ref _originalQuestionSend) is not { } registration ||
            registration.Admission is not { } admission ||
            !IsOriginalQuestionSendCurrent(registration) || !registration.HasCommitted(admission.Receipt) ||
            observed.PresentationGeneration != registration.Generation ||
            actual.MessageId != admission.AssistantMessageId || actual.ProgressOperation != admission.OperationId ||
            observed.OperationId != admission.OperationId ||
            observed.Origin != new RemediationUserChoiceOrigin(SpaceRegistry.ChatSpaceId, registration.ConversationId,
                admission.Receipt.BranchId, admission.Receipt.TurnId, admission.Receipt.Message.Id, admission.AssistantMessageId) ||
            // An actually issued question can fail to mount before this
            // native admission binds its capability. Only its exact negative
            // terminal observation may retire that same original reply; a
            // Waiting/Answered event must match the real mounted capability.
            (!ReferenceEquals(observed.Question, admission.Capability?.Observation) &&
                !(actual.Kind == ChatStreamEventKind.QuestionClosed &&
                  observed.Disposition == OriginalChatQuestionStreamDisposition.Unavailable &&
                  admission.Capability is null && admission.Presentation is null && observed.Question is { } unmounted &&
                  unmounted.Origin == observed.Origin && unmounted.OperationId == observed.OperationId &&
                  unmounted.PresentationGeneration == observed.PresentationGeneration)) ||
            !_streamingMessages.Contains(admission.AssistantMessageId) ||
            !_progressOperations.TryGetValue(admission.AssistantMessageId, out var operation) || operation != admission.OperationId ||
            _messages.FirstOrDefault(message => message.Id == admission.AssistantMessageId) is not { } reply ||
            DisplayedProgressOwner(reply) is not { } owner || owner.Conversation != registration.ConversationId ||
            owner.Branch != admission.Receipt.BranchId || owner.Generation != registration.Generation)
            return false;

        if (actual.Kind == ChatStreamEventKind.QuestionRequired)
        {
            // The actual stage is already published by the execution tracker.
            // Never recreate a card from an event or stale historical question.
            if (observed.Disposition != OriginalChatQuestionStreamDisposition.Waiting || observed.Question is null ||
                !ReferenceEquals(CurrentInlineQuestion(), admission.Presentation) || admission.Presentation is null) return false;
            RefreshMessage(reply);
            return true;
        }
        if (actual.Kind == ChatStreamEventKind.QuestionAnswered)
        {
            if (observed.Disposition != OriginalChatQuestionStreamDisposition.AnswerSupplied || observed.Question is null) return false;
            ReleaseOriginalQuestionProjection(admission);
            SetProjectionStatus("Answer supplied. The original model returned its follow-up.");
            RefreshMessage(reply);
            return true;
        }
        if (actual.Kind != ChatStreamEventKind.QuestionClosed ||
            observed.Disposition is OriginalChatQuestionStreamDisposition.Waiting or OriginalChatQuestionStreamDisposition.AnswerSupplied)
            return false;

        var status = observed.Disposition switch
        {
            OriginalChatQuestionStreamDisposition.Cancelled => "Question cancelled. No answer was sent to the model.",
            OriginalChatQuestionStreamDisposition.Withdrawn => "The original question closed. No answer was sent to the model.",
            OriginalChatQuestionStreamDisposition.Expired => "Question expired. No answer was sent to the model.",
            OriginalChatQuestionStreamDisposition.Unavailable => "The original question was unavailable. No answer was sent to the model.",
            OriginalChatQuestionStreamDisposition.AnswerNotSupplied => "Answer received, but it was not sent to the original model.",
            _ => throw new InvalidOperationException("The original question has an unknown terminal observation.")
        };
        ReleaseOriginalQuestionProjection(admission);
        _streamingMessages.Remove(admission.AssistantMessageId);
        _stoppedResponses.Add(admission.AssistantMessageId);
        _thinkingEndTick.TryAdd(admission.AssistantMessageId, Environment.TickCount64);
        SetProjectionStatus(status);
        RefreshMessage(reply);
        terminalWithoutAnswer = true;
        return true;
    }

    private void ReleaseOriginalQuestionProjection(OriginalQuestionNativeAdmission actual)
    {
        Dispatcher.UIThread.VerifyAccess();
        actual.Withdraw(); // no answer, cancellation, or coordinator operation here
        if (!ReferenceEquals(_inlineQuestionPresentation?.OwnerReceipt, actual)) return;
        _inlineQuestionPresentation = null;
        if (!_disposed && !_originalWork.IsRetiring) _inlinePermissionCard.Refresh();
    }

    internal Task ReleaseOriginalQuestionAdmissionAsync(OriginalQuestionSendRegistration registration,
        IOriginalChatQuestionNativeAdmission sameAdmission)
    {
        var actual = RequireOriginalQuestionAdmission(registration, sameAdmission);
        return Dispatcher.UIThread.InvokeAsync(() => ReleaseOriginalQuestionProjection(actual)).GetTask();
    }

    private void RetireWithdrawnQuestionPresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Volatile.Read(ref _originalQuestionSend)?.Admission is { } admission &&
            (!admission.Withdrawn.IsCompleted || ReferenceEquals(_inlineQuestionPresentation?.OwnerReceipt, admission)) &&
            !IsOriginalQuestionAdmissionCurrent(admission, requirePresented: admission.Presentation is not null))
            ReleaseOriginalQuestionProjection(admission);
    }

    private void ReleaseOriginalQuestionSend(CancellationTokenSource? sameCancellation)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Volatile.Read(ref _originalQuestionSend) is not { } registration ||
            !ReferenceEquals(registration.Cancellation, sameCancellation) ||
            !ReferenceEquals(Interlocked.CompareExchange(ref _originalQuestionSend, null, registration), registration))
            return;
        registration.Source.ReleaseOriginalQuestionInput(registration);
        registration.Retire();
        if (registration.Admission is { } admission) ReleaseOriginalQuestionProjection(admission);
    }
}
