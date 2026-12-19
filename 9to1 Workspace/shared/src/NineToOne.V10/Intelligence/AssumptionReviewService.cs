using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Assumption card actions, exact confirmations, dismiss-review
/// state, inset correction editor with authorised scopes and retention of
/// old propositions/history.</summary>
public sealed class AssumptionReviewService : IAssumptionReviewService
{
    private readonly JsonState<AssumptionReviewStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AssumptionReviewService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<AssumptionReviewStore>(rootDirectory, "intel.assumption-review");
        _audit = audit;
    }

    public async Task<AssumptionView> CreateAsync(AssumptionCreateRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.AssumptionId, nameof(request.AssumptionId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        V10Guard.Required(request.Proposition, nameof(request.Proposition));
        V10Guard.Required(request.Scope, nameof(request.Scope));
        V10Guard.Required(request.SourceRevision, nameof(request.SourceRevision));
        V10Guard.NotNull(request.AuthorisedScopes, nameof(request.AuthorisedScopes));
        V10Guard.NotNull(request.AffectedFutureWork, nameof(request.AffectedFutureWork));
        if (!request.AuthorisedScopes.Contains(request.Scope, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("assumption.scope_unauthorised", "F-INTEL",
                "The assumption scope must be one of its authorised scopes.");
        }

        var assumption = new StoredAssumption
        {
            AssumptionId = request.AssumptionId,
            PrincipalId = ctx.Principal.PrincipalId,
            TaskId = request.TaskId,
            ConversationId = request.ConversationId,
            Proposition = request.Proposition,
            Revision = "1",
            Scope = request.Scope,
            SourceRevision = request.SourceRevision,
            ReviewState = "pending-review",
            Confirmed = false,
            AuthorisedScopes = request.AuthorisedScopes.Distinct(StringComparer.Ordinal).ToArray(),
            AffectedFutureWork = request.AffectedFutureWork.Distinct(StringComparer.Ordinal).ToArray(),
            AffectedFutureWorkForReview = request.AffectedFutureWork.Distinct(StringComparer.Ordinal).ToArray(),
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Assumptions.ContainsKey(assumption.AssumptionId))
                {
                    throw V10Guard.Conflict("assumption.exists", "F-INTEL",
                        "An assumption with this identity already exists.", ctx.TraceId);
                }

                persisted.Assumptions[assumption.AssumptionId] = assumption;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("assumption.created", ctx, assumption, "pending-review", ct).ConfigureAwait(false);
        return ToView(assumption);
    }

    public async Task<AssumptionView> InspectAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        return ToView(await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<AssumptionView> ConfirmAsync(string assumptionId, string displayedProposition,
        string displayedScope, string displayedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        V10Guard.Required(displayedProposition, nameof(displayedProposition));
        V10Guard.Required(displayedScope, nameof(displayedScope));
        V10Guard.Required(displayedRevision, nameof(displayedRevision));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (current.Confirmed)
            {
                throw V10Guard.Conflict("assumption.already_confirmed", "F-INTEL",
                    "The displayed assumption proposition is already confirmed; Confirm is disabled.", ctx.TraceId);
            }

            if (!string.Equals(current.Proposition, displayedProposition, StringComparison.Ordinal) ||
                !string.Equals(current.Scope, displayedScope, StringComparison.Ordinal) ||
                !string.Equals(current.Revision, displayedRevision, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("assumption.displayed_mismatch", "F-INTEL",
                    "Confirmation must bind to the exact proposition, scope and revision displayed.", ctx.TraceId);
            }

            current.Confirmed = true;
            current.ConfirmedProposition = displayedProposition;
            current.ConfirmedScope = displayedScope;
            current.ConfirmedRevision = displayedRevision;
            current.Message = "The exact displayed proposition, scope and revision were confirmed.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.confirmed", ctx, updated, updated.Revision, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<AssumptionView> DismissReviewAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (current.ReviewState == "dismissed")
            {
                throw V10Guard.Conflict("assumption.review_already_dismissed", "F-INTEL",
                    "The assumption review was already dismissed; Dismiss review is disabled.", ctx.TraceId);
            }

            current.ReviewState = "dismissed";
            current.Message = "The assumption review was dismissed; the proposition was not confirmed.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.review_dismissed", ctx, updated, "dismissed", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<AssumptionView> OpenCorrectionAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            current.CorrectionEditorOpen = true;
            current.CorrectedInterpretationText = string.Empty;
            current.CorrectionScope = current.Scope;
            current.CorrectionStatusExplanation = null;
            current.LastCorrectionOutcome = null;
            current.Message = "Correction editor opened inside the assumption card; the action row is replaced until Save correction or Cancel.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_opened", ctx, updated, "editor", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<CorrectionSaveResult> SaveCorrectionAsync(string assumptionId,
        CorrectionSaveRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CorrectedInterpretation, nameof(request.CorrectedInterpretation));
        V10Guard.Required(request.Scope, nameof(request.Scope));
        V10Guard.Required(request.ExpectedRevision, nameof(request.ExpectedRevision));
        var outcome = "saved";
        var statusExplanation = (string?)null;
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (!current.CorrectionEditorOpen)
            {
                throw V10Guard.Conflict("assumption.correction_not_open", "F-INTEL",
                    "Saving a correction requires the inset correction editor to be open.", ctx.TraceId);
            }

            current.CorrectedInterpretationText = request.CorrectedInterpretation;
            current.CorrectionScope = request.Scope;
            current.At = DateTimeOffset.UtcNow;
            if (!current.AuthorisedScopes.Contains(request.Scope, StringComparer.Ordinal))
            {
                outcome = "scope-unauthorised";
                statusExplanation = "The selected correction scope is not authorised; editor text and scope remain intact and the saved proposition is unchanged.";
                current.LastCorrectionOutcome = outcome;
                current.CorrectionStatusExplanation = statusExplanation;
                return current;
            }

            if (!string.Equals(request.ExpectedRevision, current.Revision, StringComparison.Ordinal))
            {
                outcome = "stale-conflict";
                statusExplanation = "The assumption revision is stale; editor text and scope remain intact and the saved proposition is unchanged.";
                current.LastCorrectionOutcome = outcome;
                current.CorrectionStatusExplanation = statusExplanation;
                return current;
            }

            if (!string.IsNullOrWhiteSpace(request.SimulatedFailure))
            {
                outcome = "failed";
                statusExplanation = "Saving failed: " + request.SimulatedFailure.Trim() + "; editor text and scope remain intact and the saved proposition is unchanged.";
                current.LastCorrectionOutcome = outcome;
                current.CorrectionStatusExplanation = statusExplanation;
                return current;
            }

            current.PropositionHistory.Add($"r{current.Revision}:{current.Proposition}");
            current.Revision = (int.Parse(current.Revision, System.Globalization.CultureInfo.InvariantCulture) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            current.Proposition = request.CorrectedInterpretation;
            current.Scope = request.Scope;
            current.Confirmed = false;
            current.ConfirmedProposition = null;
            current.ConfirmedScope = null;
            current.ConfirmedRevision = null;
            current.CorrectionEditorOpen = false;
            current.CorrectedInterpretationText = string.Empty;
            current.CorrectionScope = request.Scope;
            current.CorrectionStatusExplanation = null;
            current.LastCorrectionOutcome = "saved";
            current.AffectedFutureWorkForReview = current.AffectedFutureWork.ToArray();
            current.Message = "Correction saved; the old proposition was retained, a new revision was recorded and affected future work was marked for review.";
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_saved", ctx, updated, outcome, ct).ConfigureAwait(false);
        var view = ToView(updated);
        var saved = outcome == "saved";
        return new CorrectionSaveResult(
            assumptionId,
            outcome,
            saved,
            EditorVisible: view.CorrectionEditorVisible,
            request.CorrectedInterpretation,
            request.Scope,
            view.CorrectionStatusExplanation,
            view.Proposition,
            view.Revision,
            view.Scope,
            view.PropositionHistory,
            view.AffectedFutureWorkForReview,
            view,
            saved
                ? "Correction saved; the old proposition was retained, the new revision was recorded and affected future work was marked for review."
                : view.CorrectionStatusExplanation ?? "The correction was not saved; the editor remains intact.",
            DateTimeOffset.UtcNow);
    }

    public async Task<AssumptionView> CancelCorrectionAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (!current.CorrectionEditorOpen)
            {
                throw V10Guard.Conflict("assumption.correction_not_open", "F-INTEL",
                    "Cancelling a correction requires the inset correction editor to be open.", ctx.TraceId);
            }

            current.CorrectionEditorOpen = false;
            current.CorrectedInterpretationText = string.Empty;
            current.CorrectionScope = current.Scope;
            current.CorrectionStatusExplanation = null;
            current.LastCorrectionOutcome = "cancelled";
            current.Message = "Correction cancelled; the saved proposition is unchanged.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_cancelled", ctx, updated, "cancelled", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    private static AssumptionView ToView(StoredAssumption current)
    {
        var actionRow = current.CorrectionEditorOpen
            ? Array.Empty<AssumptionActionView>()
            : new[]
            {
                new AssumptionActionView("confirm", "Confirm displayed revision", "check", !current.Confirmed, false),
                new AssumptionActionView("correct", "Correct", "pencil", true, false),
                new AssumptionActionView("dismiss-review", "Dismiss review", "x",
                    current.ReviewState != "dismissed", true),
                new AssumptionActionView("history-provenance", "History & provenance", "history", true, true)
            };
        return new AssumptionView(
            current.AssumptionId,
            current.PrincipalId,
            current.TaskId,
            current.ConversationId,
            current.Proposition,
            current.Revision,
            current.Scope,
            current.SourceRevision,
            current.ReviewState,
            current.Confirmed,
            current.ConfirmedProposition,
            current.ConfirmedScope,
            current.ConfirmedRevision,
            ActionRowVisible: !current.CorrectionEditorOpen,
            ActionRow: actionRow,
            CorrectionEditorVisible: current.CorrectionEditorOpen,
            current.CorrectedInterpretationText,
            current.CorrectionScope,
            current.AuthorisedScopes,
            "The correction scope selector is limited to the authorised scopes recorded for this assumption.",
            current.CorrectionStatusExplanation,
            current.LastCorrectionOutcome,
            current.PropositionHistory,
            current.AffectedFutureWorkForReview,
            GrantsSourceAccess: false,
            GrantsExternalEffectPermission: false,
            current.Message,
            current.At);
    }

    private async Task<StoredAssumption> ReadOwnedAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Assumptions.TryGetValue(assumptionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null)
        {
            throw V10Guard.NotFound("assumption.not_found", "F-INTEL", "The assumption does not exist.");
        }

        if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("assumption.permission_denied", "F-INTEL",
                "The assumption belongs to another principal.", ctx.TraceId);
        }

        return current;
    }

    private async Task<StoredAssumption> MutateOwnedAsync(string assumptionId, RequestContext ctx,
        Func<StoredAssumption, StoredAssumption> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Assumptions.TryGetValue(assumptionId, out var current))
                {
                    throw V10Guard.NotFound("assumption.not_found", "F-INTEL", "The assumption does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("assumption.permission_denied", "F-INTEL",
                        "The assumption belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Assumptions[assumptionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredAssumption current, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(current.AssumptionId, current.PrincipalId, "assumption.card"),
                current.PrincipalId, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class AssumptionReviewStore
    {
        public Dictionary<string, StoredAssumption> Assumptions { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredAssumption
    {
        public string AssumptionId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string Proposition { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public string Scope { get; set; } = string.Empty;
        public string SourceRevision { get; set; } = string.Empty;
        public string ReviewState { get; set; } = "pending-review";
        public bool Confirmed { get; set; }
        public string? ConfirmedProposition { get; set; }
        public string? ConfirmedScope { get; set; }
        public string? ConfirmedRevision { get; set; }
        public bool CorrectionEditorOpen { get; set; }
        public string CorrectedInterpretationText { get; set; } = string.Empty;
        public string CorrectionScope { get; set; } = string.Empty;
        public string? CorrectionStatusExplanation { get; set; }
        public string? LastCorrectionOutcome { get; set; }
        public IReadOnlyList<string> AuthorisedScopes { get; set; } = [];
        public IReadOnlyList<string> AffectedFutureWork { get; set; } = [];
        public IReadOnlyList<string> AffectedFutureWorkForReview { get; set; } = [];
        public List<string> PropositionHistory { get; set; } = [];
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
