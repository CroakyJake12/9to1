namespace HavenOS.Home.Core;

public sealed partial class HomeResourceOperationBroker
{
    internal bool IsRetainedOriginalSpaceDeletionReview(HomeResourcePreparedReview prepared,
        HavenOS.Home.PermissionsTrustNotifications.HomePermissionTrustService actualPermissions) =>
        ReferenceEquals(permissions, actualPermissions) && prepared.IssuedBy(this) &&
        _preparedReviews.ContainsKey(prepared) &&
        prepared.Submission.Scope.TargetAppId == HomeSpaceDeletionWriteSource.TargetApp &&
        HomeSpaceDeletionWriteSource.IsSupportedAction(prepared.Submission.Scope.ActionName);

    internal bool MatchesOriginalSpaceDeletionReview(HomeResourcePreparedReview prepared,
        HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest request) =>
        IsRetainedOriginalSpaceDeletionReview(prepared, permissions) && prepared.CanonicalAdmission &&
        MatchesPrepared(prepared.Submission, request);

    /// <summary>Withdraw only this exact still-pending original review, before
    /// any capability acquisition. No generic cancel or approval is granted.</summary>
    internal Task<bool> WithdrawOriginalSpaceDeletionReviewWithinSourceAsync(HomeResourcePreparedReview prepared,
        Action<Action> scope, Action<Task> retain, CancellationToken token) =>
        RunColdProjectBrokerAsync(scope, retain, async source =>
        {
            RequirePrepared(prepared);
            await WaitColdProjectBrokerGateAsync(source, prepared.Gate, token).ConfigureAwait(false);
            try
            {
                RequirePrepared(prepared);
                if (!IsRetainedOriginalSpaceDeletionReview(prepared, permissions))
                    throw new UnauthorizedAccessException("The same original Space deletion review is required.");
                var request = await source.ReadAsync(() => permissions.WithdrawOriginalSpaceDeletionReviewWithinSourceAsync(
                    this, prepared, source.Run, source.Retain, token)).ConfigureAwait(false);
                if (request is null) return false;
                if (request.State != HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Cancelled ||
                    !MatchesPrepared(prepared.Submission, request))
                    throw new UnauthorizedAccessException("The actual Space deletion withdrawal did not acknowledge the original request.");
                return source.Invoke(() =>
                {
                    if (!_preparedReviews.TryRemove(prepared, out _))
                        throw new InvalidOperationException("Original Space deletion review retirement was not acknowledged.");
                    if (prepared.BoundOnce) _bindings.TryRemove(prepared.RequestId, out _);
                    return true;
                });
            }
            finally { source.Run(() => prepared.Gate.Release()); }
        });
}
