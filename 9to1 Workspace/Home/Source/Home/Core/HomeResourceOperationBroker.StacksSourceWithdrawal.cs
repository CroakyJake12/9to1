using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed partial class HomeResourceOperationBroker
{
    // No permission is granted here. Only the process-local owner retaining the
    // exact virtual READ arguments may abandon the one unused original binding.
    public async Task WithdrawOriginalStacksBuildReadAsync(string requestId, AuthenticatedResourceActor actor,
        ResourceScope scope, JsonElement arguments)
    {
        if (!_bindings.TryGetValue(requestId, out var binding))
            return; // Begin already consumed it, or the original was already withdrawn.
        if (binding is not { TargetAppId: "dev", ActionId: "dev.project.stacks-virtual.read",
                            OriginalSubmission: { } submission,
                            OriginalPolicy: { RequiresPerActionApproval: true, IsReversible: true, HasExternalSideEffects: false } } ||
            binding.Actor != actor || scope.Kind != "dev.project.stacks-virtual.source" ||
            scope.Access != ResourceAccess.Read || binding.Scopes.Length != 1 ||
            binding.Scopes[0] != scope || binding.Digest != Digest(arguments))
            throw new UnauthorizedAccessException("The exact original Stacks file review is required.");

        // Begin and withdrawal race for the same otherwise-immutable binding.
        // A winning Begin owns settlement; a winning withdrawal denies all later begins.
        if (!_bindings.TryRemove(new KeyValuePair<string, Binding>(requestId, binding)))
            return;
        await permissions.WithdrawUnclaimedStacksBuildReadAsync(submission, actual => MatchesPrepared(submission, actual),
            CancellationToken.None).ConfigureAwait(false);
    }
}
