using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Development context for Code, Sites, Stacks and the Build start
/// surface. Opens an agent conversation beside the active project with context
/// pills for selected files, specification and current project revision; task
/// header shows requested change and completion conditions; the agent uses
/// existing project instructions/configuration and proposed changes share the
/// same review as affected work.</summary>
public sealed class DevelopmentContextService : IDevelopmentContextService
{
    private static readonly string[] EntrySurfaces = ["code", "sites", "stacks", "build-start"];
    private static readonly string[] EntryLabels = ["Code", "Sites", "Stacks", "Build start"];
    private static readonly string[] ChangeKinds = ["instructions", "configuration"];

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
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredContextFile
    {
        public string FileId { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
    }
}
