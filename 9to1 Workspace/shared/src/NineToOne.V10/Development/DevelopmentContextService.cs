using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Development context for Code, Sites, Stacks and the Build start
/// surface. Opens an agent conversation beside the active project with context
/// pills for selected files, specification and current project revision; task
/// header shows requested change and completion conditions; the agent uses
/// existing project instructions/configuration and proposed changes share the
/// same review as affected work.</summary>
public sealed class DevelopmentContextService : IDevelopmentContextService, IDevelopmentReviewService, IDevelopmentDesignInputsService
{
    private static readonly string[] EntrySurfaces = ["code", "sites", "stacks", "build-start"];
    private static readonly string[] EntryLabels = ["Code", "Sites", "Stacks", "Build start"];
    private static readonly string[] ChangeKinds = ["instructions", "configuration"];
    private static readonly string[] AgentPermissionLevels = ["ask", "read-only", "allow-actions"];
    private static readonly string[] AgentContextTargetKinds =
        ["page", "component", "range", "scene-object", "machine", "model"];

    private readonly IProjectService _projects;
    private readonly JsonState<DevelopmentContextStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DevelopmentContextService(string rootDirectory, IProjectService projects, IAuditService audit)
    {
        _projects = projects;
        _state = new JsonState<DevelopmentContextStore>(rootDirectory, "dev.development-context");
        _audit = audit;
    }

    public async Task<DevelopmentContextView> StartAsync(DevelopmentContextStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ContextId, nameof(request.ContextId));
        V10Guard.Required(request.ProjectId, nameof(request.ProjectId));
        V10Guard.Required(request.RequestedChange, nameof(request.RequestedChange));
        V10Guard.NotNull(request.CompletionConditions, nameof(request.CompletionConditions));
        V10Guard.NotNull(request.SelectedFiles, nameof(request.SelectedFiles));
        V10Guard.Required(request.Specification, nameof(request.Specification));
        V10Guard.Required(request.ProjectRevision, nameof(request.ProjectRevision));
        V10Guard.Required(request.ExistingInstructions, nameof(request.ExistingInstructions));
        V10Guard.Required(request.ExistingConfiguration, nameof(request.ExistingConfiguration));
        var entry = NormalizeEntry(request.EntrySurface);
        if (request.CompletionConditions.Count == 0 ||
            request.CompletionConditions.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("development-context.completion_conditions_required", "F-INFO",
                "The development task header requires at least one completion condition.");
        }

        if (request.SelectedFiles.Count == 0 || request.SelectedFiles.Any(file =>
            file is null || string.IsNullOrWhiteSpace(file.FileId) || string.IsNullOrWhiteSpace(file.Path) ||
            string.IsNullOrWhiteSpace(file.Revision)))
        {
            throw V10Guard.Validation("development-context.selected_files_required", "F-INFO",
                "Development context requires selected files with identity, path and revision.");
        }

        if (request.SelectedFiles.Select(file => file.FileId.Trim())
            .Distinct(StringComparer.Ordinal).Count() != request.SelectedFiles.Count)
        {
            throw V10Guard.Validation("development-context.selected_file_duplicate", "F-INFO",
                "Selected development files must be distinct.");
        }

        var project = await _projects.OpenAsync(request.ProjectId, ctx, ct).ConfigureAwait(false);
        if (!string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("development-context.not_found", "F-INFO",
                "The active project does not exist for this principal.");
        }

        var stored = new StoredDevelopmentContext
        {
            ContextId = request.ContextId.Trim(),
            PrincipalId = ctx.Principal.PrincipalId,
            ProjectId = request.ProjectId.Trim(),
            EntrySurface = entry,
            EntrySurfaceLabel = LabelForEntry(entry),
            ConversationId = $"conversation-{request.ProjectId.Trim()}-{request.ContextId.Trim()}",
            ConversationPosition = "beside-active-project",
            ProjectRevision = request.ProjectRevision.Trim(),
            RequestedChange = request.RequestedChange.Trim(),
            CompletionConditions = request.CompletionConditions.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray(),
            SelectedFiles = request.SelectedFiles.Select(file => new StoredContextFile
            {
                FileId = file.FileId.Trim(),
                Path = file.Path.Trim(),
                Revision = file.Revision.Trim()
            }).ToList(),
            SpecificationId = string.IsNullOrWhiteSpace(request.SpecificationId)
                ? "specification-1"
                : request.SpecificationId.Trim(),
            Specification = request.Specification.Trim(),
            SpecificationRevision = string.IsNullOrWhiteSpace(request.SpecificationRevision)
                ? request.ProjectRevision.Trim()
                : request.SpecificationRevision.Trim(),
            ExistingInstructions = request.ExistingInstructions.Trim(),
            ExistingConfiguration = request.ExistingConfiguration.Trim(),
            Proposals = [],
            Message = $"Development context opened from {LabelForEntry(entry)} beside active project {request.ProjectId.Trim()} using existing project instructions/configuration.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Contexts.ContainsKey(stored.ContextId))
                {
                    throw V10Guard.Conflict("development-context.exists", "F-INFO",
                        "A development context with this identity already exists.", ctx.TraceId);
                }

                persisted.Contexts[stored.ContextId] = stored;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("development_context.started", ctx, stored, stored.EntrySurface, ct).ConfigureAwait(false);
        return ToView(stored);
    }

    public async Task<DevelopmentContextView> InspectAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        return ToView(await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<DevelopmentContextView> ProposeChangeAsync(string contextId,
        DevelopmentConfigChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.NotNull(request, nameof(request));
        var kind = NormalizeChangeKind(request.Kind);
        V10Guard.Required(request.ProposedContent, nameof(request.ProposedContent));
        V10Guard.NotNull(request.AffectedWork, nameof(request.AffectedWork));
        var affected = request.AffectedWork.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (affected.Length == 0)
        {
            throw V10Guard.Validation("development-context.affected_work_required", "F-INFO",
                "A proposed instruction/configuration change must identify its affected work.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var proposal = new DevelopmentConfigProposal(
                $"proposal-{Guid.NewGuid():N}",
                kind,
                kind == "instructions" ? current.ExistingInstructions : current.ExistingConfiguration,
                request.ProposedContent.Trim(),
                "proposed",
                affected,
                DateTimeOffset.UtcNow);
            current.Proposals.Add(proposal);
            current.Message =
                $"Proposed {kind} change recorded in the same review as affected work; existing project {kind} remain in use until reviewed.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.change_proposed", ctx, updated, kind, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<DevelopmentReviewView> OpenReviewAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        return BuildReview(current);
    }

    public async Task<DevelopmentAgentPlacementView> OpenAgentPlacementAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false);
        return ToAgentPlacementView(current);
    }

    public async Task<DevelopmentAgentPlacementView> AddAgentContextTargetsAsync(string contextId,
        IReadOnlyList<DevelopmentAgentContextTargetInput> targets, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (targets is null || targets.Count == 0)
        {
            throw V10Guard.Validation("development-context.agent_context_invalid", "F-INFO",
                "Contextual Agent context requires at least one explicit page, component, range, scene-object, machine or model target.");
        }

        var normalized = new List<StoredAgentContextTarget>();
        foreach (var target in targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.ItemId) ||
                string.IsNullOrWhiteSpace(target.Label) || string.IsNullOrWhiteSpace(target.Revision))
            {
                throw V10Guard.Validation("development-context.agent_context_invalid", "F-INFO",
                    "Each contextual Agent target requires an item identity, label and revision.");
            }

