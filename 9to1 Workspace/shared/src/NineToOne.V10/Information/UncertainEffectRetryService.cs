using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Uncertain-effect callout/drawer reconciliation and attributable
/// retry workflow with preserved attempt history and fresh retry reviews.</summary>
public sealed class UncertainEffectRetryService : IUncertainEffectRetryService
{
    private static readonly string[] Observations = ["existing-effect-verified", "absence-verified", "unknown"];
    private const string ResultIcon = "magnifying-glass-check";
    private const string RetryIcon = "circular-arrow";

    private readonly JsonState<UncertainEffectStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UncertainEffectRetryService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<UncertainEffectStore>(rootDirectory, "info.uncertain-effects");
        _audit = audit;
    }

    public async Task<UncertainEffectEventView> RaiseAsync(UncertainEffectEventRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.EventId, nameof(request.EventId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.ActionId, nameof(request.ActionId));
        V10Guard.Required(request.Target.ResourceId, nameof(request.Target.ResourceId));
        V10Guard.Required(request.TargetRevision, nameof(request.TargetRevision));
        V10Guard.Required(request.SubmittedReceipt, nameof(request.SubmittedReceipt));
        V10Guard.Required(request.ExpectedEffect, nameof(request.ExpectedEffect));
        V10Guard.Required(request.CurrentEffect, nameof(request.CurrentEffect));
        V10Guard.Required(request.ScopeKey, nameof(request.ScopeKey));
        var eventState = new StoredEvent
        {
            EventId = request.EventId,
            PrincipalId = ctx.Principal.PrincipalId,
            TaskId = request.TaskId,
            ActionId = request.ActionId,
            Target = request.Target.WithoutRevision(),
            TargetRevision = request.TargetRevision,
            SubmittedReceipt = request.SubmittedReceipt,
            ExpectedEffect = request.ExpectedEffect,
            CurrentEffect = request.CurrentEffect,
            ScopeKey = request.ScopeKey,
            State = "uncertain",
            ConfirmedResult = false,
            Unresolved = true,
            NewAttemptCreated = false,
            DuplicateSubmissionCreated = false,
            DrawerOpen = false,
            RetryAsNewAttemptVisible = false,
            FailedRecordRetained = false,
            Attempts =
            [
                new StoredAttempt
                {
                    AttemptId = "attempt-1-" + request.EventId,
                    AttemptNumber = 1,
                    TargetRevision = request.TargetRevision,
                    ScopeKey = request.ScopeKey,
                    State = "uncertain",
                    SubmittedReceipt = request.SubmittedReceipt,
                    Detail = "Initial attempt has an uncertain effect.",
                    At = DateTimeOffset.UtcNow
                }
            ],
            Message = "An uncertain effect requires reconciliation before retry; no new attempt has been created.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Events.ContainsKey(eventState.EventId))
                {
                    throw V10Guard.Conflict("effect.event_exists", "F-INFO",
                        "An uncertain-effect event with this identity already exists.", ctx.TraceId);
                }

                persisted.Events[eventState.EventId] = eventState;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("effect.uncertain_raised", ctx, eventState, "uncertain", ct).ConfigureAwait(false);
        return ToView(eventState);
    }

    public async Task<UncertainEffectEventView> InspectAsync(string eventId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        return ToView(await ReadOwnedAsync(eventId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<UncertainEffectEventView> OpenReconcileDrawerAsync(string eventId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        var updated = await MutateOwnedAsync(eventId, ctx, current =>
        {
            current.DrawerOpen = true;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("effect.reconcile_drawer_opened", ctx, updated, "open", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<UncertainEffectEventView> CloseWithoutRetryAsync(string eventId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        var updated = await MutateOwnedAsync(eventId, ctx, current =>
        {
            if (current.State == "confirmed")
            {
                throw V10Guard.Conflict("effect.already_confirmed", "F-INFO",
                    "A confirmed effect no longer requires reconciliation close.", ctx.TraceId);
            }

            current.DrawerOpen = false;
            current.NewAttemptCreated = false;
            current.DuplicateSubmissionCreated = false;
            current.Message = "Closed without retry; the operation remains unresolved and no new attempt was created.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("effect.reconcile_closed_without_retry", ctx, updated, updated.State, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<UncertainEffectEventView> CheckResultAsync(string eventId, EffectObservationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Observation, nameof(request.Observation));
        if (!Observations.Contains(request.Observation, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("effect.observation_invalid", "F-INFO",
                "A result observation must be existing-effect-verified, absence-verified or unknown.");
        }

        var updated = await MutateOwnedAsync(eventId, ctx, current =>
        {
            if (current.State == "confirmed")
            {
                throw V10Guard.Conflict("effect.already_confirmed", "F-INFO",
                    "The uncertain-effect operation already has a confirmed result.", ctx.TraceId);
            }

            var latest = current.Attempts.Count > 0 ? current.Attempts[^1] : null;
            if (request.Observation == "existing-effect-verified")
            {
                current.State = "confirmed";
                current.ConfirmedResult = true;
                current.Unresolved = false;
                current.CurrentEffect = "confirmed existing effect";
                current.NewAttemptCreated = false;
                current.DuplicateSubmissionCreated = false;
                current.DrawerOpen = false;
                current.RetryAsNewAttemptVisible = false;
                current.Message = "Existing effect verified; confirmed result recorded without duplicate submission.";
                if (latest is not null)
                {
                    latest.State = "confirmed";
                    latest.Result = request.Detail ?? "existing-effect-verified";
                }
            }
            else if (request.Observation == "absence-verified")
            {
                current.State = "failed";
                current.ConfirmedResult = false;
                current.Unresolved = false;
                current.CurrentEffect = "effect absent";
                current.NewAttemptCreated = false;
                current.DuplicateSubmissionCreated = false;
                current.RetryAsNewAttemptVisible = true;
                current.FailedRecordRetained = true;
                current.Message = "Verified absence of effect; the failed operation is eligible for another attributable attempt and the failed record is retained.";
                if (latest is not null)
                {
                    latest.State = "failed";
                    latest.Result = request.Detail ?? "absence-verified";
                }
            }
            else
            {
                current.State = "unresolved";
                current.ConfirmedResult = false;
                current.Unresolved = true;
                current.CurrentEffect = "unknown";
                current.NewAttemptCreated = false;
                current.DuplicateSubmissionCreated = false;
                current.RetryAsNewAttemptVisible = false;
                current.Message = "Unknown observations leave the operation unresolved; no new attempt was created.";
                if (latest is not null)
                {
                    latest.State = "unresolved";
                    latest.Result = request.Detail ?? "unknown";
                }
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("effect.result_observed", ctx, updated, request.Observation, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<EffectRetryResult> RetryAsNewAttemptAsync(string eventId, EffectRetryAttemptRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.NewAttemptId, nameof(request.NewAttemptId));
        V10Guard.Required(request.CurrentScopeKey, nameof(request.CurrentScopeKey));
        V10Guard.Required(request.CurrentTargetRevision, nameof(request.CurrentTargetRevision));
        V10Guard.NotNull(request.CompletedEffects, nameof(request.CompletedEffects));
        EffectRetryResult? result = null;
        var updated = await MutateOwnedAsync(eventId, ctx, current =>
        {
            if (current.State != "failed" || !current.RetryAsNewAttemptVisible)
            {
                throw V10Guard.Conflict("effect.retry_not_eligible", "F-INFO",
                    "Retry requires a failed operation after verified absence of effect.", ctx.TraceId);
            }

            if (current.Attempts.Any(attempt => attempt.AttemptId == request.NewAttemptId))
            {
                throw V10Guard.Conflict("effect.attempt_exists", "F-INFO",
                    "An attempt with this identity already exists; earlier attempt history is never overwritten.", ctx.TraceId);
            }

            if (request.CompletedEffects.Contains(current.ExpectedEffect, StringComparer.Ordinal))
            {
                current.State = "confirmed";
                current.ConfirmedResult = true;
                current.Unresolved = false;
                current.NewAttemptCreated = false;
                current.DuplicateSubmissionCreated = false;
                current.CurrentEffect = "completed effect already exists";
                current.RetryAsNewAttemptVisible = false;
                current.FailedRecordRetained = true;
                current.Message = "Completed effect already exists; no new attempt was created.";
                current.At = DateTimeOffset.UtcNow;
                result = new EffectRetryResult(current.EventId, "confirmed-existing-effect", NewAttemptCreated: false,
                    ConfirmedResult: true, DuplicateSubmissionCreated: false, RequiresOwnReview: false,
                    InheritsObsoleteApproval: false,
                    current.ActiveReview is null ? null : ToReview(current.ActiveReview),
                    request.CompletedEffects.ToArray(),
                    ToView(current), current.Message, DateTimeOffset.UtcNow);
                return current;
            }

            var scopeChanged = !string.Equals(request.CurrentScopeKey, current.ScopeKey, StringComparison.Ordinal);
            var revisionChanged = !string.Equals(request.CurrentTargetRevision, current.TargetRevision, StringComparison.Ordinal);
            var review = new StoredReview
            {
                ReviewId = "retry-review-" + request.NewAttemptId,
                EventId = current.EventId,
                TargetRevision = request.CurrentTargetRevision,
                ScopeKey = request.CurrentScopeKey,
                CompletedEffects = request.CompletedEffects.ToArray(),
                Approved = !scopeChanged && !revisionChanged,
                InheritedFromObsoleteApproval = false,
                PreviousApprovalRef = current.ActiveReview?.ReviewId,
                State = scopeChanged || revisionChanged ? "pending-review" : "approved",
                Reason = scopeChanged
                    ? "The current scope differs from the failed attempt; this retry requires its own applicable review."
                    : revisionChanged
                        ? "The current target revision differs from the failed attempt; this retry requires its own applicable review."
                        : "The retry was reviewed against the current scope, target revision and completed effects.",
                At = DateTimeOffset.UtcNow
            };
            current.ActiveReview = review;
            if (scopeChanged || revisionChanged)
            {
                current.State = "review-required";
                current.NewAttemptCreated = false;
                current.DuplicateSubmissionCreated = false;
                current.RetryAsNewAttemptVisible = false;
                current.Message = "The current scope or target revision changed; this retry requires its own applicable review and does not inherit the obsolete approval.";
                current.At = DateTimeOffset.UtcNow;
                result = new EffectRetryResult(current.EventId, "review-required", NewAttemptCreated: false,
                    ConfirmedResult: false, DuplicateSubmissionCreated: false, RequiresOwnReview: true,
                    InheritsObsoleteApproval: false, new EffectRetryReview(review.ReviewId, review.EventId,
                        review.TargetRevision, review.ScopeKey, review.CompletedEffects, review.Approved,
                        review.InheritedFromObsoleteApproval, review.PreviousApprovalRef, review.State,
                        review.Reason, review.At), request.CompletedEffects.ToArray(), ToView(current),
                    current.Message, DateTimeOffset.UtcNow);
                return current;
            }

            current.Attempts.Add(new StoredAttempt
            {
                AttemptId = request.NewAttemptId,
                AttemptNumber = current.Attempts.Count + 1,
                TargetRevision = request.CurrentTargetRevision,
                ScopeKey = request.CurrentScopeKey,
                State = "pending",
                Detail = "New attributable attempt after reconciliation; earlier attempts retained.",
                At = DateTimeOffset.UtcNow
            });
            current.State = "retry-pending";
            current.NewAttemptCreated = true;
            current.ConfirmedResult = false;
            current.DuplicateSubmissionCreated = false;
            current.RetryAsNewAttemptVisible = false;
            current.FailedRecordRetained = true;
            current.Message = "A new attributable attempt was created after rechecking scope, target revision and completed effects; earlier attempts are retained.";
            current.At = DateTimeOffset.UtcNow;
            result = new EffectRetryResult(current.EventId, "retry-created", NewAttemptCreated: true,
                ConfirmedResult: false, DuplicateSubmissionCreated: false, RequiresOwnReview: false,
                InheritsObsoleteApproval: false, new EffectRetryReview(review.ReviewId, review.EventId,
                    review.TargetRevision, review.ScopeKey, review.CompletedEffects, review.Approved,
                    review.InheritedFromObsoleteApproval, review.PreviousApprovalRef, review.State,
                    review.Reason, review.At), request.CompletedEffects.ToArray(), ToView(current),
                current.Message, DateTimeOffset.UtcNow);
            return current;
        }, ct).ConfigureAwait(false);
        var completed = result ?? throw new InvalidOperationException("The retry outcome was not produced.");
        await AuditAsync("effect.retry_attempt", ctx, updated, completed.Outcome, ct).ConfigureAwait(false);
        return completed;
    }

    private static EffectRetryReview ToReview(StoredReview review) =>
        new(
            review.ReviewId,
            review.EventId,
            review.TargetRevision,
            review.ScopeKey,
            review.CompletedEffects,
            review.Approved,
            review.InheritedFromObsoleteApproval,
            review.PreviousApprovalRef,
            review.State,
            review.Reason,
            review.At);

    private static UncertainEffectEventView ToView(StoredEvent current)
    {
        var attempts = current.Attempts.Select(attempt => new EffectAttemptView(
            attempt.AttemptId, attempt.AttemptNumber, attempt.TargetRevision, attempt.ScopeKey,
            attempt.State, attempt.SubmittedReceipt, attempt.Result, attempt.Detail, attempt.At)).ToArray();
        var review = current.ActiveReview is null ? null : new EffectRetryReview(
            current.ActiveReview.ReviewId, current.ActiveReview.EventId, current.ActiveReview.TargetRevision,
            current.ActiveReview.ScopeKey, current.ActiveReview.CompletedEffects,
            current.ActiveReview.Approved, current.ActiveReview.InheritedFromObsoleteApproval,
            current.ActiveReview.PreviousApprovalRef, current.ActiveReview.State,
            current.ActiveReview.Reason, current.ActiveReview.At);
        var calloutExplanation = current.State switch
        {
            "confirmed" => "Existing effect verified; confirmed without duplicate submission.",
            "failed" => "Verified absence of effect; failed record retained and a new attributable attempt is eligible.",
            "unresolved" => "Unknown observations leave the operation unresolved; no new attempt was created.",
            "review-required" => "Changed scope or target revision requires its own applicable review; no new attempt was created yet.",
            "retry-pending" => "A new attributable attempt was created; earlier attempt history is retained.",
            _ => "No new attempt will be created yet; reconcile the uncertain effect before retry."
        };
        var rows = new[]
        {
            new EffectPropertyRow("Event", current.EventId),
            new EffectPropertyRow("Submitted receipt", current.SubmittedReceipt),
            new EffectPropertyRow("Expected target", $"{current.Target.ResourceId}@{current.TargetRevision}"),
            new EffectPropertyRow("Current effect", current.CurrentEffect)
        };
        return new UncertainEffectEventView(
            current.EventId,
            current.PrincipalId,
            current.TaskId,
            current.ActionId,
            current.Target,
            current.TargetRevision,
            current.ScopeKey,
            current.SubmittedReceipt,
            current.ExpectedEffect,
            current.CurrentEffect,
            current.State,
            current.ConfirmedResult,
            current.Unresolved,
            current.NewAttemptCreated,
            current.DuplicateSubmissionCreated,
            CalloutVisible: current.State is "uncertain" or "unresolved",
            CalloutPlacement: "beneath-evidence-actions",
            HighlightedEdge: true,
            CalloutExplanation: calloutExplanation,
            CalloutActionLabel: "Reconcile result",
            CalloutActionIcon: ResultIcon,
            CalloutActionKind: "reconcile-before-retry",
            current.DrawerOpen,
            DrawerTitle: "Reconcile uncertain effect",
            PropertyRows: rows,
            CheckResultActionVisible: current.State is not "confirmed",
            CheckResultIcon: ResultIcon,
            CloseWithoutRetryVisible: current.State is not "confirmed",
            current.RetryAsNewAttemptVisible,
            RetryActionIcon: RetryIcon,
            RetryExplanation: current.RetryAsNewAttemptVisible
                ? "The failed record is retained; Retry creates a new attributable attempt after rechecking current scope, target revision and completed effects."
                : null,
            current.FailedRecordRetained,
            attempts,
            review,
            current.Message,
            current.At);
    }

    private async Task<StoredEvent> ReadOwnedAsync(string eventId, RequestContext ctx, CancellationToken ct)
    {
        var eventState = await _state.ReadAsync(persisted =>
            persisted.Events.TryGetValue(eventId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (eventState is null)
        {
            throw V10Guard.NotFound("effect.not_found", "F-INFO", "The uncertain-effect event does not exist.");
        }

        if (!string.Equals(eventState.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("effect.permission_denied", "F-INFO",
                "The uncertain-effect event belongs to another principal.", ctx.TraceId);
        }

        return eventState;
    }

    private async Task<StoredEvent> MutateOwnedAsync(string eventId, RequestContext ctx,
        Func<StoredEvent, StoredEvent> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Events.TryGetValue(eventId, out var current))
                {
                    throw V10Guard.NotFound("effect.not_found", "F-INFO", "The uncertain-effect event does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("effect.permission_denied", "F-INFO",
                        "The uncertain-effect event belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Events[eventId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredEvent current, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(current.EventId, current.PrincipalId, "effect.event"), current.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class UncertainEffectStore
    {
        public Dictionary<string, StoredEvent> Events { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredEvent
    {
        public string EventId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ActionId { get; set; } = string.Empty;
        public ResourceRef Target { get; set; } = new("", "", "");
        public string TargetRevision { get; set; } = string.Empty;
        public string SubmittedReceipt { get; set; } = string.Empty;
        public string ExpectedEffect { get; set; } = string.Empty;
        public string CurrentEffect { get; set; } = string.Empty;
        public string ScopeKey { get; set; } = string.Empty;
        public string State { get; set; } = "uncertain";
        public bool ConfirmedResult { get; set; }
        public bool Unresolved { get; set; } = true;
        public bool NewAttemptCreated { get; set; }
        public bool DuplicateSubmissionCreated { get; set; }
        public bool DrawerOpen { get; set; }
        public bool RetryAsNewAttemptVisible { get; set; }
        public bool FailedRecordRetained { get; set; }
        public List<StoredAttempt> Attempts { get; set; } = [];
        public StoredReview? ActiveReview { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAttempt
    {
        public string AttemptId { get; set; } = string.Empty;
        public int AttemptNumber { get; set; }
        public string TargetRevision { get; set; } = string.Empty;
        public string ScopeKey { get; set; } = string.Empty;
        public string State { get; set; } = "uncertain";
        public string? SubmittedReceipt { get; set; }
        public string? Result { get; set; }
        public string? Detail { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredReview
    {
        public string ReviewId { get; set; } = string.Empty;
        public string EventId { get; set; } = string.Empty;
        public string TargetRevision { get; set; } = string.Empty;
        public string ScopeKey { get; set; } = string.Empty;
        public IReadOnlyList<string> CompletedEffects { get; set; } = [];
        public bool Approved { get; set; }
        public bool InheritedFromObsoleteApproval { get; set; }
        public string? PreviousApprovalRef { get; set; }
        public string State { get; set; } = "pending-review";
        public string Reason { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
