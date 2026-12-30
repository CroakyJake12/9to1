using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    private QuestionVisit? _teamQuestion;

    private ChatSpaceMessage? WaitingParticipant()
    {
        if (!Dispatcher.UIThread.CheckAccess() || !HostedMutationAvailable() || _draftDirty ||
            _mode == ChatConversationMode.SingleModel || _work.IsRetiring) return null;
        var reply = CurrentTeamQuestion()?.Observation.Origin.AssistantMessageId ??
            (CurrentTeamPermission()?.OwnerReceipt as TeamPermissionOwner)?.Card.AssistantMessageId;
        if (reply is not { } id) return null;
        var message = _controller.State.Conversation?.Messages.FirstOrDefault(row => row.Id == id);
        return message is not null && _controller.CanSteerParticipant(message) ? message : null;
    }

    private bool SteerWaitingParticipant(ChatSpaceMessage message, ChatSpaceComposer draft)
    {
        if (!ReferenceEquals(message, WaitingParticipant()) || !_controller.TrySteerParticipant(message, draft)) return false;
        _composerView.RefreshSurface();
        return true;
    }

    private sealed class QuestionVisit(ChatSpacePage page, ChatSpaceController.NavigationReceipt navigation,
        long generation, PersistedChatInputReceipt input, Guid operation, Guid reply,
        ChatPermissionCardCuiView.QuestionSceneObservation scene) : IOriginalChatQuestionNativeAdmission
    {
        private readonly TaskCompletionSource _retired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long PresentationGeneration => generation;
        public Task Withdrawn => _retired.Task;
        public void Withdraw() => _retired.TrySetResult();
        public ChatSpacePage Page => page;
        public ChatQuestionPresentation? Presentation { get; set; }
        public OriginalChatQuestionPresentationCapability? Capability { get; set; }

        public bool Matches(OriginalChatQuestionObservation observed) =>
            observed.OperationId == operation && observed.PresentationGeneration == generation &&
            observed.Origin == new RemediationUserChoiceOrigin(SpaceRegistry.ChatSpaceId, input.Conversation.Id,
                input.BranchId, input.TurnId, input.Message.Id, reply);

        public bool IsCurrent(bool presented)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (Withdrawn.IsCompleted || !page.IsCurrent(generation) ||
                page._controller.ObserveNavigation() != navigation ||
                navigation.ConversationId != input.Conversation.Id || navigation.BranchId != input.BranchId ||
                !page._controller.CanStopActiveResponse || page._controller.State is not
                    { IsLoading: false, IsSafetyLocked: false, Conversation: { } displayed } ||
                !displayed.Messages.Any(row => row.Id == input.Message.Id && row.Role == MessageRole.User) ||
                !displayed.Messages.Any(row => row.Id == reply && row.IsStreaming && row.Role == MessageRole.Assistant &&
                    row.Progress.LiveOperation == operation) || !page._permissionCard.IsReadyQuestionScene(scene)) return false;
            return !presented || ReferenceEquals(page._teamQuestion, this) && Presentation is not null &&
                Capability is { } current && ReferenceEquals(Presentation.Observation, current.Observation);
        }
    }

    private sealed class TeamQuestionSurface(ChatSpacePage page) : IChatQuestionSurface
    {
        public Task<IOriginalChatQuestionNativeAdmission?> CaptureAsync(PersistedChatInputReceipt input, Guid operation,
            Guid reply, CancellationToken token) => Dispatcher.UIThread.InvokeAsync<IOriginalChatQuestionNativeAdmission?>(() =>
        {
            if (token.IsCancellationRequested || page._permissionCard.CaptureReadyQuestionScene() is not { } scene) return null;
            long generation;
            lock (page._gate) generation = page._generation;
            var visit = new QuestionVisit(page, page._controller.ObserveNavigation(), generation, input, operation, reply, scene);
            return visit.IsCurrent(false) ? visit : null;
        }).GetTask();

        public Task<OriginalChatQuestionNativeDisposition> ValidateAsync(IOriginalChatQuestionNativeAdmission admission,
            bool presented, CancellationToken token) => Dispatcher.UIThread.InvokeAsync(() =>
            !token.IsCancellationRequested && admission is QuestionVisit visit && ReferenceEquals(visit.Page, page) &&
            visit.IsCurrent(presented) ? OriginalChatQuestionNativeDisposition.Current :
                OriginalChatQuestionNativeDisposition.Unavailable).GetTask();

        public Task<OriginalChatQuestionNativeDisposition> PresentAsync(IOriginalChatQuestionNativeAdmission admission,
            OriginalChatQuestionPresentationCapability capability, CancellationToken token) => Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || admission is not QuestionVisit visit || !ReferenceEquals(page, visit.Page) ||
                !visit.IsCurrent(false) || !visit.Matches(capability.Observation) || visit.Capability is not null ||
                page._teamQuestion is not null || page.CurrentTeamPermission() is not null)
                return OriginalChatQuestionNativeDisposition.Unavailable;
            visit.Capability = capability;
            visit.Presentation = new(capability.Observation, visit, true);
            page._teamQuestion = visit;
            page._permissionCard.Refresh();
            page._composerView.RefreshSurface();
            if (page._permissionCard.IsVisible && visit.IsCurrent(true)) return OriginalChatQuestionNativeDisposition.Current;
            page.WithdrawTeamQuestion(visit);
            return OriginalChatQuestionNativeDisposition.Unavailable;
        }).GetTask();

        public Task ReleaseAsync(IOriginalChatQuestionNativeAdmission admission) =>
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (admission is not QuestionVisit visit || !ReferenceEquals(visit.Page, page))
                    throw new InvalidOperationException("The question belongs to another team.");
                page.WithdrawTeamQuestion(visit);
            }).GetTask();
    }

    private void WithdrawTeamQuestion(QuestionVisit visit)
    {
        visit.Withdraw();
        if (!ReferenceEquals(visit, _teamQuestion)) return;
        _teamQuestion = null;
        if (!_work.IsRetiring)
        {
            _permissionCard.Refresh();
            _composerView.RefreshSurface();
        }
    }

    private ChatQuestionPresentation? CurrentTeamQuestion() =>
        _teamQuestion is { } current && current.IsCurrent(true) ? current.Presentation : null;

    private Task<ChatQuestionResolution> ResolveTeamQuestionAsync(ChatQuestionDecisionIntent intent, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (intent.Presentation.OwnerReceipt is not QuestionVisit visit || !ReferenceEquals(CurrentTeamQuestion(), intent.Presentation) ||
            visit.Capability is not { } capability) return Task.FromResult(ChatQuestionResolution.RefusedBeforeCommit());
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(visit.PresentationGeneration));
            original.DemandPublication();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            if (linked.IsCancellationRequested || !ReferenceEquals(CurrentTeamQuestion(), intent.Presentation))
                return ChatQuestionResolution.RefusedBeforeCommit();
            var decision = await original.AwaitAsync(InvokeOriginalSource(() =>
                intent.ExecuteAsync(capability, visit, linked.Token))).ConfigureAwait(false);
            return intent.Resolve(decision);
        });
    }
}
