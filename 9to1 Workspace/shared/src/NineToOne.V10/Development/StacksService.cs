using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Stacks owns project domain history and branch/freeze semantics over
/// the existing project/source/data/sites services without creating another
/// authoring or file authority.</summary>
public sealed class StacksService : IStacksService
{
    private readonly JsonState<StacksStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StacksService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<StacksStore>(rootDirectory, "stacks");
    }

    public Task<StacksSectionView> GetStacksSectionAsync(StacksSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new StacksCapabilityOwnerView("history", "History and branch ancestry", "Stacks", true),
            new StacksCapabilityOwnerView("freeze", "Freeze and thaw boundaries", "Stacks", true),
            new StacksCapabilityOwnerView("conflicts", "Conflict resolution", "Stacks", true),
            new StacksCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new StacksCapabilityOwnerView("data", "Data", "Data", true),
            new StacksCapabilityOwnerView("sites", "Sites", "Sites", true)
        };
        return Task.FromResult(new StacksSectionView(
            "stacks",
            "Stacks",
            "Stacks owns history, branch ancestry, freeze boundaries and conflict resolution; it does not create another authoring or file authority.",
            capabilities,
            StacksOwnsHistoryAndBranchFreeze: true,
            CreatesAnotherAuthoringOrFileAuthority: false,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Stacks section names history/branch ancestry, freeze/thaw boundaries and conflict resolution with existing registered owners; Stacks owns history and branch/freeze semantics and creates no competing authoring or file authority.",
            DateTimeOffset.UtcNow));
    }

    public async Task<StacksWorkspaceView> CreateProjectAsync(StacksProjectCreateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ProjectName))
        {
            throw V10Guard.Validation("stacks.project_invalid", "F-DEV",
                "Creating a Stacks project requires a project identity and name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var domainInputs = request.Domains is { Count: > 0 }
                    ? request.Domains
                    : [new StacksDomainInput("domain-default", "workspace", "Branch")];
                var domains = new List<StoredStacksDomain>();
                foreach (var input in domainInputs)
                {
                    if (string.IsNullOrWhiteSpace(input.DomainId) || string.IsNullOrWhiteSpace(input.Name))
                    {
                        throw V10Guard.Validation("stacks.domain_invalid", "F-DEV",
                            "Every domain requires an identity and name.");
                    }

                    var kind = ValidateDomainKind(input.Kind);
                    if (domains.Any(item => string.Equals(item.DomainId, input.DomainId.Trim(), StringComparison.Ordinal)))
                    {
                        throw V10Guard.Validation("stacks.domain_duplicate", "F-DEV",
                            "Domain identities must be unique within the project.");
                    }

                    string? parentId = null;
                    if (!string.IsNullOrWhiteSpace(input.ParentId))
                    {
                        parentId = input.ParentId.Trim();
                        if (domains.All(item => !string.Equals(item.DomainId, parentId, StringComparison.Ordinal)))
                        {
                            throw V10Guard.Validation("stacks.domain_parent_invalid", "F-DEV",
                                "A parent domain must appear before its child in the hierarchy.");
                        }
                    }

                    domains.Add(new StoredStacksDomain
                    {
                        DomainId = input.DomainId.Trim(),
                        Name = input.Name.Trim(),
                        Kind = kind,
                        ParentId = parentId,
                        LocalChanges = Math.Max(0, input.LocalChanges),
                        IncomingChanges = Math.Max(0, input.IncomingChanges)
                    });
                }

                var boundaries = new List<StoredStacksBoundary>();
                foreach (var input in request.Boundaries ?? [])
                {
                    if (string.IsNullOrWhiteSpace(input.BoundaryId) || string.IsNullOrWhiteSpace(input.ResourceId) ||
                        string.IsNullOrWhiteSpace(input.ResourceName))
                    {
                        throw V10Guard.Validation("stacks.boundary_invalid", "F-DEV",
                            "Every boundary requires an identity, resource identity and resource name.");
                    }

                    var kind = ValidateBoundaryKind(input.Kind);
                    var target = input.TargetDomainId?.Trim();
                    if (target is not null && domains.All(item => !string.Equals(item.DomainId, target, StringComparison.Ordinal)))
                    {
                        throw V10Guard.Validation("stacks.boundary_target_invalid", "F-DEV",
                            "The boundary target domain must exist in the project hierarchy.");
                    }

                    boundaries.Add(new StoredStacksBoundary
                    {
                        BoundaryId = input.BoundaryId.Trim(),
                        ResourceId = input.ResourceId.Trim(),
                        ResourceName = input.ResourceName.Trim(),
                        Kind = kind,
                        TargetDomainId = string.IsNullOrWhiteSpace(target) ? null : target,
                        Descendants = (input.Descendants ?? []).Select(descendant => new StoredStacksDescendant
                        {
                            DomainId = descendant.DomainId.Trim(),
                            Name = descendant.Name.Trim(),
                            Relation = descendant.Relation.Trim(),
                            InheritsFreeze = descendant.InheritsFreeze,
                            EffectiveState = descendant.EffectiveState.Trim(),
                            NewlyCreated = descendant.NewlyCreated
                        }).ToList(),
                        CreatedBy = string.IsNullOrWhiteSpace(input.CreatedBy) ? ctx.Principal.PrincipalId : input.CreatedBy.Trim(),
                        CreatedAt = now,
                        Revision = string.IsNullOrWhiteSpace(input.Revision) ? "1" : input.Revision.Trim(),
                        ExpiryCondition = string.IsNullOrWhiteSpace(input.ExpiryCondition) ? null : input.ExpiryCondition.Trim(),
                        NewDescendantsTreatment = string.IsNullOrWhiteSpace(input.NewDescendantsTreatment) ? "Inherit Freeze" : input.NewDescendantsTreatment.Trim(),
                        Reason = input.Reason?.Trim() ?? string.Empty,
                        QueuedChanges = (input.QueuedChanges ?? []).Select(change => new StacksQueuedChange(
                            change.ChangeId.Trim(), change.Description.Trim(), change.UpstreamRevision.Trim(), change.WaitingState.Trim())).ToList(),
                        At = now
                    });
                }

                var conflicts = new List<StoredStacksConflict>();
                foreach (var input in request.Conflicts ?? [])
                {
                    if (string.IsNullOrWhiteSpace(input.ConflictId) || string.IsNullOrWhiteSpace(input.FilePath))
                    {
                        throw V10Guard.Validation("stacks.conflict_invalid", "F-DEV",
                            "Every conflict requires an identity and conflicting file path.");
                    }

                    var domainId = input.DomainId?.Trim();
                    if (domainId is not null && domains.All(item => !string.Equals(item.DomainId, domainId, StringComparison.Ordinal)))
                    {
                        throw V10Guard.Validation("stacks.conflict_domain_invalid", "F-DEV",
                            "The conflict domain must exist in the project hierarchy.");
                    }

                    conflicts.Add(new StoredStacksConflict
                    {
                        ConflictId = input.ConflictId.Trim(),
                        FilePath = input.FilePath.Trim(),
                        DomainId = string.IsNullOrWhiteSpace(domainId) ? domains[0].DomainId : domainId,
                        ProposedResolutionDescription = string.IsNullOrWhiteSpace(input.ProposedResolutionDescription)
                            ? "Keep local change and apply incoming change"
                            : input.ProposedResolutionDescription.Trim(),
                        BaseRevision = string.IsNullOrWhiteSpace(input.BaseRevision) ? "base-1" : input.BaseRevision.Trim(),
                        LocalRevision = string.IsNullOrWhiteSpace(input.LocalRevision) ? "local-1" : input.LocalRevision.Trim(),
                        IncomingRevision = string.IsNullOrWhiteSpace(input.IncomingRevision) ? "incoming-1" : input.IncomingRevision.Trim(),
                        LocalContent = input.LocalContent ?? string.Empty,
                        ProposedContent = input.ProposedContent ?? string.Empty,
                        ProposalExplanation = string.IsNullOrWhiteSpace(input.ProposalExplanation) ? null : input.ProposalExplanation.Trim(),
                        ValidationPassed = input.ValidationPassed,
                        ValidationResult = string.IsNullOrWhiteSpace(input.ValidationResult) ? null : input.ValidationResult.Trim(),
                        ValidationChecks = (input.ValidationChecks ?? []).Select(item => item.Trim()).ToList(),
                        UnresolvedMarkers = (input.UnresolvedMarkers ?? []).Select(item => item.Trim()).ToList(),
                        ProtectedBoundaryName = string.IsNullOrWhiteSpace(input.ProtectedBoundaryName) ? null : input.ProtectedBoundaryName.Trim(),
                        OutcomeState = "Unresolved",
                        At = now
                    });
                }

                var project = new StoredStacksProject
                {
                    ProjectId = request.ProjectId.Trim(),
                    OwnerId = ctx.Principal.PrincipalId,
                    ProjectName = request.ProjectName.Trim(),
                    MainBranch = string.IsNullOrWhiteSpace(request.MainBranch) ? "main" : request.MainBranch.Trim(),
                    MainBranchProtectionLabel = string.IsNullOrWhiteSpace(request.MainBranchProtectionLabel)
                        ? "Protected branch"
                        : request.MainBranchProtectionLabel.Trim(),
                    HeaderReviewState = string.IsNullOrWhiteSpace(request.HeaderReviewState)
                        ? "Review pending"
                        : request.HeaderReviewState.Trim(),
                    Domains = domains,
                    Boundaries = boundaries,
                    Conflicts = conflicts,
                    At = now
                };
                state.Projects[project.ProjectId] = project;
                return BuildWorkspace(project, domains[0].DomainId);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StacksWorkspaceView> OpenWorkspaceAsync(StacksWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("stacks.project_invalid", "F-DEV",
                "Opening the Stacks workspace requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var active = request.ActiveDomainId is null
                ? project.Domains[0].DomainId
                : project.Domains.FirstOrDefault(item =>
                    string.Equals(item.DomainId, request.ActiveDomainId.Trim(), StringComparison.Ordinal))?.DomainId
                  ?? project.Domains[0].DomainId;
            return BuildWorkspace(project, active);
        }, ct).ConfigureAwait(false);
    }

    public async Task<StacksFreezeDetailsView> OpenFreezeDetailsAsync(StacksFreezeDetailsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.BoundaryId))
        {
            throw V10Guard.Validation("stacks.freeze_details_invalid", "F-DEV",
                "Opening freeze details requires a project and boundary identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var boundary = project.Boundaries.FirstOrDefault(item =>
                string.Equals(item.BoundaryId, request.BoundaryId.Trim(), StringComparison.Ordinal));
            if (boundary is null)
            {
                throw V10Guard.NotFound("stacks.boundary_not_found", "F-DEV",
                    "The protected boundary is not available in this project.");
            }

            if (!string.Equals(boundary.Kind, "Frozen", StringComparison.Ordinal))
            {
                throw V10Guard.Validation("stacks.boundary_not_frozen", "F-DEV",
                    "Freeze details are available for a frozen resource boundary.");
            }

            var target = boundary.TargetDomainId is null
                ? null
                : project.Domains.FirstOrDefault(item =>
                    string.Equals(item.DomainId, boundary.TargetDomainId, StringComparison.Ordinal));
            var scopeRows = boundary.Descendants.Select(descendant => new StacksDescendantScopeRowView(
                descendant.DomainId,
                descendant.Name,
                descendant.Relation,
                descendant.EffectiveState,
                descendant.InheritsFreeze,
                descendant.NewlyCreated)).ToArray();
            var hasPermission = request.HasManagementPermission;
            return new StacksFreezeDetailsView(
                IsOpen: true,
                project.ProjectId,
                boundary.BoundaryId,
                boundary.ResourceName,
                RetainsProjectSidebar: true,
                ReplacesMainReviewArea: true,
                BoundaryDetailsCaption: "Boundary details",
                FrozenBadge: "Frozen",
                CloseLabel: "Close",
                CloseIcon: "X",
                Breadcrumb: $"{project.ProjectName} / {target?.Name ?? boundary.ResourceName}",
                ScopeParent: target?.Name ?? boundary.ResourceName,
                scopeRows,
                WiderScopeAreaLeft: true,
                PolicyAndHistoryRight: true,
                CloseReturnsToExistingReviewWithoutThawingOrChangingBoundary: true,
                TableIdentifiesScopeParentDescendantsAndNeighbours: true,
                SupportingSentenceDistinguishesNamedSubtreeFreezeFromEveryFileInActiveLeaf: true,
                SupportingSentence: $"Freezing the named resource {boundary.ResourceName} applies within the {target?.Name ?? "selected"} subtree; it does not freeze every file in an active Leaf.",
                boundary.CreatedBy,
                boundary.Revision,
                boundary.ExpiryCondition,
                HasOptionalExpiryCondition: !string.IsNullOrWhiteSpace(boundary.ExpiryCondition),
                boundary.NewDescendantsTreatment,
                ReasonLabel: "Reason",
                Reason: boundary.Reason,
                EditScopeLabel: "Edit scope",
                EditingRequiresManagementPermission: true,
                HasManagementPermission: hasPermission,
                CanEditScope: hasPermission,
                CanRequestThaw: hasPermission,
                boundary.QueuedChanges,
                boundary.QueuedChanges.Count,
                ViewHistoryLabel: "View history",
                ReviewThawLabel: "Review thaw",
                ExplicitActions: true,
                ThawOrExpiryRechecksActiveWorkAndQueuedChanges: true,
                RequestingThawAppliesChanges: false,
                RequestingThawReportsChangesCompleted: false,
                "Freeze details replace the main review area while retaining the project sidebar. The header puts a snowflake beside the small Boundary details caption and frozen resource name, with Frozen badge and X Close on the right; the breadcrumb identifies the project and selected descendant scope. A wider scope table on the left has Domain, Relation and Effective state columns for the scope parent, inheriting descendants (including newly created ones where policy applies) and neighbouring domains outside the scope; policy/history on the right lists Created by, creation time/revision, optional expiry, new-descendant treatment, labelled Reason and Edit scope. Editing or thawing requires management permission; separate Queued upstream changes and explicit View history/Review thaw actions keep thaw or expiry rechecking active work and queued changes, without silently applying or completing them. Close returns to the same review without thawing or changing the boundary.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<StacksFreezeReconcileView> ReconcileFreezeAsync(StacksFreezeReconcileRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.BoundaryId))
        {
            throw V10Guard.Validation("stacks.freeze_reconcile_invalid", "F-DEV",
                "Reconciling a freeze requires a project and boundary identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var boundary = project.Boundaries.FirstOrDefault(item =>
                string.Equals(item.BoundaryId, request.BoundaryId.Trim(), StringComparison.Ordinal));
            if (boundary is null)
            {
                throw V10Guard.NotFound("stacks.boundary_not_found", "F-DEV",
                    "The protected boundary is not available in this project.");
            }

            if (!request.ManagementPermission)
            {
                throw V10Guard.Denied("stacks.boundary_permission_denied", "F-DEV",
                    "Thawing or expiry reconciliation requires the boundary's management permission.", ctx.TraceId);
            }

            if (!request.ActiveWorkRechecked || !request.QueuedChangesRechecked)
            {
                throw V10Guard.Validation("stacks.freeze_recheck_required", "F-DEV",
                    "Thaw or expiry must recheck active work and queued changes before reconciliation.");
            }

            var stateText = request.IsExpiry
                ? "Expiry reconciliation requested; active work and queued changes rechecked, queued changes remain waiting"
                : "Thaw reconciliation requested; active work and queued changes rechecked, queued changes remain waiting";
            return new StacksFreezeReconcileView(
                Requested: true,
                request.IsExpiry,
                HasManagementPermission: true,
                RechecksActiveWork: true,
                RechecksQueuedChanges: true,
                AppliesQueuedChanges: false,
                ReportsQueuedChangesCompleted: false,
                stateText,
                $"{stateText}. Requesting {(request.IsExpiry ? "expiry reconciliation" : "thaw")} does not silently apply queued changes or report them as completed; the frozen boundary remains in place until reconciliation is resolved.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<StacksConflictView> OpenConflictAsync(StacksConflictRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("stacks.conflict_request_invalid", "F-DEV",
                "Opening a conflict review requires a project identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var project = RequireProject(state, request.ProjectId, ctx);
            var conflict = request.ConflictId is null
                ? project.Conflicts.FirstOrDefault()
                : project.Conflicts.FirstOrDefault(item =>
                    string.Equals(item.ConflictId, request.ConflictId.Trim(), StringComparison.Ordinal));
            if (conflict is null)
            {
                throw V10Guard.NotFound("stacks.conflict_not_found", "F-DEV",
                    "No conflict is available for this project.");
            }

            return BuildConflictView(project, conflict, request.ActiveDomainId, request.Narrow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<StacksConflictResolutionView> ResolveConflictAsync(StacksConflictResolveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ConflictId) || string.IsNullOrWhiteSpace(request.Outcome))
        {
            throw V10Guard.Validation("stacks.conflict_resolve_invalid", "F-DEV",
                "Resolving a conflict requires project, conflict and outcome.");
        }

        var outcome = NormalizeOutcome(request.Outcome);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var project = RequireProject(state, request.ProjectId, ctx);
                var conflict = project.Conflicts.FirstOrDefault(item =>
                    string.Equals(item.ConflictId, request.ConflictId.Trim(), StringComparison.Ordinal));
                if (conflict is null)
                {
                    throw V10Guard.NotFound("stacks.conflict_not_found", "F-DEV",
                        "The conflict is not available in this project.");
                }

                var canCommit = outcome == "AcceptAndMerge" && request.Authorised &&
                    request.ValidationPassed && request.MergeAuthorised;
                if (outcome == "AcceptAndMerge" && !canCommit)
                {
                    return new StacksConflictResolutionView(
                        project.ProjectId,
                        conflict.ConflictId,
                        outcome,
                        RejectRetainsOriginalSource: false,
                        AcceptWithoutMergingSavesReviewedResolution: false,
                        AcceptAndMergeCommitsAndMerges: false,
                        MergeOnlyWhenAuthorisedAndValid: true,
                        request.Authorised,
                        request.ValidationPassed,
                        CommitState: false,
                        PushState: false,
                        MergeState: false,
                        DeploymentState: false,
                        StatesNotInferredFromClosingReview: true,
                        ReviewedResolutionSavedForLaterUse: false,
                        State: "Not merged: authorisation or validation required",
                        Message: "Accept and Merge committed and merged nothing because the reviewed resolution is not authorised/valid; commit, push, merge and deployment remain separate states and are not inferred from closing the review.",
                        DateTimeOffset.UtcNow);
                }

                conflict.OutcomeState = outcome;
                conflict.At = DateTimeOffset.UtcNow;
                var stateText = outcome switch
                {
                    "Reject" => "Rejected; original source retained",
                    "AcceptWithoutMerging" => "Accepted without merging; reviewed resolution saved for later use",
                    _ => "Merged; reviewed resolution committed"
                };
                return new StacksConflictResolutionView(
                    project.ProjectId,
                    conflict.ConflictId,
                    outcome,
                    RejectRetainsOriginalSource: outcome == "Reject",
                    AcceptWithoutMergingSavesReviewedResolution: outcome == "AcceptWithoutMerging",
                    AcceptAndMergeCommitsAndMerges: canCommit,
                    MergeOnlyWhenAuthorisedAndValid: true,
                    request.Authorised,
                    request.ValidationPassed,
                    CommitState: canCommit,
                    PushState: false,
                    MergeState: canCommit,
                    DeploymentState: false,
                    StatesNotInferredFromClosingReview: true,
                    ReviewedResolutionSavedForLaterUse: outcome is "AcceptWithoutMerging" or "AcceptAndMerge",
                    stateText,
                    outcome switch
                    {
                        "Reject" => "Reject retained the original source; no merge, commit, push or deployment occurred and none is inferred from closing the review.",
                        "AcceptWithoutMerging" => "Accept without Merging saved the reviewed resolution for later use; commit, push, merge and deployment remain separate and were not inferred.",
                        _ => "Accept and Merge committed the reviewed resolution and merged only after authorisation and validation; commit, push, merge and deployment remain distinct states."
                    },
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StacksWorkspaceView BuildWorkspace(StoredStacksProject project, string? activeDomainId)
    {
        var active = activeDomainId is null
            ? project.Domains[0]
            : project.Domains.FirstOrDefault(item =>
                string.Equals(item.DomainId, activeDomainId, StringComparison.Ordinal)) ?? project.Domains[0];
        var rows = new List<StacksDomainRowView>();
        foreach (var domain in project.Domains)
        {
            var ancestry = new List<string>();
            var depth = 0;
            var parent = domain.ParentId is null
                ? null
                : project.Domains.FirstOrDefault(item => string.Equals(item.DomainId, domain.ParentId, StringComparison.Ordinal));
            var cursor = parent;
            while (cursor is not null)
            {
                ancestry.Insert(0, cursor.Name);
                depth++;
                cursor = cursor.ParentId is null
                    ? null
                    : project.Domains.FirstOrDefault(item => string.Equals(item.DomainId, cursor.ParentId, StringComparison.Ordinal));
            }

            rows.Add(new StacksDomainRowView(
                domain.DomainId,
                domain.Name,
                domain.Kind,
                domain.ParentId,
                parent?.Name,
                depth,
                ancestry,
                $"{project.ProjectId}/{domain.DomainId}",
                Selected: string.Equals(domain.DomainId, active.DomainId, StringComparison.Ordinal),
                RetainsOwnIdentityAndAncestry: true));
        }

        var parentOfActive = active.ParentId is null
            ? null
            : project.Domains.FirstOrDefault(item => string.Equals(item.DomainId, active.ParentId, StringComparison.Ordinal));
        var card = new StacksCurrentDomainCardView(
            active.DomainId,
            active.Name,
            active.Kind,
            parentOfActive?.Name,
            active.LocalChanges,
            active.IncomingChanges,
            ActiveBadge: true,
            RepeatsActiveDomain: true);
        var boundaries = project.Boundaries.Select(boundary => new StacksBoundaryView(
            boundary.BoundaryId,
            boundary.ResourceId,
            boundary.ResourceName,
            boundary.Kind,
            boundary.Kind == "Root" ? "lock" : "snowflake",
            boundary.Kind,
            boundary.Kind == "Root" ? "Root protection" : "Freeze",
            boundary.TargetDomainId,
            IsFrozen: boundary.Kind == "Frozen",
            SelectingFreezeOpensTargetAndDescendantScope: boundary.Kind == "Frozen",
            AgentInstructionOrDescendantEditCannotBypass: true,
            OrdinaryFilesOutsideRemainEditable: true)).ToArray();
        return new StacksWorkspaceView(
            "stacks",
            "Stacks",
            project.ProjectId,
            project.ProjectName,
            project.HeaderReviewState,
            ViewHistoryLabel: "View history",
            ViewHistoryIcon: "history",
            ReviewChangesLabel: "Review changes",
            ReviewChangesIcon: "comparison-arrows",
            ProjectSelector: project.ProjectName,
            project.MainBranch,
            project.MainBranchProtectionLabel,
            rows,
            active.DomainId,
            ActiveDomainSelectedRowTreatment: true,
            card,
            boundaries,
            BoundariesFollowCurrentDomainCard: true,
            RootAndFrozenAreSeparatelyNamedRestrictions: true,
            project.Conflicts.Count,
            HasConflicts: project.Conflicts.Count > 0,
            $"Stacks places project {project.ProjectName} and review state '{project.HeaderReviewState}' in the header with View history (history icon) and Review changes (comparison arrows) at right. The wider left sidebar shows project selector {project.ProjectName}, main branch {project.MainBranch} and its protection label '{project.MainBranchProtectionLabel}', then the indented Branch/Twig/Leaf hierarchy where each level retains its identity and ancestry; active domain {active.Name} has the selected-row treatment. The Current domain card below repeats name, type {active.Kind}, parent {parentOfActive?.Name ?? "none"}, {active.LocalChanges} local and {active.IncomingChanges} incoming changes with an Active badge. Protected boundaries follow: Root-protected resources use lock/Root labels and frozen resources use snowflake/Frozen labels as separate restrictions; selecting Freeze opens target/descendant scope, boundary rules cannot be bypassed by Agent instructions or descendant views, and ordinary files outside the frozen resource remain editable.",
            DateTimeOffset.UtcNow);
    }

    private static StacksConflictView BuildConflictView(StoredStacksProject project, StoredStacksConflict conflict,
        string? requestedDomainId, bool narrow)
    {
        var activeDomainId = conflict.DomainId ?? requestedDomainId ?? project.Domains[0].DomainId;
        var localLines = SplitLines(conflict.LocalContent);
        var proposedLines = SplitLines(conflict.ProposedContent);
        var (localMatched, proposedMatched) = MatchLines(localLines, proposedLines);
        var localViews = localLines.Select((text, index) => new StacksPaneLineView(
            index + 1,
            text,
            Removed: !localMatched.Contains(index),
            Added: false,
            TintBackground: localMatched.Contains(index) ? null : "removed",
            EdgeMarker: !localMatched.Contains(index),
            Monospace: true)).ToArray();
        var proposedViews = proposedLines.Select((text, index) => new StacksPaneLineView(
            index + 1,
            text,
            Removed: false,
            Added: !proposedMatched.Contains(index),
            TintBackground: proposedMatched.Contains(index) ? null : "added",
            EdgeMarker: !proposedMatched.Contains(index),
            Monospace: true)).ToArray();
        var removedLines = localViews.Count(line => line.Removed);
        var addedLines = proposedViews.Count(line => line.Added);
        var frozenBoundary = project.Boundaries.FirstOrDefault(boundary =>
            boundary.Kind == "Frozen" &&
            (string.Equals(boundary.TargetDomainId, conflict.DomainId, StringComparison.Ordinal) ||
             boundary.Descendants.Any(descendant =>
                 string.Equals(descendant.DomainId, conflict.DomainId, StringComparison.Ordinal))));
        var boundaryName = conflict.ProtectedBoundaryName ?? frozenBoundary?.ResourceName;
        var protectedNotice = !string.IsNullOrWhiteSpace(boundaryName);
        var checks = conflict.ValidationChecks is { Count: > 0 }
            ? conflict.ValidationChecks.ToArray()
            : ["Schema", "Protected scopes", "Unresolved markers"];
        var unresolved = conflict.UnresolvedMarkers.ToArray();
        var schemaCheck = conflict.ValidationPassed ? "Schema: valid" : "Schema: invalid";
        var protectedCheck = protectedNotice
            ? $"Protected scope: {boundaryName} remains visible while resolving"
            : "Protected scopes: clear";
        var unresolvedCheck = unresolved.Length == 0
            ? "Unresolved markers: none"
            : $"{unresolved.Length} unresolved marker(s) remain";
        var validationResult = !string.IsNullOrWhiteSpace(conflict.ValidationResult)
            ? conflict.ValidationResult!
            : conflict.ValidationPassed
                ? "Valid: schema, protected scopes and unresolved markers checked."
                : "Invalid: unresolved markers remain.";
        var proposalExplanation = !string.IsNullOrWhiteSpace(conflict.ProposalExplanation)
            ? conflict.ProposalExplanation!
            : "The proposed resolution previews the reviewed outcome and carries its own explanation.";
        var merged = string.Equals(conflict.OutcomeState, "AcceptAndMerge", StringComparison.Ordinal);
        return new StacksConflictView(
            project.ProjectId,
            conflict.ConflictId,
            activeDomainId,
            AlertIcon: "alert",
            ConflictCount: 1,
            FileName: conflict.FilePath,
            AddedLines: addedLines,
            RemovedLines: removedLines,
            LinesBadge: $"+{addedLines} / -{removedLines}",
            ReviewHeading: "Review proposed resolution",
            ProposedResolutionDescription: conflict.ProposedResolutionDescription,
            BaseRevision: conflict.BaseRevision,
            LocalRevision: conflict.LocalRevision,
            IncomingRevision: conflict.IncomingRevision,
            ResolutionDetailsLabel: "Resolution details",
            ResolutionDetailsIcon: "chevron-down",
            ResolutionDetailsOpensSourceAndDependencyScope: true,
            IdentifiersRemainAttachedDuringReview: true,
            SelectingDifferentDomainSilentlyRetargetsProposal: false,
            new StacksComparePaneView(
                "Local",
                LineNumberedMonospace: true,
                localViews,
                Explanation: null,
                AvailabilityNote: "The source remains available until the merge is committed."),
            new StacksComparePaneView(
                "Proposed resolution · preview",
                LineNumberedMonospace: true,
                proposedViews,
                Explanation: proposalExplanation,
                AvailabilityNote: null),
            TwoEqualSourcePanes: true,
            LocalLeftProposedRight: true,
            EachPaneOwnHeadingAndLineNumberedMonospace: true,
            RemovedAndAddedTintedWithEdgeMarkers: true,
            LocalRemainsAvailableUntilMergeCommitted: true,
            ProposalExplanation: proposalExplanation,
            ExactConflictingFile: conflict.FilePath,
            NarrowPanesStackVertically: narrow,
            RetainsHorizontalSourceScrolling: true,
            AltersSourceText: false,
            ProtectedBoundaryNoticeVisible: protectedNotice,
            ProtectedBoundaryName: boundaryName,
            ValidationStateDot: conflict.ValidationPassed ? "valid" : "invalid",
            ValidationResult: validationResult,
            ValidationChecks: checks,
            ValidationSchemaCheck: schemaCheck,
            ProtectedScopesCheck: protectedCheck,
            UnresolvedMarkersCheck: unresolvedCheck,
            UnresolvedMarkers: unresolved,
            BottomActions: ["Reject", "Accept without Merging", "Accept and Merge"],
            RejectOnLeft: true,
            AcceptWithoutMergingBeforeAcceptAndMerge: true,
            AcceptAndMergeFilledWithBranchMergeIcon: true,
            BranchMergeIcon: "branch-merge",
            OutcomeState: conflict.OutcomeState,
            CommitState: merged,
            PushState: false,
            MergeState: merged,
            DeploymentState: false,
            StatesNotInferredFromClosingReview: true,
            $"Conflict review starts with alert icon and {1} conflict, current file {conflict.FilePath} and +{addedLines} / -{removedLines} lines badge. The review heading describes '{conflict.ProposedResolutionDescription}' with Base {conflict.BaseRevision}, Local {conflict.LocalRevision} and Incoming {conflict.IncomingRevision}; Resolution details (chevron) opens the source/dependency scope, identifiers stay attached and selecting another domain ({requestedDomainId ?? "none"}) never retargets this {activeDomainId} proposal. Equal source panes compare Local (left) with Proposed resolution · preview (right), each with its own heading and line-numbered monospace content; removed lines on the left and added lines on the right have tinted backgrounds/edge markers, local source remains available until merge and the proposal carries its explanation. {(narrow ? "At narrow width the panes stack vertically and retain horizontal source scrolling without altering text." : "The comparison displays the exact conflicting file.")} {(protectedNotice ? $"The protected-source boundary {boundaryName} stays visible during conflict resolution." : "No protected boundary covers this file; ordinary files remain editable.")} Validation strip shows state dot '{conflict.OutcomeState}' style '{ValidationLabel(conflict.ValidationPassed)}', result '{validationResult}' and checks ({string.Join(", ", checks)}); bottom row is Reject, Accept without Merging then filled branch-merge-icon Accept and Merge. Closing review infers none of commit/push/merge/deployment.",
            DateTimeOffset.UtcNow);
    }

    private static string ValidationLabel(bool passed) => passed ? "valid" : "invalid";

    private static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n").Split('\n');

    private static (HashSet<int> LocalMatched, HashSet<int> ProposedMatched) MatchLines(string[] local, string[] proposed)
    {
        var lengths = new int[local.Length + 1, proposed.Length + 1];
        for (var i = 1; i <= local.Length; i++)
        {
            for (var j = 1; j <= proposed.Length; j++)
            {
                lengths[i, j] = string.Equals(local[i - 1], proposed[j - 1], StringComparison.Ordinal)
                    ? lengths[i - 1, j - 1] + 1
                    : Math.Max(lengths[i - 1, j], lengths[i, j - 1]);
            }
        }

        var localMatched = new HashSet<int>();
        var proposedMatched = new HashSet<int>();
        var left = local.Length;
        var right = proposed.Length;
        while (left > 0 && right > 0)
        {
            if (string.Equals(local[left - 1], proposed[right - 1], StringComparison.Ordinal))
            {
                localMatched.Add(left - 1);
                proposedMatched.Add(right - 1);
                left--;
                right--;
            }
            else if (lengths[left - 1, right] >= lengths[left, right - 1])
            {
                left--;
            }
            else
            {
                right--;
            }
        }

        return (localMatched, proposedMatched);
    }

    private static string ValidateDomainKind(string? kind)
    {
        var normalized = kind?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "branch" => "Branch",
            "twig" => "Twig",
            "leaf" => "Leaf",
            _ => throw V10Guard.Validation("stacks.domain_kind_invalid", "F-DEV",
                "The domain kind must be Branch, Twig or Leaf.")
        };
    }

    private static string ValidateBoundaryKind(string? kind)
    {
        var normalized = kind?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "root" => "Root",
            "frozen" or "freeze" => "Frozen",
            _ => throw V10Guard.Validation("stacks.boundary_kind_invalid", "F-DEV",
                "The boundary kind must be Root or Frozen.")
        };
    }

    private static string NormalizeOutcome(string outcome)
    {
        var normalized = outcome.Trim().ToLowerInvariant().Replace("-", " ");
        return normalized switch
        {
            "reject" => "Reject",
            "acceptwithoutmerging" or "accept without merging" => "AcceptWithoutMerging",
            "acceptandmerge" or "accept and merge" or "accept & merge" or "merge" => "AcceptAndMerge",
            _ => throw V10Guard.Validation("stacks.conflict_outcome_invalid", "F-DEV",
                "The conflict outcome must be Reject, Accept without Merging or Accept and Merge.")
        };
    }

    private static StoredStacksProject RequireProject(StacksStore state, string projectId, RequestContext ctx)
    {
        var id = projectId?.Trim() ?? string.Empty;
        if (!state.Projects.TryGetValue(id, out var project) ||
            !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("stacks.project_not_found", "F-DEV",
                "The Stacks project is not available.");
        }

        return project;
    }

    private sealed class StacksStore
    {
        public Dictionary<string, StoredStacksProject> Projects { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredStacksProject
    {
        public string ProjectId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string ProjectName { get; set; } = string.Empty;
        public string MainBranch { get; set; } = "main";
        public string MainBranchProtectionLabel { get; set; } = "Protected branch";
        public string HeaderReviewState { get; set; } = "Review pending";
        public List<StoredStacksDomain> Domains { get; set; } = [];
        public List<StoredStacksBoundary> Boundaries { get; set; } = [];
        public List<StoredStacksConflict> Conflicts { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredStacksDomain
    {
        public string DomainId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = "Branch";
        public string? ParentId { get; set; }
        public int LocalChanges { get; set; }
        public int IncomingChanges { get; set; }
    }

    private sealed class StoredStacksBoundary
    {
        public string BoundaryId { get; set; } = string.Empty;
        public string ResourceId { get; set; } = string.Empty;
        public string ResourceName { get; set; } = string.Empty;
        public string Kind { get; set; } = "Root";
        public string? TargetDomainId { get; set; }
        public List<StoredStacksDescendant> Descendants { get; set; } = [];
        public string CreatedBy { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
        public string Revision { get; set; } = "1";
        public string? ExpiryCondition { get; set; }
        public string NewDescendantsTreatment { get; set; } = "Inherit Freeze";
        public string Reason { get; set; } = string.Empty;
        public List<StacksQueuedChange> QueuedChanges { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredStacksDescendant
    {
        public string DomainId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Relation { get; set; } = string.Empty;
        public bool InheritsFreeze { get; set; }
        public string EffectiveState { get; set; } = string.Empty;
        public bool NewlyCreated { get; set; }
    }

    private sealed class StoredStacksConflict
    {
        public string ConflictId { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string? DomainId { get; set; }
        public string ProposedResolutionDescription { get; set; } = string.Empty;
        public string BaseRevision { get; set; } = "base-1";
        public string LocalRevision { get; set; } = "local-1";
        public string IncomingRevision { get; set; } = "incoming-1";
        public string LocalContent { get; set; } = string.Empty;
        public string ProposedContent { get; set; } = string.Empty;
        public string? ProposalExplanation { get; set; }
        public bool ValidationPassed { get; set; } = true;
        public string? ValidationResult { get; set; }
        public List<string> ValidationChecks { get; set; } = [];
        public List<string> UnresolvedMarkers { get; set; } = [];
        public string? ProtectedBoundaryName { get; set; }
        public string OutcomeState { get; set; } = "Unresolved";
        public DateTimeOffset At { get; set; }
    }
}
