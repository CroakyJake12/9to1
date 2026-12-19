using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Assumption card actions, exact confirmations, dismiss-review
/// state, inset correction editor with authorised scopes and retention of
/// old propositions/history.</summary>
public sealed class AssumptionReviewService : IAssumptionReviewService, IAssumptionBankService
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
        V10Guard.Required(request.BankSupport, nameof(request.BankSupport));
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
            CompletedOutputs = (request.CompletedOutputs ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            EarlierReceipts = (request.EarlierReceipts ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            UnrelatedWork = (request.UnrelatedWork ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            CompactionCandidate = request.CompactionCandidate,
            CorrectionState = "none",
            Consequence = request.Consequence ?? "The assumption may change future work that depends on it.",
            Reversibility = request.Reversibility ?? "Reversible by reviewing or correcting the assumption.",
            Support = request.Support,
            Priority = request.Priority,
            ProjectId = request.ProjectId ?? "default-project",
            RecordedBy = request.RecordedBy ?? ctx.Principal.PrincipalId,
            RecordedAt = DateTimeOffset.UtcNow,
            ContextRevision = request.ContextRevision ?? "context-1",
            SourceAvailable = request.SourceAvailable,
            SourceState = request.SourceAvailable
                ? "available"
                : (request.SourceUnavailableState is { Length: > 0 } unavailableState ? unavailableState : "missing"),
            SourceUnavailableReason = request.SourceAvailable
                ? null
                : (request.SourceUnavailableReason ?? "The recorded source is missing."),
            SourceText = request.SourceAvailable ? request.SourceText : null,
            SourceExplanation = request.SourceExplanation ??
                "The source and context are identified at exact revisions recorded with the assumption.",
            EvidenceExplanation = request.EvidenceExplanation ??
                "Evidence and affected work stay attached to this assumption without granting access to the source.",
            EvidenceReferences = (request.EvidenceReferences ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            AffectedStepCards = BuildStepCards(request),
            PlanId = $"plan-{request.TaskId}",
            BankSupport = NormalizeBankSupport(request.BankSupport),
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
            current.BankSupport = "Confirmed";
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

            var oldProposition = current.Proposition;
            var oldRevision = current.Revision;
            var nextRevision = (int.Parse(current.Revision, System.Globalization.CultureInfo.InvariantCulture) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            current.PropositionHistory.Add($"r{oldRevision}:{oldProposition}");
            current.RevisionHistory.Add(new StoredRevisionBlock
            {
                Proposition = oldProposition,
                Revision = oldRevision,
                Support = current.Support,
                Priority = current.Priority,
                Scope = current.Scope,
                ReviewState = current.ReviewState,
                RecordedBy = current.RecordedBy,
                RecordedAt = current.RecordedAt
            });
            current.Revision = nextRevision;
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
            current.PreviousProposition = oldProposition;
            current.PreviousRevision = oldRevision;
            current.CorrectionId = $"correction-{current.AssumptionId}-r{nextRevision}";
            current.CorrectionState = "received";
            current.BankSupport = "Corrected";
            current.PendingDraftRevision ??= "draft-1";
            current.DrawerOpen = false;
            current.AdoptedPlanReferences = [];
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

    public async Task<CorrectionApplyDrawer> OpenApplyCorrectionDrawerAsync(string assumptionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (current.CorrectionState != "received")
            {
                throw V10Guard.Conflict("assumption.no_received_correction", "F-INTEL",
                    "Only a saved Correction Received can be reviewed for application to pending work.", ctx.TraceId);
            }

            current.DrawerOpen = true;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_drawer_opened", ctx, updated, "received", ct).ConfigureAwait(false);
        var actions = new[]
        {
            new AssumptionActionView("apply-pending-draft", "Apply to pending draft", "check", true, false),
            new AssumptionActionView("leave-received", "Leave received", "x", true, true)
        };
        return new CorrectionApplyDrawer(
            updated.AssumptionId,
            DrawerOpen: true,
            Title: "Apply correction to pending work",
            PanelLocation: "right",
            CorrectionId: updated.CorrectionId ?? string.Empty,
            Revision: updated.Revision,
            State: updated.CorrectionState,
            Scope: updated.Scope,
            EarlierInterpretation: updated.PreviousProposition ?? string.Empty,
            EarlierRevision: updated.PreviousRevision ?? string.Empty,
            CurrentCorrection: updated.Proposition,
            CurrentRevision: updated.Revision,
            AffectedFutureWork: updated.AffectedFutureWork,
            DependentStepStates: updated.AffectedFutureWork
                .Select(step => step + ":waiting-for-correction").ToArray(),
            PendingDraftChangeExplanation: $"The proposed pending-draft change will create a new revision of {updated.PendingDraftRevision} and update dependent future plan references.",
            Actions: actions,
            PendingApplicationButtonVisible: true,
            LeaveReceivedButtonVisible: true,
            HeldCompactionReason: updated.CompactionCandidate ? CompactionHeldReason : null,
            DateTimeOffset.UtcNow);
    }

    public async Task<CorrectionApplyResult> ApplyToPendingDraftAsync(string assumptionId,
        string expectedDraftRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        V10Guard.Required(expectedDraftRevision, nameof(expectedDraftRevision));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (current.CorrectionState != "received")
            {
                throw V10Guard.Conflict("assumption.no_received_correction", "F-INTEL",
                    "Only a saved Correction Received can be applied to the pending draft.", ctx.TraceId);
            }

            if (!string.Equals(current.PendingDraftRevision, expectedDraftRevision, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("assumption.stale_draft_revision", "F-INTEL",
                    "The pending draft revision changed; apply requires the current draft revision.", ctx.TraceId);
            }

            if (!current.AuthorisedScopes.Contains(current.Scope, StringComparer.Ordinal))
            {
                throw V10Guard.Conflict("assumption.scope_unauthorised", "F-INTEL",
                    "The correction scope is not authorised for this pending draft.", ctx.TraceId);
            }

            var newDraftRevision = NextDraftRevision(current.PendingDraftRevision!);
            current.PendingDraftRevision = newDraftRevision;
            current.AdoptedPlanReferences = current.AffectedFutureWork
                .Select(step => step + "@" + newDraftRevision).ToArray();
            current.AttributableActionId = $"apply-correction-{current.AssumptionId}-{newDraftRevision}";
            current.CorrectionState = "applied";
            current.DrawerOpen = false;
            current.At = DateTimeOffset.UtcNow;
            current.Message = "Correction applied within the authorised pending draft: a new draft revision was created, dependent future plan references were updated and an attributable action was recorded; completed outputs and earlier receipts remain inspectable; unrelated work is not cancelled.";
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_applied", ctx, updated, updated.PendingDraftRevision ?? "applied", ct).ConfigureAwait(false);
        var view = ToView(updated);
        return new CorrectionApplyResult(
            assumptionId,
            "applied",
            Applied: true,
            updated.PendingDraftRevision ?? string.Empty,
            updated.AdoptedPlanReferences,
            updated.AttributableActionId,
            CompletedOutputsPreserved: true,
            EarlierReceiptsPreserved: true,
            UnrelatedWorkCancelled: false,
            CompactionCandidateHeld: updated.CompactionCandidate,
            HeldReason: updated.CompactionCandidate ? CompactionHeldReason : null,
            view,
            updated.Message ?? "Correction applied.",
            DateTimeOffset.UtcNow);
    }

    public async Task<AssumptionView> LeaveReceivedAsync(string assumptionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            if (current.CorrectionState != "received")
            {
                throw V10Guard.Conflict("assumption.no_received_correction", "F-INTEL",
                    "Only a saved Correction Received can be left pending application.", ctx.TraceId);
            }

            current.DrawerOpen = false;
            current.Message = "Correction left received; pending work has not adopted it yet.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.correction_left_received", ctx, updated, "received", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<AssumptionSourceDrawer> OpenSourceContextAsync(string assumptionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var current = await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("assumption.source_context_opened", ctx, current,
            current.SourceAvailable ? "available" : "unavailable", ct).ConfigureAwait(false);
        return current.SourceAvailable
            ? new AssumptionSourceDrawer(
                current.AssumptionId,
                DrawerOpen: true,
                Title: "Source & context",
                Icon: "open-book",
                SourceAvailable: true,
                SourceState: current.SourceState,
                SourceRevision: current.SourceRevision,
                ContextRevision: current.ContextRevision,
                Explanation: current.SourceExplanation,
                SourceText: current.SourceText,
                ReconstructedSourceText: false,
                GrantsSourceAccess: false,
                GrantsExternalEffectPermission: false,
                DateTimeOffset.UtcNow)
            : new AssumptionSourceDrawer(
                current.AssumptionId,
                DrawerOpen: true,
                Title: "Evidence unavailable",
                Icon: "open-book",
                SourceAvailable: false,
                SourceState: current.SourceState,
                SourceRevision: null,
                ContextRevision: null,
                Explanation: current.SourceUnavailableReason ??
                    "The recorded source is unavailable; its text is not reconstructed from this assumption.",
                SourceText: null,
                ReconstructedSourceText: false,
                GrantsSourceAccess: false,
                GrantsExternalEffectPermission: false,
                DateTimeOffset.UtcNow);
    }

    public async Task<AssumptionView> RevokeSourceAsync(string assumptionId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        V10Guard.Required(reason, nameof(reason));
        var updated = await MutateOwnedAsync(assumptionId, ctx, current =>
        {
            current.SourceAvailable = false;
            current.SourceState = "revoked";
            current.BankSupport = "Stale";
            current.SourceUnavailableReason = reason;
            current.SourceText = null;
            current.Message = "The source was revoked; the source action now shows Evidence unavailable and no source text is reconstructable.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("assumption.source_revoked", ctx, updated, "revoked", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<DependentWorkDrawer> OpenDependentWorkDrawerAsync(string assumptionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var current = await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("assumption.dependent_work_opened", ctx, current, "drawer", ct).ConfigureAwait(false);
        return BuildDependentWorkDrawer(current);
    }

    public async Task<AssumptionPlanView> OpenDependentPlanAsync(string assumptionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var current = await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("assumption.dependent_plan_opened", ctx, current, current.PlanId, ct).ConfigureAwait(false);
        return new AssumptionPlanView(
            current.AssumptionId,
            Opened: true,
            current.TaskId,
            current.PlanId,
            ToStepCards(current),
            GrantsSourceAccess: false,
            GrantsExternalEffectPermission: false,
            "The dependent plan was opened at the assumption's recorded task and plan identity; no source access or external effect permission was granted.",
            DateTimeOffset.UtcNow);
    }

    public async Task<RetainedOutputInspection> InspectRetainedOutputAsync(string assumptionId,
        string outputId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        V10Guard.Required(outputId, nameof(outputId));
        var current = await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false);
        var retained = current.CompletedOutputs.Contains(outputId, StringComparer.Ordinal) ||
            current.AffectedStepCards.Any(card => card.Outputs.Contains(outputId, StringComparer.Ordinal));
        if (!retained)
        {
            throw V10Guard.NotFound("assumption.output_not_retained", "F-INTEL",
                "The requested output is not a retained output of this assumption.");
        }

        await AuditAsync("assumption.retained_output_inspected", ctx, current, outputId, ct).ConfigureAwait(false);
        return new RetainedOutputInspection(
            current.AssumptionId,
            outputId,
            Retained: true,
            StatusLabel: "Retained output",
            GrantsSourceAccess: false,
            GrantsExternalEffectPermission: false,
            "The retained output remains inspectable after the interruption; inspecting it grants neither source access nor an external effect.",
            DateTimeOffset.UtcNow);
    }

    public async Task<AssumptionHistoryDrawer> OpenHistoryProvenanceAsync(string assumptionId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assumptionId, nameof(assumptionId));
        var current = await ReadOwnedAsync(assumptionId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("assumption.history_opened", ctx, current, current.Revision, ct).ConfigureAwait(false);
        var blocks = new List<AssumptionRevisionBlock>
        {
            new(
                current.Proposition,
                current.Revision,
                current.Support,
                current.Priority,
                current.Scope,
                current.ReviewState,
                current.RecordedBy,
                current.RecordedAt,
                Current: true)
        };
        foreach (var earlier in current.RevisionHistory)
        {
            blocks.Add(new AssumptionRevisionBlock(
                earlier.Proposition,
                earlier.Revision,
                earlier.Support,
                earlier.Priority,
                earlier.Scope,
                earlier.ReviewState,
                earlier.RecordedBy,
                earlier.RecordedAt,
                Current: false));
        }

        return new AssumptionHistoryDrawer(
            current.AssumptionId,
            DrawerOpen: true,
            Title: "History & provenance",
            Icon: "history",
            CurrentProposition: current.Proposition,
            CurrentRevision: current.Revision,
            Blocks: blocks,
            DateTimeOffset.UtcNow);
    }

    public async Task<AssumptionBankView> OpenAsync(AssumptionBankOpenRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.NotNull(request.Support, nameof(request.Support));
        V10Guard.NotNull(request.Review, nameof(request.Review));
        V10Guard.NotNull(request.Support, nameof(request.Support));
        var supportOptions = new[]
        {
            new AssumptionBankOption("All", "All"),
            new AssumptionBankOption("Tentative", "Tentative"),
            new AssumptionBankOption("Confirmed", "Confirmed"),
            new AssumptionBankOption("Corrected", "Corrected"),
            new AssumptionBankOption("Stale", "Stale"),
            new AssumptionBankOption("Retracted", "Retracted")
        };
        var reviewOptions = new[]
        {
            new AssumptionBankOption("All", "All"),
            new AssumptionBankOption("Unreviewed", "Unreviewed"),
            new AssumptionBankOption("Reviewed", "Reviewed"),
            new AssumptionBankOption("Dismissed", "Dismissed")
        };
        var priorityOptions = new[]
        {
            new AssumptionBankOption("All", "All"),
            new AssumptionBankOption("High", "High"),
            new AssumptionBankOption("Normal", "Normal"),
            new AssumptionBankOption("Low", "Low")
        };
        var timeOptions = new[]
        {
            new AssumptionBankOption("All", "All"),
            new AssumptionBankOption("Today", "Today"),
            new AssumptionBankOption("Last 7 days", "Last 7 days"),
            new AssumptionBankOption("Last 30 days", "Last 30 days")
        };
        var supportFilter = request.ClearFilters
            ? "All"
            : NormalizeBankFilter(request.Support, supportOptions, "support");
        var reviewFilter = request.ClearFilters
            ? "All"
            : NormalizeBankFilter(request.Review, reviewOptions, "review");
        var priorityFilter = request.ClearFilters
            ? "All"
            : NormalizeOptionalBankFilter(request.ReviewPriority, priorityOptions, "review priority");
        var timeFilter = request.ClearFilters
            ? "All"
            : NormalizeOptionalBankFilter(request.Time, timeOptions, "time");
        var searchText = request.ClearFilters ? null : request.Search?.Trim();
        if (string.IsNullOrWhiteSpace(searchText))
        {
            searchText = null;
        }

        var scopeFilter = request.ClearFilters ? null : request.Scope?.Trim();
        if (string.IsNullOrWhiteSpace(scopeFilter) ||
            string.Equals(scopeFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            scopeFilter = null;
        }

        var projectConversationFilter = request.ClearFilters
            ? null
            : request.ProjectConversation?.Trim();
        if (string.IsNullOrWhiteSpace(projectConversationFilter))
        {
            projectConversationFilter = null;
        }

        var affectedWorkFilter = request.ClearFilters ? null : request.AffectedWork?.Trim();
        if (string.IsNullOrWhiteSpace(affectedWorkFilter))
        {
            affectedWorkFilter = null;
        }

        var taskRecords = await _state.ReadAsync(persisted =>
            persisted.Assumptions.Values
                .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                .Where(item => string.Equals(item.TaskId, request.TaskId, StringComparison.Ordinal))
                .OrderBy(item => item.RecordedAt)
                .ThenBy(item => item.AssumptionId, StringComparer.Ordinal)
                .ToList(), ct).ConfigureAwait(false);

        var scopeValues = taskRecords
            .Select(item => item.Scope)
            .Where(scope => !string.IsNullOrWhiteSpace(scope))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(scope => scope, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var scopeOptions = new List<AssumptionBankOption> { new("All", "All") };
        scopeOptions.AddRange(scopeValues.Select(scope => new AssumptionBankOption(scope, scope)));

        IEnumerable<StoredAssumption> filtered = taskRecords;
        if (searchText is not null)
        {
            filtered = filtered.Where(item => MatchesBankSearch(item, searchText));
        }

        if (scopeFilter is not null)
        {
            filtered = filtered.Where(item =>
                string.Equals(item.Scope, scopeFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(supportFilter, "All", StringComparison.Ordinal))
        {
            filtered = filtered.Where(item =>
                string.Equals(item.BankSupport, supportFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(reviewFilter, "All", StringComparison.Ordinal))
        {
            filtered = filtered.Where(item =>
                string.Equals(BankReviewOf(item), reviewFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(priorityFilter, "All", StringComparison.Ordinal))
        {
            filtered = filtered.Where(item =>
                string.Equals(item.Priority, priorityFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (projectConversationFilter is not null)
        {
            filtered = filtered.Where(item =>
                (item.ProjectId + " / " + item.ConversationId)
                    .Contains(projectConversationFilter, StringComparison.OrdinalIgnoreCase) ||
                item.ProjectId.Contains(projectConversationFilter, StringComparison.OrdinalIgnoreCase) ||
                item.ConversationId.Contains(projectConversationFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (affectedWorkFilter is not null)
        {
            filtered = filtered.Where(item =>
                item.AffectedFutureWork.Any(step =>
                    step.Contains(affectedWorkFilter, StringComparison.OrdinalIgnoreCase)) ||
                item.AffectedStepCards.Any(card =>
                    card.StepId.Contains(affectedWorkFilter, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.Equals(timeFilter, "All", StringComparison.Ordinal))
        {
            var now = DateTimeOffset.UtcNow;
            var cutoff = timeFilter switch
            {
                "Today" => new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero),
                "Last 7 days" => now.AddDays(-7),
                "Last 30 days" => now.AddDays(-30),
                _ => now.AddYears(-100)
            };
            filtered = filtered.Where(item => item.RecordedAt >= cutoff);
        }

        var matched = filtered.ToList();
        var cards = matched.Select(item => new AssumptionBankCardView(
            item.AssumptionId,
            item.Proposition,
            BuildBankSnippet(item),
            item.Scope,
            item.BankSupport,
            BankReviewOf(item),
            BadgeLabelForPriority(item.Priority))).ToArray();
        var count = cards.Length;
        var active = searchText is not null || scopeFilter is not null ||
            !string.Equals(supportFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(reviewFilter, "All", StringComparison.Ordinal) ||
            priorityFilter != "All" || projectConversationFilter is not null ||
            affectedWorkFilter is not null || timeFilter != "All";
        var clearAction = new AssumptionActionView("clear-filters", "Clear filters", "x", active, true);
        var firstFilters = new[]
        {
            new AssumptionBankFilter("search", "Search", "search",
                "Search assumptions or evidence", [], searchText ?? string.Empty),
            new AssumptionBankFilter("scope", "Scope", "select", null,
                scopeOptions, scopeFilter ?? "All"),
            new AssumptionBankFilter("support", "Support", "select", null,
                supportOptions, supportFilter),
            new AssumptionBankFilter("review", "Review", "select", null,
                reviewOptions, reviewFilter)
        };
        var moreFilters = new[]
        {
            new AssumptionBankFilter("review-priority", "Review priority", "select", null,
                priorityOptions, priorityFilter),
            new AssumptionBankFilter("project-conversation", "Project / conversation", "text",
                "Project / conversation", [], projectConversationFilter ?? string.Empty),
            new AssumptionBankFilter("affected-work", "Affected work", "text",
                "Affected work", [], affectedWorkFilter ?? string.Empty),
            new AssumptionBankFilter("time", "Time", "select", null,
                timeOptions, timeFilter)
        };
        var disclosure = new AssumptionBankDisclosure(
            "more-filters",
            "More filters",
            InitiallyExpanded: true,
            Expanded: request.MoreFiltersExpanded,
            moreFilters,
            clearAction,
            active);
        var empty = count == 0;
        var main = new AssumptionBankMain(
            request.TaskScope ?? $"task:{request.TaskId}",
            "above-heading",
            "Assumptions Bank",
            new AssumptionActionView("knowledge-workspace", "Knowledge workspace", "book-marked", true, false),
            "upper-right",
            firstFilters,
            disclosure,
            count,
            count == 1 ? "1 matching assumption" : $"{count} matching assumptions",
            cards,
            empty,
            empty ? "No assumptions match" : null,
            empty
                ? "Adjust or clear the filters to see assumptions within your authorised scope."
                : null,
            empty
                ? new AssumptionActionView("empty-clear-filters", "Clear filters", "x", true, true)
                : null);
        var rows = new[]
        {
            new AssumptionBankNavigationRow("goal-plan", "Goal & Plan", "flag", false),
            new AssumptionBankNavigationRow("action-log", "Action Log", "list", false),
            new AssumptionBankNavigationRow("assumptions", "Assumptions", "book", true),
            new AssumptionBankNavigationRow("outputs", "Outputs", "file", false),
            new AssumptionBankNavigationRow("compaction", "Compaction", "compress", false)
        };
        var sidebar = new AssumptionBankSidebar(
            "adjacent-left",
            "shared-space-navigation",
            UsesSharedSpaceNavigation: true,
            request.AgentName ?? "Agent",
            "outlined-monitor-clicking-pointer",
            request.TaskTitle ?? request.TaskId,
            request.TaskId,
            "smaller",
            rows,
            "assumptions");
        var rail = new AssumptionBankSpaceRail("far-left", "narrow", "narrow", true);
        return new AssumptionBankView(
            "task-record-workspace",
            UsesTaskRecordWorkspace: true,
            rail,
            sidebar,
            main,
            FilterLayout: request.NarrowLayout ? "single-column" : "first-row",
            LayoutMode: request.NarrowLayout ? "narrow-single-column" : "regular",
            FilteringEditedAssumptions: false,
            DateTimeOffset.UtcNow);
    }

    private static string NormalizeBankSupport(string support) => support.Trim().ToLowerInvariant() switch
    {
        "tentative" => "Tentative",
        "confirmed" => "Confirmed",
        "corrected" => "Corrected",
        "stale" => "Stale",
        "retracted" => "Retracted",
        _ => throw V10Guard.Validation("assumption.bank_support_invalid", "F-INTEL",
            "Assumption bank support must be Tentative, Confirmed, Corrected, Stale or Retracted.")
    };

    private static string NormalizeBankFilter(string value, IReadOnlyList<AssumptionBankOption> options,
        string filterName)
    {
        var match = options.FirstOrDefault(option =>
            string.Equals(option.Value, value?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(option.Label, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("assumption.bank_filter_invalid", "F-INFO",
                $"The {filterName} filter value is not one of the offered options.");
        }

        return match.Value;
    }

    private static string NormalizeOptionalBankFilter(string? value, IReadOnlyList<AssumptionBankOption> options,
        string filterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "All";
        }

        return NormalizeBankFilter(value, options, filterName);
    }

    private static bool MatchesBankSearch(StoredAssumption item, string search) =>
        item.Proposition.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.AssumptionId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.EvidenceExplanation.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.EvidenceReferences.Any(reference =>
            reference.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
        item.Consequence.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Reversibility.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.TaskId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.ConversationId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.ProjectId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.SourceRevision.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static string BankReviewOf(StoredAssumption item)
    {
        if (string.Equals(item.ReviewState, "dismissed", StringComparison.Ordinal))
        {
            return "Dismissed";
        }

        if (item.Confirmed)
        {
            return "Reviewed";
        }

        return "Unreviewed";
    }

    private static string BuildBankSnippet(StoredAssumption item)
    {
        var text = item.Proposition + " — " + item.EvidenceExplanation;
        if (text.Length <= 140)
        {
            return text;
        }

        return text[..137] + "...";
    }

    private static IReadOnlyList<StoredStepCard> BuildStepCards(AssumptionCreateRequest request)
    {
        var cards = new List<StoredStepCard>();
        if (request.AffectedStepDeclarations is { Count: > 0 } declarations)
        {
            foreach (var declaration in declarations)
            {
                cards.Add(new StoredStepCard
                {
                    StepId = declaration.StepId,
                    State = declaration.State,
                    Outputs = (declaration.Outputs ?? []).Distinct(StringComparer.Ordinal).ToArray(),
                    Evidence = (declaration.Evidence ?? []).Distinct(StringComparer.Ordinal).ToArray()
                });
            }
        }
        else
        {
            foreach (var step in request.AffectedFutureWork.Distinct(StringComparer.Ordinal))
            {
                cards.Add(new StoredStepCard
                {
                    StepId = step,
                    State = "waiting",
                    Outputs = (request.CompletedOutputs ?? []).Distinct(StringComparer.Ordinal).ToArray(),
                    Evidence = (request.EarlierReceipts ?? []).Distinct(StringComparer.Ordinal).ToArray()
                });
            }
        }

        return cards;
    }

    private static IReadOnlyList<AffectedStepCard> ToStepCards(StoredAssumption current) =>
        current.AffectedStepCards
            .Select(card => new AffectedStepCard(card.StepId, card.State, card.Outputs, card.Evidence))
            .ToArray();

    private static DependentWorkDrawer BuildDependentWorkDrawer(StoredAssumption current)
    {
        var actions = new[]
        {
            new AssumptionActionView("open-plan", "Open plan", "map", true, false),
            new AssumptionActionView("inspect-retained-output", "Inspect retained output", "file", true, true)
        };
        return new DependentWorkDrawer(
            current.AssumptionId,
            DrawerOpen: true,
            Icon: "branch",
            TaskId: current.TaskId,
            PlanId: current.PlanId,
            StepCards: ToStepCards(current),
            Actions: actions,
            GrantsSourceAccess: false,
            GrantsExternalEffectPermission: false,
            DateTimeOffset.UtcNow);
    }

    private static string BadgeLabelForReview(string reviewState) => reviewState switch
    {
        "pending-review" => "Pending review",
        "dismissed" => "Review dismissed",
        "confirmed" => "Review confirmed",
        _ => reviewState
    };

    private static string BadgeLabelForPriority(string priority) => priority switch
    {
        "high" => "High priority",
        "normal" => "Normal priority",
        "low" => "Low priority",
        _ => priority
    };

    private static string BadgeLabelForSupport(string support) => support switch
    {
        "supported" => "Supported",
        "uncorroborated" => "Uncorroborated",
        "mixed" => "Mixed support",
        _ => support
    };

    private const string CompactionHeldReason =
        "An affected compaction candidate stays held for repair and audit rather than silently adopting stale context.";

    private static string NextDraftRevision(string draftRevision)
    {
        const string prefix = "draft-";
        if (draftRevision.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(draftRevision[prefix.Length..], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return prefix + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return draftRevision + "-next";
    }

    private static AssumptionView ToView(StoredAssumption current)
    {
        var received = current.CorrectionState == "received";
        var applied = current.CorrectionState == "applied";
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
        var supportLabel = BadgeLabelForSupport(current.Support);
        var reviewLabel = BadgeLabelForReview(current.ReviewState);
        var priorityLabel = BadgeLabelForPriority(current.Priority);
        var badges = new[]
        {
            new AssumptionBadgeView("support", supportLabel),
            new AssumptionBadgeView("review", reviewLabel),
            new AssumptionBadgeView("priority", priorityLabel)
        };
        var detailRows = new[]
        {
            new AssumptionDetailRow("Scope / revision", $"{current.Scope} / r{current.Revision}"),
            new AssumptionDetailRow("Recorded by",
                $"{current.RecordedBy} at {current.RecordedAt:O}"),
            new AssumptionDetailRow("Project / conversation",
                $"{current.ProjectId} / {current.ConversationId}")
        };
        var sourceActionLabel = current.SourceAvailable ? "Source & context" : "Evidence unavailable";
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
            current.At,
            CorrectionId: current.CorrectionId,
            CorrectionState: current.CorrectionState,
            CorrectionStateLabel: applied ? "Correction Applied" : received ? "Correction Received" : "None",
            CorrectionCalloutVisible: received,
            CorrectionCalloutPlacement: received ? "below-evidence-above-actions" : null,
            CorrectionCalloutExplanation: received
                ? "The corrected interpretation is recorded, but pending work has not yet adopted it."
                : null,
            ReviewAffectedWorkActionVisible: received,
            ReviewAffectedWorkActionLabel: received ? "Review affected work" : null,
            ReviewAffectedWorkIcon: received ? "comparison-arrows" : null,
            PendingApplicationButtonVisible: received,
            CorrectionApplied: applied,
            DrawerOpen: current.DrawerOpen,
            PreviousProposition: current.PreviousProposition,
            PreviousRevision: current.PreviousRevision,
            PendingDraftRevision: current.PendingDraftRevision,
            AdoptedPlanReferences: current.AdoptedPlanReferences,
            CompletedOutputs: current.CompletedOutputs,
            EarlierReceipts: current.EarlierReceipts,
            UnrelatedWork: current.UnrelatedWork,
            CompactionCandidateHeld: current.CompactionCandidate,
            CompactionHeldReason: current.CompactionCandidate ? CompactionHeldReason : null,
            AttributableActionId: current.AttributableActionId,
            CardLayout: "stacked-rounded-cards",
            CardHeading: current.Proposition,
            IdentityLine: current.AssumptionId,
            SourceRevisionLine: current.SourceRevision,
            Badges: badges,
            SupportBadge: supportLabel,
            ReviewBadge: reviewLabel,
            PriorityBadge: priorityLabel,
            DetailRows: detailRows,
            LowerLayout: "two-columns",
            LeftColumnTitle: "Consequence and reversibility",
            ConsequenceColumnTitle: "Consequence",
            Consequence: current.Consequence,
            Reversibility: current.Reversibility,
            RightColumnTitle: "Evidence & affected work",
            EvidenceExplanation: current.EvidenceExplanation,
            SourceActionId: "source-context",
            SourceActionLabel: sourceActionLabel,
            SourceActionIcon: "open-book",
            SourceAvailable: current.SourceAvailable,
            EvidenceUnavailableReason: current.SourceAvailable ? null : current.SourceUnavailableReason,
            DependentWorkActionId: "dependent-work",
            DependentWorkActionLabel: "Dependent work",
            DependentWorkActionIcon: "branch");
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
        public string? PreviousProposition { get; set; }
        public string? PreviousRevision { get; set; }
        public string? CorrectionId { get; set; }
        public string CorrectionState { get; set; } = "none";
        public string? PendingDraftRevision { get; set; }
        public bool DrawerOpen { get; set; }
        public IReadOnlyList<string> AdoptedPlanReferences { get; set; } = [];
        public IReadOnlyList<string> CompletedOutputs { get; set; } = [];
        public IReadOnlyList<string> EarlierReceipts { get; set; } = [];
        public IReadOnlyList<string> UnrelatedWork { get; set; } = [];
        public bool CompactionCandidate { get; set; }
        public string? AttributableActionId { get; set; }
        public string Consequence { get; set; } = string.Empty;
        public string Reversibility { get; set; } = string.Empty;
        public string Support { get; set; } = "supported";
        public string BankSupport { get; set; } = "Tentative";
        public string Priority { get; set; } = "normal";
        public string ProjectId { get; set; } = string.Empty;
        public string RecordedBy { get; set; } = string.Empty;
        public DateTimeOffset RecordedAt { get; set; }
        public string ContextRevision { get; set; } = string.Empty;
        public bool SourceAvailable { get; set; } = true;
        public string SourceState { get; set; } = "available";
        public string? SourceUnavailableReason { get; set; }
        public string? SourceText { get; set; }
        public string? SourceExplanation { get; set; }
        public string EvidenceExplanation { get; set; } = string.Empty;
        public IReadOnlyList<string> EvidenceReferences { get; set; } = [];
        public string PlanId { get; set; } = string.Empty;
        public IReadOnlyList<StoredStepCard> AffectedStepCards { get; set; } = [];
        public List<StoredRevisionBlock> RevisionHistory { get; set; } = [];
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredStepCard
    {
        public string StepId { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public IReadOnlyList<string> Outputs { get; set; } = [];
        public IReadOnlyList<string> Evidence { get; set; } = [];
    }

    private sealed class StoredRevisionBlock
    {
        public string Proposition { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public string Support { get; set; } = string.Empty;
        public string Priority { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string ReviewState { get; set; } = string.Empty;
        public string RecordedBy { get; set; } = string.Empty;
        public DateTimeOffset RecordedAt { get; set; }
    }
}
