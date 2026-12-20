using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Task effect activity list with explicit owning-service
/// confirmation, reconciliation before retry, completed entry receipts with
/// service-supported undo actions only, and failed items available for
/// correction without repeating completed items.</summary>
public sealed class TaskEffectActivityService : ITaskEffectActivityService
{
    private static readonly string[] Kinds = ["move", "event-update", "authorised-send"];
    private static readonly string[] ReconciliationOutcomes = ["confirmed", "failed", "retry-required"];

    private readonly JsonState<TaskEffectStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskEffectActivityService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<TaskEffectStore>(rootDirectory, "platform.task-effects");
        _audit = audit;
    }

    public async Task<TaskEffectActivityView> StartTaskAsync(TaskEffectTaskStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId))
        {
            throw V10Guard.Validation("task-effects.task_invalid", "F-PLAT",
                "A task effect activity list requires a task identity.");
        }

        var taskId = request.TaskId.Trim();
        StoredTask? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Tasks.ContainsKey(taskId))
                {
                    throw V10Guard.Conflict("task-effects.task_exists", "F-PLAT",
                        "A task effect activity list with this identity already exists.", ctx.TraceId);
                }

                var task = new StoredTask
                {
                    TaskId = taskId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Message = "Task activity list started with no effect items yet.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                persisted.Tasks[taskId] = task;
                return task;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("task_effects.task_started", ctx, created!, taskId, ct).ConfigureAwait(false);
        return ToActivityView(created!);
    }

    public async Task<TaskEffectActivityView> OpenTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return ToActivityView(await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<TaskEffectEntryView> QueueAsync(string taskId, TaskEffectRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        if (request is null || string.IsNullOrWhiteSpace(request.EffectId) ||
            string.IsNullOrWhiteSpace(request.Kind) || string.IsNullOrWhiteSpace(request.Description) ||
            string.IsNullOrWhiteSpace(request.OwningService) || string.IsNullOrWhiteSpace(request.Item))
        {
            throw V10Guard.Validation("task-effects.effect_invalid", "F-PLAT",
                "An effect item requires identity, kind, description, owning service and item.");
        }

        var kind = NormalizeKind(request.Kind);
        var destination = string.IsNullOrWhiteSpace(request.Destination) ? null : request.Destination.Trim();
        var scheduledFor = string.IsNullOrWhiteSpace(request.ScheduledFor) ? null : request.ScheduledFor.Trim();
        var recipients = NormalizeRecipients(request.Recipients);
        ValidateKindDetails(kind, destination, scheduledFor, recipients);
        var effectId = request.EffectId.Trim();
        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            if (current.Items.Any(item => string.Equals(item.EffectId, effectId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("task-effects.exists", "F-PLAT",
                    "An effect item with this identity already exists in the task activity list.", ctx.TraceId);
            }

            stored = new StoredEntry
            {
                EffectId = effectId,
                Kind = kind,
                Description = request.Description.Trim(),
                OwningService = request.OwningService.Trim(),
                OriginalItem = request.Item.Trim(),
                CurrentItem = request.Item.Trim(),
                Destination = destination,
                ScheduledFor = scheduledFor,
                Recipients = recipients.ToList(),
                State = "awaiting-action",
                Attempt = 1,
                Message = $"Effect item {effectId} is awaiting action by owning service {request.OwningService.Trim()}.",
                UpdatedAt = DateTimeOffset.UtcNow
            };
            current.Items.Add(stored);
            current.Message = stored.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.effect_queued", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> OpenEntryAsync(string taskId, string effectId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        var current = await ReadOwnedAsync(taskId.Trim(), ctx, ct).ConfigureAwait(false);
        var entry = FindEntry(current, effectId.Trim());
        return ToEntryView(current.TaskId, entry);
    }

    public async Task<TaskEffectEntryView> ConfirmAsync(string taskId, string effectId,
        TaskEffectConfirmation confirmation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        if (confirmation is null || string.IsNullOrWhiteSpace(confirmation.OwningService) ||
            string.IsNullOrWhiteSpace(confirmation.CurrentItem) || string.IsNullOrWhiteSpace(confirmation.ReceiptId))
        {
            throw V10Guard.Validation("task-effects.confirmation_invalid", "F-PLAT",
                "Owning service confirmation requires owning service, current item and receipt identity.");
        }

        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "awaiting-action", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("task-effects.not_awaiting_action", "F-PLAT",
                    $"The effect item cannot be confirmed from state {entry.State}.", ctx.TraceId);
            }

            if (!string.Equals(entry.OwningService, confirmation.OwningService.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Validation("task-effects.owning_service_mismatch", "F-PLAT",
                    "Only the effect item's owning service can confirm it.");
            }

            stored = entry;
            entry.CurrentItem = confirmation.CurrentItem.Trim();
            entry.ReceiptId = confirmation.ReceiptId.Trim();
            entry.State = "completed";
            entry.CanUndo = confirmation.ServiceSupportsUndo;
            entry.UndoAction = confirmation.ServiceSupportsUndo
                ? string.IsNullOrWhiteSpace(confirmation.UndoLabel) ? "Undo" : confirmation.UndoLabel.Trim()
                : null;
            entry.ReconciliationState = null;
            entry.FailureReason = null;
            entry.AvailableForCorrection = false;
            entry.CanRetry = false;
            entry.Message =
                $"Owning service {entry.OwningService} confirmed current item {entry.CurrentItem} with receipt {entry.ReceiptId}; completed entry exposes {(entry.CanUndo ? entry.UndoAction : "no undo or reversal action")}.";
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.effect_confirmed", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> ReportUncertainAsync(string taskId, string effectId,
        TaskEffectUncertaintyReport report, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        if (report is null || string.IsNullOrWhiteSpace(report.OwningService) ||
            string.IsNullOrWhiteSpace(report.Reason))
        {
            throw V10Guard.Validation("task-effects.uncertainty_reason_required", "F-PLAT",
                "An uncertain effect response requires owning service and reason.");
        }

        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "awaiting-action", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("task-effects.not_awaiting_action", "F-PLAT",
                    $"An uncertain response cannot be reported from state {entry.State}.", ctx.TraceId);
            }

            RequireOwningService(entry, report.OwningService);
            stored = entry;
            entry.State = "reconciliation-in-progress";
            entry.ReconciliationState = "in-progress";
            entry.ReceiptId = null;
            entry.CanUndo = false;
            entry.UndoAction = null;
            entry.FailureReason = null;
            entry.AvailableForCorrection = false;
            entry.CanRetry = false;
            entry.Message =
                $"Owning service {entry.OwningService} returned an uncertain response: {report.Reason.Trim()} Reconciliation is in progress before retry.";
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.uncertain_reported", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> ResolveReconciliationAsync(string taskId, string effectId,
        TaskEffectReconciliationResolution resolution, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        if (resolution is null || string.IsNullOrWhiteSpace(resolution.Outcome))
        {
            throw V10Guard.Validation("task-effects.reconciliation_outcome_invalid", "F-PLAT",
                "Reconciliation resolution requires confirmed, failed or retry-required outcome.");
        }

        var outcome = resolution.Outcome.Trim().ToLowerInvariant();
        if (!ReconciliationOutcomes.Contains(outcome, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("task-effects.reconciliation_outcome_invalid", "F-PLAT",
                "Reconciliation resolution requires confirmed, failed or retry-required outcome.");
        }

        if (outcome == "confirmed" &&
            (string.IsNullOrWhiteSpace(resolution.CurrentItem) || string.IsNullOrWhiteSpace(resolution.ReceiptId)))
        {
            throw V10Guard.Validation("task-effects.confirmation_invalid", "F-PLAT",
                "A confirmed reconciliation requires current item and receipt identity.");
        }

        if (outcome == "failed" && string.IsNullOrWhiteSpace(resolution.FailureReason))
        {
            throw V10Guard.Validation("task-effects.failure_reason_required", "F-PLAT",
                "A failed reconciliation requires a failure reason.");
        }

        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "reconciliation-in-progress", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("task-effects.not_reconciling", "F-PLAT",
                    $"The effect item is not reconciling (state {entry.State}).", ctx.TraceId);
            }

            stored = entry;
            if (outcome == "confirmed")
            {
                entry.CurrentItem = resolution.CurrentItem!.Trim();
                entry.ReceiptId = resolution.ReceiptId!.Trim();
                entry.State = "completed";
                entry.ReconciliationState = "resolved-confirmed";
                entry.CanUndo = resolution.ServiceSupportsUndo;
                entry.UndoAction = resolution.ServiceSupportsUndo
                    ? string.IsNullOrWhiteSpace(resolution.UndoLabel) ? "Undo" : resolution.UndoLabel.Trim()
                    : null;
                entry.Message = resolution.Message is { Length: > 0 } custom
                    ? custom.Trim()
                    : $"Reconciliation confirmed current item {entry.CurrentItem} with receipt {entry.ReceiptId}; completed entry exposes {(entry.CanUndo ? entry.UndoAction : "no undo or reversal action")}.";
            }
            else if (outcome == "failed")
            {
                entry.State = "failed";
                entry.ReconciliationState = "resolved-failed";
                entry.FailureReason = resolution.FailureReason!.Trim();
                entry.ReceiptId = null;
                entry.CanUndo = false;
                entry.UndoAction = null;
                entry.AvailableForCorrection = true;
                entry.Message = $"Reconciliation failed: {entry.FailureReason} The item remains available for correction without repeating completed items.";
            }
            else
            {
                entry.State = "ready-for-retry";
                entry.ReconciliationState = "resolved-retry";
                entry.ReceiptId = null;
                entry.FailureReason = null;
                entry.CanUndo = false;
                entry.UndoAction = null;
                entry.CanRetry = true;
                entry.Message = "Reconciliation completed and retry is available; no completed item is repeated.";
            }

            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.reconciliation_resolved", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> RetryAsync(string taskId, string effectId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "ready-for-retry", StringComparison.Ordinal) || !entry.CanRetry)
            {
                throw V10Guard.Conflict("task-effects.retry_not_ready", "F-PLAT",
                    "Retry is only available after reconciliation completes with retry-required.", ctx.TraceId);
            }

            stored = entry;
            entry.State = "awaiting-action";
            entry.ReconciliationState = "resolved-retry";
            entry.CanRetry = false;
            entry.Attempt = checked(entry.Attempt + 1);
            entry.ReceiptId = null;
            entry.Message = $"Retry attempt {entry.Attempt} requested; waiting for owning service {entry.OwningService} confirmation.";
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.retry_requested", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> ReportFailedAsync(string taskId, string effectId,
        TaskEffectFailureReport report, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        if (report is null || string.IsNullOrWhiteSpace(report.OwningService) ||
            string.IsNullOrWhiteSpace(report.Reason))
        {
            throw V10Guard.Validation("task-effects.failure_reason_required", "F-PLAT",
                "A failed effect item requires owning service and failure reason.");
        }

        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "awaiting-action", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("task-effects.not_awaiting_action", "F-PLAT",
                    $"A failure cannot be reported from state {entry.State}.", ctx.TraceId);
            }

            RequireOwningService(entry, report.OwningService);
            stored = entry;
            entry.State = "failed";
            entry.ReconciliationState = null;
            entry.FailureReason = report.Reason.Trim();
            entry.ReceiptId = null;
            entry.CanUndo = false;
            entry.UndoAction = null;
            entry.AvailableForCorrection = true;
            entry.CanRetry = false;
            entry.Message = $"Owning service {entry.OwningService} reported failure: {entry.FailureReason} The item remains available for correction without repeating completed items.";
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.effect_failed", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    public async Task<TaskEffectEntryView> CorrectFailedAsync(string taskId, string effectId,
        TaskEffectCorrectionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(effectId, nameof(effectId));
        if (request is null || string.IsNullOrWhiteSpace(request.CorrectionNote))
        {
            throw V10Guard.Validation("task-effects.correction_invalid", "F-PLAT",
                "Correcting a failed effect item requires a correction note.");
        }

        StoredEntry? stored = null;
        var updated = await MutateOwnedAsync(taskId.Trim(), ctx, current =>
        {
            var entry = FindEntry(current, effectId.Trim());
            if (!string.Equals(entry.State, "failed", StringComparison.Ordinal) || !entry.AvailableForCorrection)
            {
                throw V10Guard.Conflict("task-effects.not_failed", "F-PLAT",
                    "Only a failed effect item remains available for correction.", ctx.TraceId);
            }

            var item = string.IsNullOrWhiteSpace(request.Item) ? entry.OriginalItem : request.Item.Trim();
            var destination = request.Destination is null ? entry.Destination
                : string.IsNullOrWhiteSpace(request.Destination) ? null : request.Destination.Trim();
            var scheduledFor = request.ScheduledFor is null ? entry.ScheduledFor
                : string.IsNullOrWhiteSpace(request.ScheduledFor) ? null : request.ScheduledFor.Trim();
            var recipients = request.Recipients is null
                ? entry.Recipients.ToArray()
                : NormalizeRecipients(request.Recipients);
            ValidateKindDetails(entry.Kind, destination, scheduledFor, recipients);
            stored = entry;
            entry.OriginalItem = item;
            entry.CurrentItem = item;
            entry.Destination = destination;
            entry.ScheduledFor = scheduledFor;
            entry.Recipients = recipients.ToList();
            entry.State = "awaiting-action";
            entry.ReconciliationState = null;
            entry.FailureReason = null;
            entry.ReceiptId = null;
            entry.CanUndo = false;
            entry.UndoAction = null;
            entry.AvailableForCorrection = false;
            entry.CanRetry = false;
            entry.CorrectionNote = request.CorrectionNote.Trim();
            entry.Attempt = checked(entry.Attempt + 1);
            entry.Message = $"Failed item corrected ({entry.CorrectionNote}) and returned to awaiting action as attempt {entry.Attempt}; completed items were not repeated.";
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            current.Message = entry.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("task_effects.effect_corrected", ctx, updated, stored!.EffectId, ct).ConfigureAwait(false);
        return ToEntryView(updated.TaskId, stored!);
    }

    private static void RequireOwningService(StoredEntry entry, string owningService)
    {
        if (!string.Equals(entry.OwningService, owningService.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("task-effects.owning_service_mismatch", "F-PLAT",
                "Only the effect item's owning service can report its outcome.");
        }
    }

    private static void ValidateKindDetails(string kind, string? destination, string? scheduledFor,
        string[] recipients)
    {
        if (kind == "move" && string.IsNullOrWhiteSpace(destination))
        {
            throw V10Guard.Validation("task-effects.destination_required", "F-PLAT",
                "A move effect item requires a destination.");
        }

        if (kind == "event-update" && string.IsNullOrWhiteSpace(scheduledFor))
        {
            throw V10Guard.Validation("task-effects.scheduled_for_required", "F-PLAT",
                "An event update effect item requires the scheduled date, time or timezone detail.");
        }

        if (kind == "authorised-send" && recipients.Length == 0)
        {
            throw V10Guard.Validation("task-effects.recipients_required", "F-PLAT",
                "An authorised send effect item requires at least one recipient.");
        }
    }

    private static string NormalizeKind(string? kind)
    {
        var value = kind?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!Kinds.Contains(value, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("task-effects.kind_invalid", "F-PLAT",
                "Effect item kind must be move, event-update or authorised-send.");
        }

        return value;
    }

    private static string[] NormalizeRecipients(IReadOnlyList<string>? recipients)
    {
        if (recipients is null || recipients.Count == 0) return [];
        if (recipients.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("task-effects.recipients_required", "F-PLAT",
                "Authorised send recipients must be non-empty.");
        }

        return recipients.Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static StoredEntry FindEntry(StoredTask current, string effectId) =>
        current.Items.FirstOrDefault(item => string.Equals(item.EffectId, effectId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("task-effects.entry_not_found", "F-PLAT",
            "The effect activity entry does not exist for this task.");

    private static TaskEffectEntryView ToEntryView(string taskId, StoredEntry entry) =>
        new(
            taskId,
            entry.EffectId,
            entry.Kind,
            entry.Description,
            entry.OwningService,
            entry.OriginalItem,
            entry.CurrentItem,
            entry.Destination,
            entry.ScheduledFor,
            entry.Recipients.ToArray(),
            entry.State,
            entry.ReceiptId,
            entry.CanUndo,
            entry.UndoAction,
            entry.ReconciliationState,
            entry.FailureReason,
            entry.AvailableForCorrection,
            entry.CanRetry,
            entry.Attempt,
            entry.CorrectionNote,
            entry.Message,
            entry.UpdatedAt);

    private static TaskEffectActivityView ToActivityView(StoredTask current)
    {
        var items = current.Items.Select(entry => ToEntryView(current.TaskId, entry)).ToArray();
        return new(
            current.TaskId,
            current.PrincipalId,
            items,
            items.Where(item => item.State == "awaiting-action").Select(item => item.EffectId).ToArray(),
            items.Where(item => item.State == "completed").Select(item => item.EffectId).ToArray(),
            items.Where(item => item.State == "failed").Select(item => item.EffectId).ToArray(),
            items.Where(item => item.State is "reconciliation-in-progress" or "ready-for-retry")
                .Select(item => item.EffectId).ToArray(),
            current.Message,
            current.UpdatedAt);
    }

    private async Task<StoredTask> ReadOwnedAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var task = await _state.ReadAsync(persisted =>
            persisted.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (task is null || !string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("task-effects.not_found", "F-PLAT",
                "The task effect activity list does not exist for this principal.");
        }

        return task;
    }

    private async Task<StoredTask> MutateOwnedAsync(string taskId, RequestContext ctx,
        Func<StoredTask, StoredTask> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Tasks.TryGetValue(taskId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("task-effects.not_found", "F-PLAT",
                        "The task effect activity list does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Tasks[taskId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredTask task, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(task.TaskId, task.PrincipalId, "task.effects"),
                task.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class TaskEffectStore
    {
        public Dictionary<string, StoredTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public List<StoredEntry> Items { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class StoredEntry
    {
        public string EffectId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string OwningService { get; set; } = string.Empty;
        public string OriginalItem { get; set; } = string.Empty;
        public string CurrentItem { get; set; } = string.Empty;
        public string? Destination { get; set; }
        public string? ScheduledFor { get; set; }
        public List<string> Recipients { get; set; } = [];
        public string State { get; set; } = "awaiting-action";
        public string? ReceiptId { get; set; }
        public bool CanUndo { get; set; }
        public string? UndoAction { get; set; }
        public string? ReconciliationState { get; set; }
        public string? FailureReason { get; set; }
        public bool AvailableForCorrection { get; set; }
        public bool CanRetry { get; set; }
        public int Attempt { get; set; } = 1;
        public string? CorrectionNote { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
