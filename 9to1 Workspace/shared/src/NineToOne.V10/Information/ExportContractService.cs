using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Explicit export contract over canonical resources. A plan pins source revisions,
/// format, range, options and destination before output starts. Generated files have their own
/// state; a failed export retains the native source and chosen options, retry uses the intended
/// revision or asks for an explicit refresh, and download is offered only for an existing output.</summary>
public sealed class ExportContractService : IExportService
{
    private readonly JsonState<ExportStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IAuditService _audit;
    private readonly string _exportDirectory;

    public ExportContractService(string rootDirectory, IResourceRegistry registry, IAuditService audit)
    {
        _state = new JsonState<ExportStore>(rootDirectory, "info.export-contracts");
        _registry = registry;
        _audit = audit;
        _exportDirectory = Path.Combine(rootDirectory, "export-contracts");
        Directory.CreateDirectory(_exportDirectory);
    }

    public async Task<ExportPlan> PlanAsync(ExportPlanRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Format, nameof(request.Format));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        if (request.Sources.Count == 0)
        {
            throw V10Guard.Validation("info.export_sources_required", "F-INFO", "An export plan requires at least one source.");
        }

        var snapshots = new List<ExportSourceSnapshot>();
        foreach (var source in request.Sources)
        {
            var resolved = await _registry.ResolveAsync(source.WithoutRevision(), ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null &&
                (source.Revision is null || string.Equals(source.Revision, resolved.Resource.Ref.Revision, StringComparison.Ordinal)))
            {
                snapshots.Add(new ExportSourceSnapshot(resolved.Resource.Ref.WithoutRevision(), resolved.Resource.Ref.Revision, true));
            }
            else if (resolved.Availability == ResourceAvailability.Denied)
            {
                snapshots.Add(new ExportSourceSnapshot(source.WithoutRevision(), null, false, Denied: true, "The source is not available."));
            }
            else if (source.Revision is not null && resolved.Availability == ResourceAvailability.Stale)
            {
                snapshots.Add(new ExportSourceSnapshot(source.WithoutRevision(), null, false, Reason: "The requested source revision is not current."));
            }
            else
            {
                snapshots.Add(new ExportSourceSnapshot(source.WithoutRevision(), null, false, Reason: "The source is not available."));
            }
        }

