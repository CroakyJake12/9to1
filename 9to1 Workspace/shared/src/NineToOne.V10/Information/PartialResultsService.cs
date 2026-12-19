using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Partial multi-document task results with per-item owner, saved
/// revision and actual state. Retry continues only failed/uncommitted items
/// after unknown receipts are reconciled; source changes after a proposal
/// draft produce a conflict or revised proposal; generated/exported outputs
/// keep their native metadata and labels; stopped tasks preserve all work.</summary>
public sealed class PartialResultsService : IPartialResultsService
{
    private static readonly string[] ItemStates = ["completed", "failed", "uncommitted", "stopped"];
    private static readonly string[] OwningOutcomes = ["committed", "not-committed", "failed"];

    private readonly JsonState<PartialResultsStore> _state;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PartialResultsService(string rootDirectory, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<PartialResultsStore>(rootDirectory, "info.partial-results");
        _operations = operations;
        _audit = audit;
    }

    public async Task<PartialTaskView> StartTaskAsync(PartialTaskRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        V10Guard.NotNull(request.Sources, nameof(request.Sources));
        var task = new StoredTask
        {
            TaskId = request.TaskId,
            PrincipalId = ctx.Principal.PrincipalId,
            Objective = request.Objective,
            Sources = request.Sources.Select(item => item.WithoutRevision()).ToList(),
            State = "active",
            Stopped = false,
            DraftContent = request.DraftContent,
            History = ["task-started"],
            ConfirmedEffects = (request.ConfirmedEffects ?? []).Distinct(StringComparer.Ordinal).ToList(),
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Tasks.ContainsKey(task.TaskId))
                {
                    throw V10Guard.Conflict("partial.task_exists", "F-INFO",
                        "A partial-results task with this identity already exists.", ctx.TraceId);
                }

                state.Tasks[task.TaskId] = task;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("partial.task_started", ctx, task.TaskId, "active", ct).ConfigureAwait(false);
        return ToView(task);
    }

    public async Task<PartialResultItemView> RecordItemAsync(string taskId, PartialResultItemInput input,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.ItemId, nameof(input.ItemId));
        V10Guard.Required(input.Owner.ResourceId, nameof(input.Owner.ResourceId));
        V10Guard.Required(input.SavedRevision, nameof(input.SavedRevision));
        V10Guard.Required(input.State, nameof(input.State));
        if (!ItemStates.Contains(input.State, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("partial.item_state_invalid", "F-INFO",
                "An item result state must be completed, failed, uncommitted or stopped.");
        }

        if (input.IsExport && string.IsNullOrWhiteSpace(input.ExportLabel))
        {
            throw V10Guard.Validation("partial.export_label_required", "F-INFO",
                "An exported image or document must remain labelled as an export.");
        }

        var item = new StoredItem
        {
            ItemId = input.ItemId,
            Owner = input.Owner.WithoutRevision(),
            SavedRevision = input.SavedRevision,
            State = input.State,
            Detail = input.Detail,
            ResultContent = input.ResultContent,
            Available = input.State == "completed",
            OperationId = input.OperationId,
            NativeObjects = (input.NativeObjects ?? []).ToArray(),
            Assets = (input.Assets ?? []).ToArray(),
            SourceReferences = (input.SourceReferences ?? []).Select(source => source.WithoutRevision()).ToArray(),
            IsExport = input.IsExport,
            ExportLabel = input.IsExport ? input.ExportLabel!.Trim() : null,
            OutputLabel = input.IsExport ? input.ExportLabel!.Trim() : "Native generated content",
            ProposalState = "none",
            At = DateTimeOffset.UtcNow
        };
        await UpdateTaskAsync(taskId, ctx, task =>
        {
            if (task.Stopped)
            {
                throw V10Guard.Conflict("partial.task_stopped", "F-INFO",
                    "A stopped task preserves its outputs and cannot record new results.", ctx.TraceId);
            }

            if (task.Items.ContainsKey(item.ItemId))
            {
                throw V10Guard.Conflict("partial.item_exists", "F-INFO",
                    "A partial result item with this identity already exists.", ctx.TraceId);
            }

            task.Items[item.ItemId] = item;
            task.History.Add($"item:{item.ItemId}:{item.State}");
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        await AuditAsync("partial.item_recorded", ctx, taskId + "/" + item.ItemId, item.State, ct).ConfigureAwait(false);
        return ToItemView(item);
    }

    public async Task<PartialTaskView> InspectTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        return await ReadOwnedTaskAsync(taskId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<PartialRetryResult> RetryAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var state = await _state.ReadAsync(persisted =>
            persisted.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("partial.task_not_found", "F-INFO", "The partial-results task does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("partial.permission_denied", "F-INFO",
                "The partial-results task belongs to another principal.", ctx.TraceId);
        }

        if (state.Stopped)
        {
            throw V10Guard.Conflict("partial.task_stopped", "F-INFO",
                "A stopped task preserves its results and cannot retry.", ctx.TraceId);
        }

        var retried = new List<string>();
        var retained = new List<string>();
        var uncertain = new List<string>();
        var decisions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in state.Items.Values.OrderBy(entry => entry.ItemId, StringComparer.Ordinal).ToArray())
        {
            if (item.State == "completed")
            {
                retained.Add(item.ItemId);
                continue;
            }

            if (item.State is not ("failed" or "uncommitted"))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.OperationId))
            {
                var receipt = await _operations.GetReceiptAsync(item.OperationId, ctx, ct).ConfigureAwait(false);
                if (receipt is null || receipt.State is OperationState.Unknown or OperationState.Pending)
                {
                    uncertain.Add(item.ItemId);
                    decisions[item.ItemId] = "uncertain";
                    continue;
                }

                if (receipt.State == OperationState.Committed)
                {
                    retained.Add(item.ItemId);
                    decisions[item.ItemId] = "completed-receipt";
                    continue;
                }
            }

            retried.Add(item.ItemId);
            decisions[item.ItemId] = "retrying";
        }

        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (task.Stopped)
            {
                throw V10Guard.Conflict("partial.task_stopped", "F-INFO",
                    "A stopped task preserves its results and cannot retry.", ctx.TraceId);
            }

