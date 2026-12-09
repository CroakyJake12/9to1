using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed partial class HomeResourceOperationBroker
{
    // No permission is granted here. Only the process-local owner retaining the
    // exact virtual READ arguments may abandon the one unused original binding.
    public Task WithdrawOriginalStacksBuildReadAsync(string requestId, AuthenticatedResourceActor actor,
        ResourceScope scope, JsonElement arguments) => WithdrawUnclaimedStacksSourceAsync(requestId, actor, scope, arguments,
            "dev", "dev.project.stacks-virtual.read", "dev.project.stacks-virtual.source", ResourceAccess.Read,
            "HOME_STACKS_BUILD_READ_WITHDRAWN", "The originating Stacks file review ended before Build admitted the read.");

    // This only retires one unused write. It never cancels a claimed operation, changes
    // Main, changes trust, withdraws another app's permission, or implies that bytes were saved.
    public Task WithdrawOriginalStacksBranchWriteAsync(string requestId, AuthenticatedResourceActor actor,
        ResourceScope scope, JsonElement arguments) => WithdrawUnclaimedStacksSourceAsync(requestId, actor, scope, arguments,
            "files", "files.stacks.branch-working-edit", "files.item", ResourceAccess.Write,
            "HOME_STACKS_BRANCH_WRITE_WITHDRAWN", "The original branch save ended before Stacks admitted the write.");

    internal Task WithdrawOriginalDeveloperGitEnrollmentAsync(string requestId, AuthenticatedResourceActor actor,
        ResourceScope scope, JsonElement arguments) => WithdrawUnclaimedStacksSourceAsync(requestId, actor, scope, arguments,
            "dev", HomeDeveloperGitEnrollmentReview.ActionId, HomeDeveloperGitEnrollmentReview.ScopeKind, ResourceAccess.Write,
            "HOME_DEV_GIT_ENROLLMENT_WITHDRAWN", "The original Git link review ended before Build admitted the change.");

    private async Task WithdrawUnclaimedStacksSourceAsync(string requestId, AuthenticatedResourceActor actor,
        ResourceScope scope, JsonElement arguments, string app, string action, string kind, ResourceAccess access,
        string resultCode, string resultMessage)
    {
        if (!_bindings.TryGetValue(requestId, out var binding))
            return; // Begin already consumed it, or the original was already withdrawn.
        if (binding is not { OriginalSubmission: { } submission,
                            OriginalPolicy: { RequiresPerActionApproval: true, HasExternalSideEffects: false } policy } ||
            policy.IsReversible != (action != HomeDeveloperGitEnrollmentReview.ActionId) ||
            binding.TargetAppId != app || binding.ActionId != action || binding.Actor != actor || scope.Kind != kind ||
            scope.Access != access || binding.Scopes.Length != 1 ||
            binding.Scopes[0] != scope || binding.Digest != Digest(arguments))
            throw new UnauthorizedAccessException("The exact original Stacks file review is required.");

        // Begin and withdrawal race for the same otherwise-immutable binding.
        // A winning Begin owns settlement; a winning withdrawal denies all later begins.
        if (!_bindings.TryRemove(new KeyValuePair<string, Binding>(requestId, binding)))
            return;
        await permissions.WithdrawUnclaimedStacksSourceAsync(submission, actual => MatchesPrepared(submission, actual),
            app, action, resultCode, resultMessage, CancellationToken.None).ConfigureAwait(false);
    }
}
