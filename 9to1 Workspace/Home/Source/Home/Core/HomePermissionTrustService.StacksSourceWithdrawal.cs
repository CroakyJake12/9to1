namespace HavenOS.Home.PermissionsTrustNotifications;

public sealed partial class HomePermissionTrustService
{
    internal async Task WithdrawUnclaimedStacksBuildReadAsync(HomePermissionRequestSubmission original,
        Func<HomePermissionRequest, bool> exactBinding, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(token).ConfigureAwait(false);
            var stored = state.Requests.SingleOrDefault(row => row.RequestId == original.RequestId);
            if (stored is null || !exactBinding(stored) ||
                stored is not { Scope.TargetAppId: "dev", Scope.ActionName: "dev.project.stacks-virtual.read",
                                Policy.RequiresPerActionApproval: true })
                throw new UnauthorizedAccessException("The exact original Stacks file review is unavailable.");
            if (stored.State is not (HomePermissionRequestState.PendingApproval or HomePermissionRequestState.Approved))
                return; // Keep an actual denial and do not overwrite an execution or terminal outcome.
            var withdrawn = stored with
            {
                State = HomePermissionRequestState.Cancelled,
                ResultCode = "HOME_STACKS_BUILD_READ_WITHDRAWN",
                ResultMessage = "The originating Stacks file review ended before Build admitted the read."
            };
            ReplaceRequest(state, withdrawn);
            AddAudit(state, withdrawn, HomePermissionAuditKind.DecisionMade, withdrawn.State,
                withdrawn.ResultCode, withdrawn.ResultMessage, _timeProvider.GetUtcNow());
            await SaveAsync(state, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
