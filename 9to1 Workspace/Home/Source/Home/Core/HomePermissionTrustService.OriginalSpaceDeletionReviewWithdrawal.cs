using HavenOS.Home.Core;

namespace HavenOS.Home.PermissionsTrustNotifications;

public sealed partial class HomePermissionTrustService
{
    // Distinct exact owning review, never an external/request-ID cancellation.
    // An already approved/executing operation is joined by its own producer.
    internal Task<HomePermissionRequest?> WithdrawOriginalSpaceDeletionReviewWithinSourceAsync(
        HomeResourceOperationBroker sameBroker, HomeResourcePreparedReview samePrepared,
        Action<Action> scope, Action<Task> retain, CancellationToken token) =>
        RunOriginalImportPermissionAsync(scope, retain, async source =>
        {
            if (!sameBroker.IsRetainedOriginalSpaceDeletionReview(samePrepared, this))
                throw new UnauthorizedAccessException("The same original broker/prepared Space deletion review is required.");
            await WaitOriginalImportPermissionGateAsync(source, token).ConfigureAwait(false);
            try
            {
                var state = await LoadAsync(token, source).ConfigureAwait(false);
                var request = state.Requests.SingleOrDefault(value => value.RequestId == samePrepared.RequestId);
                if (request is null || !sameBroker.MatchesOriginalSpaceDeletionReview(samePrepared, request))
                    throw new UnauthorizedAccessException("The stored Space deletion request does not match the original submission.");
                if (request.State != HomePermissionRequestState.PendingApproval) return null;
                request = request with
                {
                    State = HomePermissionRequestState.Cancelled,
                    ResultCode = "HOME_SPACE_DELETION_REVIEW_WITHDRAWN",
                    ResultMessage = "The owning process withdrew the exact pending Space deletion review before durable effect admission."
                };
                ReplaceRequest(state, request);
                AddAudit(state, request, HomePermissionAuditKind.DecisionMade, request.State,
                    request.ResultCode, request.ResultMessage, _timeProvider.GetUtcNow());
                await SaveAsync(state, token, source).ConfigureAwait(false);
                return request;
            }
            finally { source.Run(() => _gate.Release()); }
        });
}
