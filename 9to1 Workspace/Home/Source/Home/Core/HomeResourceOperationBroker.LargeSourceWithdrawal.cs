using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed partial class HomeResourceOperationBroker
{
    // One exact original section-write approval that has not begun. A matching
    // live context is local owner evidence, not an execution capability.
    internal async Task WithdrawStaleLargeSourceReviewAsync(string requestId, IOriginalCanonicalWriteContext original,
        JsonElement arguments, CancellationToken token)
    {
        if (!_bindings.TryGetValue(requestId, out var binding) ||
            !ReferenceEquals(binding.OriginalWriteContext, original) || binding.TargetAppId != "dev" ||
            binding.ActionId != HomeDeveloperLargeSourceWriteReview.Action || binding.Digest != Digest(arguments) ||
            binding.OriginalSubmission is not { } submission ||
            binding.OriginalPolicy is not { RequiresPerActionApproval: true } ||
            !((ICollection<KeyValuePair<string, Binding>>)_bindings).Remove(new(requestId, binding)))
            throw new UnauthorizedAccessException("The same unclaimed original section review is required.");

        await permissions.WithdrawStaleLargeSourceReviewAsync(submission,
            stored => MatchesPrepared(submission, stored), token).ConfigureAwait(false);
    }
}
