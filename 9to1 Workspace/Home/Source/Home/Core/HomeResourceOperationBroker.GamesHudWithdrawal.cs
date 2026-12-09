using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed partial class HomeResourceOperationBroker
{
    /// <summary>Withdraw only the originating, unused HUD request. This cannot take an
    /// executing capability from its owner or issue permission.</summary>
    public async Task WithdrawUnstartedGamesHudReviewAsync(string requestId, AuthenticatedResourceActor actor,
        IOriginalCanonicalWriteContext original, HomeGamesHudAttachmentIntent intent, CancellationToken token)
    {
        if (!_bindings.TryGetValue(requestId, out var binding))
            return; // A successful Begin already owns settlement, or the unused binding was removed.
        var scope = intent.DescribeHomeScope();
        if (original is not IHomeOriginalGamesHudReview || original.OriginalScope != scope ||
            binding.Actor != actor || !ReferenceEquals(binding.OriginalWriteContext, original) ||
            binding.TargetAppId != "games" || binding.ActionId != HomeGamesHudAttachmentIntent.HomeAction ||
            binding.Scopes.Length != 1 || binding.Scopes[0] != scope ||
            binding.Digest != Digest(intent.DescribeHomeArguments()) ||
            binding.OriginalSubmission is not { } submission ||
            binding.OriginalPolicy is not { RequiresPerActionApproval: true, HasExternalSideEffects: false })
            throw new UnauthorizedAccessException("The exact original unstarted HUD review is required.");

        if (!_bindings.TryRemove(new KeyValuePair<string, Binding>(requestId, binding))) return;
        await permissions.WithdrawUnstartedGamesHudReviewAsync(submission, actual => MatchesPrepared(submission, actual),
            token).ConfigureAwait(false);
    }
}
