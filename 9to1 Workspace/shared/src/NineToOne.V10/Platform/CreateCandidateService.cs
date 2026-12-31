using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Canonical Create brief/candidate workspace for Frame, Wave,
/// Motion and Sculpt with candidate inspection versus current version,
/// exact owning-project revision/review commit, native/flattened save,
/// separated export destination/settings, retained failures and explicit
/// incomplete render labels.</summary>
public sealed class CreateCandidateService : ICreateCandidateService
{
    private static readonly string[] Apps = ["frame", "wave", "motion", "sculpt"];
    private static readonly string[] AppLabels = ["Frame", "Wave", "Motion", "Sculpt"];
    private static readonly string[] TargetKinds = ["asset", "timeline"];
    private static readonly string[] PreviewKinds = ["image", "audio", "video", "waveform", "render"];
    private static readonly string[] RenderStates = ["complete", "incomplete"];
    private static readonly string[] PlaybackControls = ["play", "pause", "scrub", "seek", "loop"];
    private static readonly string[] CommitModes = ["apply", "save"];

    private readonly JsonState<CreateWorkspaceStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CreateCandidateService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<CreateWorkspaceStore>(rootDirectory, "platform.create-workspace");
        _audit = audit;
    }

    public async Task<IReadOnlyList<CreateBriefSummary>> ListBriefsAsync(string app, string targetId,
        string workspacePrefix, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(targetId, nameof(targetId));
        V10Guard.Required(workspacePrefix, nameof(workspacePrefix));
        var owner = ctx.Principal.PrincipalId;
        var application = NormalizeChoice(app, Apps, "create-workspace.app_invalid", "Choose a Create app.");
        return await _state.ReadAsync(persisted => persisted.Workspaces.Values
            .Where(item => item.PrincipalId == owner && item.App == application && item.TargetId == targetId &&
                item.WorkspaceId.StartsWith(workspacePrefix, StringComparison.Ordinal))
            .OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.WorkspaceId, StringComparer.Ordinal)
            .Take(50).Select(item => new CreateBriefSummary(item.WorkspaceId, item.TargetRevision,
                item.Constraints.ToArray(), item.UpdatedAt)).ToArray(), ct).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> StartBriefAsync(CreateBriefStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkspaceId) ||
            string.IsNullOrWhiteSpace(request.TargetId) || string.IsNullOrWhiteSpace(request.TargetRevision) ||
            string.IsNullOrWhiteSpace(request.OutputType) || string.IsNullOrWhiteSpace(request.ProjectRevision))
        {
            throw V10Guard.Validation("create-workspace.brief_invalid", "F-PLAT",
                "A Create brief requires workspace identity, selected target/revision, output type and project revision.");
        }

        var app = NormalizeChoice(request.App, Apps, "create-workspace.app_invalid",
            "Create workspace app must be Frame, Wave, Motion or Sculpt.");
        var label = AppLabels[Array.IndexOf(Apps, app)];
        var targetKind = NormalizeChoice(request.TargetKind, TargetKinds, "create-workspace.target_kind_invalid",
            "Create workspace target must be a selected asset or timeline.");
        if (request.SourceAssets is null || request.SourceAssets.Count == 0 ||
            request.SourceAssets.Any(asset => asset is null || string.IsNullOrWhiteSpace(asset.AssetId) ||
                string.IsNullOrWhiteSpace(asset.Kind) || string.IsNullOrWhiteSpace(asset.Revision)) ||
            request.SourceAssets.Select(asset => asset.AssetId.Trim()).Distinct(StringComparer.Ordinal).Count() != request.SourceAssets.Count)
        {
            throw V10Guard.Validation("create-workspace.source_assets_required", "F-PLAT",
                "A Create brief requires distinct source assets with identity, kind and revision.");
        }

        var constraints = (request.Constraints ?? []).Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (constraints.Length == 0)
        {
            throw V10Guard.Validation("create-workspace.constraints_required", "F-PLAT",
                "A Create brief requires at least one constraint.");
        }

        var workspaceId = request.WorkspaceId.Trim();
        var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? $"conversation-{app}-{workspaceId}"
            : request.ConversationId.Trim();
        var position = targetKind == "asset" ? "beside-selected-asset" : "beside-timeline";
        StoredWorkspace? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Workspaces.ContainsKey(workspaceId))
                {
                    throw V10Guard.Conflict("create-workspace.exists", "F-PLAT",
                        "A Create workspace with this identity already exists.", ctx.TraceId);
                }

                var workspace = new StoredWorkspace
                {
                    WorkspaceId = workspaceId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    App = app,
                    AppLabel = label,
                    TargetKind = targetKind,
                    TargetId = request.TargetId.Trim(),
                    TargetRevision = request.TargetRevision.Trim(),
                    ConversationId = conversationId,
                    ConversationPosition = position,
                    SourceAssets = request.SourceAssets.Select(asset => new CreateSourceAsset(
                        asset.AssetId.Trim(), asset.Kind.Trim(), asset.Revision.Trim())).ToList(),
                    OutputType = request.OutputType.Trim(),
                    Constraints = constraints.ToList(),
                    ProjectRevision = request.ProjectRevision.Trim(),
                    Message = $"{label} saved the brief with its source assets, output type and constraints.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                persisted.Workspaces[workspaceId] = workspace;
                return workspace;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("create_workspace.brief_started", ctx, created!, workspaceId, ct).ConfigureAwait(false);
        return ToWorkspaceView(created!);
    }

    public async Task<CreateWorkspaceView> OpenWorkspaceAsync(string workspaceId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        return ToWorkspaceView(await ReadOwnedAsync(workspaceId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<CreateCandidateView> OpenCandidateAsync(string workspaceId, string candidateId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(candidateId, nameof(candidateId));
        var workspace = await ReadOwnedAsync(workspaceId.Trim(), ctx, ct).ConfigureAwait(false);
        return ToCandidateView(workspace, FindCandidate(workspace, candidateId.Trim()));
    }

    public Task<CreateCandidateView> GenerateCandidateAsync(string workspaceId,
        CreateCandidateGenerateRequest request, RequestContext ctx, CancellationToken ct = default) =>
        GenerateCoreAsync(workspaceId, request, isAlternative: false, ctx, ct);

    public Task<CreateCandidateView> CreateAlternativeAsync(string workspaceId,
        CreateCandidateGenerateRequest request, RequestContext ctx, CancellationToken ct = default) =>
        GenerateCoreAsync(workspaceId, request, isAlternative: true, ctx, ct);

    public async Task<CreateCandidateComparisonView> CompareCandidatesAsync(string workspaceId,
        string leftCandidateId, string rightCandidateId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(leftCandidateId, nameof(leftCandidateId));
        V10Guard.Required(rightCandidateId, nameof(rightCandidateId));
        if (string.Equals(leftCandidateId.Trim(), rightCandidateId.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("create-workspace.compare_requires_two", "F-PLAT",
                "Comparing candidates requires two different candidate identities.");
        }

        var workspace = await ReadOwnedAsync(workspaceId.Trim(), ctx, ct).ConfigureAwait(false);
        var left = FindCandidate(workspace, leftCandidateId.Trim());
        var right = FindCandidate(workspace, rightCandidateId.Trim());
        var comparison = $"{left.VersionLabel} ({left.PreviewKind}) vs {right.VersionLabel} ({right.PreviewKind})";
        await AuditAsync("create_workspace.candidates_compared", ctx, workspace,
            $"{left.CandidateId}:{right.CandidateId}", ct).ConfigureAwait(false);
        return new(
            workspace.WorkspaceId,
            left.CandidateId,
            right.CandidateId,
            left.VersionLabel,
            right.VersionLabel,
            left.PreviewReference,
            right.PreviewReference,
            comparison,
            $"Comparing {comparison}; both candidate previews remain available.",
            DateTimeOffset.UtcNow);
    }

    public async Task<CreateWorkspaceView> SelectCandidateAsync(string workspaceId, string candidateId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(candidateId, nameof(candidateId));
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            var candidate = FindCandidate(current, candidateId.Trim());
            current.InspectedCandidateId = candidate.CandidateId;
            current.Message =
                $"Selected {candidate.VersionLabel} ({candidate.CandidateId}) as the inspected revision only; current candidate remains {(current.CurrentCandidateId ?? "none")}.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.candidate_selected", ctx, updated, candidateId.Trim(), ct).ConfigureAwait(false);
        return ToWorkspaceView(updated);
    }

    public async Task<CreateCandidateView> RefineCandidateAsync(string workspaceId, string baseCandidateId,
        CreateCandidateRefineRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(baseCandidateId, nameof(baseCandidateId));
        if (request is null || string.IsNullOrWhiteSpace(request.CandidateId) ||
            string.IsNullOrWhiteSpace(request.VersionLabel) || string.IsNullOrWhiteSpace(request.RefineInstruction) ||
            string.IsNullOrWhiteSpace(request.PreviewKind) || string.IsNullOrWhiteSpace(request.PreviewReference) ||
            string.IsNullOrWhiteSpace(request.RenderState) || string.IsNullOrWhiteSpace(request.Format))
        {
            throw V10Guard.Validation("create-workspace.refine_invalid", "F-PLAT",
                "Refining a candidate requires candidate identity, version label, instruction, preview, render state and format.");
        }

        var previewKind = NormalizeChoice(request.PreviewKind, PreviewKinds, "create-workspace.preview_kind_invalid",
            "Candidate preview kind must be image, audio, video, waveform or render.");
        var renderState = NormalizeChoice(request.RenderState, RenderStates, "create-workspace.render_state_invalid",
            "Candidate render state must be complete or incomplete.");
        var controls = NormalizePlayback(request.PlaybackControls);
        var candidateId = request.CandidateId.Trim();
        StoredCandidate? stored = null;
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            var baseCandidate = FindCandidate(current, baseCandidateId.Trim());
            if (!string.Equals(current.InspectedCandidateId, baseCandidate.CandidateId, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("create-workspace.refine_not_inspected", "F-PLAT",
                    "Refine targets the selected inspected version; select the base candidate first.", ctx.TraceId);
            }

            if (current.Candidates.Any(candidate => string.Equals(candidate.CandidateId, candidateId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("create-workspace.candidate_exists", "F-PLAT",
                    "A candidate with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredCandidate
            {
                CandidateId = candidateId,
                VersionLabel = request.VersionLabel.Trim(),
                PreviewKind = previewKind,
                PreviewReference = request.PreviewReference.Trim(),
                PlaybackControls = controls.ToList(),
                RenderState = renderState,
                Format = request.Format.Trim(),
                EditableNative = request.EditableNative,
                DerivedFromCandidateId = baseCandidate.CandidateId,
                RefineInstruction = request.RefineInstruction.Trim(),
                Message = $"Refined selected version {baseCandidate.VersionLabel} into {request.VersionLabel.Trim()}; existing candidates remain available.",
                At = DateTimeOffset.UtcNow
            };
            current.Candidates.Add(stored);
            current.Message = stored.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.candidate_refined", ctx, updated, candidateId, ct).ConfigureAwait(false);
        return ToCandidateView(updated, stored!);
    }

    public async Task<CreateWorkspaceView> ApplyOrSaveCandidateAsync(string workspaceId, string candidateId,
        CreateCandidateCommitRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(candidateId, nameof(candidateId));
        if (request is null || string.IsNullOrWhiteSpace(request.ExpectedProjectRevision) ||
            string.IsNullOrWhiteSpace(request.ResultingProjectRevision))
        {
            throw V10Guard.Validation("create-workspace.commit_invalid", "F-PLAT",
                "Apply or Save requires the owning project's exact expected and resulting revision.");
        }

        var mode = NormalizeChoice(request.Mode, CommitModes, "create-workspace.commit_mode_invalid",
            "Candidate commit mode must be apply or save.");
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            var candidate = FindCandidate(current, candidateId.Trim());
            if (!string.Equals(request.ExpectedProjectRevision.Trim(), current.ProjectRevision, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("create-workspace.stale_project_revision", "F-PLAT",
                    $"The owning project is at revision '{current.ProjectRevision}', not '{request.ExpectedProjectRevision.Trim()}'; refresh before applying or saving.", ctx.TraceId);
            }

            if (request.RequiresReview && string.IsNullOrWhiteSpace(request.ReviewRef))
            {
                throw V10Guard.Conflict("create-workspace.review_required", "F-PLAT",
                    "Applying or saving this candidate requires an exact applicable review reference.", ctx.TraceId);
            }

            string? committedFormat = null;
            if (request.Flattened)
            {
                if (string.IsNullOrWhiteSpace(request.OutputFormat))
                {
                    throw V10Guard.Validation("create-workspace.output_format_required", "F-PLAT",
                        "A flattened or rendered output must identify its format.");
                }

                committedFormat = request.OutputFormat.Trim();
            }
            else
            {
                if (!candidate.EditableNative)
                {
                    throw V10Guard.Validation("create-workspace.native_save_unsupported", "F-PLAT",
                        "This candidate format does not support an editable native save; use a flattened or rendered output with its format identified.");
                }

                committedFormat = candidate.Format;
            }

            current.CurrentCandidateId = candidate.CandidateId;
            current.ProjectRevision = request.ResultingProjectRevision.Trim();
            current.RetainedEditableNative = !request.Flattened;
            current.CommittedOutputFormat = committedFormat;
            current.Message = request.Flattened
                ? $"{TitleCase(mode)} made {candidate.VersionLabel} ({candidate.CandidateId}) current through project revision {request.ResultingProjectRevision.Trim()} and review {request.ReviewRef?.Trim() ?? "not-required"}; flattened/rendered output format {committedFormat} identified."
                : $"{TitleCase(mode)} made {candidate.VersionLabel} ({candidate.CandidateId}) current through project revision {request.ResultingProjectRevision.Trim()} and review {request.ReviewRef?.Trim() ?? "not-required"}; editable native result retained in {committedFormat}.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.candidate_committed", ctx, updated, candidateId.Trim(), ct).ConfigureAwait(false);
        return ToWorkspaceView(updated);
    }

    public async Task<CreateWorkspaceView> ReportGenerationFailureAsync(string workspaceId,
        CreateGenerationFailureRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        if (request is null || string.IsNullOrWhiteSpace(request.RequestId) ||
            string.IsNullOrWhiteSpace(request.RequestedVersionLabel) || string.IsNullOrWhiteSpace(request.Reason))
        {
            throw V10Guard.Validation("create-workspace.failure_invalid", "F-PLAT",
                "A generation failure requires request identity, requested version label and reason.");
        }

        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            current.Failures.Add(new StoredFailure
            {
                FailureId = request.RequestId.Trim(),
                OperationKind = "generation",
                Reason = request.Reason.Trim(),
                RequestedVersionLabel = request.RequestedVersionLabel.Trim(),
                At = DateTimeOffset.UtcNow
            });
            current.Message =
                $"Generation request {request.RequestId.Trim()} for {request.RequestedVersionLabel.Trim()} failed: {request.Reason.Trim()}; the last valid candidate and revision request remain accessible.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.generation_failed", ctx, updated, request.RequestId.Trim(), ct).ConfigureAwait(false);
        return ToWorkspaceView(updated);
    }

    public async Task<CreateExportView> PlanExportAsync(string workspaceId, CreateExportPlanRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        if (request is null || string.IsNullOrWhiteSpace(request.ExportId) ||
            string.IsNullOrWhiteSpace(request.CandidateId) || string.IsNullOrWhiteSpace(request.Destination) ||
            string.IsNullOrWhiteSpace(request.Format) || request.OutputSettings is null ||
            request.OutputSettings.Count == 0 || request.OutputSettings.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)))
        {
            throw V10Guard.Validation("create-workspace.export_invalid", "F-PLAT",
                "Export requires identity, candidate, destination, output settings and format.");
        }

        StoredExport? stored = null;
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            var candidate = FindCandidate(current, request.CandidateId.Trim());
            if (current.Exports.Any(export => string.Equals(export.ExportId, request.ExportId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("create-workspace.export_exists", "F-PLAT",
                    "An export with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredExport
            {
                ExportId = request.ExportId.Trim(),
                CandidateId = candidate.CandidateId,
                Destination = request.Destination.Trim(),
                OutputSettings = request.OutputSettings.ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim(), StringComparer.Ordinal),
                Format = request.Format.Trim(),
                State = "planned",
                Message = $"Export {request.ExportId.Trim()} planned for {candidate.VersionLabel} with destination {request.Destination.Trim()}, output settings and format {request.Format.Trim()} chosen separately.",
                At = DateTimeOffset.UtcNow
            };
            current.Exports.Add(stored);
            current.Message = stored.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.export_planned", ctx, updated, stored!.ExportId, ct).ConfigureAwait(false);
        return ToExportView(updated.WorkspaceId, stored!);
    }

    public async Task<CreateExportView> CompleteExportAsync(string workspaceId, string exportId,
        CreateExportCompletionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(exportId, nameof(exportId));
        if (request is null)
        {
            throw V10Guard.Validation("create-workspace.export_result_invalid", "F-PLAT",
                "An export completion result is required.");
        }

        if (!request.Success && string.IsNullOrWhiteSpace(request.FailureReason))
        {
            throw V10Guard.Validation("create-workspace.export_failure_reason_required", "F-PLAT",
                "A failed export must identify its failure reason.");
        }

        if (request.Success && string.IsNullOrWhiteSpace(request.OutputReference))
        {
            throw V10Guard.Validation("create-workspace.export_output_required", "F-PLAT",
                "A completed or partial export must identify its output reference.");
        }

        StoredExport? stored = null;
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            stored = current.Exports.FirstOrDefault(export =>
                string.Equals(export.ExportId, exportId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("create-workspace.export_not_found", "F-PLAT",
                    "The export plan does not exist for this workspace.");
            if (!string.Equals(stored.State, "planned", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("create-workspace.export_not_planned", "F-PLAT",
                    $"The export can only complete from planned state (current {stored.State}).", ctx.TraceId);
            }

            var candidate = FindCandidate(current, stored.CandidateId);
            if (!request.Success)
            {
                stored.State = "failed";
                stored.Incomplete = false;
                stored.OutputReference = null;
                stored.FailureReason = request.FailureReason!.Trim();
                stored.Message =
                    $"Export {stored.ExportId} failed: {stored.FailureReason}; the last valid candidate {candidate.VersionLabel} and revision request remain accessible.";
                current.Failures.Add(new StoredFailure
                {
                    FailureId = $"export-failure-{stored.ExportId}",
                    OperationKind = "export",
                    Reason = stored.FailureReason,
                    Destination = stored.Destination,
                    Format = stored.Format,
                    At = DateTimeOffset.UtcNow
                });
            }
            else if (request.PartialRender)
            {
                stored.State = "incomplete";
                stored.Incomplete = true;
                stored.OutputReference = request.OutputReference!.Trim();
                stored.FailureReason = null;
                stored.Message =
                    $"Export {stored.ExportId} is incomplete (partial render) in {stored.Format} at {stored.Destination}; the partial render remains labelled incomplete.";
            }
            else
            {
                stored.State = "completed";
                stored.Incomplete = false;
                stored.OutputReference = request.OutputReference!.Trim();
                stored.FailureReason = null;
                stored.Message =
                    $"Export {stored.ExportId} completed in {stored.Format} at {stored.Destination} with output settings {string.Join(", ", stored.OutputSettings.Select(pair => pair.Key + "=" + pair.Value))}.";
            }

            stored.At = DateTimeOffset.UtcNow;
            current.Message = stored.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("create_workspace.export_finished", ctx, updated, stored!.ExportId, ct).ConfigureAwait(false);
        return ToExportView(updated.WorkspaceId, stored!);
    }

    private async Task<CreateCandidateView> GenerateCoreAsync(string workspaceId,
        CreateCandidateGenerateRequest request, bool isAlternative, RequestContext ctx, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        if (request is null || string.IsNullOrWhiteSpace(request.CandidateId) ||
            string.IsNullOrWhiteSpace(request.VersionLabel) || string.IsNullOrWhiteSpace(request.PreviewKind) ||
            string.IsNullOrWhiteSpace(request.PreviewReference) || string.IsNullOrWhiteSpace(request.RenderState) ||
            string.IsNullOrWhiteSpace(request.Format))
        {
            throw V10Guard.Validation("create-workspace.candidate_invalid", "F-PLAT",
                "A candidate requires identity, version label, preview, render state and format.");
        }

        var previewKind = NormalizeChoice(request.PreviewKind, PreviewKinds, "create-workspace.preview_kind_invalid",
            "Candidate preview kind must be image, audio, video, waveform or render.");
        var renderState = NormalizeChoice(request.RenderState, RenderStates, "create-workspace.render_state_invalid",
            "Candidate render state must be complete or incomplete.");
        var controls = NormalizePlayback(request.PlaybackControls);
        var candidateId = request.CandidateId.Trim();
        StoredCandidate? stored = null;
        var updated = await MutateOwnedAsync(workspaceId.Trim(), ctx, current =>
        {
            if (current.Candidates.Any(candidate => string.Equals(candidate.CandidateId, candidateId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("create-workspace.candidate_exists", "F-PLAT",
                    "A candidate with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredCandidate
            {
                CandidateId = candidateId,
                VersionLabel = request.VersionLabel.Trim(),
                PreviewKind = previewKind,
                PreviewReference = request.PreviewReference.Trim(),
                PlaybackControls = controls.ToList(),
                RenderState = renderState,
                Format = request.Format.Trim(),
                EditableNative = request.EditableNative,
                Message = isAlternative
                    ? $"Alternative candidate {request.VersionLabel.Trim()} generated with preview/playback controls; existing candidates remain available."
                    : $"Candidate {request.VersionLabel.Trim()} generated with preview/playback controls, version label and Compare, Select and Refine actions.",
                At = DateTimeOffset.UtcNow
            };
            current.Candidates.Add(stored);
            current.InspectedCandidateId ??= stored.CandidateId;
            current.Message = stored.Message;
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync(isAlternative ? "create_workspace.alternative_created" : "create_workspace.candidate_generated",
            ctx, updated, candidateId, ct).ConfigureAwait(false);
        return ToCandidateView(updated, stored!);
    }

    private static string[] NormalizePlayback(IReadOnlyList<string>? controls)
    {
        if (controls is null || controls.Count == 0) return [];
        var result = new List<string>();
        foreach (var control in controls)
        {
            var value = control?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!PlaybackControls.Contains(value, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("create-workspace.playback_control_invalid", "F-PLAT",
                    "Candidate playback controls must be play, pause, scrub, seek or loop.");
            }

            if (!result.Contains(value, StringComparer.Ordinal)) result.Add(value);
        }

        return result.ToArray();
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return match;
    }

    private static string TitleCase(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static StoredWorkspace FindWorkspace(CreateWorkspaceStore persisted, string workspaceId) =>
        persisted.Workspaces.TryGetValue(workspaceId, out var found)
            ? found
            : throw V10Guard.NotFound("create-workspace.not_found", "F-PLAT",
                "The Create workspace does not exist for this principal.");

    private static StoredCandidate FindCandidate(StoredWorkspace workspace, string candidateId) =>
        workspace.Candidates.FirstOrDefault(candidate =>
            string.Equals(candidate.CandidateId, candidateId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("create-workspace.candidate_not_found", "F-PLAT",
            "The candidate does not exist in this Create workspace.");

    private static CreateWorkspaceView ToWorkspaceView(StoredWorkspace current)
    {
        var candidates = current.Candidates.Select(candidate => ToCandidateView(current, candidate)).ToArray();
        var lastValid = current.CurrentCandidateId ??
            current.Candidates.LastOrDefault(candidate => candidate.RenderState == "complete")?.CandidateId;
        return new(
            current.WorkspaceId,
            current.PrincipalId,
            current.App,
            current.AppLabel,
            current.TargetKind,
            current.TargetId,
            current.TargetRevision,
            current.ConversationId,
            current.ConversationPosition,
            ConversationBesideSelection: true,
            current.SourceAssets.ToArray(),
            current.OutputType,
            current.Constraints.ToArray(),
            current.ProjectRevision,
            current.InspectedCandidateId,
            current.CurrentCandidateId,
            lastValid,
            current.RetainedEditableNative,
            current.CommittedOutputFormat,
            candidates,
            current.Failures.Select(failure => new CreateFailureView(
                current.WorkspaceId,
                failure.FailureId,
                failure.OperationKind,
                failure.Reason,
                failure.RequestedVersionLabel,
                failure.Destination,
                failure.Format,
                failure.At)).ToArray(),
            current.Exports.Select(export => ToExportView(current.WorkspaceId, export)).ToArray(),
            current.Message,
            current.UpdatedAt);
    }

    private static CreateCandidateView ToCandidateView(StoredWorkspace current, StoredCandidate candidate)
    {
        var candidateCount = current.Candidates.Count;
        var actions = new[]
        {
            new CreateCandidateAction("compare", "Compare", "compare", candidateCount > 1),
            new CreateCandidateAction("select", "Select", "check", !string.Equals(candidate.CandidateId, current.InspectedCandidateId, StringComparison.Ordinal)),
            new CreateCandidateAction("refine", "Refine", "wand", true)
        };
        return new(
            current.WorkspaceId,
            candidate.CandidateId,
            candidate.VersionLabel,
            candidate.PreviewKind,
            candidate.PreviewReference,
            candidate.PlaybackControls.ToArray(),
            candidate.RenderState,
            candidate.Format,
            candidate.EditableNative,
            string.Equals(candidate.CandidateId, current.InspectedCandidateId, StringComparison.Ordinal),
            string.Equals(candidate.CandidateId, current.CurrentCandidateId, StringComparison.Ordinal),
            candidate.DerivedFromCandidateId,
            candidate.RefineInstruction,
            actions,
            candidate.Message,
            candidate.At);
    }

    private static CreateExportView ToExportView(string workspaceId, StoredExport export) =>
        new(
            workspaceId,
            export.ExportId,
            export.CandidateId,
            export.Destination,
            new Dictionary<string, string>(export.OutputSettings, StringComparer.Ordinal),
            export.Format,
            export.State,
            export.Incomplete,
            export.OutputReference,
            export.FailureReason,
            export.Message,
            export.At);

    private async Task<StoredWorkspace> ReadOwnedAsync(string workspaceId, RequestContext ctx, CancellationToken ct)
    {
        var workspace = await _state.ReadAsync(persisted =>
            persisted.Workspaces.TryGetValue(workspaceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (workspace is null || !string.Equals(workspace.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("create-workspace.not_found", "F-PLAT",
                "The Create workspace does not exist for this principal.");
        }

        return workspace;
    }

    private async Task<StoredWorkspace> MutateOwnedAsync(string workspaceId, RequestContext ctx,
        Func<StoredWorkspace, StoredWorkspace> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Workspaces.TryGetValue(workspaceId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("create-workspace.not_found", "F-PLAT",
                        "The Create workspace does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Workspaces[workspaceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredWorkspace workspace, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(workspace.WorkspaceId, workspace.PrincipalId, "create.workspace"),
                workspace.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class CreateWorkspaceStore
    {
        public Dictionary<string, StoredWorkspace> Workspaces { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredWorkspace
    {
        public string WorkspaceId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string App { get; set; } = string.Empty;
        public string AppLabel { get; set; } = string.Empty;
        public string TargetKind { get; set; } = string.Empty;
        public string TargetId { get; set; } = string.Empty;
        public string TargetRevision { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string ConversationPosition { get; set; } = string.Empty;
        public List<CreateSourceAsset> SourceAssets { get; set; } = [];
        public string OutputType { get; set; } = string.Empty;
        public List<string> Constraints { get; set; } = [];
        public string ProjectRevision { get; set; } = string.Empty;
        public string? InspectedCandidateId { get; set; }
        public string? CurrentCandidateId { get; set; }
        public bool? RetainedEditableNative { get; set; }
        public string? CommittedOutputFormat { get; set; }
        public List<StoredCandidate> Candidates { get; set; } = [];
        public List<StoredFailure> Failures { get; set; } = [];
        public List<StoredExport> Exports { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class StoredCandidate
    {
        public string CandidateId { get; set; } = string.Empty;
        public string VersionLabel { get; set; } = string.Empty;
        public string PreviewKind { get; set; } = string.Empty;
        public string PreviewReference { get; set; } = string.Empty;
        public List<string> PlaybackControls { get; set; } = [];
        public string RenderState { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public bool EditableNative { get; set; }
        public string? DerivedFromCandidateId { get; set; }
        public string? RefineInstruction { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredFailure
    {
        public string FailureId { get; set; } = string.Empty;
        public string OperationKind { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string? RequestedVersionLabel { get; set; }
        public string? Destination { get; set; }
        public string? Format { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredExport
    {
        public string ExportId { get; set; } = string.Empty;
        public string CandidateId { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public Dictionary<string, string> OutputSettings { get; set; } = new(StringComparer.Ordinal);
        public string Format { get; set; } = string.Empty;
        public string State { get; set; } = "planned";
        public bool Incomplete { get; set; }
        public string? OutputReference { get; set; }
        public string? FailureReason { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