            foreach (var pair in decisions)
            {
                if (!task.Items.TryGetValue(pair.Key, out var item))
                {
                    continue;
                }

                if (pair.Value == "completed-receipt")
                {
                    item.State = "completed";
                    item.Available = true;
                    item.OperationId = null;
                    item.Detail = "Earlier commit confirmed by owning-service receipt.";
                }
                else if (pair.Value == "uncertain")
                {
                    item.State = "uncommitted";
                    item.Available = false;
                    item.Detail = "Unknown earlier receipt blocks retry until reconciled.";
                }
                else
                {
                    item.State = "retrying";
                    item.Available = false;
                    item.Detail = "Retry scheduled after reconciling receipts.";
                }

                item.At = DateTimeOffset.UtcNow;
            }

            task.History.Add("retry:" + string.Join(',', retried));
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        var result = new PartialRetryResult(
            taskId,
            retried,
            retained,
            uncertain,
            uncertain.Count > 0,
            updated.Results,
            uncertain.Count > 0
                ? "Unknown earlier receipts remain blocked until reconciled; only failed/uncommitted work is retried and completed edits remain available."
                : "Only failed/uncommitted work was retried; completed edits remain available and confirmed receipts were not retried.",
            DateTimeOffset.UtcNow);
        await AuditAsync("partial.retried", ctx, taskId, "retried:" + retried.Count, ct).ConfigureAwait(false);
        return result;
    }

    public async Task<PartialReconcileResult> ReconcileReceiptAsync(string taskId, string itemId, string owningOutcome,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(itemId, nameof(itemId));
        V10Guard.Required(owningOutcome, nameof(owningOutcome));
        if (!OwningOutcomes.Contains(owningOutcome, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("partial.owning_outcome_invalid", "F-INFO",
                "An owning-service reconciliation outcome must be committed, not-committed or failed.");
        }

        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (!task.Items.TryGetValue(itemId, out var item))
            {
                throw V10Guard.NotFound("partial.item_not_found", "F-INFO", "The partial result item does not exist.");
            }

            if (item.State is not ("failed" or "uncommitted" or "retrying"))
            {
                throw V10Guard.Conflict("partial.item_not_reconcilable", "F-INFO",
                    "Only failed, uncommitted or retrying work can reconcile an uncertain receipt.", ctx.TraceId);
            }

            if (string.IsNullOrWhiteSpace(item.OperationId))
            {
                throw V10Guard.Validation("partial.no_pending_receipt", "F-INFO",
                    "The item has no pending earlier receipt to reconcile.");
            }

            item.State = owningOutcome switch
            {
                "committed" => "completed",
                "not-committed" => "uncommitted",
                _ => "failed"
            };
            item.Available = item.State == "completed";
            item.OperationId = null;
            item.Detail = owningOutcome switch
            {
                "committed" => "Owning service confirmed the earlier commit; it will not be retried.",
                "not-committed" => "Owning service confirmed the earlier work was not committed.",
                _ => "Owning service confirmed the earlier work failed."
            };
            task.History.Add($"reconcile:{itemId}:{owningOutcome}");
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        var view = updated.Results.Single(item => item.ItemId == itemId);
        await AuditAsync("partial.receipt_reconciled", ctx, taskId + "/" + itemId, owningOutcome, ct).ConfigureAwait(false);
        return new PartialReconcileResult(taskId, itemId, owningOutcome, view.State, Confirmed: true, updated,
            DateTimeOffset.UtcNow);
    }

    public async Task<PartialProposalResult> DraftProposalAsync(string taskId, string itemId, string content,
        string expectedSourceRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(itemId, nameof(itemId));
        V10Guard.NotNull(content, nameof(content));
        V10Guard.Required(expectedSourceRevision, nameof(expectedSourceRevision));
        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (!task.Items.TryGetValue(itemId, out var item))
            {
                throw V10Guard.NotFound("partial.item_not_found", "F-INFO", "The partial result item does not exist.");
            }

            if (item.State == "completed")
            {
                throw V10Guard.Conflict("partial.item_completed", "F-INFO",
                    "Completed work cannot receive a new proposal draft.", ctx.TraceId);
            }

            item.ProposalContent = content;
            item.ProposalBaseRevision = expectedSourceRevision;
            item.ProposalState = "draft";
            item.AppliedContent = null;
            item.At = DateTimeOffset.UtcNow;
            task.History.Add($"proposal-draft:{itemId}");
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        var view = updated.Results.Single(item => item.ItemId == itemId);
        return new PartialProposalResult(taskId, itemId, "drafted", Applied: false, SourceChanged: false, null, view,
            "Proposal drafted against the expected source revision; it has not been applied.", DateTimeOffset.UtcNow);
    }

    public async Task<PartialProposalResult> ApplyProposalAsync(string taskId, string itemId,
        string currentSourceRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(itemId, nameof(itemId));
        V10Guard.Required(currentSourceRevision, nameof(currentSourceRevision));
        var conflict = false;
        string? appliedContent = null;
        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (!task.Items.TryGetValue(itemId, out var item))
            {
                throw V10Guard.NotFound("partial.item_not_found", "F-INFO", "The partial result item does not exist.");
            }

            if (item.ProposalContent is null || item.ProposalBaseRevision is null || item.ProposalState is "none")
            {
                throw V10Guard.Validation("partial.proposal_missing", "F-INFO",
                    "Applying a proposal requires a drafted proposal for this item.");
            }

            if (!string.Equals(currentSourceRevision, item.ProposalBaseRevision, StringComparison.Ordinal))
            {
                item.ProposalState = "conflict";
                conflict = true;
                item.At = DateTimeOffset.UtcNow;
                task.History.Add($"proposal-conflict:{itemId}");
                task.At = DateTimeOffset.UtcNow;
                return true;
            }

            appliedContent = item.ProposalContent;
            item.AppliedContent = item.ProposalContent;
            item.ResultContent = item.ProposalContent;
            item.State = "completed";
            item.Available = true;
            item.ProposalState = "applied";
            item.Detail = "Proposal applied to the current source revision.";
            item.At = DateTimeOffset.UtcNow;
            task.History.Add($"proposal-applied:{itemId}");
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        var view = updated.Results.Single(item => item.ItemId == itemId);
        await AuditAsync("partial.proposal_applied", ctx, taskId + "/" + itemId,
            conflict ? "conflict" : "applied", ct).ConfigureAwait(false);
        return new PartialProposalResult(
            taskId,
            itemId,
            conflict ? "conflict" : "applied",
            Applied: !conflict,
            SourceChanged: conflict,
            appliedContent,
            view,
            conflict
                ? "Source changed after the proposal was drafted; conflict recorded without silent overwrite. Revise the proposal against the current source revision."
                : "Proposal applied to the matching current source revision.",
            DateTimeOffset.UtcNow);
    }

    public async Task<PartialProposalResult> ReviseProposalAsync(string taskId, string itemId, string content,
        string expectedSourceRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(itemId, nameof(itemId));
        V10Guard.NotNull(content, nameof(content));
        V10Guard.Required(expectedSourceRevision, nameof(expectedSourceRevision));
        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (!task.Items.TryGetValue(itemId, out var item))
            {
                throw V10Guard.NotFound("partial.item_not_found", "F-INFO", "The partial result item does not exist.");
            }

            if (item.ProposalContent is null || item.ProposalState is "none" or "applied")
            {
                throw V10Guard.Validation("partial.proposal_missing", "F-INFO",
                    "Revising a proposal requires a drafted or conflicted proposal.");
            }

            item.ProposalContent = content;
            item.ProposalBaseRevision = expectedSourceRevision;
            item.ProposalState = "draft";
            item.AppliedContent = null;
            item.At = DateTimeOffset.UtcNow;
            task.History.Add($"proposal-revised:{itemId}");
            task.At = DateTimeOffset.UtcNow;
            return true;
        }, ct).ConfigureAwait(false);
        var view = updated.Results.Single(item => item.ItemId == itemId);
        return new PartialProposalResult(taskId, itemId, "revised", Applied: false, SourceChanged: false, null, view,
            "Proposal revised against the current source revision; apply requires an explicit matching revision.", DateTimeOffset.UtcNow);
    }

    public async Task<PartialTaskView> StopTaskAsync(string taskId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var updated = await MutateTaskAsync(taskId, ctx, task =>
        {
            if (!task.Stopped)
            {
                task.Stopped = true;
                task.State = "stopped";
                task.History.Add("task-stopped");
                task.At = DateTimeOffset.UtcNow;
            }

            return true;
        }, ct).ConfigureAwait(false);
        await AuditAsync("partial.task_stopped", ctx, taskId, "stopped", ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<PartialTaskView> ReadOwnedTaskAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var task = await _state.ReadAsync(persisted =>
            persisted.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (task is null)
        {
            throw V10Guard.NotFound("partial.task_not_found", "F-INFO", "The partial-results task does not exist.");
        }

        if (!string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("partial.permission_denied", "F-INFO",
                "The partial-results task belongs to another principal.", ctx.TraceId);
        }

        return ToView(task);
    }

    private async Task UpdateTaskAsync(string taskId, RequestContext ctx, Func<StoredTask, bool> update,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (!persisted.Tasks.TryGetValue(taskId, out var task))
                {
                    throw V10Guard.NotFound("partial.task_not_found", "F-INFO", "The partial-results task does not exist.");
                }

                if (!string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("partial.permission_denied", "F-INFO",
                        "The partial-results task belongs to another principal.", ctx.TraceId);
                }

                _ = update(task);
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PartialTaskView> MutateTaskAsync(string taskId, RequestContext ctx,
        Func<StoredTask, bool> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Tasks.TryGetValue(taskId, out var task))
                {
                    throw V10Guard.NotFound("partial.task_not_found", "F-INFO", "The partial-results task does not exist.");
                }

                if (!string.Equals(task.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("partial.permission_denied", "F-INFO",
                        "The partial-results task belongs to another principal.", ctx.TraceId);
                }

                _ = update(task);
                return ToView(task);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PartialTaskView ToView(StoredTask task) =>
        new(
            task.TaskId,
            task.PrincipalId,
            task.Objective,
            task.Sources.ToArray(),
            task.State,
            task.Stopped,
            task.DraftContent,
            task.History.ToArray(),
            task.ConfirmedEffects.ToArray(),
            task.Items.Values.OrderBy(item => item.ItemId, StringComparer.Ordinal).Select(ToItemView).ToArray(),
            task.At);

    private static PartialResultItemView ToItemView(StoredItem item) =>
        new(
            item.ItemId,
            item.Owner,
            item.SavedRevision,
            item.State,
            item.Detail,
            item.ResultContent,
            item.Available,
            item.OperationId,
            item.NativeObjects,
            item.Assets,
            item.SourceReferences,
            item.IsExport,
            item.ExportLabel,
            item.OutputLabel,
            item.ProposalContent,
            item.ProposalBaseRevision,
            item.ProposalState,
            item.AppliedContent,
            item.At);

    private async Task AuditAsync(string action, RequestContext ctx, string targetId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(targetId, ctx.Principal.PrincipalId, "partial.task"), ctx.Principal.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class PartialResultsStore
    {
        public Dictionary<string, StoredTask> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTask
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public List<ResourceRef> Sources { get; set; } = [];
        public string State { get; set; } = "active";
        public bool Stopped { get; set; }
        public string? DraftContent { get; set; }
        public List<string> History { get; set; } = [];
        public List<string> ConfirmedEffects { get; set; } = [];
        public Dictionary<string, StoredItem> Items { get; set; } = new(StringComparer.Ordinal);
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredItem
    {
        public string ItemId { get; set; } = string.Empty;
        public ResourceRef Owner { get; set; } = new("", "", "");
        public string SavedRevision { get; set; } = string.Empty;
        public string State { get; set; } = "uncommitted";
        public string? Detail { get; set; }
        public string? ResultContent { get; set; }
        public bool Available { get; set; }
        public string? OperationId { get; set; }
        public IReadOnlyList<string> NativeObjects { get; set; } = [];
        public IReadOnlyList<string> Assets { get; set; } = [];
        public IReadOnlyList<ResourceRef> SourceReferences { get; set; } = [];
        public bool IsExport { get; set; }
        public string? ExportLabel { get; set; }
        public string OutputLabel { get; set; } = "Native generated content";
        public string? ProposalContent { get; set; }
        public string? ProposalBaseRevision { get; set; }
        public string ProposalState { get; set; } = "none";
        public string? AppliedContent { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
