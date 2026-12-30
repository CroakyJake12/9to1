using Avalonia.Threading;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    private sealed record TeamPermissionOwner(ChatSpacePermissionCard Card,
        ChatSpaceController.NavigationReceipt Navigation, long Generation);
    private ChatPermissionPresentation? _teamPermissionPresentation;

    private ChatPermissionPresentation? CurrentTeamPermission()
    {
        var presentation = _teamPermissionPresentation;
        if (presentation?.OwnerReceipt is not TeamPermissionOwner receipt ||
            !IsCurrent(receipt.Generation)) return null;
        var state = _controller.State;
        return !state.IsLoading && ReferenceEquals(state.PermissionCard, receipt.Card) &&
            _controller.ObserveNavigation() == receipt.Navigation ? presentation : null;
    }

    private void RefreshTeamPermission()
    {
        Dispatcher.UIThread.VerifyAccess();
        var state = _controller.State;
        long generation;
        lock (_gate) generation = _generation;
        if (!IsCurrent(generation) || state.IsLoading || state.PermissionCard is not { } card)
            _teamPermissionPresentation = null;
        else
        {
            var navigation = _controller.ObserveNavigation();
            if (_teamPermissionPresentation?.OwnerReceipt is not TeamPermissionOwner previous ||
                !ReferenceEquals(previous.Card, card) || previous.Generation != generation || previous.Navigation != navigation)
                _teamPermissionPresentation = new(card.RequestId, card.Title, card.Explanation, card.Actions,
                    card.CanRespond, new TeamPermissionOwner(card, navigation, generation));
        }
        if (_teamQuestion is { } question && CurrentTeamQuestion() is null)
            WithdrawTeamQuestion(question);
        _permissionCard.Refresh();
    }

    private Task ResolveTeamPermissionAsync(ChatPermissionIntent intent, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (intent.Presentation.OwnerReceipt is not TeamPermissionOwner receipt ||
            !ReferenceEquals(CurrentTeamPermission(), intent.Presentation))
            throw new InvalidOperationException("The original Team permission request is no longer current.");
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(receipt.Generation));
            original.DemandPublication();
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            if (!ReferenceEquals(CurrentTeamPermission(), intent.Presentation))
                throw new InvalidOperationException("The original Team permission request changed before the action was admitted.");
            await original.AwaitAsync(InvokeOriginalSource(() =>
                _controller.ResolvePermissionAsync(receipt.Card, receipt.Navigation, intent.Action, scope.Token))).ConfigureAwait(false);
        });
    }
}