        var created = DateTimeOffset.UtcNow;
        var plan = new ExportPlan(
            $"export-plan-{Guid.NewGuid():N}",
            snapshots.All(item => item.Available) ? "ready" : "blocked",
            request.Format,
            string.IsNullOrWhiteSpace(request.Range) ? null : request.Range,
            new Dictionary<string, string>(request.Options ?? new Dictionary<string, string>(), StringComparer.Ordinal),
            request.Destination,
            request.IncludeHistory,
            snapshots,
            created);
        var stored = await _state.MutateAsync(state =>
        {
            state.Plans[plan.PlanId] = plan;
            return plan;
        }, ct).ConfigureAwait(false);
        await AuditAsync("export.planned", ctx, new ResourceRef(plan.PlanId, "info", "export_plan"), plan.State, ct).ConfigureAwait(false);
        return stored;
    }

    public async Task<ExportPlan> InspectPlanAsync(string planId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(planId, nameof(planId));
        return await _state.ReadAsync(
            state => state.Plans.TryGetValue(planId, out var plan)
                ? plan
                : throw V10Guard.NotFound("info.export_plan_not_found", "F-INFO", "The export plan does not exist."),
            ct).ConfigureAwait(false);
    }

    public async Task<ExportOutput> StartAsync(string planId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(planId, nameof(planId));
        var plan = await InspectPlanAsync(planId, ctx, ct).ConfigureAwait(false);
        if (plan.State != "ready")
        {
            throw V10Guard.Conflict("info.export_plan_blocked", "F-INFO", "The export plan has unavailable sources and cannot start.", ctx.TraceId);
        }

        var output = await ProduceAsync(plan, refreshSources: false, ctx, ct).ConfigureAwait(false);
        return await SaveOutputAsync(output, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ExportOutput> RetryAsync(string outputId, bool refreshSources, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(outputId, nameof(outputId));
        var output = await _state.ReadAsync(
            state => state.Outputs.TryGetValue(outputId, out var found)
                ? found
                : throw V10Guard.NotFound("info.export_output_not_found", "F-INFO", "The export output does not exist."),
            ct).ConfigureAwait(false);
        var plan = await InspectPlanAsync(output.PlanId, ctx, ct).ConfigureAwait(false);
        var retried = await ProduceAsync(plan, refreshSources, ctx, ct).ConfigureAwait(false);
        var updated = retried with { OutputId = output.OutputId };
        var stored = await SaveOutputAsync(updated, ctx, ct).ConfigureAwait(false);
        await AuditAsync("export.retried", ctx, new ResourceRef(stored.OutputId, "info", "export_output"), stored.State, ct).ConfigureAwait(false);
        return stored;
    }

    public async Task<ExportDownload> DownloadAsync(string outputId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(outputId, nameof(outputId));
        var output = await _state.ReadAsync(
            state => state.Outputs.TryGetValue(outputId, out var found)
                ? found
                : throw V10Guard.NotFound("info.export_output_not_found", "F-INFO", "The export output does not exist."),
            ct).ConfigureAwait(false);
        var exists = output.State == "saved" && output.Exists && !string.IsNullOrWhiteSpace(output.Path) && File.Exists(output.Path);
        return exists
            ? new ExportDownload(true, output.Path)
            : new ExportDownload(false, null, "The export output does not exist.");
    }

    private async Task<ExportOutput> ProduceAsync(ExportPlan plan, bool refreshSources, RequestContext ctx, CancellationToken ct)
    {
        var requested = new List<ExportSourceSnapshot>();
        var bundles = new List<object>();
        var available = true;
        var requiresRefresh = false;
        foreach (var intended in plan.Sources)
        {
            var requestedRef = refreshSources ? intended.Source.WithoutRevision() : intended.Source;
            if (!refreshSources && intended.Revision is not null)
            {
                requestedRef = requestedRef.WithRevision(intended.Revision);
            }

            var resolved = await _registry.ResolveAsync(requestedRef, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
            {
                var record = resolved.Resource;
                object? history = null;
                if (plan.IncludeHistory)
                {
                    history = await _registry.HistoryAsync(record.Ref.WithoutRevision(), ctx, ct).ConfigureAwait(false);
                }

                requested.Add(new ExportSourceSnapshot(record.Ref.WithoutRevision(), record.Ref.Revision, true));
                bundles.Add(new
                {
                    resource = record.Ref.IdentityKey,
                    revision = record.Ref.Revision,
                    title = record.Title,
                    format = record.FormatType,
                    content = record.Content,
                    history
                });
                continue;
            }

            available = false;
            if (resolved.Availability == ResourceAvailability.Denied)
            {
                requested.Add(new ExportSourceSnapshot(intended.Source, null, false, Denied: true, "The source is not available."));
            }
            else if (resolved.Availability == ResourceAvailability.Stale)
            {
                requiresRefresh = true;
                requested.Add(new ExportSourceSnapshot(intended.Source, null, false, Reason: "The source changed since the export was planned."));
            }
            else
            {
                requested.Add(new ExportSourceSnapshot(intended.Source, null, false, Reason: "The source is not available."));
            }
        }

        var outputId = $"export-output-{Guid.NewGuid():N}";
        if (!available)
        {
            var message = refreshSources && requiresRefresh
                ? "A source changed again while refreshing the export; review the plan and retry."
                : requiresRefresh
                    ? "A source changed since the export was planned; refresh the sources to retry."
                    : "The export failed because a source is not available; the native source and chosen options were retained.";
            return new ExportOutput(outputId, plan.PlanId, "failed", false, null, plan.Format, plan.Range,
                plan.Destination, plan.Options, plan.Sources, requiresRefresh, message);
        }

        var extension = new string(plan.Format.Where(char.IsLetterOrDigit).ToArray());
        if (extension.Length == 0) extension = "json";
        var path = Path.Combine(_exportDirectory, $"{plan.PlanId}.{extension}");
        var payload = V10Json.Serialize(new
        {
            outputId,
            planId = plan.PlanId,
            format = plan.Format,
            range = plan.Range,
            destination = plan.Destination,
            options = plan.Options,
            exportedAt = DateTimeOffset.UtcNow,
            sources = bundles
        });
        await File.WriteAllTextAsync(path, payload, ct).ConfigureAwait(false);
        var exists = File.Exists(path);
        return new ExportOutput(outputId, plan.PlanId, exists ? "saved" : "failed", exists, exists ? path : null,
            plan.Format, plan.Range, plan.Destination, plan.Options, requested, false,
            exists ? null : "The export output was not written.");
    }

    private async Task<ExportOutput> SaveOutputAsync(ExportOutput output, RequestContext ctx, CancellationToken ct)
    {
        var stored = await _state.MutateAsync(state =>
        {
            state.Outputs[output.OutputId] = output;
            return output;
        }, ct).ConfigureAwait(false);
        await AuditAsync("export.output_recorded", ctx, new ResourceRef(output.OutputId, "info", "export_output"), output.State, ct).ConfigureAwait(false);
        return stored;
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ExportStore
    {
        public Dictionary<string, ExportPlan> Plans { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ExportOutput> Outputs { get; set; } = new(StringComparer.Ordinal);
    }
}
