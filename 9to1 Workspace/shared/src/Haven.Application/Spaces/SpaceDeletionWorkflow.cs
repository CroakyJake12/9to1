using Haven.Core;

namespace Haven.Application;

public enum SpaceDeletionWorkflowStatus { Refused, AwaitingRecovery, Complete }
public sealed record SpaceDeletionWorkflowResult(SpaceDeletionWorkflowStatus Status,
    SpaceDeletionOperation? Operation, SpaceConversationDetachReceipt? Receipt, string Message);

/// <summary>One actual host-issued, scope-exclusive retained-owner preparation.
/// A host must atomically prevent new conversation/page/task/membership admission
/// for this Space until release, and settle the exact current drafts/sends before
/// returning true. Reconciliation may update/retire only the same original
/// owners after the acknowledged SQL detach. There is no empty/fake fallback.
/// Dispose releases only reversible preparation before a durable operation.
/// After retaining an operation it must not re-enable an unreconciled stale
/// page (including unknown SQL commit outcome or failed cleanup). Such pages
/// remain refused/retired until exact current recovery; the durable registry
/// stage also prevents canonical re-activation.</summary>
public interface ISpaceDeletionRetainedOwnerLease : IAsyncDisposable
{
    Guid SpaceId { get; }
    bool IsCurrent { get; }
    Task<bool> PrepareAsync(SpaceDefinition space, IReadOnlyList<Conversation> rows, CancellationToken token);
    // Synchronous private custody before the writer enters. It must retain
    // even if later publication/currentness is withdrawn.
    void RetainOperation(SpaceDeletionOperation operation);
    // Once the actual durable SQL receipt is acquired, record it before
    // attempting any page publication or conditional reconciliation.
    void RetainCommittedDetach(SpaceConversationDetachReceipt receipt);
    Task<bool> ReconcileAsync(SpaceConversationDetachReceipt receipt, CancellationToken token);
}

/// <summary>Coordinates the existing durable registry stages and the SAME
/// admitted conversation-store receipt, without representing two stores as one
/// transaction. The caller must supply the actual scoped settings guard,
/// conversation source and retained-owner lease; an absent owner never falls
/// back to the legacy raw delete. A pending operation is recoverable by its
/// exact ID after restart/current authority/preparation, not blanket replay.</summary>
public sealed class SpaceDeletionWorkflow
{
    private readonly SpaceRegistry _registry;
    private readonly ISpaceDeletionConversationSource _conversations;
    private readonly SpaceDeletionOriginalIntentIssuer _intentIssuer;
    private readonly ISpaceDeletionWriteAuthority _writeAuthority;
    private readonly SpaceDeletionAuthorityBinding _binding;

    public SpaceDeletionWorkflow(SpaceRegistry sameRegistry, ISpaceDeletionConversationSource actualConversations,
        SettingsStoreIdentity actualSettingsStore, SpaceDeletionOriginalIntentIssuer originalIntentIssuer,
        ISpaceDeletionWriteAuthority actualWriteAuthority)
    {
        _registry = sameRegistry ?? throw new ArgumentNullException(nameof(sameRegistry));
        _conversations = actualConversations ?? throw new ArgumentNullException(nameof(actualConversations));
        ArgumentNullException.ThrowIfNull(actualSettingsStore);
        _intentIssuer = originalIntentIssuer ?? throw new ArgumentNullException(nameof(originalIntentIssuer));
        _writeAuthority = actualWriteAuthority ?? throw new ArgumentNullException(nameof(actualWriteAuthority));
        _binding = new(actualSettingsStore, _conversations.StoreIdentity, _conversations.ProfileId);
        if (!_binding.IsValid || !_intentIssuer.HasOriginalRegistry(_registry))
            throw new UnauthorizedAccessException("The exact original registry and existing settings/conversation-store profile binding are unavailable.");
    }

