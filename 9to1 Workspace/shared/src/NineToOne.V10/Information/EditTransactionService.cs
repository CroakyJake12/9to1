using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Attributable editing transactions, per-owner/per-context undo
/// history, preview coalescing, tooltip ownership, consistent command
/// bindings and explicit non-undoable effect reporting.</summary>
public sealed class EditTransactionService : IEditTransactionService
{
    private static readonly string[] OperationKinds =
        ["typing-group", "drag", "paste", "style-application", "multi-object", "placement-change", "embedded-edit"];
    private static readonly string[] Surfaces =
        ["Documents", "Sheets", "Boards", "Flow", "Canvas", "Slides", "Forms", "Decks"];

    private readonly JsonState<EditTransactionStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EditTransactionService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<EditTransactionStore>(rootDirectory, "info.edit-transactions");
        _audit = audit;
    }

    public async Task<EditUndoResult> RecordOperationAsync(EditTransactionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.ContextId, nameof(request.ContextId));
        V10Guard.Required(request.Owner.ResourceId, nameof(request.Owner.ResourceId));
        V10Guard.Required(request.Kind, nameof(request.Kind));
        V10Guard.Required(request.Description, nameof(request.Description));
        V10Guard.Required(request.ExpectedRevision, nameof(request.ExpectedRevision));
        V10Guard.Required(request.ResultRevision, nameof(request.ResultRevision));
        V10Guard.NotNull(request.BeforeState, nameof(request.BeforeState));
        V10Guard.NotNull(request.AfterState, nameof(request.AfterState));
        if (!OperationKinds.Contains(request.Kind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("transaction.kind_invalid", "F-TRUST",
                "A document operation must be a typing-group, drag, paste, style-application, multi-object, placement-change or embedded-edit.");
        }

        var preserved = PreservedEffects(request.IrreversibleExternalEffects, request.CompletedSends, request.RevokedPermissions);
        var owner = request.Owner.WithoutRevision();
        var intendedTarget = $"{request.Description} on {owner.ResourceId} ({request.OperationId})";
        var warning = preserved.Count == 0
            ? null
            : "Irreversible external effects, completed sends and revoked permissions are preserved and cannot be undone.";
        if (request.IsPreview)
        {
            return new EditUndoResult(
                "preview",
                request.ContextId,
                owner.ResourceId,
                Applied: false,
                request.OperationId,
                request.Description,
                intendedTarget,
                request.BeforeState,
                request.AfterState,
                preserved,
                "Preview frame did not create an undo entry; commit the completed operation to record it.",
                DateTimeOffset.UtcNow);
        }

        var key = Key(owner, request.ContextId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entry = await _state.MutateAsync(state =>
            {
                if (!state.Histories.TryGetValue(key, out var history))
                {
                    history = new StoredHistory { PrincipalId = ctx.Principal.PrincipalId };
                    state.Histories[key] = history;
                }

                if (history.Undoable.Any(item => item.OperationId == request.OperationId))
                {
                    throw V10Guard.Conflict("transaction.exists", "F-TRUST",
                        "A document operation with this identity already exists in the editing context.", ctx.TraceId);
                }

                if (!string.Equals(history.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("transaction.permission_denied", "F-TRUST",
                        "The editing history belongs to another principal.", ctx.TraceId);
                }

                var created = new StoredOperation
                {
                    OperationId = request.OperationId,
                    OwnerId = owner.ResourceId,
                    OwnerIdentity = owner.IdentityKey,
                    Kind = request.Kind,
                    Description = request.Description,
                    ExpectedRevision = request.ExpectedRevision,
                    ResultRevision = request.ResultRevision,
                    TargetPlacementId = request.TargetPlacementId,
                    BeforeState = request.BeforeState,
                    AfterState = request.AfterState,
                    PreservedEffects = preserved.ToList(),
                    RecordedAt = DateTimeOffset.UtcNow
                };
                history.Undoable.Add(created);
                if (history.Redoable.Count > 0)
                {
                    history.Redoable.Clear();
                }

                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("transaction.recorded", ctx, owner, entry.OperationId, entry.Kind, ct).ConfigureAwait(false);
            return new EditUndoResult(
                "recorded",
                request.ContextId,
                owner.ResourceId,
                Applied: true,
                entry.OperationId,
                entry.Description,
                intendedTarget,
                entry.BeforeState,
                entry.AfterState,
                preserved,
                warning ?? "Document operation recorded in the owner's history for this editing context.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EditUndoResult> UndoAsync(string contextId, ResourceRef owner, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(owner.ResourceId, nameof(owner.ResourceId));
        var normalized = owner.WithoutRevision();
        var key = Key(normalized, contextId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                if (!state.Histories.TryGetValue(key, out var history))
                {
                    return Nothing("undo", contextId, normalized, "Nothing to undo in this editing context.");
                }

                if (!string.Equals(history.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("transaction.permission_denied", "F-TRUST",
                        "The editing history belongs to another principal.", ctx.TraceId);
                }

                if (history.Undoable.Count == 0)
                {
                    return Nothing("undo", contextId, normalized, "Nothing to undo in this editing context.");
                }

                var operation = history.Undoable[^1];
                history.Undoable.RemoveAt(history.Undoable.Count - 1);
                history.Redoable.Add(operation);
                var message = operation.PreservedEffects.Count > 0
                    ? $"Undid {operation.Description} on {normalized.ResourceId}; irreversible external effects, completed sends and revoked permissions are preserved and cannot be undone."
                    : $"Undid {operation.Description} on {normalized.ResourceId}.";
                return Result("undo", contextId, normalized, operation, operation.AfterState, operation.BeforeState, message);
            }, ct).ConfigureAwait(false);
            await AuditAsync("transaction.undo", ctx, normalized, result.OperationId ?? contextId, result.Action, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EditUndoResult> RedoAsync(string contextId, ResourceRef owner, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(owner.ResourceId, nameof(owner.ResourceId));
        var normalized = owner.WithoutRevision();
        var key = Key(normalized, contextId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                if (!state.Histories.TryGetValue(key, out var history))
                {
                    return Nothing("redo", contextId, normalized, "Redo is no longer valid in this editing context.");
                }

                if (!string.Equals(history.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("transaction.permission_denied", "F-TRUST",
                        "The editing history belongs to another principal.", ctx.TraceId);
                }

                if (history.Redoable.Count == 0)
                {
                    return Nothing("redo", contextId, normalized, "Redo is no longer valid in this editing context.");
                }

                var operation = history.Redoable[^1];
                history.Redoable.RemoveAt(history.Redoable.Count - 1);
                history.Undoable.Add(operation);
                var message = operation.PreservedEffects.Count > 0
                    ? $"Redid {operation.Description} on {normalized.ResourceId}; irreversible external effects, completed sends and revoked permissions remain preserved and are not undone."
                    : $"Redid {operation.Description} on {normalized.ResourceId}.";
                return Result("redo", contextId, normalized, operation, operation.BeforeState, operation.AfterState, message);
            }, ct).ConfigureAwait(false);
            await AuditAsync("transaction.redo", ctx, normalized, result.OperationId ?? contextId, result.Action, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EditHistoryView> InspectHistoryAsync(string contextId, ResourceRef owner, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(owner.ResourceId, nameof(owner.ResourceId));
        var normalized = owner.WithoutRevision();
        var key = Key(normalized, contextId);
        var history = await _state.ReadAsync(state =>
            state.Histories.TryGetValue(key, out var found) ? found : null, ct).ConfigureAwait(false);
        if (history is null)
        {
            throw V10Guard.NotFound("transaction.history_not_found", "F-TRUST",
                "The editing history for this context does not exist.");
        }

        if (!string.Equals(history.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("transaction.permission_denied", "F-TRUST",
                "The editing history belongs to another principal.", ctx.TraceId);
        }

        return new EditHistoryView(
            contextId,
            normalized.ResourceId,
            history.Undoable.Select(ToHistoryEntry).ToArray(),
            history.Redoable.Select(ToHistoryEntry).ToArray(),
            DateTimeOffset.UtcNow);
    }

    public async Task<EditUndoTooltip> GetUndoTooltipAsync(string contextId, ResourceRef historyOwner,
        ResourceRef activeEditorOwner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(historyOwner.ResourceId, nameof(historyOwner.ResourceId));
        V10Guard.Required(activeEditorOwner.ResourceId, nameof(activeEditorOwner.ResourceId));
        var owner = historyOwner.WithoutRevision();
        var key = Key(owner, contextId);
        var history = await _state.ReadAsync(state =>
            state.Histories.TryGetValue(key, out var found) ? found : null, ct).ConfigureAwait(false);
        if (history is not null && !string.Equals(history.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("transaction.permission_denied", "F-TRUST",
                "The editing history belongs to another principal.", ctx.TraceId);
        }

        var operation = history?.Undoable.Count > 0 ? history.Undoable[^1] : null;
        var redo = history?.Redoable.Count > 0 ? history.Redoable[^1] : null;
        if (operation is null)
        {
            return new EditUndoTooltip(contextId, owner.ResourceId, UndoAvailable: false,
                RedoAvailable: redo is not null, null, null, null, OwnersDiffer: false,
                "Nothing to undo in this editing context.", DateTimeOffset.UtcNow);
        }

        var ownersDiffer = !string.Equals(operation.OwnerIdentity,
            activeEditorOwner.WithoutRevision().IdentityKey, StringComparison.Ordinal);
        var tooltip = "Undo " + operation.Description +
                      (ownersDiffer ? " (affected owner: " + operation.OwnerId + ")" : string.Empty);
        return new EditUndoTooltip(
            contextId,
            owner.ResourceId,
            UndoAvailable: true,
            RedoAvailable: redo is not null,
            operation.OperationId,
            operation.Description,
            $"{(operation.Kind)}:{operation.Description} -> {operation.BeforeState} on {operation.OwnerId}",
            ownersDiffer,
            tooltip,
            DateTimeOffset.UtcNow);
    }

    public async Task<EditCommandSet> ConfigureBindingsAsync(EditBindingsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Surface, nameof(request.Surface));
        ValidateSurface(request.Surface);
        V10Guard.Required(request.UndoBinding, nameof(request.UndoBinding));
        V10Guard.Required(request.RedoBinding, nameof(request.RedoBinding));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Bindings[request.Surface] = new StoredBindings
                {
                    UndoBinding = request.UndoBinding.Trim(),
                    RedoBinding = request.RedoBinding.Trim()
                };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return await GetCommandsAsync(request.Surface, ctx, ct).ConfigureAwait(false);
    }

    public async Task<EditCommandSet> GetCommandsAsync(string surface, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surface, nameof(surface));
        ValidateSurface(surface);
        var bindings = await _state.ReadAsync(state =>
            state.Bindings.TryGetValue(surface, out var found) ? found : null, ct).ConfigureAwait(false);
        var preset = bindings is null ? "default" : "configured";
        var undoBinding = bindings?.UndoBinding ?? "Ctrl+Z";
        var redoBinding = bindings?.RedoBinding ?? "Ctrl+Shift+Z";
        return new EditCommandSet(
            surface,
            preset,
            new[]
            {
                new EditCommandBinding("edit.undo", "Undo", undoBinding, Enabled: true, Configurable: true,
                    "active-editor-history"),
                new EditCommandBinding("edit.redo", "Redo", redoBinding, Enabled: true, Configurable: true,
                    "active-editor-history")
            },
            DateTimeOffset.UtcNow);
    }

    private static void ValidateSurface(string surface)
    {
        if (!Surfaces.Contains(surface, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("transaction.surface_invalid", "F-TRUST",
                "Supported editing surfaces are Documents, Sheets, Boards, Flow, Canvas, Slides, Forms and Decks.");
        }
    }

    private static EditUndoResult Result(string action, string contextId, ResourceRef owner,
        StoredOperation operation, string currentState, string resultingState, string message) =>
        new(
            action,
            contextId,
            owner.ResourceId,
            Applied: true,
            operation.OperationId,
            operation.Description,
            $"{operation.Kind}:{operation.Description} on {owner.ResourceId} ({operation.OperationId})",
            currentState,
            resultingState,
            operation.PreservedEffects.ToArray(),
            message,
            DateTimeOffset.UtcNow);

    private static EditUndoResult Nothing(string action, string contextId, ResourceRef owner, string message) =>
        new(
            action,
            contextId,
            owner.ResourceId,
            Applied: false,
            null,
            null,
            null,
            null,
            null,
            [],
            message,
            DateTimeOffset.UtcNow);

    private static EditHistoryEntry ToHistoryEntry(StoredOperation operation) =>
        new(
            operation.OperationId,
            operation.OwnerId,
            operation.Kind,
            operation.Description,
            operation.ExpectedRevision,
            operation.ResultRevision,
            operation.TargetPlacementId,
            operation.PreservedEffects.ToArray(),
            operation.RecordedAt);

    private static List<string> PreservedEffects(IReadOnlyList<string>? external, IReadOnlyList<string>? sends,
        IReadOnlyList<string>? revoked) =>
        (external ?? []).Concat(sends ?? []).Concat(revoked ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal).ToList();

    private static string Key(ResourceRef owner, string contextId) => owner.IdentityKey + "|" + contextId;

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef owner, string targetId,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(targetId, owner.Owner, owner.Type), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class EditTransactionStore
    {
        public Dictionary<string, StoredHistory> Histories { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredBindings> Bindings { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredHistory
    {
        public string PrincipalId { get; set; } = string.Empty;
        public List<StoredOperation> Undoable { get; set; } = [];
        public List<StoredOperation> Redoable { get; set; } = [];
    }

    private sealed class StoredOperation
    {
        public string OperationId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string OwnerIdentity { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string ExpectedRevision { get; set; } = string.Empty;
        public string ResultRevision { get; set; } = string.Empty;
        public string? TargetPlacementId { get; set; }
        public string BeforeState { get; set; } = string.Empty;
        public string AfterState { get; set; } = string.Empty;
        public List<string> PreservedEffects { get; set; } = [];
        public DateTimeOffset RecordedAt { get; set; }
    }

    private sealed class StoredBindings
    {
        public string UndoBinding { get; set; } = string.Empty;
        public string RedoBinding { get; set; } = string.Empty;
    }
}
