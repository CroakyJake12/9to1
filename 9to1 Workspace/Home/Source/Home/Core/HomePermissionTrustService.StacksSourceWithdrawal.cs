namespace HavenOS.Home.PermissionsTrustNotifications;

public sealed partial class HomePermissionTrustService
{
    internal async Task WithdrawUnclaimedStacksSourceAsync(HomePermissionRequestSubmission original,
        Func<HomePermissionRequest, bool> exactBinding, string app, string action, string resultCode, string resultMessage,
        CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(token).ConfigureAwait(false);
            var stored = state.Requests.SingleOrDefault(row => row.RequestId == original.RequestId);
            if (stored is null || !exactBinding(stored) ||
                stored.Scope.TargetAppId != app || stored.Scope.ActionName != action ||
                !stored.Policy.RequiresPerActionApproval)
                throw new UnauthorizedAccessException("The exact original Stacks file review is unavailable.");
            if (stored.State is not (HomePermissionRequestState.PendingApproval or HomePermissionRequestState.Approved))
                return; // Keep an actual denial and do not overwrite an execution or terminal outcome.
            var withdrawn = stored with
            {
                State = HomePermissionRequestState.Cancelled,
                ResultCode = resultCode,
                ResultMessage = resultMessage
            };
            ReplaceRequest(state, withdrawn);
            AddAudit(state, withdrawn, HomePermissionAuditKind.DecisionMade, withdrawn.State,
                withdrawn.ResultCode, withdrawn.ResultMessage, _timeProvider.GetUtcNow());
            await SaveAsync(state, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