    /// <summary>Start only from a currently confirmed original Space snapshot,
    /// before any archive or detach. This method consumes the host lease.</summary>
    public async Task<SpaceDeletionWorkflowResult> BeginAsync(SpaceDefinition expected, Guid operationId,
        ISpaceDeletionRetainedOwnerLease retained, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(retained);
        await using var originalOwners = retained;
        if (operationId == Guid.Empty || !Eligible(expected) || !Owns(expected.Id, originalOwners))
            return Refuse("This exact personal Space does not have current guarded deletion owners.");
        var old = await _registry.ReadDeletionAsync(operationId, token).ConfigureAwait(false);
        if (old is not null)
            return Refuse("An existing deletion operation must be recovered by its exact operation ID, not begun again.");
        var current = await _registry.ReadExistingAsync(expected.Id, token).ConfigureAwait(false);
        if (current is null || !MatchesConfirmation(current, expected))
            return Refuse("The confirmed Space changed. Refresh and review deletion again.");
        var page = await PrepareRowsAsync(current, originalOwners, token).ConfigureAwait(false);
        if (page is null || !Owns(expected.Id, originalOwners))
            return Refuse("Space conversations or retained owners could not be settled. Nothing was deleted.");
        var intent = await _intentIssuer.IssueAsync(current, operationId, _binding, _conversations,
            page, originalOwners, _writeAuthority, null, token).ConfigureAwait(false);
        return await RunApprovedAsync(intent, null, async claim =>
        {
            // The FIRST durable effect is the independently approved registry
            // archive + resumable operation, never the SQLite detach.
            SpaceDeletionOperation operation;
            var fence = await claim.CaptureFenceAsync(SpaceDeletionCommitStage.BeginRegistry, null, null, token).ConfigureAwait(false);
            if (fence is null) return Refuse("The exact Home deletion WRITE is not currently admitted.");
            await using (fence)
            {
                if (fence.Stage != SpaceDeletionCommitStage.BeginRegistry || !Owns(expected.Id, originalOwners))
                    return Refuse("The original Space deletion entry changed before any durable effect.");
                operation = await _registry.BeginDeletionAsync(expected, operationId, _binding, Guard(claim, fence), token).ConfigureAwait(false);
                originalOwners.RetainOperation(operation);
            }
            return await FinishAsync(operation, page.Rows, originalOwners, claim, token).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    /// <summary>Resume only the exact persisted operation using a fresh current
    /// actor/store/scope admission and actual retained-owner preparation.
    /// Complete replay still verifies the original SQLite receipt read-only.</summary>
    public async Task<SpaceDeletionWorkflowResult> ResumeAsync(Guid operationId,
        ISpaceDeletionRetainedOwnerLease retained, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(retained);
        await using var originalOwners = retained;
        if (operationId == Guid.Empty || !Owns(originalOwners.SpaceId, originalOwners))
            return Refuse("Current guarded Space deletion recovery owners are unavailable.");
        var operation = await _registry.ReadDeletionAsync(operationId, token).ConfigureAwait(false);
        if (operation is null || operation.SpaceId != originalOwners.SpaceId ||
            operation.Authority != _binding)
            return Refuse("This deletion operation is not available in the same admitted Space, store and profile.");
        var current = await _registry.ReadExistingAsync(operation.SpaceId, token).ConfigureAwait(false);
        if (current is null || !Eligible(current) || !current.IsArchived ||
            current.Revision != operation.ArchivedRevision)
            return Pending(operation, null, "The recorded archived Space no longer matches its deletion operation. Review recovery.");
        var page = await PrepareRowsAsync(current, originalOwners, token).ConfigureAwait(false);
        if (page is null || !Owns(operation.SpaceId, originalOwners))
            return Pending(operation, null, "The current exact Space conversations or retained owners could not be settled.");
        var intent = await _intentIssuer.IssueAsync(current, operationId, _binding, _conversations,
            page, originalOwners, _writeAuthority, operation, token).ConfigureAwait(false);
        return await RunApprovedAsync(intent, operation, async claim =>
        {
            originalOwners.RetainOperation(operation);
            return await FinishAsync(operation, page.Rows, originalOwners, claim, token).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    private async Task<ConversationSpaceMembershipPage?> PrepareRowsAsync(SpaceDefinition space,
        ISpaceDeletionRetainedOwnerLease retained, CancellationToken token)
    {
        var prior = await _conversations.ReadMembershipAsync(space.Id, token).ConfigureAwait(false);
        if (!AdmittedPage(prior, space.Id) || !Owns(space.Id, retained)) return null;
        if (!await retained.PrepareAsync(space, prior.Rows, token).ConfigureAwait(false) || !Owns(space.Id, retained)) return null;
        // The exact retained page may have persisted its own pending draft
        // during preparation. Read the actual settled full rows again, but
        // refuse any different membership or changed row metadata other than
        // its expected timestamp. Recheck these settled rows in the SQL CAS.
        var settled = await _conversations.ReadMembershipAsync(space.Id, token).ConfigureAwait(false);
        if (!AdmittedPage(settled, space.Id) || !Owns(space.Id, retained) ||
            prior.Rows.Count != settled.Rows.Count) return null;
        var expected = prior.Rows.ToDictionary(row => row.Id);
        if (settled.Rows.Any(row => !expected.TryGetValue(row.Id, out var before) ||
            (before with { UpdatedAt = row.UpdatedAt }) != row || row.UpdatedAt < before.UpdatedAt))
            return null;
        return settled; // SAME source-issued observation, never a copied caller page.
    }

    private async Task<SpaceDeletionWorkflowResult> FinishAsync(SpaceDeletionOperation operation,
        IReadOnlyList<Conversation> rows, ISpaceDeletionRetainedOwnerLease retained,
        ISpaceDeletionWriteClaim claim, CancellationToken token)
    {
        if (operation.Authority != _binding)
            return Pending(operation, null, "The original deletion owner changed. Recover this exact pending operation.");
        // The actual durable operation was privately retained before entering
        // this method. Dispose must never reopen an uncertain/stale original.
        if (!Owns(operation.SpaceId, retained))
            return Pending(operation, null, "The original deletion owner changed. Recover this exact pending operation.");
        // The physical source revalidates the actual durable operation through
        // its bound pre/publication authority, and returns the SAME durable
        // receipt on crash recovery rather than repeating the SQL effect.
        var detach = await _conversations.DetachAsync(operation, rows, claim, token).ConfigureAwait(false);
        var receipt = detach.Receipt;
        if (detach.Status != ConversationSpaceCommitStatus.Committed || receipt is null ||
            !MatchesReceipt(receipt, operation))
            return Pending(operation, null, "The exact conversation detach was not acknowledged. Recover without deleting or moving other conversations.");
        retained.RetainCommittedDetach(receipt);
        if (!Owns(operation.SpaceId, retained) ||
            !await retained.ReconcileAsync(receipt, token).ConfigureAwait(false) ||
            !Owns(operation.SpaceId, retained))
            return Pending(operation, receipt, "Conversation detach is committed, but retained owners have not confirmed reconciliation. Recovery is required.");
        // This is a distinct guarded registry commit. A failure/cancellation
        // leaves the actual SQLite receipt and pending stage for explicit resume.
        SpaceDeletionOperation complete;
        var completionFence = await claim.CaptureFenceAsync(SpaceDeletionCommitStage.CompleteRegistry,
            operation, receipt, token).ConfigureAwait(false);
        if (completionFence is null)
            return Pending(operation, receipt, "The actual conversation detach is acknowledged; guarded registry completion requires recovery.");
        await using (completionFence)
        {
            if (completionFence.Stage != SpaceDeletionCommitStage.CompleteRegistry || !Owns(operation.SpaceId, retained))
                return Pending(operation, receipt, "The original registry completion entry changed.");
            complete = await _registry.CompleteDeletionAsync(receipt, Guard(claim, completionFence), token).ConfigureAwait(false);
        }
        if (complete.Stage != SpaceDeletionStage.Complete || complete.OperationId != operation.OperationId ||
            complete.SpaceId != operation.SpaceId || complete.ArchivedRevision != operation.ArchivedRevision)
            throw new InvalidDataException("The exact deletion completion receipt was not returned by the registry.");
        if (!Owns(operation.SpaceId, retained))
            return Pending(complete, receipt, "Deletion is recorded, but original selection could not yet be reconciled.");
        var selectionFence = await claim.CaptureFenceAsync(SpaceDeletionCommitStage.ClearSelection,
            complete, receipt, token).ConfigureAwait(false);
        if (selectionFence is null)
            return Pending(complete, receipt, "Deletion is recorded, but guarded selection reconciliation requires recovery.");
        await using (selectionFence)
        {
            if (selectionFence.Stage != SpaceDeletionCommitStage.ClearSelection || !Owns(operation.SpaceId, retained))
                return Pending(complete, receipt, "The original selection reconciliation entry changed.");
            await _registry.ClearDeletedSelectionAsync(operation.OperationId, _binding, Guard(claim, selectionFence), token).ConfigureAwait(false);
        }
        return new(SpaceDeletionWorkflowStatus.Complete, complete, receipt,
            "Space deletion is acknowledged; its conversations remain saved and detached.");
    }

    private bool Owns(Guid id, ISpaceDeletionRetainedOwnerLease retained) =>
        id != Guid.Empty && _conversations.SpaceId == id && retained.SpaceId == id && retained.IsCurrent &&
        _conversations.StoreIdentity is { SchemaVersion: 1, NewlyCreated: false } identity &&
        identity.StoreId != Guid.Empty && !string.IsNullOrWhiteSpace(_conversations.ProfileId);

    private bool AdmittedPage(ConversationSpaceMembershipPage page, Guid id) =>
        page.Status == ConversationSpaceReadStatus.Available && !page.HasMore && page.SpaceId == id &&
        page.StoreIdentity == _conversations.StoreIdentity && page.Rows.Count <= 1000 &&
        page.Rows.All(row => row.Id != Guid.Empty && row.SpaceId == id && !row.IsTemporary &&
            row.Mode == HavenMode.Chat && row.Kind == ConversationKind.Chat && row.LessonId is null) &&
        page.Rows.Select(row => row.Id).Distinct().Count() == page.Rows.Count;

    private static bool Eligible(SpaceDefinition value) =>
        value.Id != Guid.Empty && !value.IsBuiltIn && value.Origin == SpaceOrigin.UserCreated &&
        (value.Kind is SpaceKind.General or SpaceKind.Chat) && value.Shares is not { Count: > 0 };

    private static bool MatchesConfirmation(SpaceDefinition actual, SpaceDefinition expected) =>
        Eligible(actual) && actual.Id == expected.Id && actual.Revision == expected.Revision &&
        actual.ActiveConfigurationRevision == expected.ActiveConfigurationRevision &&
        actual.DraftConfigurationRevision == expected.DraftConfigurationRevision &&
        actual.DraftBaseActiveRevision == expected.DraftBaseActiveRevision &&
        actual.UpdatedAt == expected.UpdatedAt && actual.IsArchived == expected.IsArchived &&
        actual.Kind == expected.Kind && actual.ParentSpaceId == expected.ParentSpaceId;

    private bool MatchesReceipt(SpaceConversationDetachReceipt receipt, SpaceDeletionOperation operation) =>
        receipt.SchemaVersion == 1 && receipt.RegistryStoreIdentity == _binding.RegistryStore &&
        receipt.StoreIdentity == _conversations.StoreIdentity && receipt.ProfileId == _conversations.ProfileId && receipt.OperationId == operation.OperationId &&
        receipt.SpaceId == operation.SpaceId && receipt.ArchivedRevision == operation.ArchivedRevision &&
        receipt.RequestedAt == operation.RequestedAt && receipt.CommittedAt >= operation.RequestedAt &&
        receipt.ConversationIds is not null && receipt.ConversationIds.Count <= 1000 &&
        receipt.ConversationIds.All(id => id != Guid.Empty) &&
        receipt.ConversationIds.Distinct().Count() == receipt.ConversationIds.Count;

    private ISettingsCommitAdmission Guard(ISpaceDeletionWriteClaim claim, ISpaceDeletionCommitFence actualFence) =>
        new BoundSettingsAdmission(_binding.RegistryStore, _writeAuthority, claim, actualFence);

    private sealed class BoundSettingsAdmission(SettingsStoreIdentity expected, ISpaceDeletionWriteAuthority authority,
        ISpaceDeletionWriteClaim claim, ISpaceDeletionCommitFence fence) : ISettingsCommitAdmission
    {
        public async ValueTask<bool> CheckAsync(SettingsCommitContext context, CancellationToken token)
        {
            if (context.StoreIdentity != expected || !authority.IsIssuedOriginalWriteClaim(claim, claim.Intent)) return false;
            // Conflicting compare-exchange attempts never hold Home. Only
            // the actual owner's publication under its disk lease acquires the
            // Home final fence, after any original settings admission checks.
            if (context.Phase == SettingsCommitPhase.Admission) return true;
            if (!await fence.ValidateAsync(token).ConfigureAwait(false)) return false;
            fence.DemandCurrent();
            return authority.IsIssuedOriginalWriteClaim(claim, claim.Intent);
        }
    }

    private async Task<SpaceDeletionWorkflowResult> RunApprovedAsync(SpaceDeletionOriginalIntent intent,
        SpaceDeletionOperation? recovery, Func<ISpaceDeletionWriteClaim, Task<SpaceDeletionWorkflowResult>> execute,
        CancellationToken token)
    {
        ISpaceDeletionWriteClaim? claim = null;
        SpaceDeletionWorkflowResult? result = null;
        var failures = new List<Exception>();
        try
        {
            claim = await _writeAuthority.AcquireOriginalWriteAsync(intent, token).ConfigureAwait(false);
            if (claim is null)
                result = recovery is null ? Refuse("The exact Home deletion was not individually approved; nothing was deleted.")
                    : Pending(recovery, null, "The original deletion recovery was not individually approved.");
            else if (!_writeAuthority.IsIssuedOriginalWriteClaim(claim, intent) || !ReferenceEquals(claim.Intent, intent))
                throw new UnauthorizedAccessException("The actual original Home WRITE did not issue the same deletion claim.");
            else result = await execute(claim).ConfigureAwait(false);
        }
        catch (Exception cause) { failures.Add(cause); }
        bool released = claim is null;
        if (claim is not null)
        {
            try { await claim.SettleAsync(result, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception cause) { failures.Add(cause); }
            try { await claim.DisposeAsync().ConfigureAwait(false); released = true; }
            catch (Exception cause) { failures.Add(cause); }
        }
        if (released) _intentIssuer.Retire(intent);
        if (failures.Count != 0)
            throw new AggregateException("The original Space deletion, claim or terminal audit remains unresolved; use the exact durable operation for recovery.", failures);
        return result ?? throw new InvalidOperationException("The original deletion did not return an acknowledged outcome.");
    }

    private static SpaceDeletionWorkflowResult Refuse(string message) =>
        new(SpaceDeletionWorkflowStatus.Refused, null, null, message);
    private static SpaceDeletionWorkflowResult Pending(SpaceDeletionOperation operation,
        SpaceConversationDetachReceipt? receipt, string message) =>
        new(SpaceDeletionWorkflowStatus.AwaitingRecovery, operation, receipt, message);
}
