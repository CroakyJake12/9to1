using HavenOS.Home.Core;

namespace HavenOS.Home.PermissionsTrustNotifications;

public sealed partial class HomePermissionTrustService
{
    internal async Task WithdrawStaleLargeSourceReviewAsync(HomePermissionRequestSubmission original,
        Func<HomePermissionRequest, bool> matchesOriginal, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(token).ConfigureAwait(false);
            var stored = state.Requests.SingleOrDefault(row => row.RequestId == original.RequestId);
            if (stored is not { State: HomePermissionRequestState.Approved, Policy.RequiresPerActionApproval: true,
                    Scope.TargetAppId: "dev", Scope.ActionName: HomeDeveloperLargeSourceWriteReview.Action } ||
                !matchesOriginal(stored))
                throw new UnauthorizedAccessException("The exact approved unclaimed section review is unavailable.");
            var withdrawn = stored with
            {
                State = HomePermissionRequestState.Cancelled,
                ResultCode = "DEV_LARGE_SECTION_STALE",
                ResultMessage = "The original file changed before writing began. Nothing was saved."
            };
            ReplaceRequest(state, withdrawn);
            AddAudit(state, withdrawn, HomePermissionAuditKind.DecisionMade, withdrawn.State,
                withdrawn.ResultCode, withdrawn.ResultMessage, _timeProvider.GetUtcNow());
            await SaveAsync(state, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
