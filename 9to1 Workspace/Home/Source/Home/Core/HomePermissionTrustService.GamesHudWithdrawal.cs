using HavenOS.Home.Core;

namespace HavenOS.Home.PermissionsTrustNotifications;

public sealed partial class HomePermissionTrustService
{
    internal async Task WithdrawUnstartedGamesHudReviewAsync(HomePermissionRequestSubmission original,
        Func<HomePermissionRequest, bool> exactBinding, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(token).ConfigureAwait(false);
            var stored = state.Requests.SingleOrDefault(request => request.RequestId == original.RequestId);
            if (stored is not { Policy.RequiresPerActionApproval: true, Scope.TargetAppId: "games",
                    Scope.ActionName: HomeGamesHudAttachmentIntent.HomeAction } || !exactBinding(stored))
                throw new UnauthorizedAccessException("The exact original unstarted HUD review is unavailable.");
            if (stored.State is not (HomePermissionRequestState.PendingApproval or HomePermissionRequestState.Approved))
                return; // Preserve the genuine Decline, Block, or execution outcome.
            var withdrawn = stored with
            {
                State = HomePermissionRequestState.Cancelled,
                ResultCode = "GAMES_HUD_REVIEW_WITHDRAWN",
                ResultMessage = "The review ended before the HUD attachment started. Nothing changed."
            };
            ReplaceRequest(state, withdrawn);
            AddAudit(state, withdrawn, HomePermissionAuditKind.DecisionMade, withdrawn.State,
                withdrawn.ResultCode, withdrawn.ResultMessage, _timeProvider.GetUtcNow());
            await SaveAsync(state, token).ConfigureAwait(false);
            _sessionApprovals.RemoveAll(item => item.CallerId == stored.Caller.CallerId &&
                item.SessionId == stored.SessionId && ScopeEquals(item.Scope, stored.Scope));
        }
        finally { _gate.Release(); }
    }
}
