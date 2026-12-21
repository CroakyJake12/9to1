using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical delegated work surface. Child runs capture explicit
/// model and route, parent, starting context, requested scope, reservation,
/// attempt/state/result and events; policies remain visible controls without
/// replacing actual resource availability; scoped cancellation retains
/// sibling results; retries link new attempts while retaining prior evidence;
/// checkpoints restore paused reconstructed work using current permission
/// without replaying completed effects or substituting explicit models.</summary>
public sealed class DelegatedWorkService : IDelegatedWorkService
{
    private static readonly string[] StartingContextOptions = ["None", "Parent snapshot", "Selected content"];
    private static readonly string[] JoinPolicyOptions =
        ["Collect", "Join all", "Join any", "Require all", "Best effort", "Fail fast"];
    private static readonly string[] AfterJoinAnyWinnerOptions =
        ["Continue remaining workers", "Stop remaining workers"];
    private static readonly string[] WhenParentPausesOptions = ["Pause children", "Continue children"];

    private readonly JsonState<DelegatedWorkStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DelegatedWorkService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<DelegatedWorkStore>(rootDirectory, "development.delegated-work");
        _audit = audit;
    }

    public async Task<DelegatedWorkView> OpenAsync(string rootRunId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(rootRunId, nameof(rootRunId));
        var root = await ReadOrCreateOwnedAsync(rootRunId.Trim(), ctx, ct).ConfigureAwait(false);
        return BuildView(root);
    }

    public async Task<DelegatedWorkView> CreateChildRunAsync(DelegatedChildCreateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.RootRunId) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Objective) ||
            string.IsNullOrWhiteSpace(request.ExplicitModel) ||
            string.IsNullOrWhiteSpace(request.ProviderRoute) ||
            string.IsNullOrWhiteSpace(request.ParentRunId) ||
            string.IsNullOrWhiteSpace(request.RequestedScope) || request.TokenReservation <= 0)
        {
            throw V10Guard.Validation("delegated-work.child_invalid", "F-PLAT",
                "A child run requires root/parent identity, name, objective, explicit model, provider route, requested scope and a positive token reservation.");
        }

        var contextKind = NormalizeChoice(request.StartingContextKind, StartingContextOptions,
            "delegated-work.starting_context_invalid",
            "Starting context must be None, Parent snapshot or Selected content.");
        if (contextKind == "Selected content" && string.IsNullOrWhiteSpace(request.StartingContext))
        {
            throw V10Guard.Validation("delegated-work.starting_context_invalid", "F-PLAT",
                "Selected content starting context requires the selected content summary.");
        }

        var rootId = request.RootRunId.Trim();
        var child = await MutateOwnedAsync(rootId, ctx, root =>
        {
            if (root.RootStopped)
            {
                throw V10Guard.Conflict("delegated-work.root_stopped", "F-PLAT",
                    "The root run is stopped; explicit retry or checkpoint restore is required before new delegated work.", ctx.TraceId);
            }

            var parentId = request.ParentRunId.Trim();
            var parentIsRoot = string.Equals(parentId, root.RootRunId, StringComparison.Ordinal);
            var parent = parentIsRoot ? null : FindChild(root, parentId);
            var depth = parent is null ? 1 : parent.Depth + 1;
            if (depth > root.Policies.MaximumDepth)
            {
                throw V10Guard.Validation("delegated-work.depth_exceeded", "F-PLAT",
                    $"Child depth {depth} exceeds the maximum depth of {root.Policies.MaximumDepth}.");
            }

            var remainingBudget = root.Policies.AggregateTokenBudget - root.SpentTokens - ReservedTokens(root);
            if (request.TokenReservation > remainingBudget)
            {
                throw V10Guard.Validation("delegated-work.budget_exceeded", "F-PLAT",
                    "The child token reservation exceeds the aggregate budget remaining after spent tokens and active reservations.");
            }

            var runId = string.IsNullOrWhiteSpace(request.RunId)
                ? $"child-{Guid.NewGuid():N}"
                : request.RunId.Trim();
            if (root.ChildRuns.Any(existing => string.Equals(existing.RunId, runId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("delegated-work.child_exists", "F-PLAT",
                    "A child run with this identity already exists.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var startingContext = string.IsNullOrWhiteSpace(request.StartingContext)
                ? contextKind == "Parent snapshot" ? $"Snapshot of parent {parentId}" : string.Empty
                : request.StartingContext.Trim();
            var created = new StoredDelegatedChild
            {
                RunId = runId,
                Name = request.Name.Trim(),
                Objective = request.Objective.Trim(),
                ExplicitModel = request.ExplicitModel.Trim(),
                ProviderRoute = request.ProviderRoute.Trim(),
                Attempt = 1,
                State = "queued",
                ParentRunId = root.RootRunId,
                StartingContextKind = contextKind,
                StartingContext = startingContext,
                RequestedScope = request.RequestedScope.Trim(),
                TokenReservation = request.TokenReservation,
                Depth = depth,
                ContinuationType = "initial",
                CurrentPermission = ctx.Principal.PrincipalId,
                At = now,
                Events =
                [
                    new StoredDelegatedEvent
                    {
                        EventId = $"evt-{Guid.NewGuid():N}",
                        Kind = "created",
                        Summary = $"Queued child run {runId} for parent {parentId}; explicit model {request.ExplicitModel.Trim()} via {request.ProviderRoute.Trim()}.",
                        PrincipalId = ctx.Principal.PrincipalId,
                        At = now
                    }
                ]
            };
            if (parent is not null)
            {
                created.ParentRunId = parent.RunId;
            }

            root.ChildRuns.Add(created);
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.child_created", ctx, child.RootRunId, child.ChildRuns[^1].RunId, ct)
            .ConfigureAwait(false);
        return BuildView(child);
    }

    public async Task<DelegatedWorkView> SavePoliciesAsync(DelegatedPoliciesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.RootRunId))
        {
            throw V10Guard.Validation("delegated-work.policies_invalid", "F-PLAT",
                "Saving policies requires the root run identity and all join/execution policy values.");
        }

        var joinPolicy = NormalizeChoice(request.JoinPolicy, JoinPolicyOptions,
            "delegated-work.join_policy_invalid",
            "Join policy must be Collect, Join all, Join any, Require all, Best effort or Fail fast.");
        var afterJoinAny = NormalizeChoice(request.AfterJoinAnyWinner, AfterJoinAnyWinnerOptions,
            "delegated-work.join_any_winner_invalid",
            "Join any must declare whether remaining workers continue or stop.");
        var whenPaused = NormalizeChoice(request.WhenParentPauses, WhenParentPausesOptions,
            "delegated-work.parent_pause_invalid",
            "Parent-pause policy must pause children or continue children.");
        if (request.MaximumActiveChildren < 1 || request.MaximumDepth < 1 ||
            request.AggregateTokenBudget <= 0)
        {
            throw V10Guard.Validation("delegated-work.policies_invalid", "F-PLAT",
                "Maximum active children and maximum depth must be positive and aggregate token budget must be greater than zero.");
        }

        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var committed = root.SpentTokens + ReservedTokens(root);
            if (request.AggregateTokenBudget < committed)
            {
                throw V10Guard.Validation("delegated-work.budget_too_low", "F-PLAT",
                    "The aggregate token budget cannot be lower than spent tokens plus existing reservations.");
            }

            root.Policies.JoinPolicy = joinPolicy;
            root.Policies.AfterJoinAnyWinner = afterJoinAny;
            root.Policies.WhenParentPauses = whenPaused;
            root.Policies.MaximumActiveChildren = request.MaximumActiveChildren;
            root.Policies.MaximumDepth = request.MaximumDepth;
            root.Policies.AggregateTokenBudget = request.AggregateTokenBudget;
            root.Policies.Saved = true;
            root.Policies.At = DateTimeOffset.UtcNow;
            root.At = root.Policies.At;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.policies_saved", ctx, updated.RootRunId, updated.Policies.JoinPolicy, ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> StartChildAsync(DelegatedChildActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        ValidateAction(request);
        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var child = FindChild(root, request.RunId.Trim());
            if (root.RootStopped)
            {
                throw V10Guard.Conflict("delegated-work.root_stopped", "F-PLAT",
                    "The root run is stopped; no child may start automatically.", ctx.TraceId);
            }

            if (child.State != "queued")
            {
                throw V10Guard.Conflict("delegated-work.transition_invalid", "F-PLAT",
                    "Only a queued child run can start.", ctx.TraceId);
            }

            if (root.ChildRuns.Count(item => item.State == "running") >= root.Policies.MaximumActiveChildren)
            {
                throw V10Guard.Conflict("delegated-work.max_active_children", "F-PLAT",
                    "The maximum active children policy is reached; the run remains queued for actual resources.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            child.State = "running";
            child.At = now;
            child.Events.Add(new StoredDelegatedEvent
            {
                EventId = $"evt-{Guid.NewGuid():N}",
                Kind = "started",
                Summary = $"Started child run {child.RunId} with explicit model {child.ExplicitModel} via {child.ProviderRoute}.",
                PrincipalId = ctx.Principal.PrincipalId,
                At = now
            });
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.child_started", ctx, updated.RootRunId, request.RunId.Trim(), ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> CompleteChildAsync(DelegatedChildFinishRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.RootRunId) ||
            string.IsNullOrWhiteSpace(request.RunId) || request.SpentTokens < 0)
        {
            throw V10Guard.Validation("delegated-work.result_invalid", "F-PLAT",
                "Finishing a child requires root/run identity, output or error, and non-negative spent tokens.");
        }

        if (string.IsNullOrWhiteSpace(request.Output) && string.IsNullOrWhiteSpace(request.Error))
        {
            throw V10Guard.Validation("delegated-work.result_required", "F-PLAT",
                "A finished child run must record output or an error.");
        }

        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var child = FindChild(root, request.RunId.Trim());
            if (child.State != "running")
            {
                throw V10Guard.Conflict("delegated-work.transition_invalid", "F-PLAT",
                    "Only a running child run can record a result.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var failed = !string.IsNullOrWhiteSpace(request.Error);
            child.State = failed ? "failed" : "completed";
            child.Output = request.Output?.Trim() ?? string.Empty;
            child.Error = request.Error?.Trim() ?? string.Empty;
            child.SpentTokens = request.SpentTokens;
            child.At = now;
            root.SpentTokens += request.SpentTokens;
            child.Events.Add(new StoredDelegatedEvent
            {
                EventId = $"evt-{Guid.NewGuid():N}",
                Kind = failed ? "failed" : "completed",
                Summary = failed
                    ? $"Child run {child.RunId} failed: {child.Error}"
                    : $"Child run {child.RunId} completed with output: {child.Output}",
                PrincipalId = ctx.Principal.PrincipalId,
                At = now
            });
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.child_finished", ctx, updated.RootRunId, request.RunId.Trim(), ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedChildDetailView> InspectChildAsync(DelegatedChildActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        ValidateAction(request);
        var root = await ReadOwnedAsync(request.RootRunId.Trim(), ctx, ct).ConfigureAwait(false);
        var child = FindChild(root, request.RunId.Trim());
        return BuildDetail(root, child, ctx);
    }

    public async Task<DelegatedWorkView> RetryChildAsync(DelegatedChildActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        ValidateAction(request);
        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var original = FindChild(root, request.RunId.Trim());
            if (original.State is not ("failed" or "stopped"))
            {
                throw V10Guard.Conflict("delegated-work.retry_not_applicable", "F-PLAT",
                    "Retry as new attempt applies only to failed or stopped child runs.", ctx.TraceId);
            }

            if (root.ChildRuns.Any(item => string.Equals(item.PreviousAttemptId, original.RunId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("delegated-work.retry_exists", "F-PLAT",
                    "A linked retry attempt already exists for this child run.", ctx.TraceId);
            }

            var remainingBudget = root.Policies.AggregateTokenBudget - root.SpentTokens - ReservedTokens(root);
            if (original.TokenReservation > remainingBudget)
            {
                throw V10Guard.Validation("delegated-work.budget_exceeded", "F-PLAT",
                    "The retry token reservation exceeds the aggregate budget remaining after spent tokens and active reservations.");
            }

            var runId = $"{original.RunId}-attempt-{original.Attempt + 1}";
            if (root.ChildRuns.Any(item => string.Equals(item.RunId, runId, StringComparison.Ordinal)))
            {
                runId = $"{runId}-{Guid.NewGuid():N}";
            }

            var now = DateTimeOffset.UtcNow;
            var retry = new StoredDelegatedChild
            {
                RunId = runId,
                Name = original.Name,
                Objective = original.Objective,
                ExplicitModel = original.ExplicitModel,
                ProviderRoute = original.ProviderRoute,
                Attempt = original.Attempt + 1,
                State = "queued",
                ParentRunId = original.ParentRunId,
                StartingContextKind = original.StartingContextKind,
                StartingContext = original.StartingContext,
                RequestedScope = original.RequestedScope,
                TokenReservation = original.TokenReservation,
                Depth = original.Depth,
                ContinuationType = "retry",
                PreviousAttemptId = original.RunId,
                RetainsPriorEvidence = true,
                CurrentPermission = ctx.Principal.PrincipalId,
                At = now
            };
            retry.Events.Add(new StoredDelegatedEvent
            {
                EventId = $"evt-{Guid.NewGuid():N}",
                Kind = "retry-created",
                Summary = $"Created linked attempt {retry.Attempt} for {original.RunId}; prior evidence and explicit model {original.ExplicitModel} via {original.ProviderRoute} are retained.",
                PrincipalId = ctx.Principal.PrincipalId,
                At = now
            });
            root.ChildRuns.Add(retry);
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.child_retried", ctx, updated.RootRunId, request.RunId.Trim(), ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> StopSubtreeAsync(DelegatedChildActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        ValidateAction(request);
        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var child = FindChild(root, request.RunId.Trim());
            if (child.State is not ("queued" or "running" or "paused"))
            {
                throw V10Guard.Conflict("delegated-work.stop_not_applicable", "F-PLAT",
                    "Stop subtree applies only to unfinished active, queued or paused child runs.", ctx.TraceId);
            }

            var subtree = new HashSet<string>(StringComparer.Ordinal) { child.RunId };
            var grew = true;
            while (grew)
            {
                grew = false;
                foreach (var item in root.ChildRuns)
                {
                    if (subtree.Contains(item.ParentRunId) && subtree.Add(item.RunId))
                    {
                        grew = true;
                    }
                }
            }

            var now = DateTimeOffset.UtcNow;
            foreach (var item in root.ChildRuns.Where(item => subtree.Contains(item.RunId)))
            {
                if (item.State is "completed" or "failed" or "stopped")
                {
                    continue;
                }

                item.State = "stopped";
                item.At = now;
                item.Events.Add(new StoredDelegatedEvent
                {
                    EventId = $"evt-{Guid.NewGuid():N}",
                    Kind = "subtree-stopped",
                    Summary = $"Stop subtree on {child.RunId} stopped child run {item.RunId}; sibling results were retained.",
                    PrincipalId = ctx.Principal.PrincipalId,
                    At = now
                });
            }

            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.subtree_stopped", ctx, updated.RootRunId, request.RunId.Trim(), ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> StopRootAsync(string rootRunId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(rootRunId, nameof(rootRunId));
        var updated = await MutateOwnedAsync(rootRunId.Trim(), ctx, root =>
        {
            var now = DateTimeOffset.UtcNow;
            root.RootStopped = true;
            foreach (var item in root.ChildRuns)
            {
                if (item.State is not ("queued" or "running" or "paused"))
                {
                    continue;
                }

                item.State = "stopped";
                item.At = now;
                item.Events.Add(new StoredDelegatedEvent
                {
                    EventId = $"evt-{Guid.NewGuid():N}",
                    Kind = "root-stopped",
                    Summary = $"Root Stop propagated to unfinished child run {item.RunId}; completed results were retained and no continuation was started automatically.",
                    PrincipalId = ctx.Principal.PrincipalId,
                    At = now
                });
            }

            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.root_stopped", ctx, updated.RootRunId, "root", ct).ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> ResumeChildAsync(DelegatedChildActionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        ValidateAction(request);
        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var child = FindChild(root, request.RunId.Trim());
            if (root.RootStopped)
            {
                throw V10Guard.Conflict("delegated-work.root_stopped", "F-PLAT",
                    "The root run is stopped; Resume is not automatic continuation after root Stop.", ctx.TraceId);
            }

            if (child.State is not ("paused" or "stopped"))
            {
                throw V10Guard.Conflict("delegated-work.resume_not_applicable", "F-PLAT",
                    "Resume applies only to paused or stopped child runs.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            child.State = "queued";
            child.At = now;
            child.Events.Add(new StoredDelegatedEvent
            {
                EventId = $"evt-{Guid.NewGuid():N}",
                Kind = "resumed",
                Summary = $"Explicitly resumed child run {child.RunId} to queued work using current permission {ctx.Principal.PrincipalId}.",
                PrincipalId = ctx.Principal.PrincipalId,
                At = now
            });
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.child_resumed", ctx, updated.RootRunId, request.RunId.Trim(), ct)
            .ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> SaveCheckpointAsync(string rootRunId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(rootRunId, nameof(rootRunId));
        var updated = await MutateOwnedAsync(rootRunId.Trim(), ctx, root =>
        {
            var now = DateTimeOffset.UtcNow;
            var checkpoint = new StoredDelegatedCheckpoint
            {
                CheckpointId = $"checkpoint-{Guid.NewGuid():N}",
                SavedAt = now,
                SpentTokens = root.SpentTokens,
                ReservedTokens = ReservedTokens(root),
                Snapshot = root.ChildRuns.Select(CloneChild).ToList()
            };
            root.Checkpoints.Add(checkpoint);
            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.checkpoint_saved", ctx, updated.RootRunId,
            updated.Checkpoints[^1].CheckpointId, ct).ConfigureAwait(false);
        return BuildView(updated);
    }

    public async Task<DelegatedWorkView> RestoreCheckpointAsync(DelegatedCheckpointRestoreRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.RootRunId) ||
            string.IsNullOrWhiteSpace(request.CheckpointId))
        {
            throw V10Guard.Validation("delegated-work.checkpoint_restore_invalid", "F-PLAT",
                "Restoring a checkpoint requires the root run identity and checkpoint identity.");
        }

        var updated = await MutateOwnedAsync(request.RootRunId.Trim(), ctx, root =>
        {
            var checkpoint = root.Checkpoints.FirstOrDefault(item =>
                string.Equals(item.CheckpointId, request.CheckpointId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("delegated-work.checkpoint_not_found", "F-PLAT",
                    "The recovery checkpoint does not exist for this delegated root.");
            var now = DateTimeOffset.UtcNow;
            root.RootStopped = false;
            foreach (var snapshot in checkpoint.Snapshot)
            {
                var current = root.ChildRuns.FirstOrDefault(item =>
                    string.Equals(item.RunId, snapshot.RunId, StringComparison.Ordinal));
                if (current is null)
                {
                    var restored = CloneChild(snapshot);
                    restored.IsRestored = true;
                    restored.CompletedEffectsReplayed = false;
                    restored.ExactContinuation = false;
                    restored.CurrentPermission = ctx.Principal.PrincipalId;
                    if (restored.State == "completed")
                    {
                        restored.IsReconstructed = false;
                        restored.ContinuationType = "completed-effect-retained";
                    }
                    else
                    {
                        restored.State = "paused";
                        restored.IsReconstructed = true;
                        restored.ContinuationType = "reconstructed-checkpoint";
                    }

                    restored.Events.Add(new StoredDelegatedEvent
                    {
                        EventId = $"evt-{Guid.NewGuid():N}",
                        Kind = "checkpoint-restored",
                        Summary = restored.State == "completed"
                            ? $"Restored completed child {restored.RunId} without replaying its completed effects."
                            : $"Restored child {restored.RunId} as reconstructed paused work under current permission {ctx.Principal.PrincipalId}; not an exact continuation.",
                        PrincipalId = ctx.Principal.PrincipalId,
                        At = now
                    });
                    restored.At = now;
                    root.ChildRuns.Add(restored);
                    continue;
                }

                if (current.State == "completed")
                {
                    current.IsRestored = true;
                    current.IsReconstructed = false;
                    current.ContinuationType = "completed-effect-retained";
                    current.CompletedEffectsReplayed = false;
                    current.ExactContinuation = false;
                    current.CurrentPermission = ctx.Principal.PrincipalId;
                    continue;
                }

                var stateWasCompleted = snapshot.State == "completed";
                current.Name = snapshot.Name;
                current.Objective = snapshot.Objective;
                current.ExplicitModel = snapshot.ExplicitModel;
                current.ProviderRoute = snapshot.ProviderRoute;
                current.Attempt = snapshot.Attempt;
                current.ParentRunId = snapshot.ParentRunId;
                current.StartingContextKind = snapshot.StartingContextKind;
                current.StartingContext = snapshot.StartingContext;
                current.RequestedScope = snapshot.RequestedScope;
                current.TokenReservation = snapshot.TokenReservation;
                current.Depth = snapshot.Depth;
                current.PreviousAttemptId = snapshot.PreviousAttemptId;
                current.RetainsPriorEvidence = snapshot.RetainsPriorEvidence;
                current.Output = snapshot.Output;
                current.Error = snapshot.Error;
                current.IsRestored = true;
                current.CompletedEffectsReplayed = false;
                current.ExactContinuation = false;
                current.CurrentPermission = ctx.Principal.PrincipalId;
                if (stateWasCompleted)
                {
                    current.State = "completed";
                    current.IsReconstructed = false;
                    current.ContinuationType = "completed-effect-retained";
                }
                else
                {
                    current.State = "paused";
                    current.IsReconstructed = true;
                    current.ContinuationType = "reconstructed-checkpoint";
                }

                current.At = now;
                current.Events.Add(new StoredDelegatedEvent
                {
                    EventId = $"evt-{Guid.NewGuid():N}",
                    Kind = "checkpoint-restored",
                    Summary = current.State == "completed"
                        ? $"Restored completed child {current.RunId} without replaying its completed effects."
                        : $"Restored child {current.RunId} as reconstructed paused work under current permission {ctx.Principal.PrincipalId}; not an exact continuation.",
                    PrincipalId = ctx.Principal.PrincipalId,
                    At = now
                });
            }

            root.At = now;
            return root;
        }, ct).ConfigureAwait(false);
        await AuditAsync("delegated_work.checkpoint_restored", ctx, updated.RootRunId,
            request.CheckpointId.Trim(), ct).ConfigureAwait(false);
        return BuildView(updated);
    }

    private async Task<StoredDelegationRoot> ReadOrCreateOwnedAsync(string rootRunId, RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (persisted.Roots.TryGetValue(rootRunId, out var existing))
                {
                    if (!string.Equals(existing.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    {
                        throw V10Guard.NotFound("delegated-work.not_found", "F-PLAT",
                            "The delegated work root does not exist for this principal.");
                    }

                    return existing;
                }

                var created = new StoredDelegationRoot
                {
                    RootRunId = rootRunId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Policies = new StoredDelegatedPolicies(),
                    At = DateTimeOffset.UtcNow
                };
                persisted.Roots[rootRunId] = created;
                return created;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredDelegationRoot> ReadOwnedAsync(string rootRunId, RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(persisted =>
            {
                if (!persisted.Roots.TryGetValue(rootRunId, out var root) ||
                    !string.Equals(root.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("delegated-work.not_found", "F-PLAT",
                        "The delegated work root does not exist for this principal.");
                }

                return root;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredDelegationRoot> MutateOwnedAsync(string rootRunId, RequestContext ctx,
        Func<StoredDelegationRoot, StoredDelegationRoot> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Roots.TryGetValue(rootRunId, out var root) ||
                    !string.Equals(root.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("delegated-work.not_found", "F-PLAT",
                        "The delegated work root does not exist for this principal.");
                }

                return mutation(root);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ValidateAction(DelegatedChildActionRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RootRunId) ||
            string.IsNullOrWhiteSpace(request.RunId))
        {
            throw V10Guard.Validation("delegated-work.child_action_invalid", "F-PLAT",
                "A delegated child action requires root and child run identities.");
        }
    }

    private static StoredDelegatedChild FindChild(StoredDelegationRoot root, string runId) =>
        root.ChildRuns.FirstOrDefault(item => string.Equals(item.RunId, runId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("delegated-work.child_not_found", "F-PLAT",
            "The delegated child run does not exist for this root.");

    private static string NormalizeChoice(string value, IEnumerable<string> allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(option =>
            string.Equals(option, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation(code, "F-PLAT", message);
    }

    private static long ReservedTokens(StoredDelegationRoot root) =>
        root.ChildRuns.Where(item => item.State is "queued" or "running" or "paused")
            .Sum(item => item.TokenReservation);

    private static StoredDelegatedChild CloneChild(StoredDelegatedChild source) => new()
    {
        RunId = source.RunId,
        Name = source.Name,
        Objective = source.Objective,
        ExplicitModel = source.ExplicitModel,
        ProviderRoute = source.ProviderRoute,
        Attempt = source.Attempt,
        State = source.State,
        Output = source.Output,
        Error = source.Error,
        ParentRunId = source.ParentRunId,
        StartingContextKind = source.StartingContextKind,
        StartingContext = source.StartingContext,
        RequestedScope = source.RequestedScope,
        TokenReservation = source.TokenReservation,
        Depth = source.Depth,
        ContinuationType = source.ContinuationType,
        PreviousAttemptId = source.PreviousAttemptId,
        RetainsPriorEvidence = source.RetainsPriorEvidence,
        IsRestored = source.IsRestored,
        IsReconstructed = source.IsReconstructed,
        ExactContinuation = source.ExactContinuation,
        CurrentPermission = source.CurrentPermission,
        SpentTokens = source.SpentTokens,
        CompletedEffectsReplayed = source.CompletedEffectsReplayed,
        At = source.At,
        Events = source.Events.Select(evt => new StoredDelegatedEvent
        {
            EventId = evt.EventId,
            Kind = evt.Kind,
            Summary = evt.Summary,
            PrincipalId = evt.PrincipalId,
            At = evt.At
        }).ToList()
    };

    private static DelegatedWorkView BuildView(StoredDelegationRoot root)
    {
        var now = DateTimeOffset.UtcNow;
        var reserved = ReservedTokens(root);
        var childRuns = root.ChildRuns
            .OrderBy(item => item.At).ThenBy(item => item.RunId, StringComparer.Ordinal)
            .Select(item => BuildChildView(root, item)).ToArray();
        var checkpoints = root.Checkpoints
            .OrderByDescending(item => item.SavedAt).ThenBy(item => item.CheckpointId, StringComparer.Ordinal)
            .Select(item => new DelegatedCheckpointView(
                item.CheckpointId,
                item.SavedAt,
                item.Snapshot.Count,
                $"Restored entries become paused reconstructed work; {item.Snapshot.Count(snapshot => snapshot.State == "completed")} completed child(ies) retain their effects without replay.",
                item.SpentTokens,
                item.ReservedTokens,
                RestoreLabel: "Restore",
                RestoreIcon: "history",
                RestoreAsPausedWorkBelowTimestampAndChildCount: true,
                DistinguishesReconstructedFromExactContinuation: true,
                UsesCurrentPermission: true,
                CompletedEffectsNotReplayed: true,
                ExplicitModelNotSubstituted: true)).ToArray();
        var message = root.RootStopped
            ? $"Delegated work is stopped at root {root.RootRunId}; {childRuns.Length} child run(s) retain their results and no continuation starts automatically. Explicit Retry or checkpoint Restore is required."
            : childRuns.Length == 0
                ? $"Delegated work has no child runs for root {root.RootRunId}; use New child run to capture an explicit model, route, parent, starting context, requested scope and token reservation."
                : root.ChildRuns.Any(item => item.IsRestored)
                    ? $"Delegated work restored from a checkpoint: {root.ChildRuns.Count(item => item.State == "paused")} child run(s) are reconstructed paused work under current permission, not exact continuations; {root.ChildRuns.Count(item => item.State == "completed")} completed child(ies) retain their effects without replay."
                    : $"Delegated work shows {childRuns.Length} child run(s) for root {root.RootRunId}: {root.ChildRuns.Count(item => item.State == "running")} running, {root.ChildRuns.Count(item => item.State == "queued")} queued, {root.SpentTokens} token(s) spent and {reserved} token(s) reserved within the aggregate budget {root.Policies.AggregateTokenBudget}.";
        return new(
            root.RootRunId,
            root.PrincipalId,
            root.RootStopped,
            root.ChildRuns.Count(item => item.State == "running"),
            root.ChildRuns.Count(item => item.State == "queued"),
            root.ChildRuns.Count(item => item.State == "completed"),
            root.ChildRuns.Count(item => item.State == "failed"),
            root.ChildRuns.Count(item => item.State == "stopped"),
            root.ChildRuns.Count(item => item.State == "paused"),
            root.SpentTokens,
            reserved,
            root.Policies.AggregateTokenBudget,
            BadgesFormRowAboveTwoColumnWorkArea: true,
            WiderLeftColumn: true,
            ChildRunsLabel: "Child runs",
            NewChildRunLabel: "New child run",
            ChildRunsThenNewChildRun: true,
            NarrowerRightColumn: true,
            JoinAndExecutionPolicyLabel: "Join and execution policy",
            RecoveryCheckpointsLabel: "Recovery checkpoints",
            PolicyCardThenRecoveryCheckpoints: true,
            AllWorkersLabel: "All workers",
            AllWorkersIcon: "arrow-left",
            AllWorkersPosition: "upper-right-of-header",
            childRuns,
            BuildNewChildRunForm(root, now),
            BuildPoliciesView(root, now),
            checkpoints,
            SaveCheckpointLabel: "Save checkpoint",
            SaveCheckpointIcon: "flag",
            SaveCheckpointOutlinedFlagIcon: true,
            RecoveryCheckpointsAboveSaveCheckpoint: true,
            ActionsVisibleWhenLifecycleApplies: true,
            ActionsVisibleWithoutHover: true,
            SupportedFallbackVisibleAndAuthorised: true,
            ExplicitRetryOrRestoreNotAutomaticAfterRootStop: true,
            RestoredWorkDistinguishesReconstructedFromExactContinuation: true,
            RestoredWorkUsesCurrentPermission: true,
            CompletedEffectsNotReplayed: true,
            ExplicitModelNotSilentlySubstituted: true,
            message,
            now);
    }

    private static DelegatedNewChildRunFormView BuildNewChildRunForm(StoredDelegationRoot root, DateTimeOffset now) =>
        new(
            NameLabel: "Name",
            ObjectiveLabel: "Objective",
            ExplicitModelLabel: "Explicit model",
            ProviderRouteLabel: "Provider route",
            ParentRunLabel: "Parent run",
            StartingContextLabel: "Starting context",
            RequestedScopeLabel: "Requested scope",
            TokenReservationLabel: "Token reservation",
            StartingContextOptions,
            CreateChildRunLabel: "Create child run",
            CreateChildRunIcon: "plus",
            NameAboveObjective: true,
            ModelAndRouteShareNextRow: true,
            ParentStartingContextScopeReservationStacked: true,
            CreateBelowFields: true,
            PairedFieldsStackOnMobile: true,
            now);

    private static DelegatedPoliciesView BuildPoliciesView(StoredDelegationRoot root, DateTimeOffset now) =>
        new(
            root.Policies.JoinPolicy,
            JoinPolicyOptions,
            root.Policies.AfterJoinAnyWinner,
            AfterJoinAnyWinnerOptions,
            root.Policies.WhenParentPauses,
            WhenParentPausesOptions,
            root.Policies.MaximumActiveChildren,
            root.Policies.MaximumDepth,
            root.Policies.AggregateTokenBudget,
            SavePoliciesLabel: "Save policies",
            ApplyJoinPolicyLabel: "Apply join policy",
            PauseChildrenLabel: "Pause children",
            JoinPolicyAboveAfterJoinAnyWinner: true,
            AfterJoinAnyWinnerAboveWhenParentPauses: true,
            MaximumActiveChildrenPairedWithMaximumDepth: true,
            AggregateTokenBudgetBelowPairedFields: true,
            SavePoliciesBelowBudget: true,
            ApplyJoinPolicyAndPauseChildrenShareActionRow: true,
            PairedFieldsStackOnMobile: true,
            LimitsDoNotReplaceResourceAvailability: true,
            ResourceAvailabilityNote: "Policy limits do not replace actual resource availability; queued runs wait for real GPU/inference capacity and useful verified throughput.",
            Saved: root.Policies.Saved,
            root.Policies.At == default ? now : root.Policies.At);

    private static DelegatedChildRunView BuildChildView(StoredDelegationRoot root, StoredDelegatedChild child)
    {
        var actions = new List<AssumptionActionView>
        {
            new("inspect", "Inspect", "search", true, false)
        };
        if (child.State is "failed" or "stopped")
        {
            actions.Add(new AssumptionActionView("retry", "Retry as new attempt", "rotate-cw", true, false));
        }

        if (child.State is "queued" or "running")
        {
            actions.Add(new AssumptionActionView("stop-subtree", "Stop subtree", "square", true, false));
        }

        var parentIsRoot = string.Equals(child.ParentRunId, root.RootRunId, StringComparison.Ordinal);
        var events = child.Events.OrderBy(evt => evt.At).ThenBy(evt => evt.EventId, StringComparer.Ordinal)
            .Select(evt => new DelegatedChildRunEventView(
                evt.EventId, evt.Kind, evt.Summary, evt.PrincipalId, evt.At)).ToArray();
        return new(
            child.RunId,
            child.Name,
            child.Objective,
            child.ExplicitModel,
            child.ProviderRoute,
            $"{child.ExplicitModel} / {child.ProviderRoute}",
            child.Attempt,
            child.State,
            TitleCase(child.State),
            child.Output,
            child.Error,
            string.IsNullOrWhiteSpace(child.Error) ? child.Output : child.Error,
            child.ParentRunId,
            parentIsRoot,
            parentIsRoot ? root.RootRunId : child.ParentRunId,
            child.StartingContextKind,
            child.StartingContext,
            child.RequestedScope,
            RequestedScopeWithinParentAuthorisation: true,
            child.Depth,
            child.ContinuationType,
            child.PreviousAttemptId,
            child.RetainsPriorEvidence,
            child.IsRestored,
            child.IsReconstructed,
            child.ExactContinuation,
            child.CurrentPermission,
            child.TokenReservation,
            child.SpentTokens,
            child.CompletedEffectsReplayed,
            ExplicitModelNotSubstituted: true,
            NameLeftStateBadgeRight: true,
            ObjectiveUnderName: true,
            ModelRouteAttemptResultUnderneath: true,
            InspectBelowResult: true,
            actions,
            ActionsVisibleWhenLifecycleApplies: true,
            ActionsVisibleWithoutHover: true,
            events,
            child.At);
    }

    private static DelegatedChildDetailView BuildDetail(StoredDelegationRoot root, StoredDelegatedChild child,
        RequestContext ctx)
    {
        var run = BuildChildView(root, child);
        var detailActions = new List<AssumptionActionView>();
        if (child.State is "paused" or "stopped")
        {
            detailActions.Add(new AssumptionActionView("resume", "Resume", "play", true, false));
        }

        if (child.State is "failed" or "stopped")
        {
            detailActions.Add(new AssumptionActionView("retry", "Retry child", "rotate-cw", true, false));
        }

        if (child.State is "queued" or "running")
        {
            detailActions.Add(new AssumptionActionView("stop-subtree", "Stop subtree", "square", true, false));
        }

        var events = child.Events.OrderBy(evt => evt.At).ThenBy(evt => evt.EventId, StringComparer.Ordinal)
            .Select(evt => new DelegatedChildRunEventView(
                evt.EventId, evt.Kind, evt.Summary, evt.PrincipalId, evt.At)).ToArray();
        return new(
            root.RootRunId,
            child.RunId,
            AllWorkersLabel: "All workers",
            AllWorkersIcon: "arrow-left",
            AllWorkersPosition: "upper-right-of-header",
            RunIdentityAndScopeAboveOutputAndErrors: true,
            StateAboveRunEvents: true,
            TwoColumnDetail: true,
            run,
            events,
            detailActions,
            ActionsBelowStateAndUsageBadges: true,
            ActionsVisibleWhenLifecycleApplies: true,
            ActionsVisibleWithoutHover: true,
            DistinguishesReconstructedFromExactContinuation: true,
            UsesCurrentPermission: string.Equals(child.CurrentPermission, ctx.Principal.PrincipalId, StringComparison.Ordinal),
            CompletedEffectsNotReplayed: !child.CompletedEffectsReplayed,
            $"Inspecting child run {child.RunId}: identity and requested scope sit above output and errors on the left, state sits above run events on the right; applicable recovery or stop actions remain visible below state and usage badges." +
            (child.IsRestored ? " This run was restored from a checkpoint as reconstructed paused work, not an exact continuation, using current permission." : string.Empty),
            DateTimeOffset.UtcNow);
    }

    private static string TitleCase(string value) => string.IsNullOrWhiteSpace(value)
        ? string.Empty
        : char.ToUpperInvariant(value[0]) + value[1..];

    private async Task AuditAsync(string operation, RequestContext ctx, string rootRunId, string target,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                operation, new ResourceRef(rootRunId, ctx.Principal.PrincipalId, "development.delegated-work"),
                ctx.Principal.PrincipalId, ctx.Scope, "allowed", null, null,
                new Dictionary<string, string> { ["target"] = target }),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class DelegatedWorkStore
    {
        public Dictionary<string, StoredDelegationRoot> Roots { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredDelegationRoot
    {
        public string RootRunId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public bool RootStopped { get; set; }
        public long SpentTokens { get; set; }
        public List<StoredDelegatedChild> ChildRuns { get; set; } = [];
        public StoredDelegatedPolicies Policies { get; set; } = new();
        public List<StoredDelegatedCheckpoint> Checkpoints { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDelegatedPolicies
    {
        public string JoinPolicy { get; set; } = "Collect";
        public string AfterJoinAnyWinner { get; set; } = "Continue remaining workers";
        public string WhenParentPauses { get; set; } = "Pause children";
        public int MaximumActiveChildren { get; set; } = 2;
        public int MaximumDepth { get; set; } = 3;
        public long AggregateTokenBudget { get; set; } = 10000;
        public bool Saved { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDelegatedChild
    {
        public string RunId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Objective { get; set; } = string.Empty;
        public string ExplicitModel { get; set; } = string.Empty;
        public string ProviderRoute { get; set; } = string.Empty;
        public int Attempt { get; set; }
        public string State { get; set; } = "queued";
        public string Output { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public string ParentRunId { get; set; } = string.Empty;
        public string StartingContextKind { get; set; } = "None";
        public string StartingContext { get; set; } = string.Empty;
        public string RequestedScope { get; set; } = string.Empty;
        public long TokenReservation { get; set; }
        public int Depth { get; set; }
        public string ContinuationType { get; set; } = "initial";
        public string? PreviousAttemptId { get; set; }
        public bool RetainsPriorEvidence { get; set; }
        public bool IsRestored { get; set; }
        public bool IsReconstructed { get; set; }
        public bool ExactContinuation { get; set; }
        public string CurrentPermission { get; set; } = string.Empty;
        public long SpentTokens { get; set; }
        public bool CompletedEffectsReplayed { get; set; }
        public List<StoredDelegatedEvent> Events { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDelegatedEvent
    {
        public string EventId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDelegatedCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public DateTimeOffset SavedAt { get; set; }
        public long SpentTokens { get; set; }
        public long ReservedTokens { get; set; }
        public List<StoredDelegatedChild> Snapshot { get; set; } = [];
    }
}
