using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Recovery records for interrupted artifacts. Reopening shows the
/// recovered draft, last saved revision and interruption time; open shows the
/// recoverable version; compare opens a difference view; discard removes only
/// that recovery record after scope confirmation; only Save as copy creates a
/// new document. Unknown earlier commits are reconciled before retry and
/// unsynchronised media/source statuses remain visible.</summary>
public sealed class InterruptionRecoveryService : IInterruptionRecoveryService
{
    private static readonly string[] OwningOutcomes = ["committed", "not-committed"];

    private readonly JsonState<InterruptionRecoveryStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public InterruptionRecoveryService(string rootDirectory, IResourceRegistry resources,
        IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<InterruptionRecoveryStore>(rootDirectory, "info.interruption-recovery");
        _resources = resources;
        _operations = operations;
        _audit = audit;
    }

    public async Task<InterruptionRecoveryRecord> RecordInterruptionAsync(InterruptionRecordRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.RecoveryId, nameof(request.RecoveryId));
        V10Guard.Required(request.Resource.ResourceId, nameof(request.Resource.ResourceId));
        V10Guard.NotNull(request.DraftContent, nameof(request.DraftContent));
        var record = new InterruptionRecoveryRecord(
            request.RecoveryId,
            ctx.Principal.PrincipalId,
            request.Resource.WithoutRevision(),
            "recovered-draft-" + request.RecoveryId,
            request.DraftContent,
            request.LastSavedRevision,
            request.InterruptionTime,
            "recoverable",
            Recoverable: true,
            request.UnsynchronisedStatuses is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(request.UnsynchronisedStatuses, StringComparer.Ordinal),
            (request.PendingOperationIds ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            new Dictionary<string, string>(StringComparer.Ordinal),
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Recoveries.ContainsKey(record.RecoveryId))
                {
                    throw V10Guard.Conflict("recovery.exists", "F-INFO",
                        "A recovery record with this identity already exists.", ctx.TraceId);
                }

                state.Recoveries[record.RecoveryId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("recovery.recorded", ctx, record, "recoverable", ct).ConfigureAwait(false);
        return record;
    }

    public async Task<RecoveryBanner> ReopenArtifactAsync(ResourceRef resource, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(resource.ResourceId, nameof(resource.ResourceId));
        var identity = resource.WithoutRevision().IdentityKey;
        var record = await _state.ReadAsync(state => state.Recoveries.Values
            .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
                           string.Equals(item.Resource.IdentityKey, identity, StringComparison.Ordinal) &&
                           item.Recoverable)
            .OrderByDescending(item => item.UpdatedAt)
            .FirstOrDefault(), ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("recovery.not_found", "F-INFO",
                "The artifact has no recoverable interrupted draft.");
        }

        await AuditAsync("recovery.reopened", ctx, record, record.State, ct).ConfigureAwait(false);
        return Banner(record);
    }

    public async Task<RecoveryBanner> InspectBannerAsync(string recoveryId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        return Banner(record);
    }

