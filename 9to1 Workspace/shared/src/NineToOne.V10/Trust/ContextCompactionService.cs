using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Context compaction settings, strategy draft/save boundary,
/// active context/candidate evidence and retained independent records. Saving
/// changes future policy while the current cycle keeps its captured strategy.
/// Corrections invalidate affected future context and missing/stale audit
/// receipts never present a completed boundary switch.</summary>
public sealed class ContextCompactionService : IContextCompactionService
{
    private readonly JsonState<ContextCompactionStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private static readonly string[] Strategies = ["Cumulative", "Summary", "Disabled"];

    public ContextCompactionService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ContextCompactionStore>(rootDirectory, "trust.context-compaction");
        _audit = audit;
    }

    public async Task<ContextCompactionView> CreateAsync(ContextCompactionCreateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        var currentCycle = NormalizeStrategy(request.CurrentCycleStrategy);
        var futurePolicy = request.FuturePolicyStrategy is null
            ? currentCycle
            : NormalizeStrategy(request.FuturePolicyStrategy);
        var now = DateTimeOffset.UtcNow;
        var stored = new StoredCompactionSettings
        {
            PrincipalId = ctx.Principal.PrincipalId,
            ConversationId = request.ConversationId,
            CurrentCycleStrategy = currentCycle,
            FuturePolicyStrategy = futurePolicy,
            DraftStrategy = futurePolicy,
            PolicyRevision = "policy-r1",
            ActiveContextRevision = string.IsNullOrWhiteSpace(request.ActiveContextRevision)
                ? ""
                : request.ActiveContextRevision.Trim(),
            CandidateRevision = string.IsNullOrWhiteSpace(request.CandidateRevision)
                ? ""
                : request.CandidateRevision.Trim(),
            CandidateState = string.IsNullOrWhiteSpace(request.CandidateState)
                ? "none"
                : request.CandidateState.Trim(),
            SourceCut = string.IsNullOrWhiteSpace(request.SourceCut)
                ? ""
                : request.SourceCut.Trim(),
            AuditReceipt = string.IsNullOrWhiteSpace(request.AuditReceipt)
                ? null
                : request.AuditReceipt.Trim(),
            AuditStale = request.AuditStale,
            FutureContextInvalidated = false,
            CorrectionReason = null,
            Message = $"{futurePolicy} is saved for the next response.",
            At = now
        };
        var key = Key(stored.PrincipalId, stored.ConversationId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Settings.ContainsKey(key))
                {
                    throw V10Guard.Conflict("compaction.exists", "F-TRUST",
                        "Context compaction settings already exist for this conversation.", ctx.TraceId);
                }

                persisted.Settings[key] = stored.Snapshot();
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("compaction.created", ctx, stored, stored.PolicyRevision, ct).ConfigureAwait(false);
        return ToView(stored);
    }

    public async Task<ContextCompactionView> OpenAsync(string conversationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        var current = await ReadOwnedAsync(conversationId, ctx, ct).ConfigureAwait(false);
        return ToView(current);
    }

    public Task<ContextCompactionView> SelectStrategyAsync(string conversationId, string strategy,
        RequestContext ctx, CancellationToken ct = default) => SelectAsync(conversationId, strategy, null, ctx, ct);

    public Task<ContextCompactionView> SelectObservedStrategyAsync(ContextCompactionView displayed, string strategy,
        RequestContext ctx, CancellationToken ct = default) =>
        SelectAsync(displayed.Header.CurrentConversationId, strategy, displayed, ctx, ct);

    private async Task<ContextCompactionView> SelectAsync(string conversationId, string strategy,
        ContextCompactionView? displayed, RequestContext ctx, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        var selected = NormalizeStrategy(strategy);
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            DemandSameObservation(current, displayed, ctx);
            current.DraftStrategy = selected;
            current.Message = selected == current.FuturePolicyStrategy
                ? $"{selected} is already saved for the next response."
                : $"You selected {selected}. Save to use it for the next response.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("compaction.strategy_drafted", ctx, updated, updated.DraftStrategy, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public Task<ContextCompactionView> SaveForNextResponseAsync(string conversationId,
        RequestContext ctx, CancellationToken ct = default) => SaveAsync(conversationId, null, ctx, ct);

    public Task<ContextCompactionView> SaveObservedStrategyAsync(ContextCompactionView displayed,
        RequestContext ctx, CancellationToken ct = default) =>
        SaveAsync(displayed.Header.CurrentConversationId, displayed, ctx, ct);

    private static void DemandSameObservation(StoredCompactionSettings current, ContextCompactionView? displayed,
        RequestContext ctx)
    {
        if (displayed is null) return;
        if (current.PrincipalId != ctx.Principal.PrincipalId || current.ConversationId != displayed.Header.CurrentConversationId ||
            current.At != displayed.At || current.PolicyRevision != displayed.Header.PolicyRevision ||
            current.DraftStrategy != displayed.DraftStrategy || current.FuturePolicyStrategy != displayed.FuturePolicyStrategy ||
            current.CurrentCycleStrategy != displayed.CurrentCycleStrategy ||
            current.FutureContextInvalidated != displayed.FutureContextInvalidated)
            throw V10Guard.Conflict("compaction.changed", "F-TRUST",
                "The strategy changed in another view. Review the current choices before saving.", ctx.TraceId);
    }

    private async Task<ContextCompactionView> SaveAsync(string conversationId, ContextCompactionView? displayed,
        RequestContext ctx, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            DemandSameObservation(current, displayed, ctx);
            if (current.FutureContextInvalidated)
            {
                throw V10Guard.Conflict("compaction.future_context_invalidated", "F-TRUST",
                    "A correction invalidated affected future context; review the correction before saving a strategy for the next response.",
                    ctx.TraceId);
            }

            if (string.Equals(current.DraftStrategy, current.FuturePolicyStrategy, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("compaction.no_pending_strategy_change", "F-TRUST",
                    "Save for next response is disabled because there is no pending strategy change.", ctx.TraceId);
            }

            current.FuturePolicyStrategy = current.DraftStrategy;
            current.PolicyRevision = NextPolicyRevision(current.PolicyRevision);
            current.Message = $"Saved {current.FuturePolicyStrategy} for the next response. Any response in progress keeps its original strategy.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("compaction.strategy_saved", ctx, updated, updated.PolicyRevision, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ContextCompactionView> RecordCorrectionAsync(string conversationId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        V10Guard.Required(reason, nameof(reason));
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            current.FutureContextInvalidated = true;
            current.CorrectionReason = reason.Trim();
            current.CandidateState = "stale-correction";
            current.Message = "A correction invalidated affected future context; the candidate is stale until the affected assumptions and future context are reviewed.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("compaction.correction_invalidated_future_context", ctx, updated, "stale-correction", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<ContextCompactionView> RecordAuditAsync(string conversationId, string auditReceipt,
        bool stale, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        V10Guard.Required(auditReceipt, nameof(auditReceipt));
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            current.AuditReceipt = auditReceipt.Trim();
            current.AuditStale = stale;
            current.Message = stale
                ? "A stale audit receipt was recorded; the boundary switch is not completed until a current audit receipt is available."
                : "The audit receipt was recorded for this candidate boundary.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("compaction.audit_recorded", ctx, updated, stale ? "stale" : "current", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    private static string NormalizeStrategy(string? strategy)
    {
        var match = Strategies.FirstOrDefault(item =>
            string.Equals(item, strategy?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("compaction.strategy_invalid", "F-TRUST",
                "Compaction strategy must be Cumulative, Summary or Disabled.");
        }

        return match;
    }

    private static string NextPolicyRevision(string current)
    {
        const string prefix = "policy-r";
        if (current.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(current[prefix.Length..], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return prefix + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return current + "-next";
    }

    private static string Key(string principalId, string conversationId) =>
        principalId + "|" + conversationId;

    // Earlier Settings visits created the same four placeholder labels even
    // for an empty conversation. Preserve the record but never present that
    // exact unaudited tuple as evidence of a replacement.
    private static bool IsInitialDisplay(StoredCompactionSettings current) =>
        current.ActiveContextRevision == "context-r1" && current.CandidateRevision == "candidate-r1" &&
        current.CandidateState == "ready" && current.SourceCut == "cut-1" &&
        string.IsNullOrWhiteSpace(current.AuditReceipt) && !current.AuditStale && !current.FutureContextInvalidated;

    private static void ClearInitialDisplay(StoredCompactionSettings current)
    {
        current.ActiveContextRevision = current.CandidateRevision = current.SourceCut = "";
        current.CandidateState = "none";
    }

    private static string CandidateStatusExplanation(StoredCompactionSettings current)
    {
        if (current.FutureContextInvalidated)
        {
            return "A correction invalidated affected future context; the candidate is stale until the correction and affected assumptions are reviewed.";
        }

        if (current.AuditStale)
        {
            return "The audit receipt is stale or missing; the boundary switch is not completed until a current audit receipt is recorded.";
        }

        if (current.CandidateState == "none")
            return "No replacement context has been proposed. The original messages remain available.";
        if (string.IsNullOrWhiteSpace(current.AuditReceipt))
            return "No audit receipt was recorded. The original context is still in use.";

        if (!string.Equals(current.CandidateState, "ready", StringComparison.Ordinal))
        {
            return $"The candidate state is {current.CandidateState}; the captured cycle strategy remains {current.CurrentCycleStrategy} until the boundary is reviewed.";
        }

        return "The candidate and source cut are current with a recorded audit receipt; no stale or missing audit is reported.";
    }

    private static bool BoundarySwitchCompleted(StoredCompactionSettings current) =>
        !current.FutureContextInvalidated &&
        !current.AuditStale &&
        !string.IsNullOrWhiteSpace(current.AuditReceipt) &&
        string.Equals(current.CandidateState, "ready", StringComparison.Ordinal);

    private static ContextCompactionView ToView(StoredCompactionSettings current)
    {
        if (IsInitialDisplay(current))
        {
            current = current.Snapshot();
            ClearInitialDisplay(current);
            current.Message = current.DraftStrategy == current.FuturePolicyStrategy
                ? $"{current.FuturePolicyStrategy} is saved for the next response."
                : $"The draft choice is {current.DraftStrategy}. Save to use it for the next response.";
        }
        var strategies = new[]
        {
            new CompactionStrategyOption(
                "Cumulative",
                "Keeps goals and decisions. Before replacing context, Chat asks the same model to review the candidate without tools.",
                IsDefault: true,
                DefaultLabel: "Default",
                SelectedDraft: string.Equals(current.DraftStrategy, "Cumulative", StringComparison.Ordinal),
                AccentOutline: string.Equals(current.DraftStrategy, "Cumulative", StringComparison.Ordinal),
                TintedBackground: string.Equals(current.DraftStrategy, "Cumulative", StringComparison.Ordinal),
                RadioPosition: "left",
                TextPosition: "right",
                NameStyle: "bold"),
            new CompactionStrategyOption(
                "Summary",
                "Summarises earlier steps when the response needs more room. Keeps the original messages.",
                IsDefault: false,
                DefaultLabel: null,
                SelectedDraft: string.Equals(current.DraftStrategy, "Summary", StringComparison.Ordinal),
                AccentOutline: string.Equals(current.DraftStrategy, "Summary", StringComparison.Ordinal),
                TintedBackground: string.Equals(current.DraftStrategy, "Summary", StringComparison.Ordinal),
                RadioPosition: "left",
                TextPosition: "right",
                NameStyle: "bold"),
            new CompactionStrategyOption(
                "Disabled",
                "Keeps the captured context. Chat stops if the next request cannot fit without compaction.",
                IsDefault: false,
                DefaultLabel: null,
                SelectedDraft: string.Equals(current.DraftStrategy, "Disabled", StringComparison.Ordinal),
                AccentOutline: string.Equals(current.DraftStrategy, "Disabled", StringComparison.Ordinal),
                TintedBackground: string.Equals(current.DraftStrategy, "Disabled", StringComparison.Ordinal),
                RadioPosition: "left",
                TextPosition: "right",
                NameStyle: "bold")
        };
        var pendingChange = !string.Equals(current.DraftStrategy, current.FuturePolicyStrategy, StringComparison.Ordinal);
        var saveAvailable = pendingChange && !current.FutureContextInvalidated;
        var header = new ContextCompactionHeader(
            "Context compaction",
            current.ConversationId,
            current.PolicyRevision,
            $"Current conversation: {current.ConversationId} · Policy revision: {current.PolicyRevision}",
            "beneath-title");
        var strategy = new CompactionStrategySection(
            "strategy",
            "Strategy",
            strategies,
            new AssumptionActionView("save-for-next-response", "Save for next response", "check",
                saveAvailable, false),
            "beneath-choices");
        var activeRows = new[]
        {
            new ContextCompactionRow("Next response", current.FuturePolicyStrategy),
            new ContextCompactionRow("Current cycle strategy", string.IsNullOrEmpty(current.ActiveContextRevision)
                ? "No cycle recorded" : current.CurrentCycleStrategy),
            new ContextCompactionRow("Active context revision", string.IsNullOrEmpty(current.ActiveContextRevision)
                ? "None" : current.ActiveContextRevision),
            new ContextCompactionRow("Candidate revision", string.IsNullOrEmpty(current.CandidateRevision)
                ? "None" : current.CandidateRevision),
            new ContextCompactionRow("Candidate state", current.CandidateState == "none" ? "None" : current.CandidateState),
            new ContextCompactionRow("Source cut", string.IsNullOrEmpty(current.SourceCut) ? "None" : current.SourceCut),
            new ContextCompactionRow("Audit receipt", string.IsNullOrWhiteSpace(current.AuditReceipt) ? "Missing" : current.AuditReceipt)
        };
        var groups = new[]
        {
            new CompactionRetainedRecordGroup("goals", "goals", true, "check"),
            new CompactionRetainedRecordGroup("versioned-plans", "versioned plans", true, "check"),
            new CompactionRetainedRecordGroup("action-log-receipts", "Action Log receipts", true, "check"),
            new CompactionRetainedRecordGroup("assumptions-corrections", "assumptions/corrections", true, "check"),
            new CompactionRetainedRecordGroup("saved-outputs-sources", "saved outputs/sources", true, "check"),
            new CompactionRetainedRecordGroup("checkpoints", "checkpoints", true, "check"),
            new CompactionRetainedRecordGroup("pending-approvals", "pending approvals", true, "check")
        };
        var retainedActions = new[]
        {
            new AssumptionActionView("open-retained-work", "Open retained work", "folder", true, false),
            new AssumptionActionView("review-assumptions", "Review assumptions", "book", true, true)
        };
        var retained = new CompactionRetentionPanel(
            "retained-records",
            "Records retained in every strategy",
            groups,
            retainedActions);
        var note = new CompactionBoundaryNote(
            "compaction-boundary-note",
            "shield-check",
            "Compaction changes model-facing context without removing independent records or permissions.",
            "beneath-both-panels");
        return new ContextCompactionView(
            "settings-layout",
            "settings-context-compaction",
            header,
            strategy,
            PanelsLayout: "beside",
            ActivePanelPosition: "left",
            RetainedPanelPosition: "right",
            ActivePanelTitle: "Active context & candidate",
            ActiveContextRows: activeRows,
            CandidateStatusExplanation: CandidateStatusExplanation(current),
            RetainedRecords: retained,
            BoundaryNote: note,
            CurrentCycleStrategy: current.CurrentCycleStrategy,
            FuturePolicyStrategy: current.FuturePolicyStrategy,
            DraftStrategy: current.DraftStrategy,
            PendingStrategyChange: pendingChange,
            SaveAvailable: saveAvailable,
            CandidateState: current.CandidateState,
            AuditReceipt: current.AuditReceipt,
            AuditStale: current.AuditStale,
            BoundarySwitchCompleted: BoundarySwitchCompleted(current),
            FutureContextInvalidated: current.FutureContextInvalidated,
            CorrectionReason: current.CorrectionReason,
            Message: current.Message,
            At: current.At);
    }

    private async Task<StoredCompactionSettings> ReadOwnedAsync(string conversationId, RequestContext ctx,
        CancellationToken ct)
    {
        var key = Key(ctx.Principal.PrincipalId, conversationId);
        var current = await _state.ReadAsync(persisted =>
            persisted.Settings.TryGetValue(key, out var found) ? found.Snapshot() : null, ct).ConfigureAwait(false);
        if (current is null)
        {
            throw V10Guard.NotFound("compaction.not_found", "F-TRUST",
                "Context compaction settings do not exist for this conversation.");
        }

        return current;
    }

    private async Task<StoredCompactionSettings> MutateOwnedAsync(string conversationId, RequestContext ctx,
        Func<StoredCompactionSettings, StoredCompactionSettings> update, CancellationToken ct)
    {
        var key = Key(ctx.Principal.PrincipalId, conversationId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Settings.TryGetValue(key, out var current))
                {
                    throw V10Guard.NotFound("compaction.not_found", "F-TRUST",
                        "Context compaction settings do not exist for this conversation.");
                }

                // Compare, mutate and snapshot inside the canonical store's
                // lock. Draft changes have their own identity even before Save.
                var previous = current.At;
                if (IsInitialDisplay(current)) ClearInitialDisplay(current);
                var updated = update(current);
                if (updated.At <= previous) updated.At = previous.AddTicks(1);
                persisted.Settings[key] = updated;
                return updated.Snapshot();
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredCompactionSettings current,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef($"compaction:{current.ConversationId}", current.PrincipalId, "context.compaction"),
                current.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class ContextCompactionStore
    {
        public Dictionary<string, StoredCompactionSettings> Settings { get; set; } =
            new(StringComparer.Ordinal);
    }

    private sealed class StoredCompactionSettings
    {
        // Only immutable strings and value types leave the lock.
        internal StoredCompactionSettings Snapshot() => (StoredCompactionSettings)MemberwiseClone();
        public string PrincipalId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string CurrentCycleStrategy { get; set; } = "Cumulative";
        public string FuturePolicyStrategy { get; set; } = "Cumulative";
        public string DraftStrategy { get; set; } = "Cumulative";
        public string PolicyRevision { get; set; } = "policy-r1";
        public string ActiveContextRevision { get; set; } = "";
        public string CandidateRevision { get; set; } = "";
        public string CandidateState { get; set; } = "none";
        public string SourceCut { get; set; } = "";
        public string? AuditReceipt { get; set; }
        public bool AuditStale { get; set; }
        public bool FutureContextInvalidated { get; set; }
        public string? CorrectionReason { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