            var kind = NormalizeAgentTargetKind(target.Kind);
            var itemId = target.ItemId.Trim();
            var revision = target.Revision.Trim();
            normalized.Add(new StoredAgentContextTarget
            {
                Kind = kind,
                ItemId = itemId,
                Label = target.Label.Trim(),
                Revision = revision,
                Identity = $"{kind}:{itemId}@{revision}",
                Detail = string.IsNullOrWhiteSpace(target.Detail) ? null : target.Detail.Trim(),
                At = DateTimeOffset.UtcNow
            });
        }

        var updated = await MutateOwnedAsync(contextId.Trim(), ctx, current =>
        {
            var identities = new HashSet<string>(current.AgentContextTargets.Select(target => target.Identity),
                StringComparer.Ordinal);
            foreach (var target in normalized)
            {
                if (!identities.Add(target.Identity))
                {
                    throw V10Guard.Conflict("development-context.agent_context_exists", "F-INFO",
                        "A contextual Agent target with this identity already exists in the development task.", ctx.TraceId);
                }
            }

            foreach (var target in normalized)
            {
                current.AgentContextTargets.Add(target);
            }

            current.Message =
                $"Added {normalized.Count} explicit contextual Agent target(s); the shared contextual Agent entry and conversation {current.ConversationId} remain beside the active work.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.agent_context_added", ctx, updated,
            string.Join(",", normalized.Select(target => target.Identity)), ct).ConfigureAwait(false);
        return ToAgentPlacementView(updated, updated.Message);
    }

    public async Task<DevelopmentAgentPlacementView> SelectAgentPermissionLevelAsync(string contextId,
        string permissionLevel, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var level = NormalizeAgentPermissionLevel(permissionLevel);
        var updated = await MutateOwnedAsync(contextId.Trim(), ctx, current =>
        {
            current.AgentPermissionLevel = level;
            current.Message =
                $"Shared composer permission level set to {level}; action controls remain shared and conversation settings remain in Conversation Options.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.agent_permission_selected", ctx, updated, level, ct).ConfigureAwait(false);
        return ToAgentPlacementView(updated, updated.Message);
    }

    public async Task<DevelopmentAgentPlacementView> OpenInSpacesAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var updated = await MutateOwnedAsync(contextId.Trim(), ctx, current =>
        {
            current.OpenedInSpaces = true;
            current.Message =
                $"Open in Spaces expanded the existing conversation {current.ConversationId} for task {current.ContextId} without creating an unrelated task; source link {BuildAgentSourceLink(current)} remains retained.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.opened_in_spaces", ctx, updated, updated.ConversationId, ct).ConfigureAwait(false);
        return ToAgentPlacementView(updated);
    }

    public async Task<DevelopmentAgentWriteBoundaryView> CheckDataWriteAsync(string contextId,
        DevelopmentDataAgentWriteRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.Action) ||
            string.IsNullOrWhiteSpace(request.Target) || string.IsNullOrWhiteSpace(request.Payload) ||
            string.IsNullOrWhiteSpace(request.TargetRevision))
        {
            throw V10Guard.Validation("development-agent-write.data_invalid", "F-PLAT",
                "A Data write check requires action, target, payload and target revision.");
        }

        var current = await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false);
        var action = request.Action.Trim();
        var target = request.Target.Trim();
        var payload = request.Payload.Trim();
        var revision = request.TargetRevision.Trim();
        var matched = false;
        string? approvalRef = null;
        string state;
        bool allowed;
        string? reason;
        string message;
        if (request.Approval is null)
        {
            state = "awaiting-approval";
            allowed = false;
            reason = "exact-action-approval-required";
            message =
                $"Data requires exact-action approval for action '{action}' on {target}@{revision} even though the Agent has general write authority.";
        }
        else
        {
            var approval = request.Approval;
            if (string.IsNullOrWhiteSpace(approval.ApprovalRef) ||
                string.IsNullOrWhiteSpace(approval.ApprovedAction) ||
                string.IsNullOrWhiteSpace(approval.ApprovedTarget) ||
                string.IsNullOrWhiteSpace(approval.ApprovedPayload) ||
                string.IsNullOrWhiteSpace(approval.ApprovedTargetRevision))
            {
                throw V10Guard.Validation("development-agent-write.approval_invalid", "F-PLAT",
                    "Exact-action approval requires reference, action, target, payload and target revision.");
            }

            approvalRef = approval.ApprovalRef.Trim();
            matched = string.Equals(approval.ApprovedAction.Trim(), action, StringComparison.Ordinal) &&
                string.Equals(approval.ApprovedTarget.Trim(), target, StringComparison.Ordinal) &&
                string.Equals(approval.ApprovedPayload.Trim(), payload, StringComparison.Ordinal) &&
                string.Equals(approval.ApprovedTargetRevision.Trim(), revision, StringComparison.Ordinal);
            if (matched)
            {
                state = "approved";
                allowed = true;
                reason = null;
                message =
                    $"Exact-action approval {approvalRef} matched action '{action}', target {target}@{revision} and payload; Data write allowed while general write authority alone remains insufficient.";
            }
            else
            {
                state = "approval-mismatch";
                allowed = false;
                reason = "exact-action-approval-mismatch";
                message =
                    $"Data write for action '{action}' on {target}@{revision} does not match exact-action approval {approvalRef}; exact action, target, payload and revision must all match even when the Agent has general write authority.";
            }
        }

        await AuditAsync("development_agent_write.data_checked", ctx, current, state, ct).ConfigureAwait(false);
        return new(
            current.ContextId,
            "data",
            action,
            target,
            revision,
            request.AgentHasGeneralWriteAuthority,
            RequiresExactActionApproval: true,
            ExactActionApprovalMatched: matched,
            approvalRef,
            state,
            allowed,
            reason,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<DevelopmentStackAgentWriteResult> CheckStackWriteAsync(string contextId,
        DevelopmentStackAgentWriteRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.Action) ||
            string.IsNullOrWhiteSpace(request.Target) || string.IsNullOrWhiteSpace(request.TargetRevision) ||
            string.IsNullOrWhiteSpace(request.StackRoot) || request.FreezeBoundaries is null ||
            request.FreezeBoundaries.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("development-agent-write.stack_invalid", "F-PLAT",
                "A Stacks write check requires action, target, target revision, stack root and explicit Freeze boundaries.");
        }

        var current = await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false);
        var action = request.Action.Trim();
        var target = NormalizeStackPath(request.Target);
        var root = NormalizeStackPath(request.StackRoot);
        var freeze = request.FreezeBoundaries.Select(NormalizeStackPath).Distinct(StringComparer.Ordinal).ToArray();
        if (target.Length == 0 || root.Length == 0 || freeze.Any(value => value.Length == 0))
        {
            throw V10Guard.Validation("development-agent-write.stack_invalid", "F-PLAT",
                "Stacks root, target and Freeze boundaries must be valid paths.");
        }

        var withinRoot = IsWithinPath(target, root);
        var frozenBoundary = freeze.FirstOrDefault(boundary => IsWithinPath(target, boundary));
        var hitsFreeze = frozenBoundary is not null;
        string state;
        bool allowed;
        string? reason;
        string message;
        if (!withinRoot)
        {
            state = "denied-outside-root";
            allowed = false;
            reason = "stacks-root-boundary";
            message =
                $"Stacks write '{action}' to {target} is outside stack root {root}; the root boundary is retained even though the Agent has general write authority.";
        }
        else if (hitsFreeze)
        {
            state = "denied-frozen-boundary";
            allowed = false;
            reason = "stacks-freeze-boundary";
            message =
                $"Stacks write '{action}' to {target} hits Freeze boundary {frozenBoundary} under root {root}; the Freeze boundary is retained even though the Agent has general write authority.";
        }
        else
        {
            state = "allowed";
            allowed = true;
            reason = null;
            message =
                $"Stacks write '{action}' to {target} is inside root {root} and outside Freeze boundaries; root and Freeze boundaries remain enforced under general write authority.";
        }

        await AuditAsync("development_agent_write.stack_checked", ctx, current, state, ct).ConfigureAwait(false);
        return new(
            current.ContextId,
            action,
            target,
            root,
            freeze,
            request.AgentHasGeneralWriteAuthority,
            withinRoot,
            hitsFreeze,
            RootBoundaryEnforced: true,
            FreezeBoundaryEnforced: true,
            state,
            allowed,
            reason,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<DevelopmentWorkspaceView> OpenWorkspaceAsync(string contextId, string? selectedFileId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        string? selected = selectedFileId;
        if (!string.IsNullOrWhiteSpace(selected) &&
            current.ChangedFiles.All(file => !string.Equals(file.FileId, selected, StringComparison.Ordinal)))
        {
            throw V10Guard.NotFound("development-review.file_not_found", "F-INFO",
                "The changed file does not exist in this development workspace.");
        }

        return BuildWorkspaceView(current, selected);
    }

    public async Task<DevelopmentWorkspaceView> ProposeEditAsync(string contextId,
        DevelopmentChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.FileId, nameof(request.FileId));
        V10Guard.Required(request.Path, nameof(request.Path));
        V10Guard.Required(request.ChangeKind, nameof(request.ChangeKind));
        V10Guard.Required(request.Diff, nameof(request.Diff));
        V10Guard.Required(request.AffectedLocation, nameof(request.AffectedLocation));
        var changeKind = NormalizeChangeKindForFile(request.ChangeKind);
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var existing = current.ChangedFiles.FirstOrDefault(file =>
                string.Equals(file.FileId, request.FileId.Trim(), StringComparison.Ordinal));
            if (existing is null)
            {
                existing = new StoredChangedFile
                {
                    FileId = request.FileId.Trim(),
                    Path = request.Path.Trim(),
                    ChangeKind = changeKind,
                    Diff = request.Diff.Trim(),
                    AffectedLocation = request.AffectedLocation.Trim(),
                    Content = request.ProposedContent ?? request.Diff.Trim(),
                    ProposedEditState = "proposed",
                    SavedChangeState = "unchanged",
                    CommitState = "not-committed",
                    DeploymentState = "not-deployed"
                };
                current.ChangedFiles.Add(existing);
            }
            else
            {
                existing.Path = request.Path.Trim();
                existing.ChangeKind = changeKind;
                existing.Diff = request.Diff.Trim();
                existing.AffectedLocation = request.AffectedLocation.Trim();
                existing.Content = request.ProposedContent ?? existing.Content;
                existing.ProposedEditState = "proposed";
            }

            current.SelectedFileId = existing.FileId;
            current.Message =
                $"Proposed edit recorded for {existing.Path}; proposed edit, saved change, commit and deployed version states remain separate.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.edit_proposed", ctx, updated, request.FileId.Trim(), ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentWorkspaceView> SelectFileAsync(string contextId, string fileId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(fileId, nameof(fileId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.ChangedFiles.All(file => !string.Equals(file.FileId, fileId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.NotFound("development-review.file_not_found", "F-INFO",
                    "The changed file does not exist in this development workspace.");
            }

            current.SelectedFileId = fileId.Trim();
            current.Message = $"Selected difference opened beside the conversation for {fileId.Trim()}.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.file_selected", ctx, updated, fileId.Trim(), ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentOpenFileResult> OpenFileAsync(string contextId, string fileId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(fileId, nameof(fileId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        var file = current.ChangedFiles.FirstOrDefault(item =>
            string.Equals(item.FileId, fileId.Trim(), StringComparison.Ordinal));
        if (file is null)
        {
            throw V10Guard.NotFound("development-review.file_not_found", "F-INFO",
                "The changed file does not exist in this development workspace.");
        }

        await AuditAsync("development_context.file_opened", ctx, current, fileId.Trim(), ct).ConfigureAwait(false);
        return new DevelopmentOpenFileResult(
            current.ContextId,
            file.FileId,
            file.Path,
            Navigated: true,
            file.AffectedLocation,
            $"Opened file {file.Path} and navigated to affected location {file.AffectedLocation}.",
            DateTimeOffset.UtcNow);
    }

    public async Task<DevelopmentWorkspaceView> SaveChangeAsync(string contextId, string fileId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(fileId, nameof(fileId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var file = FindFile(current, fileId);
            file.SavedChangeState = "saved";
            current.SelectedFileId = file.FileId;
            current.Message =
                $"Saved change recorded for {file.Path}; proposed edit, saved change, commit and deployed version states remain separate.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.change_saved", ctx, updated, fileId.Trim(), ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentWorkspaceView> CommitChangeAsync(string contextId, string fileId,
        string commitId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(fileId, nameof(fileId));
        V10Guard.Required(commitId, nameof(commitId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var file = FindFile(current, fileId);
            if (!string.Equals(file.SavedChangeState, "saved", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("development-review.not_saved", "F-INFO",
                    "A change must be saved before it can be committed.", ctx.TraceId);
            }

            file.CommitState = "committed";
            file.CommitId = commitId.Trim();
            current.SelectedFileId = file.FileId;
            current.Message =
                $"Commit {commitId.Trim()} recorded for {file.Path}; commit state is separate from saved change and deployment state.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.change_committed", ctx, updated, commitId.Trim(), ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentWorkspaceView> DeployVersionAsync(string contextId, string fileId,
        string versionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(fileId, nameof(fileId));
        V10Guard.Required(versionId, nameof(versionId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var file = FindFile(current, fileId);
            if (!string.Equals(file.CommitState, "committed", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("development-review.not_committed", "F-INFO",
                    "A change must be committed before its deployed version can be recorded.", ctx.TraceId);
            }

            file.DeploymentState = "deployed";
            file.DeployedVersion = versionId.Trim();
            current.SelectedFileId = file.FileId;
            current.Message =
                $"Deployed version {versionId.Trim()} recorded for {file.Path}; deployment state is separate from proposed, saved and commit states.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.version_deployed", ctx, updated, versionId.Trim(), ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentWorkspaceView> RecordControlAsync(string contextId, string controlId,
        string outputSurface, string? command, string actualOutput, int exitCode, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(actualOutput, nameof(actualOutput));
        var control = controlId?.Trim().ToLowerInvariant();
        if (control is not ("run" or "test"))
        {
            throw V10Guard.Validation("development-review.control_invalid", "F-INFO",
                "Development controls are run and test.");
        }

        var expectedSurface = control == "run" ? "project-terminal" : "project-preview";
        if (!string.Equals(outputSurface?.Trim(), expectedSurface, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("development-review.output_surface_invalid", "F-INFO",
                $"The {control} control exposes output in {expectedSurface}.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (control == "run")
            {
                current.RunCommand = command;
                current.RunOutput = actualOutput;
                current.RunExitCode = exitCode;
                current.RunOutputState = "recorded";
                current.RunAt = DateTimeOffset.UtcNow;
            }
            else
            {
                current.TestCommand = command;
                current.TestOutput = actualOutput;
                current.TestExitCode = exitCode;
                current.TestOutputState = "recorded";
                current.TestAt = DateTimeOffset.UtcNow;
            }

            current.Message = $"{TitleCase(control)} control exposed actual output in the {expectedSurface}.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.control_output", ctx, updated, control, ct).ConfigureAwait(false);
        return BuildWorkspaceView(updated, updated.SelectedFileId);
    }

    public async Task<DevelopmentConflictView> OpenConflictAsync(string contextId,
        DevelopmentConflictRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.FileId, nameof(request.FileId));
        V10Guard.Required(request.IncomingContributionId, nameof(request.IncomingContributionId));
        V10Guard.Required(request.IncomingAuthor, nameof(request.IncomingAuthor));
        V10Guard.Required(request.IncomingContent, nameof(request.IncomingContent));
        var conflictId = $"conflict-{Guid.NewGuid():N}";
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var file = FindFile(current, request.FileId);
            current.Conflicts.Add(new StoredConflict
            {
                ConflictId = conflictId,
                FileId = file.FileId,
                IncomingContributionId = request.IncomingContributionId.Trim(),
                IncomingAuthor = request.IncomingAuthor.Trim(),
                IncomingContent = request.IncomingContent,
                IncomingRevision = request.IncomingRevision,
                CurrentContent = file.Content,
                State = "open",
                ReplacementBlocked = true,
                ReviewOpened = true,
                Resolution = null,
                At = DateTimeOffset.UtcNow
            });
            current.Message = "Conflicting contribution opened in conflict review; replacement is blocked until the review is resolved.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.conflict_opened", ctx, updated, conflictId, ct).ConfigureAwait(false);
        var conflict = updated.Conflicts.First(item =>
            string.Equals(item.ConflictId, conflictId, StringComparison.Ordinal));
        return ToConflictView(updated, conflict);
    }

    public async Task<DevelopmentConflictView> ResolveConflictAsync(string contextId, string conflictId,
        string resolution, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(conflictId, nameof(conflictId));
        V10Guard.Required(resolution, nameof(resolution));
        var action = resolution.Trim().ToLowerInvariant();
        if (action is not ("keep-current" or "replace-with-incoming" or "merge"))
        {
            throw V10Guard.Validation("development-review.conflict_resolution_invalid", "F-INFO",
                "Conflict resolution must keep-current, replace-with-incoming or merge.");
        }

        var snapshot = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        var conflict = snapshot.Conflicts.FirstOrDefault(item =>
            string.Equals(item.ConflictId, conflictId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("development-review.conflict_not_found", "F-INFO",
                "The conflict review does not exist.");
        if (!string.Equals(conflict.State, "open", StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("development-review.conflict_not_open", "F-INFO",
                "Only an open conflict review can be resolved.", ctx.TraceId);
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var storedConflict = current.Conflicts.First(item =>
                string.Equals(item.ConflictId, conflictId.Trim(), StringComparison.Ordinal));
            var file = FindFile(current, storedConflict.FileId);
            if (action == "replace-with-incoming")
            {
                file.Content = storedConflict.IncomingContent;
                file.Diff = storedConflict.IncomingContent;
                file.SavedChangeState = "saved";
            }
            else if (action == "merge")
            {
                file.Content = storedConflict.CurrentContent + "\n" + storedConflict.IncomingContent;
                file.Diff = file.Content;
                file.SavedChangeState = "saved";
            }

            storedConflict.Resolution = action;
            storedConflict.State = "resolved";
            storedConflict.ReplacementBlocked = false;
            storedConflict.At = DateTimeOffset.UtcNow;
            current.Message = action == "keep-current"
                ? "Conflict reviewed; current contribution retained without replacement."
                : $"Conflict reviewed and resolved with {action}.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.conflict_resolved", ctx, updated, action, ct).ConfigureAwait(false);
        var resolved = updated.Conflicts.First(item =>
            string.Equals(item.ConflictId, conflictId.Trim(), StringComparison.Ordinal));
        return ToConflictView(updated, resolved);
    }

    public async Task<DevelopmentResultSummaryView> RecordCheckResultAsync(string contextId,
        DevelopmentCheckRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CheckId, nameof(request.CheckId));
        V10Guard.Required(request.CheckName, nameof(request.CheckName));
        V10Guard.Required(request.Outcome, nameof(request.Outcome));
        var outcome = request.Outcome.Trim().ToLowerInvariant();
        if (outcome is not ("passed" or "failed" or "could-not-run"))
        {
            throw V10Guard.Validation("development-review.check_outcome_invalid", "F-INFO",
                "Check outcome must be passed, failed or could-not-run.");
        }

        if (outcome == "could-not-run" && string.IsNullOrWhiteSpace(request.CouldNotRunReason))
        {
            throw V10Guard.Validation("development-review.check_reason_required", "F-INFO",
                "A check that could not run must identify why it could not run.");
        }

        if ((outcome is "passed" or "failed") && string.IsNullOrWhiteSpace(request.Link))
        {
            throw V10Guard.Validation("development-review.check_link_required", "F-INFO",
                "A completed check result summary must link the relevant check.");
        }

        var summary = new DevelopmentCheckSummary(
            request.CheckId.Trim(),
            request.CheckName.Trim(),
            outcome,
            request.Output,
            request.Link,
            outcome == "could-not-run" ? request.CouldNotRunReason : null);
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var existing = current.Checks.FindIndex(check =>
                string.Equals(check.CheckId, summary.CheckId, StringComparison.Ordinal));
            if (existing >= 0)
            {
                current.Checks[existing] = summary;
            }
            else
            {
                current.Checks.Add(summary);
            }

            current.Message = "Result summary updated with linked checks and checks that could not run.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_context.check_result", ctx, updated, outcome, ct).ConfigureAwait(false);
        return BuildResultSummary(updated);
    }

    public async Task<DevelopmentResultSummaryView> OpenResultSummaryAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        return BuildResultSummary(current);
    }

    public async Task<DevelopmentDesignInputsView> OpenDesignViewAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        return BuildDesignInputsView(current);
    }

    public async Task<DevelopmentDesignInputsView> SelectVisualInterfaceProposalAsync(string contextId,
        DevelopmentVisualInterfaceProposalRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.ProposalId) ||
            string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Proposal) ||
            string.IsNullOrWhiteSpace(request.Revision))
        {
            throw V10Guard.Validation("development-design.visual_proposal_invalid", "F-PLAT",
                "A selected Visual Planning interface proposal requires proposal identity, title, proposal content and revision.");
        }

        var proposalId = request.ProposalId.Trim();
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var existing = current.VisualProposals.FirstOrDefault(proposal =>
                string.Equals(proposal.ProposalId, proposalId, StringComparison.Ordinal));
            if (existing is null)
            {
                current.VisualProposals.Add(new StoredVisualProposal
                {
                    ProposalId = proposalId,
                    Title = request.Title.Trim(),
                    Proposal = request.Proposal.Trim(),
                    Revision = request.Revision.Trim(),
                    Source = "visual-planning",
                    ChangeNote = request.ChangeNote?.Trim(),
                    ThumbnailKind = string.IsNullOrWhiteSpace(request.ThumbnailKind)
                        ? "layout"
                        : request.ThumbnailKind.Trim(),
                    ThumbnailReference = string.IsNullOrWhiteSpace(request.ThumbnailReference)
                        ? $"visual-planning://{proposalId}/{request.Revision.Trim()}/thumbnail"
                        : request.ThumbnailReference.Trim(),
                    At = DateTimeOffset.UtcNow
                });
            }
            else
            {
                existing.Title = request.Title.Trim();
                existing.Proposal = request.Proposal.Trim();
                existing.Revision = request.Revision.Trim();
                existing.Source = "visual-planning";
                existing.ChangeNote = request.ChangeNote?.Trim();
                existing.ThumbnailKind = string.IsNullOrWhiteSpace(request.ThumbnailKind)
                    ? existing.ThumbnailKind
                    : request.ThumbnailKind.Trim();
                existing.ThumbnailReference = string.IsNullOrWhiteSpace(request.ThumbnailReference)
                    ? existing.ThumbnailReference
                    : request.ThumbnailReference.Trim();
                existing.At = DateTimeOffset.UtcNow;
            }

            current.SelectedVisualProposalId = proposalId;
            current.Message =
                $"Visual Planning selected interface proposal {proposalId}@{request.Revision.Trim()}; it remains available from the task design view.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.visual_proposal_selected", ctx, updated, proposalId, ct).ConfigureAwait(false);
        return BuildDesignInputsView(updated);
    }

    public async Task<DevelopmentVisualPlanningDetailView> OpenVisualPlanningDetailAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        return BuildVisualPlanningDetail(await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<DevelopmentVisualPlanningDetailView> SaveVisualPlanningNotesAsync(string contextId,
        DevelopmentVisualPlanningNotesRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || request.DecisionsAndRevisions is null)
        {
            throw V10Guard.Validation("development-design.planning_notes_invalid", "F-PLAT",
                "Saving Visual Planning notes requires the editable decisions and revisions text.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (!string.IsNullOrWhiteSpace(request.SelectedProposalId))
            {
                var proposalId = request.SelectedProposalId.Trim();
                if (current.VisualProposals.All(proposal => !string.Equals(proposal.ProposalId, proposalId, StringComparison.Ordinal)))
                {
                    throw V10Guard.NotFound("development-design.visual_proposal_not_found", "F-PLAT",
                        "The selected Visual Planning proposal does not exist for this development task.");
                }

                current.SelectedVisualProposalId = proposalId;
            }

            current.PlanningNotes = request.DecisionsAndRevisions;
            current.PlanningNotesSavedAt = DateTimeOffset.UtcNow;
            current.Message =
                "Saved Visual Planning decisions and revisions; the selected proposal and editable planning notes remain retained with the task.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.planning_notes_saved", ctx, updated,
            updated.SelectedVisualProposalId ?? "none", ct).ConfigureAwait(false);
        return BuildVisualPlanningDetail(updated);
    }

    public async Task<DevelopmentGenerativeUiStudyView> OpenGenerativeUiStudyAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        var selected = current.VisualProposals.FirstOrDefault(proposal =>
            string.Equals(proposal.ProposalId, current.SelectedVisualProposalId, StringComparison.Ordinal))
            ?? throw V10Guard.Validation("development-design.visual_proposal_required", "F-PLAT",
                "Visual Planning requires a selected proposal before opening the generative UI study.");
        await AuditAsync("development_design.generative_ui_study_opened", ctx, current, selected.ProposalId, ct)
            .ConfigureAwait(false);
        return new(
            $"generative-ui-study-{current.ContextId}",
            current.ContextId,
            "Visual Planning",
            selected.ProposalId,
            selected.Title,
            selected.Proposal,
            selected.Revision,
            string.IsNullOrWhiteSpace(selected.ThumbnailKind) ? "layout" : selected.ThumbnailKind,
            string.IsNullOrWhiteSpace(selected.ThumbnailReference)
                ? $"visual-planning://{selected.ProposalId}/{selected.Revision}/thumbnail"
                : selected.ThumbnailReference,
            current.PlanningNotes ?? string.Empty,
            RetainsSelectedComposition: true,
            RetainsDecisions: true,
            OpensBeforeImplementation: true,
            ImplementationStarted: false,
            "rounded-rectangle window outline divided by a top bar and a left column",
            $"Opened generative UI study generative-ui-study-{current.ContextId} before implementation; selected proposal {selected.ProposalId}@{selected.Revision} retains its chosen composition and decisions/revisions for implementation.",
            DateTimeOffset.UtcNow);
    }

    private static DevelopmentVisualPlanningDetailView BuildVisualPlanningDetail(StoredDevelopmentContext current)
    {
        var cards = current.VisualProposals.OrderBy(proposal => proposal.At).Select(proposal => new DevelopmentVisualProposalCardView(
            proposal.ProposalId,
            proposal.Title,
            proposal.Proposal,
            proposal.Revision,
            string.IsNullOrWhiteSpace(proposal.ThumbnailKind) ? "layout" : proposal.ThumbnailKind,
            string.IsNullOrWhiteSpace(proposal.ThumbnailReference)
                ? $"visual-planning://{proposal.ProposalId}/{proposal.Revision}/thumbnail"
                : proposal.ThumbnailReference,
            proposal.Title,
            string.Equals(proposal.ProposalId, current.SelectedVisualProposalId, StringComparison.Ordinal),
            string.Equals(proposal.ProposalId, current.SelectedVisualProposalId, StringComparison.Ordinal),
            proposal.ChangeNote)).ToArray();
        var selected = current.VisualProposals.FirstOrDefault(proposal =>
            string.Equals(proposal.ProposalId, current.SelectedVisualProposalId, StringComparison.Ordinal));
        return new(
            current.ContextId,
            $"design-view-{current.ContextId}",
            "Visual Planning",
            cards,
            SelectableProposals: true,
            SelectedProposalHasAccentOutline: selected is not null,
            ProposalCardsStayVisible: true,
            selected?.ProposalId ?? string.Empty,
            selected?.Title ?? string.Empty,
            selected?.Proposal ?? string.Empty,
            selected?.Revision ?? string.Empty,
            SelectedRetainedWithTask: true,
            current.PlanningNotes ?? string.Empty,
            DecisionsAndRevisionsEditable: true,
            PlanningNotesSaved: current.PlanningNotesSavedAt is not null,
            current.PlanningNotesSavedAt,
            SavePlanningNotesLabel: "Save planning notes",
            SavePlanningNotesIcon: "save",
            OpenGenerativeUiStudyLabel: "Open generative UI study",
            GenerativeUiStudyIcon: "window-layout",
            SaveAndOpenControlsStayVisible: true,
            WindowOutline: "rounded-rectangle window outline divided by a top bar and a left column",
            Layout: "horizontal row of rounded proposal cards with layout thumbnails above labels, selected accent outline, decisions/revisions multiline field below, Save planning notes then Open generative UI study",
            current.Message ?? $"Visual Planning shows {cards.Length} selectable proposal(s); selected proposal {current.SelectedVisualProposalId ?? "(none)"} retains the chosen composition and decisions for implementation.",
            DateTimeOffset.UtcNow);
    }

    public async Task<DevelopmentDesignInputsView> RecordInDepthPlanAsync(string contextId,
        DevelopmentInDepthPlanRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.SpecificationId) ||
            string.IsNullOrWhiteSpace(request.SpecificationRevision) ||
            string.IsNullOrWhiteSpace(request.CompleteSpecification) ||
            string.IsNullOrWhiteSpace(request.ImplementationPlanId) ||
            string.IsNullOrWhiteSpace(request.ImplementationPlanRevision) ||
            string.IsNullOrWhiteSpace(request.ImplementationPlan))
        {
            throw V10Guard.Validation("development-design.in_depth_plan_invalid", "F-PLAT",
                "An In-Depth Plan requires the complete specification and the implementation plan with their identities and revisions.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            current.InDepthPlan = new StoredInDepthPlan
            {
                SpecificationId = request.SpecificationId.Trim(),
                SpecificationRevision = request.SpecificationRevision.Trim(),
                CompleteSpecification = request.CompleteSpecification.Trim(),
                ImplementationPlanId = request.ImplementationPlanId.Trim(),
                ImplementationPlanRevision = request.ImplementationPlanRevision.Trim(),
                ImplementationPlan = request.ImplementationPlan.Trim(),
                At = DateTimeOffset.UtcNow
            };
            current.Message =
                "In-Depth Plan keeps the complete specification beside the implementation plan.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.in_depth_plan_recorded", ctx, updated,
            request.SpecificationId.Trim(), ct).ConfigureAwait(false);
        return BuildDesignInputsView(updated);
    }

    public async Task<DevelopmentPingPongDetailView> OpenPingPongDetailAsync(string contextId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        return BuildPingPongDetail(await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<DevelopmentPingPongHandoverView> HandOverToAgentAsync(string contextId,
        DevelopmentPingPongHandoverRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.Contribution))
        {
            throw V10Guard.Validation("development-design.ping_pong_contribution_required", "F-PLAT",
                "Handover requires a non-empty design or creative contribution.");
        }

        var contributionId = string.IsNullOrWhiteSpace(request.ContributionId)
            ? $"ping-pong-contribution-{Guid.NewGuid():N}"
            : request.ContributionId.Trim();
        var author = string.IsNullOrWhiteSpace(request.Author)
            ? ctx.Principal.PrincipalId
            : request.Author.Trim();
        StoredPingPongContribution? stored = null;
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.PingPongContributions.Any(item =>
                string.Equals(item.ContributionId, contributionId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("development-design.ping_pong_contribution_exists", "F-PLAT",
                    "A Ping Pong contribution with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredPingPongContribution
            {
                ContributionId = contributionId,
                Author = author,
                Text = request.Contribution,
                At = DateTimeOffset.UtcNow,
                Sequence = current.PingPongSources.Count + current.PingPongContributions.Count + 1
            };
            current.PingPongContributions.Add(stored);
            current.PingPongHandedOver = true;
            current.Message =
                $"Handed contribution {contributionId} over to the agent; author {author} and time are saved, phase moved to agent development, and earlier design input remains visible in exchange history.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.ping_pong_handover", ctx, updated, contributionId, ct).ConfigureAwait(false);
        var detail = BuildPingPongDetail(updated);
        return new(
            updated.ContextId,
            detail.Phase,
            stored!.ContributionId,
            stored.Author,
            stored.At,
            stored.Text,
            HandedOver: true,
            PhaseMovedToAgentDevelopment: detail.Phase == "agent-development",
            detail.ExchangeHistory,
            $"Handed contribution {stored.ContributionId} over to the agent; author {stored.Author} and time are saved, phase moved to agent development, and {detail.ExchangeHistory.Count} exchange-history contribution(s) remain visible without overwriting earlier design input.",
            DateTimeOffset.UtcNow);
    }

    private static DevelopmentPingPongDetailView BuildPingPongDetail(StoredDevelopmentContext current)
    {
        var entries = new List<(string Id, string Kind, string Author, string Text, DateTimeOffset At, bool Source)>();
        entries.AddRange(current.PingPongSources.Select(source => (
            source.SourceId, "retained-source", source.SuppliedBy, source.Content, source.At, true)));
        entries.AddRange(current.PingPongContributions.Select(item => (
            item.ContributionId, "handover", item.Author, item.Text, item.At, false)));
        var ordered = entries.OrderBy(entry => entry.At).ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
        var history = ordered.Select((entry, index) => new DevelopmentPingPongContributionView(
            entry.Id,
            entry.Kind,
            entry.Author,
            entry.Text,
            entry.At,
            AuthorAboveText: true,
            TimestampBelowText: true,
            TimestampStyle: "smaller muted",
            HasShortVerticalRule: true,
            Sequence: index + 1,
            FromRetainedSource: entry.Source)).ToArray();
        var latest = current.PingPongContributions.OrderBy(item => item.At).ThenBy(item => item.ContributionId, StringComparer.Ordinal)
            .LastOrDefault();
        var phase = current.PingPongHandedOver ? "agent-development" : "user-contribution";
        var message = latest is null
            ? "Ping Pong is open for user contribution; enter a design or creative contribution and hand it over to the agent, retaining earlier design inputs in exchange history."
            : $"Ping Pong exchange history retains {history.Length} contribution(s) without overwriting earlier design input; phase is {phase} and latest handover {latest.ContributionId} by {latest.Author} is visible.";
        return new(
            current.ContextId,
            $"design-view-{current.ContextId}",
            "Ping Pong",
            phase,
            "ping-pong",
            "two horizontal arrows pointing in opposite directions: the upper arrow points left and the lower arrow points right",
            "Ping Pong supports the user actively supplying creative or ambiguous parts, such as an interface design, for the agent to develop.",
            "Your design or creative contribution",
            latest?.Text ?? string.Empty,
            FullWidthMultilineField: true,
            FieldBelowDescriptionAndEnablement: true,
            HandOverButtonLabel: "Hand over to agent",
            HandOverButtonIcon: "arrow-right",
            HandOverBelowField: true,
            HandOverEnabled: true,
            history,
            ContributionsRetained: true,
            LaterContributionsDoNotOverwrite: true,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<DevelopmentDesignInputsView> RetainPingPongSourceAsync(string contextId,
        DevelopmentPingPongSourceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.SourceId) ||
            string.IsNullOrWhiteSpace(request.Content) || string.IsNullOrWhiteSpace(request.Revision))
        {
            throw V10Guard.Validation("development-design.ping_pong_source_invalid", "F-PLAT",
                "A Ping Pong source requires identity, content and revision.");
        }

        var kind = NormalizePingPongKind(request.SourceKind);
        var sourceId = request.SourceId.Trim();
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.PingPongSources.Any(source =>
                string.Equals(source.SourceId, sourceId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("development-design.ping_pong_source_exists", "F-PLAT",
                    "A Ping Pong source with this identity already exists.", ctx.TraceId);
            }

            current.PingPongSources.Add(new StoredPingPongSource
            {
                SourceId = sourceId,
                SourceKind = kind,
                Content = request.Content,
                Revision = request.Revision.Trim(),
                SuppliedByPrincipalId = current.PrincipalId,
                SuppliedBy = current.PrincipalId,
                Origin = "user-supplied",
                At = DateTimeOffset.UtcNow
            });
            current.Message =
                $"Ping Pong retains the user-supplied {kind} {sourceId}@{request.Revision.Trim()} as an identified source.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.ping_pong_source_retained", ctx, updated, sourceId, ct).ConfigureAwait(false);
        return BuildDesignInputsView(updated);
    }

    public async Task<DevelopmentDesignInputsView> AcceptDesignAsync(string contextId,
        DevelopmentDesignAcceptanceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.DesignId) ||
            string.IsNullOrWhiteSpace(request.DesignRevision) || string.IsNullOrWhiteSpace(request.Summary) ||
            request.AcceptedRequirements is null || request.AcceptedRequirements.Count == 0 ||
            request.AcceptedRequirements.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("development-design.accepted_design_invalid", "F-PLAT",
                "An accepted design requires identity, revision, summary and at least one accepted requirement.");
        }

        var requirements = request.AcceptedRequirements.Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal).ToArray();
        var designId = request.DesignId.Trim();
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.AcceptedDesigns.Any(design =>
                string.Equals(design.DesignId, designId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("development-design.accepted_design_exists", "F-PLAT",
                    "An accepted design with this identity already exists.", ctx.TraceId);
            }

            current.AcceptedDesigns.Add(new StoredAcceptedDesign
            {
                DesignId = designId,
                DesignRevision = request.DesignRevision.Trim(),
                Summary = request.Summary.Trim(),
                AcceptedRequirements = requirements.ToList(),
                AcceptedByPrincipalId = current.PrincipalId,
                AcceptedAt = DateTimeOffset.UtcNow
            });
            current.Message =
                $"Design {designId}@{request.DesignRevision.Trim()} accepted with identified requirements.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.design_accepted", ctx, updated, designId, ct).ConfigureAwait(false);
        return BuildDesignInputsView(updated);
    }

    public async Task<DevelopmentImplementationChangeView> RecordImplementationChangeAsync(string contextId,
        DevelopmentImplementationChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.ChangeId) ||
            string.IsNullOrWhiteSpace(request.Description))
        {
            throw V10Guard.Validation("development-design.implementation_change_invalid", "F-PLAT",
                "An implementation change requires identity and description.");
        }

        if (request.DepartsFromAcceptedDesign)
        {
            if (string.IsNullOrWhiteSpace(request.AcceptedDesignId))
            {
                throw V10Guard.Validation("development-design.accepted_design_required", "F-PLAT",
                    "An implementation change departing from an accepted design must name that design.");
            }

            if (string.IsNullOrWhiteSpace(request.AffectedRequirementId))
            {
                throw V10Guard.Validation("development-design.affected_requirement_required", "F-PLAT",
                    "An implementation change departing from an accepted design must identify the affected requirement.");
            }

            if (string.IsNullOrWhiteSpace(request.UnresolvedDecisionId) ||
                string.IsNullOrWhiteSpace(request.UnresolvedDecision))
            {
                throw V10Guard.Validation("development-design.unresolved_decision_required", "F-PLAT",
                    "An implementation change departing from an accepted design must identify the unresolved decision before dependent work can be treated as complete.");
            }
        }

        var dependentWork = (request.DependentWork ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal).ToArray();
        var changeId = request.ChangeId.Trim();
        StoredImplementationChange? recorded = null;
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.ImplementationChanges.Any(change =>
                string.Equals(change.ChangeId, changeId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("development-design.change_exists", "F-PLAT",
                    "An implementation change with this identity already exists.", ctx.TraceId);
            }

            StoredAcceptedDesign? accepted = null;
            if (!string.IsNullOrWhiteSpace(request.AcceptedDesignId))
            {
                accepted = current.AcceptedDesigns.FirstOrDefault(design =>
                    string.Equals(design.DesignId, request.AcceptedDesignId.Trim(), StringComparison.Ordinal));
                if (accepted is null)
                {
                    throw V10Guard.NotFound("development-design.accepted_design_not_found", "F-PLAT",
                        "The accepted design does not exist for this development task.");
                }

                if (request.DepartsFromAcceptedDesign &&
                    !accepted.AcceptedRequirements.Contains(request.AffectedRequirementId!.Trim(), StringComparer.Ordinal))
                {
                    throw V10Guard.Validation("development-design.requirement_not_accepted", "F-PLAT",
                        "The affected requirement is not part of the accepted design.");
                }
            }

            recorded = new StoredImplementationChange
            {
                ChangeId = changeId,
                Description = request.Description.Trim(),
                AcceptedDesignId = accepted?.DesignId,
                AcceptedDesignRevision = accepted?.DesignRevision,
                DepartsFromAcceptedDesign = request.DepartsFromAcceptedDesign,
                AffectedRequirementId = request.DepartsFromAcceptedDesign
                    ? request.AffectedRequirementId!.Trim()
                    : request.AffectedRequirementId?.Trim(),
                UnresolvedDecisionId = request.DepartsFromAcceptedDesign
                    ? request.UnresolvedDecisionId!.Trim()
                    : request.UnresolvedDecisionId?.Trim(),
                UnresolvedDecision = request.DepartsFromAcceptedDesign
                    ? request.UnresolvedDecision!.Trim()
                    : request.UnresolvedDecision?.Trim(),
                DependentWork = dependentWork.ToList(),
                UnresolvedDecisionResolved = false,
                DecisionResolution = null,
                Message = request.DepartsFromAcceptedDesign
                    ? $"Implementation change {changeId} departs from accepted design {accepted!.DesignId}@{accepted.DesignRevision}; affected requirement {request.AffectedRequirementId!.Trim()} and unresolved decision {request.UnresolvedDecisionId!.Trim()} are identified; dependent work remains blocked until the decision is resolved."
                    : $"Implementation change {changeId} recorded; dependent work is not blocked.",
                At = DateTimeOffset.UtcNow
            };
            current.ImplementationChanges.Add(recorded);
            current.Message = recorded.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.implementation_change_recorded", ctx, updated, changeId, ct).ConfigureAwait(false);
        return ToImplementationChangeView(recorded!);
    }

    public async Task<DevelopmentDesignInputsView> ResolveDesignDecisionAsync(string contextId, string changeId,
        string resolution, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(changeId, nameof(changeId));
        if (string.IsNullOrWhiteSpace(resolution))
        {
            throw V10Guard.Validation("development-design.decision_resolution_required", "F-PLAT",
                "Resolving a design decision requires the recorded resolution.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var change = current.ImplementationChanges.FirstOrDefault(item =>
                string.Equals(item.ChangeId, changeId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("development-design.change_not_found", "F-PLAT",
                    "The implementation change does not exist for this development task.");
            if (!change.DepartsFromAcceptedDesign || string.IsNullOrWhiteSpace(change.UnresolvedDecisionId))
            {
                throw V10Guard.Validation("development-design.decision_not_required", "F-PLAT",
                    "This implementation change has no unresolved design decision.");
            }

            if (change.UnresolvedDecisionResolved)
            {
                throw V10Guard.Conflict("development-design.decision_already_resolved", "F-PLAT",
                    "The unresolved design decision was already resolved.", ctx.TraceId);
            }

            change.UnresolvedDecisionResolved = true;
            change.DecisionResolution = resolution.Trim();
            change.Message =
                $"Unresolved design decision {change.UnresolvedDecisionId} resolved with '{resolution.Trim()}'; dependent work is no longer blocked.";
            change.At = DateTimeOffset.UtcNow;
            current.Message = change.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("development_design.decision_resolved", ctx, updated, changeId.Trim(), ct).ConfigureAwait(false);
        return BuildDesignInputsView(updated);
    }

    private static DevelopmentDesignInputsView BuildDesignInputsView(StoredDevelopmentContext current)
    {
        var designViewId = $"design-view-{current.ContextId}";
        var selectedProposal = current.VisualProposals.FirstOrDefault(proposal =>
            string.Equals(proposal.ProposalId, current.SelectedVisualProposalId, StringComparison.Ordinal));
        var visual = selectedProposal is null
            ? null
            : new DevelopmentVisualPlanningView(
                "Visual Planning",
                designViewId,
                selectedProposal.ProposalId,
                selectedProposal.Title,
                selectedProposal.Proposal,
                selectedProposal.Revision,
                Selected: true,
                AvailableFromDesignView: true,
                selectedProposal.Source,
                selectedProposal.ChangeNote,
                selectedProposal.At);
        var inDepth = current.InDepthPlan is null
            ? null
            : new DevelopmentInDepthPlanView(
                "In-Depth Plan",
                current.InDepthPlan.SpecificationId,
                current.InDepthPlan.SpecificationRevision,
                current.InDepthPlan.CompleteSpecification,
                current.InDepthPlan.ImplementationPlanId,
                current.InDepthPlan.ImplementationPlanRevision,
                current.InDepthPlan.ImplementationPlan,
                SpecificationBesideImplementationPlan: true,
                CompleteSpecificationAvailable: true,
                current.InDepthPlan.At);
        var pingPong = current.PingPongSources.Select(source => new DevelopmentPingPongSourceView(
            "Ping Pong",
            source.SourceId,
            source.SourceKind,
            $"ping-pong:{source.SourceKind}:{source.SourceId}@{source.Revision}",
            source.Content,
            source.Revision,
            source.SuppliedByPrincipalId,
            source.SuppliedBy,
            source.Origin,
            Retained: true,
            IdentifiedSource: true,
            source.At)).ToArray();
        var accepted = current.AcceptedDesigns.Select(design => new DevelopmentAcceptedDesignView(
            design.DesignId,
            design.DesignRevision,
            design.Summary,
            design.AcceptedRequirements.ToArray(),
            design.AcceptedByPrincipalId,
            design.AcceptedAt)).ToArray();
        var changes = current.ImplementationChanges.Select(ToImplementationChangeView).ToArray();
        var blocked = changes.Where(change => change.DependentWorkBlocked)
            .SelectMany(change => change.DependentWork).Distinct(StringComparer.Ordinal).ToArray();
        var message = blocked.Length > 0
            ? "Design view keeps the selected Visual Planning interface proposal available from the task design view, In-Depth Plan complete specification beside the implementation plan and Ping Pong sources; dependent work is blocked pending unresolved decision(s) for affected requirement(s)."
            : visual is not null || inDepth is not null || pingPong.Length > 0 || accepted.Length > 0 || changes.Length > 0
                ? "Selected Visual Planning interface proposal remains available from the task design view; In-Depth Plan keeps the complete specification beside the implementation plan; Ping Pong retains user-supplied design/scaffold as identified source(s)."
                : "No design inputs have been recorded for this development task.";
        return new DevelopmentDesignInputsView(
            current.ContextId,
            current.ProjectId,
            current.PrincipalId,
            current.ContextId,
            designViewId,
            visual,
            inDepth,
            pingPong,
            accepted,
            changes,
            blocked,
            message,
            current.At);
    }

    private static DevelopmentImplementationChangeView ToImplementationChangeView(StoredImplementationChange change)
    {
        var blocked = change.DepartsFromAcceptedDesign && !change.UnresolvedDecisionResolved;
        var state = change.DepartsFromAcceptedDesign
            ? change.UnresolvedDecisionResolved ? "decision-resolved" : "blocked-pending-decision"
            : "not-blocked";
        return new DevelopmentImplementationChangeView(
            change.ChangeId,
            change.Description,
            change.AcceptedDesignId,
            change.AcceptedDesignRevision,
            change.DepartsFromAcceptedDesign,
            change.AffectedRequirementId,
            change.UnresolvedDecisionId,
            change.UnresolvedDecision,
            change.DependentWork.ToArray(),
            blocked,
            state,
            change.UnresolvedDecisionResolved,
            change.DecisionResolution,
            !blocked,
            change.Message,
            change.At);
    }

    private static string NormalizePingPongKind(string? kind)
    {
        var value = kind?.Trim().ToLowerInvariant();
        if (value is not ("design" or "scaffold"))
        {
            throw V10Guard.Validation("development-design.ping_pong_source_kind_invalid", "F-PLAT",
                "A Ping Pong source must be a user-supplied design or scaffold.");
        }

        return value;
    }

    private static StoredChangedFile FindFile(StoredDevelopmentContext current, string fileId) =>
        current.ChangedFiles.FirstOrDefault(file =>
            string.Equals(file.FileId, fileId.Trim(), StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("development-review.file_not_found", "F-INFO",
            "The changed file does not exist in this development workspace.");

    private static string NormalizeChangeKindForFile(string? kind)
    {
        var value = kind?.Trim().ToLowerInvariant();
        if (value is not ("modified" or "added" or "deleted"))
        {
            throw V10Guard.Validation("development-review.change_kind_invalid", "F-INFO",
                "A changed file kind must be modified, added or deleted.");
        }

        return value;
    }

    private static DevelopmentWorkspaceView BuildWorkspaceView(StoredDevelopmentContext current,
        string? selectedOverride = null)
    {
        var selectedId = string.IsNullOrWhiteSpace(selectedOverride)
            ? current.SelectedFileId
            : selectedOverride;
        var selected = current.ChangedFiles.FirstOrDefault(file =>
            string.Equals(file.FileId, selectedId, StringComparison.Ordinal))
            ?? current.ChangedFiles.FirstOrDefault();
        var files = current.ChangedFiles.Select(file => new DevelopmentChangedFileView(
            file.FileId,
            file.Path,
            file.ChangeKind,
            file.Diff,
            file.AffectedLocation,
            file.Content,
            file.ProposedEditState,
            file.SavedChangeState,
            file.CommitState,
            file.CommitId,
            file.DeploymentState,
            file.DeployedVersion,
            string.Equals(file.FileId, selected?.FileId, StringComparison.Ordinal),
            new AssumptionActionView("open-file", "Open file", "file-code", true, false))).ToArray();
        return new DevelopmentWorkspaceView(
            current.ContextId,
            current.ProjectId,
            current.ConversationId,
            current.ConversationPosition,
            files,
            selected?.FileId,
            selected?.Diff,
            DiffBesideConversation: true,
            selected?.AffectedLocation,
            new DevelopmentRunControlView(
                "run", "Run", "play", true, "project-terminal", current.RunCommand,
                current.RunOutput ?? string.Empty, current.RunExitCode,
                current.RunOutputState ?? "not-run-yet", current.RunAt),
            new DevelopmentTestControlView(
                "test", "Test", "play-circle", true, "project-preview", current.TestCommand,
                current.TestOutput ?? string.Empty, current.TestExitCode,
                current.TestOutputState ?? "not-run-yet", current.TestAt),
            current.Message,
            current.At);
    }

    private static DevelopmentConflictView ToConflictView(StoredDevelopmentContext current,
        StoredConflict conflict)
    {
        var file = current.ChangedFiles.FirstOrDefault(item =>
            string.Equals(item.FileId, conflict.FileId, StringComparison.Ordinal));
        return new DevelopmentConflictView(
            current.ContextId,
            conflict.ConflictId,
            conflict.FileId,
            file?.Path ?? string.Empty,
            conflict.CurrentContent,
            conflict.IncomingContent,
            conflict.IncomingAuthor,
            conflict.State,
            conflict.ReplacementBlocked,
            conflict.ReviewOpened,
            [
                new AssumptionActionView("keep-current", "Keep current", "check", conflict.State == "open", false),
                new AssumptionActionView("replace-with-incoming", "Replace with incoming", "swap", conflict.State == "open", false),
                new AssumptionActionView("merge", "Merge", "git-merge", conflict.State == "open", true)
            ],
            conflict.Resolution,
            conflict.State == "open"
                ? "Conflicting contribution requires review before replacement; current content is unchanged."
                : $"Conflict resolved with {conflict.Resolution}.",
            conflict.At);
    }

    private static DevelopmentResultSummaryView BuildResultSummary(StoredDevelopmentContext current)
    {
        var checks = current.Checks.ToArray();
        var linked = checks.Where(check => !string.IsNullOrWhiteSpace(check.Link))
            .Select(check => check.Link!).ToArray();
        var couldNotRun = checks.Where(check => check.Outcome == "could-not-run")
            .Select(check => check.CheckId).ToArray();
        var message = checks.Length == 0
            ? "No check results have been recorded yet."
            : couldNotRun.Length > 0
                ? $"Result summary links {linked.Length} check(s) and identifies check(s) that could not run: {string.Join(", ", couldNotRun)}."
                : $"Result summary links the relevant check(s): {string.Join(", ", linked)}.";
        return new DevelopmentResultSummaryView(
            current.ContextId,
            $"summary-{current.ContextId}",
            checks,
            linked,
            couldNotRun,
            message,
            DateTimeOffset.UtcNow);
    }

    private static string TitleCase(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static string NormalizeEntry(string? entry)
    {
        var index = Array.FindIndex(EntrySurfaces, value =>
            string.Equals(value, entry?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw V10Guard.Validation("development-context.entry_invalid", "F-INFO",
                "Development context entry must be Code, Sites, Stacks or Build start.");
        }

        return EntrySurfaces[index];
    }

    private static string LabelForEntry(string entry)
    {
        var index = Array.IndexOf(EntrySurfaces, entry);
        return index >= 0 ? EntryLabels[index] : entry;
    }

    private static string NormalizeChangeKind(string? kind)
    {
        var match = ChangeKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("development-context.change_kind_invalid", "F-INFO",
                "A proposed development-context change must be project instructions or configuration.");
        }

        return match;
    }

    private static string NormalizeAgentTargetKind(string? kind)
    {
        var match = AgentContextTargetKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-context.agent_context_kind_invalid", "F-INFO",
            "A contextual Agent target kind must be page, component, range, scene-object, machine or model.");
    }

    private static string NormalizeAgentPermissionLevel(string? level)
    {
        var match = AgentPermissionLevels.FirstOrDefault(value =>
            string.Equals(value, level?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-context.permission_level_invalid", "F-INFO",
            "The shared composer permission level must be ask, read-only or allow-actions.");
    }

    private static string NormalizeStackPath(string value)
    {
        var path = value.Trim().Replace('\\', '/');
        while (path.Contains("//", StringComparison.Ordinal))
        {
            path = path.Replace("//", "/", StringComparison.Ordinal);
        }

        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    private static bool IsWithinPath(string target, string boundary)
    {
        if (string.Equals(target, boundary, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(boundary, "/", StringComparison.Ordinal))
        {
            return target.StartsWith("/", StringComparison.Ordinal);
        }

        return target.StartsWith(boundary + "/", StringComparison.Ordinal);
    }

    private static string BuildAgentSourceLink(StoredDevelopmentContext current) =>
        $"project:{current.ProjectId}@{current.ProjectRevision}|files:" +
        string.Join(",", current.SelectedFiles.Select(file => $"file:{file.FileId}@{file.Revision}"));

    private static DevelopmentAgentPlacementView ToAgentPlacementView(StoredDevelopmentContext current,
        string? messageOverride = null)
    {
        var controls = new[]
        {
            new HavenComposerControl("plus", "Plus", "button", "leading"),
            new HavenComposerControl("Aa", "Aa", "toggle", "leading"),
            new HavenComposerControl("emoji", "Emoji", "button", "leading"),
            new HavenComposerControl("permission-level", "Permission level", "select", "trailing"),
            new HavenComposerControl("action-stack", "Action stack", "stack", "trailing")
        };
        var targets = new List<DevelopmentAgentContextTargetView>
        {
            new(
                "project",
                current.ProjectId,
                current.ProjectId,
                current.ProjectRevision,
                $"project:{current.ProjectId}@{current.ProjectRevision}",
                "project",
                current.Specification)
        };
        foreach (var file in current.SelectedFiles)
        {
            targets.Add(new(
                "source-file",
                file.FileId,
                file.Path,
                file.Revision,
                $"file:{file.FileId}@{file.Revision}",
                "selected-source-file",
                null));
        }

        foreach (var target in current.AgentContextTargets)
        {
            targets.Add(new(
                target.Kind,
                target.ItemId,
                target.Label,
                target.Revision,
                target.Identity,
                "context-target",
                target.Detail));
        }

        var sourceLink = BuildAgentSourceLink(current);
        var message = current.OpenedInSpaces
            ? $"Opened in Spaces expanded the existing conversation {current.ConversationId} for task {current.ContextId} without creating an unrelated task; source link {sourceLink} remains retained."
            : $"Shared contextual Agent entry 'contextual-agent' is available for {current.EntrySurfaceLabel} at the default bottom position (not a separate mandatory bar), with sparkles icon at left and prompt in the middle; the shared composer permission-level toggle and action controls are used, conversation settings remain in Conversation Options, and conversation {current.ConversationId} is presented beside the active work.";
        return new(
            current.ContextId,
            current.ProjectId,
            current.PrincipalId,
            current.ContextId,
            current.EntrySurface,
            current.EntrySurfaceLabel,
            "contextual-agent",
            UsesSingleSharedEntry: true,
            Position: "bottom",
            IsDefaultApprovedPosition: true,
            IsSeparateMandatoryBar: false,
            Icon: "sparkles",
            IconPlacement: "left",
            PromptPlacement: "middle",
            controls,
            current.AgentPermissionLevel,
            ConversationSettingsLocation: "conversation-options",
            current.ConversationId,
            current.ConversationPosition,
            ConversationBesideActiveWork: true,
            current.RequestedChange,
            current.CompletionConditions,
            targets,
            ExpandedExistingConversation: current.OpenedInSpaces,
            CreatedUnrelatedTask: false,
            SourceLinkRetained: true,
            sourceLink,
            messageOverride ?? message,
            DateTimeOffset.UtcNow);
    }

    private static DevelopmentReviewView BuildReview(StoredDevelopmentContext current)
    {
        var affected = current.Proposals.SelectMany(proposal => proposal.AffectedWork)
            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        return new DevelopmentReviewView(
            $"review-{current.ContextId}",
            current.ContextId,
            SameReview: true,
            QueueEntryId: $"review-queue-{current.ContextId}",
            ProposedChanges: current.Proposals.ToArray(),
            AffectedWork: affected,
            Message: current.Proposals.Count == 0
                ? "No proposed instruction or configuration changes are awaiting review."
                : "Proposed instruction/configuration changes appear in the same review together with their affected work.",
            DateTimeOffset.UtcNow);
    }

    private static DevelopmentContextView ToView(StoredDevelopmentContext current)
    {
        var pills = new List<DevelopmentContextPill>();
        foreach (var file in current.SelectedFiles)
        {
            pills.Add(new DevelopmentContextPill(
                $"file:{file.FileId}",
                "file",
                file.FileId,
                file.Path,
                file.Revision,
                "file",
                $"file:{file.FileId}@{file.Revision}"));
        }

        pills.Add(new DevelopmentContextPill(
            $"specification:{current.SpecificationId}",
            "specification",
            current.SpecificationId,
            current.Specification,
            current.SpecificationRevision,
            "specification",
            $"specification:{current.SpecificationId}@{current.SpecificationRevision}"));
        pills.Add(new DevelopmentContextPill(
            $"project-revision:{current.ProjectId}",
            "project-revision",
            current.ProjectId,
            "Current project revision",
            current.ProjectRevision,
            "project-revision",
            $"project-revision:{current.ProjectId}@{current.ProjectRevision}"));

        var header = new DevelopmentTaskHeader(
            "Requested change and completion conditions",
            current.RequestedChange,
            "Completion conditions",
            current.CompletionConditions,
            current.CompletionConditions.Count);
        var review = BuildReview(current);
        return new DevelopmentContextView(
            current.ContextId,
            current.ProjectId,
            current.PrincipalId,
            current.EntrySurface,
            current.EntrySurfaceLabel,
            current.ConversationId,
            current.ConversationPosition,
            ConversationBesideActiveProject: true,
            current.ProjectRevision,
            current.RequestedChange,
            header,
            pills,
            current.ExistingInstructions,
            current.ExistingConfiguration,
            UsesExistingInstructions: true,
            UsesExistingConfiguration: true,
            InstructionsSource: "existing-project",
            ConfigurationSource: "existing-project",
            current.Proposals.ToArray(),
            review.AffectedWork,
            review,
            current.Message,
            current.At);
    }

    private async Task<StoredDevelopmentContext> ReadOwnedAsync(string contextId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Contexts.TryGetValue(contextId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null ||
            !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("development-context.not_found", "F-INFO",
                "The development context does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredDevelopmentContext> MutateOwnedAsync(string contextId, RequestContext ctx,
        Func<StoredDevelopmentContext, StoredDevelopmentContext> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Contexts.TryGetValue(contextId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("development-context.not_found", "F-INFO",
                        "The development context does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Contexts[contextId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredDevelopmentContext current,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(current.ContextId, current.PrincipalId, "development.context"),
                current.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class DevelopmentContextStore
    {
        public Dictionary<string, StoredDevelopmentContext> Contexts { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredDevelopmentContext
    {
        public string ContextId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string EntrySurface { get; set; } = string.Empty;
        public string EntrySurfaceLabel { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string ConversationPosition { get; set; } = string.Empty;
        public string ProjectRevision { get; set; } = string.Empty;
        public string RequestedChange { get; set; } = string.Empty;
        public IReadOnlyList<string> CompletionConditions { get; set; } = [];
        public List<StoredContextFile> SelectedFiles { get; set; } = [];
        public string SpecificationId { get; set; } = string.Empty;
        public string Specification { get; set; } = string.Empty;
        public string SpecificationRevision { get; set; } = string.Empty;
        public string ExistingInstructions { get; set; } = string.Empty;
        public string ExistingConfiguration { get; set; } = string.Empty;
        public List<DevelopmentConfigProposal> Proposals { get; set; } = [];
        public List<StoredChangedFile> ChangedFiles { get; set; } = [];
        public string? SelectedFileId { get; set; }
        public string? RunCommand { get; set; }
        public string? RunOutput { get; set; }
        public int? RunExitCode { get; set; }
        public string? RunOutputState { get; set; }
        public DateTimeOffset? RunAt { get; set; }
        public string? TestCommand { get; set; }
        public string? TestOutput { get; set; }
        public int? TestExitCode { get; set; }
        public string? TestOutputState { get; set; }
        public DateTimeOffset? TestAt { get; set; }
        public List<StoredConflict> Conflicts { get; set; } = [];
        public List<DevelopmentCheckSummary> Checks { get; set; } = [];
        public List<StoredVisualProposal> VisualProposals { get; set; } = [];
        public string? SelectedVisualProposalId { get; set; }
        public string? PlanningNotes { get; set; }
        public DateTimeOffset? PlanningNotesSavedAt { get; set; }
        public StoredInDepthPlan? InDepthPlan { get; set; }
        public List<StoredPingPongSource> PingPongSources { get; set; } = [];
        public List<StoredPingPongContribution> PingPongContributions { get; set; } = [];
        public bool PingPongHandedOver { get; set; }
        public List<StoredAcceptedDesign> AcceptedDesigns { get; set; } = [];
        public List<StoredImplementationChange> ImplementationChanges { get; set; } = [];
        public List<StoredAgentContextTarget> AgentContextTargets { get; set; } = [];
        public string AgentPermissionLevel { get; set; } = "ask";
        public bool OpenedInSpaces { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAgentContextTarget
    {
        public string Kind { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string Identity { get; set; } = string.Empty;
        public string? Detail { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredChangedFile
    {
        public string FileId { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string ChangeKind { get; set; } = "modified";
        public string Diff { get; set; } = string.Empty;
        public string AffectedLocation { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string ProposedEditState { get; set; } = "none";
        public string SavedChangeState { get; set; } = "unchanged";
        public string CommitState { get; set; } = "not-committed";
        public string? CommitId { get; set; }
        public string DeploymentState { get; set; } = "not-deployed";
        public string? DeployedVersion { get; set; }
    }

    private sealed class StoredConflict
    {
        public string ConflictId { get; set; } = string.Empty;
        public string FileId { get; set; } = string.Empty;
        public string IncomingContributionId { get; set; } = string.Empty;
        public string IncomingAuthor { get; set; } = string.Empty;
        public string IncomingContent { get; set; } = string.Empty;
        public string? IncomingRevision { get; set; }
        public string CurrentContent { get; set; } = string.Empty;
        public string State { get; set; } = "open";
        public bool ReplacementBlocked { get; set; } = true;
        public bool ReviewOpened { get; set; } = true;
        public string? Resolution { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredVisualProposal
    {
        public string ProposalId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Proposal { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string Source { get; set; } = "visual-planning";
        public string? ChangeNote { get; set; }
        public string ThumbnailKind { get; set; } = "layout";
        public string ThumbnailReference { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredInDepthPlan
    {
        public string SpecificationId { get; set; } = string.Empty;
        public string SpecificationRevision { get; set; } = string.Empty;
        public string CompleteSpecification { get; set; } = string.Empty;
        public string ImplementationPlanId { get; set; } = string.Empty;
        public string ImplementationPlanRevision { get; set; } = string.Empty;
        public string ImplementationPlan { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPingPongSource
    {
        public string SourceId { get; set; } = string.Empty;
        public string SourceKind { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string SuppliedByPrincipalId { get; set; } = string.Empty;
        public string SuppliedBy { get; set; } = string.Empty;
        public string Origin { get; set; } = "user-supplied";
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPingPongContribution
    {
        public string ContributionId { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public int Sequence { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAcceptedDesign
    {
        public string DesignId { get; set; } = string.Empty;
        public string DesignRevision { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public List<string> AcceptedRequirements { get; set; } = [];
        public string AcceptedByPrincipalId { get; set; } = string.Empty;
        public DateTimeOffset AcceptedAt { get; set; }
    }

    private sealed class StoredImplementationChange
    {
        public string ChangeId { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? AcceptedDesignId { get; set; }
        public string? AcceptedDesignRevision { get; set; }
        public bool DepartsFromAcceptedDesign { get; set; }
        public string? AffectedRequirementId { get; set; }
        public string? UnresolvedDecisionId { get; set; }
        public string? UnresolvedDecision { get; set; }
        public List<string> DependentWork { get; set; } = [];
        public bool UnresolvedDecisionResolved { get; set; }
        public string? DecisionResolution { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredContextFile
    {
        public string FileId { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
    }
}