    public async Task<RecoveredDraftView> OpenRecoveredDraftAsync(string recoveryId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        var updated = await UpdateOwnedAsync(recoveryId, ctx, current =>
        {
            if (!current.Recoverable || current.State is "discarded" or "saved-as-copy")
            {
                throw V10Guard.Conflict("recovery.not_recoverable", "F-INFO",
                    "The recovery record is no longer an open recoverable draft.", ctx.TraceId);
            }

            return current with { State = "opened", Recoverable = true, UpdatedAt = DateTimeOffset.UtcNow };
        }, ct).ConfigureAwait(false);
        await AuditAsync("recovery.draft_opened", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return new RecoveredDraftView(
            updated.RecoveryId,
            updated.DraftId,
            updated.Resource,
            updated.DraftContent,
            updated.Recoverable,
            updated.State,
            CreatesNewDocument: false,
            updated.UnsynchronisedStatuses,
            GenericSavedMessage: false,
            Message(updated),
            DateTimeOffset.UtcNow);
    }

    public async Task<RecoveryComparison> CompareAsync(string recoveryId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        if (!record.Recoverable || record.State is "discarded" or "saved-as-copy")
        {
            throw V10Guard.Conflict("recovery.not_recoverable", "F-INFO",
                "The recovery record is no longer a recoverable draft to compare.", ctx.TraceId);
        }

        var target = record.LastSavedRevision is null
            ? record.Resource
            : record.Resource.WithRevision(record.LastSavedRevision);
        var resolved = await _resources.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        var hasSaved = resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null;
        var savedContent = hasSaved ? resolved.Resource!.Content : null;
        var savedRevision = hasSaved ? resolved.Resource!.Ref.Revision : null;
        var differences = hasSaved && string.Equals(savedContent, record.DraftContent, StringComparison.Ordinal)
            ? Array.Empty<string>()
            : ["recovered-draft-differs-from-saved-revision"];
        await AuditAsync("recovery.compared", ctx, record, "difference-view", ct).ConfigureAwait(false);
        return new RecoveryComparison(
            record.RecoveryId,
            record.Resource,
            hasSaved,
            savedRevision,
            savedContent,
            record.DraftContent,
            differences.Length > 0,
            differences,
            OpensDifferenceView: true,
            record.UnsynchronisedStatuses,
            DateTimeOffset.UtcNow);
    }

    public async Task<RecoveryDiscardResult> DiscardRecoveredDraftAsync(string recoveryId, bool scopeConfirmed,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        if (!scopeConfirmed)
        {
            throw V10Guard.Validation("recovery.discard_scope_confirmation_required", "F-INFO",
                "Discarding a recovered draft requires confirmation of the exact recovery record scope.");
        }

        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        var resourceBefore = await _resources.ResolveAsync(record.Resource, ctx, ct).ConfigureAwait(false);
        var updated = await UpdateOwnedAsync(recoveryId, ctx, current =>
        {
            if (current.State == "discarded")
            {
                throw V10Guard.Conflict("recovery.already_discarded", "F-INFO",
                    "The recovery record was already discarded.", ctx.TraceId);
            }

            return current with { State = "discarded", Recoverable = false, UpdatedAt = DateTimeOffset.UtcNow };
        }, ct).ConfigureAwait(false);
        var resourceAfter = await _resources.ResolveAsync(record.Resource, ctx, ct).ConfigureAwait(false);
        var unchanged = resourceBefore.Availability == resourceAfter.Availability &&
                        resourceBefore.Resource?.Ref.Revision == resourceAfter.Resource?.Ref.Revision &&
                        resourceBefore.Resource?.Content == resourceAfter.Resource?.Content;
        var otherRetained = await _state.ReadAsync(state => state.Recoveries.Values.Any(item =>
            !string.Equals(item.RecoveryId, recoveryId, StringComparison.Ordinal) &&
            string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
            item.Recoverable), ct).ConfigureAwait(false);
        await AuditAsync("recovery.discarded", ctx, updated, "discarded", ct).ConfigureAwait(false);
        return new RecoveryDiscardResult(updated.RecoveryId, updated.State, DiscardConfirmed: true,
            RecordRemoved: true, ResourceUnchanged: unchanged, OtherRecoveriesRetained: otherRetained,
            DateTimeOffset.UtcNow);
    }

    public async Task<RecoverySaveCopyResult> SaveAsCopyAsync(string recoveryId, string newDocumentId,
        string? title, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        V10Guard.Required(newDocumentId, nameof(newDocumentId));
        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        if (!record.Recoverable || record.State is "discarded" or "saved-as-copy")
        {
            throw V10Guard.Conflict("recovery.not_recoverable", "F-INFO",
                "The recovery record is no longer recoverable for Save as copy.", ctx.TraceId);
        }

        var sourceBefore = await _resources.ResolveAsync(record.Resource, ctx, ct).ConfigureAwait(false);
        if (sourceBefore.Availability != ResourceAvailability.Available || sourceBefore.Resource is null)
        {
            throw V10Guard.NotFound("recovery.source_unavailable", "F-INFO",
                "The interrupted artifact is not available to copy.");
        }

        var created = await _resources.RegisterAsync(
            new RegisterResourceRequest(
                new ResourceRef(newDocumentId, ctx.Principal.PrincipalId, record.Resource.Type),
                string.IsNullOrWhiteSpace(title) ? sourceBefore.Resource.Title + " copy" : title.Trim(),
                sourceBefore.Resource.FormatType,
                sourceBefore.Resource.FormatVersion,
                sourceBefore.Resource.CodecId,
                sourceBefore.Resource.Classification,
                record.DraftContent,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["recovered-from"] = recoveryId }),
            ctx,
            ct).ConfigureAwait(false);
        var sourceAfter = await _resources.ResolveAsync(record.Resource, ctx, ct).ConfigureAwait(false);
        var originalUnchanged = sourceAfter.Availability == ResourceAvailability.Available &&
                                sourceAfter.Resource is not null &&
                                sourceAfter.Resource.Content == sourceBefore.Resource.Content &&
                                sourceAfter.Resource.Ref.Revision == sourceBefore.Resource.Ref.Revision;
        var updated = await UpdateOwnedAsync(recoveryId, ctx, current => current with
        {
            State = "saved-as-copy",
            Recoverable = false,
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("recovery.saved_as_copy", ctx, updated, "saved-as-copy", ct).ConfigureAwait(false);
        return new RecoverySaveCopyResult("saved-copy", updated.RecoveryId, created.Ref,
            CreatedNewDocument: true, originalUnchanged, updated.UnsynchronisedStatuses, DateTimeOffset.UtcNow);
    }

    public async Task<RecoveryReconcileResult> ReconcileBeforeRetryAsync(string recoveryId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        var confirmed = new List<string>();
        var safeToRetry = new List<string>();
        var unresolved = new List<string>();
        foreach (var operationId in record.PendingOperationIds)
        {
            if (record.ReconciledOwners.TryGetValue(operationId, out var reconciledOutcome))
            {
                if (reconciledOutcome == "committed") confirmed.Add(operationId);
                else safeToRetry.Add(operationId);
                continue;
            }

            var receipt = await _operations.GetReceiptAsync(operationId, ctx, ct).ConfigureAwait(false);
            if (receipt is null)
            {
                unresolved.Add(operationId);
                continue;
            }

            if (receipt.State == OperationState.Committed)
            {
                confirmed.Add(operationId);
            }
            else if (receipt.State is OperationState.Failed or OperationState.Cancelled or OperationState.Denied)
            {
                safeToRetry.Add(operationId);
            }
            else
            {
                unresolved.Add(operationId);
            }
        }

        var result = new RecoveryReconcileResult(
            recoveryId,
            confirmed,
            safeToRetry,
            unresolved,
            unresolved,
            RetryAllowed: unresolved.Count == 0,
            unresolved.Count == 0
                ? "Earlier commits were reconciled; only failed, not-committed or unconfirmed-safe work remains eligible for retry, and confirmed operations are not retried."
                : "Unknown earlier commits remain unresolved; reconcile them before retry. Confirmed operations are not retried.",
            DateTimeOffset.UtcNow);
        await AuditAsync("recovery.reconciled_before_retry", ctx, record, result.RetryAllowed ? "retry-allowed" : "retry-blocked", ct).ConfigureAwait(false);
        return result;
    }

    public async Task<RecoveryReconcileResult> ReconcileUnknownCommitAsync(string recoveryId,
        RecoveryReconcileUnknownRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recoveryId, nameof(recoveryId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.OwningOutcome, nameof(request.OwningOutcome));
        if (!OwningOutcomes.Contains(request.OwningOutcome, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("recovery.owning_outcome_invalid", "F-INFO",
                "An owning-service reconciliation outcome must be committed or not-committed.");
        }

        var record = await ReadOwnedAsync(recoveryId, ctx, ct).ConfigureAwait(false);
        if (!record.PendingOperationIds.Contains(request.OperationId, StringComparer.Ordinal))
        {
            throw V10Guard.NotFound("recovery.operation_not_found", "F-INFO",
                "The operation identity is not part of this recovery record.");
        }

        var updated = await UpdateOwnedAsync(recoveryId, ctx, current =>
        {
            var reconciled = new Dictionary<string, string>(current.ReconciledOwners, StringComparer.Ordinal)
            {
                [request.OperationId] = request.OwningOutcome
            };
            return current with { ReconciledOwners = reconciled, UpdatedAt = DateTimeOffset.UtcNow };
        }, ct).ConfigureAwait(false);
        await AuditAsync("recovery.unknown_commit_reconciled", ctx, updated, request.OwningOutcome, ct).ConfigureAwait(false);
        return await ReconcileBeforeRetryAsync(recoveryId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RecoveryBanner>> ListRecoveriesAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var records = await _state.ReadAsync(state => state.Recoveries.Values
            .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
                           item.Recoverable)
            .OrderBy(item => item.RecoveryId, StringComparer.Ordinal)
            .ToArray(), ct).ConfigureAwait(false);
        return records.Select(Banner).ToArray();
    }

    private static RecoveryBanner Banner(InterruptionRecoveryRecord record) =>
        new(
            record.RecoveryId,
            record.DraftId,
            record.Resource,
            "Recovered draft " + record.DraftId,
            record.LastSavedRevision,
            record.InterruptionTime,
            InterruptionTimeKnown: record.InterruptionTime is not null,
            record.State,
            record.Recoverable,
            record.UnsynchronisedStatuses,
            GenericSavedMessage: false,
            Message(record),
            CreatesNewDocument: false,
            DateTimeOffset.UtcNow);

    private static string Message(InterruptionRecoveryRecord record)
    {
        if (record.State == "discarded")
        {
            return "Recovery record discarded.";
        }

        if (record.State == "saved-as-copy")
        {
            return "Recovered draft saved as a new copy; the original artifact remains unchanged.";
        }

        return record.UnsynchronisedStatuses.Count > 0
            ? "Recovered draft is available; unsynchronised media and embedded source edits retain their own status."
            : "Recovered draft is available; the artifact is not saved as a new document.";
    }

    private async Task<InterruptionRecoveryRecord> ReadOwnedAsync(string recoveryId, RequestContext ctx,
        CancellationToken ct)
    {
        var record = await _state.ReadAsync(state =>
            state.Recoveries.TryGetValue(recoveryId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("recovery.not_found", "F-INFO", "The recovery record does not exist.");
        }

        if (!string.Equals(record.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("recovery.permission_denied", "F-INFO",
                "The recovery record belongs to another principal.", ctx.TraceId);
        }

        return record;
    }

    private async Task<InterruptionRecoveryRecord> UpdateOwnedAsync(string recoveryId, RequestContext ctx,
        Func<InterruptionRecoveryRecord, InterruptionRecoveryRecord> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Recoveries.TryGetValue(recoveryId, out var current))
                {
                    throw V10Guard.NotFound("recovery.not_found", "F-INFO", "The recovery record does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("recovery.permission_denied", "F-INFO",
                        "The recovery record belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                state.Recoveries[recoveryId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, InterruptionRecoveryRecord record, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(record.RecoveryId, record.PrincipalId, "recovery.record"), record.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class InterruptionRecoveryStore
    {
        public Dictionary<string, InterruptionRecoveryRecord> Recoveries { get; set; } = new(StringComparer.Ordinal);
    }
}
