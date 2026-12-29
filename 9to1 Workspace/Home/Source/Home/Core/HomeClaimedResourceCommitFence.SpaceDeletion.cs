using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeClaimedResourceCommitFence
{
    /// <summary>Internal exact Space-deletion claim capture. Both originally
    /// reviewed Home store receipts are required. No generic second receipt
    /// factory or broad ownership-only mutation path is exposed. Capture before
    /// acquiring either owning-store transaction; Validate uses the existing
    /// owner-first held Home entry and no recursive reads.</summary>
    internal static ValueTask<HomeClaimedResourceCommitFence?> CaptureSpaceDeletionWithinOriginalSourceAsync(
        HomeResourceOperationBroker broker, FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
        HomeResourceStoreOwnershipAuthority ownership, SpaceDeletionOriginalIntentIssuer producer,
        SpaceDeletionOriginalIntent intent, HomeResourceExecutionCapability capability,
        string action, ResourceScope exactScope, JsonElement exactArguments,
        VerifiedResourceStoreOwnership spacesReceipt, VerifiedResourceStoreOwnership conversationReceipt,
        Func<bool> actualClaimCurrent, Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(producer);
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(exactScope);
        ArgumentNullException.ThrowIfNull(spacesReceipt);
        ArgumentNullException.ThrowIfNull(conversationReceipt);
        ArgumentNullException.ThrowIfNull(actualClaimCurrent);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(retain);
        var attestation = broker.CaptureClaimedAttestation(capability);
        if (!producer.IsIssuedOriginalIntent(intent) || !intent.Binding.IsValid ||
            !profiles.IsBoundToStore(store) || !broker.IsBoundToLocalCommitStore(store) ||
            !ownership.IsBoundTo(store, profiles) || !LifetimeCurrent(actualClaimCurrent) ||
            attestation is null || attestation.Actor != intent.Actor ||
            attestation.Submission.Scope.TargetAppId != HomeSpaceDeletionWriteSource.TargetApp ||
            attestation.Submission.Scope.ActionName != action || !HomeSpaceDeletionWriteSource.IsSupportedAction(action) ||
            exactScope.Kind != HomeSpaceDeletionWriteSource.ScopeKind || exactScope.Access != ResourceAccess.Write ||
            exactScope.Id != HomeSpaceDeletionWriteSource.ScopeId(intent) ||
            attestation.Submission.Impact.ResourceBinding is not { SchemaVersion: 1 } binding ||
            binding.Scopes.Count != 1 || binding.Scopes[0] != exactScope ||
            capability.Scopes.Count != 1 || capability.Scopes[0] != exactScope ||
            exactArguments.ValueKind != JsonValueKind.Object ||
            attestation.Submission.Impact.ArgumentsDigest != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(exactArguments.GetRawText()))) ||
            !MatchesReceipt(spacesReceipt, "spaces", intent.Binding.RegistryStore.StoreId, intent.Actor) ||
            !MatchesReceipt(conversationReceipt, "canonical.sqlite", intent.Binding.ConversationStore.StoreId, intent.Actor))
            return ValueTask.FromResult<HomeClaimedResourceCommitFence?>(null);

        var original = new OriginalFenceCapture();
        original.Sources = new(original, scope, retain);
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (OriginalCaptureGate)
        {
            OriginalCaptures.RemoveAll(value => value.Driver.IsCompletedSuccessfully && value.Sources.IsHealthy &&
                (value.Fence is null || value.Fence.OriginalClose?.IsCompletedSuccessfully == true));
            if (OriginalCaptures.Count >= 128) throw new InvalidOperationException("Actual unresolved original Home fence captures remain retained.");
            original.Driver = Drive();
            OriginalCaptures.Add(original);
        }
        original.Sources.Publish(original.Driver);
        begin.SetResult();
        return new(original.Driver);

        async Task<HomeClaimedResourceCommitFence?> Drive()
        {
            await begin.Task.ConfigureAwait(false);
            using var active = CloudflareOriginalExecutionGuard.EnterOriginal(original);
            HomeClaimedResourceCommitFence? result = null;
            try
            {
                original.Sources.DemandHealthy();
                var actor = await original.Sources.Read(() => profiles.GetCurrentAsync(original.Sources.Scope,
                    original.Sources.Retain, token).AsTask()).ConfigureAwait(false);
                // Compare to the reviewed original receipts, never substitute a
                // new binding. These evidence reads precede BOTH store leases.
                var spaces = await original.Sources.Read(() => ownership.GetVerifiedWithinOriginalSourceAsync("spaces",
                    intent.Binding.RegistryStore.StoreId.ToString("D"), original.Sources.Scope,
                    original.Sources.Retain, token).AsTask()).ConfigureAwait(false);
                var conversations = await original.Sources.Read(() => ownership.GetVerifiedWithinOriginalSourceAsync("canonical.sqlite",
                    intent.Binding.ConversationStore.StoreId.ToString("D"), original.Sources.Scope,
                    original.Sources.Retain, token).AsTask()).ConfigureAwait(false);
                var currentActor = await original.Sources.Read(() => profiles.GetCurrentAsync(original.Sources.Scope,
                    original.Sources.Retain, token).AsTask()).ConfigureAwait(false);
                if (actor == intent.Actor && currentActor == actor && spaces == spacesReceipt &&
                    conversations == conversationReceipt && producer.IsIssuedOriginalIntent(intent) &&
                    ReferenceEquals(broker.CaptureClaimedAttestation(capability), attestation) &&
                    LifetimeCurrent(actualClaimCurrent))
                {
                    result = original.Sources.Invoke(() =>
                    {
                        var actual = new HomeClaimedResourceCommitFence(broker, store, profiles, attestation,
                            spacesReceipt, [], () => producer.IsIssuedOriginalIntent(intent) && LifetimeCurrent(actualClaimCurrent))
                        { _originalFenceScoped = true, _spaceDeletionConversationOwnership = conversationReceipt };
                        original.Fence = actual; // Actual custody before caller publication.
                        return actual;
                    });
                }
            }
            catch (Exception cause) { original.Sources.Add(cause); }
            await original.Sources.Settle().ConfigureAwait(false);
            return result;
        }
    }

    private static bool MatchesReceipt(VerifiedResourceStoreOwnership receipt, string kind, Guid id, AuthenticatedResourceActor actor) =>
        receipt.Receipt is not null && receipt.ResourceKind == kind && receipt.StoreId == id.ToString("D") &&
        receipt.ProfileId == actor.ProfileId && actor.AccountId is null && actor.OrganisationId is null;

    /// <summary>Pure same-held-entry evidence for the actual protected
    /// SQLite commit. The writer first awaited ValidateWithinOriginalSource;
    /// this must not reacquire Home actor or either owner store.</summary>
    internal void DemandHeldSpaceDeletionEntry()
    {
        if (_spaceDeletionConversationOwnership is null || _lease is null || _completionLease is null ||
            !_attempted || _disposed || !LifetimeCurrent(_isOriginalLifetimeCurrent) ||
            !_admission.Capability.IsUncompletedClaim(_broker))
            throw new UnauthorizedAccessException("The exact retained Home Space deletion entry is unavailable.");
    }
}
