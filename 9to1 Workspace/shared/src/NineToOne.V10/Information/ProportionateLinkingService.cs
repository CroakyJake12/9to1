using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Offers live links only for host kinds that can display the source
/// meaningfully for a useful relationship. Incompatible destinations offer an
/// independent copy or explicit export instead of an inert live-link control;
/// removing an appearance never deletes the original resource.</summary>
public sealed class ProportionateLinkingService : IProportionateLinkingService
{
    private static readonly LinkHostDeclaration[] Defaults =
    [
        new("Data.chart", "Data", ["data-series", "dataset"], true, true),
        new("Flow.write-section", "Flow", ["document-section", "flow-section"], true, true),
        new("Boards.embedded-canvas", "Boards", ["canvas-page", "boards.canvas"], true, true)
    ];

    private readonly JsonState<ProportionateLinkingStore> _state;
    private readonly IReferencePlacementService _placements;
    private readonly IResourceRegistry _resources;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProportionateLinkingService(string rootDirectory, IReferencePlacementService placements,
        IResourceRegistry resources, IAuditService audit)
    {
        _state = new JsonState<ProportionateLinkingStore>(rootDirectory, "info.proportionate-linking");
        _placements = placements;
        _resources = resources;
        _audit = audit;
    }

    public async Task<LinkHostDeclaration> DeclareHostAsync(LinkHostDeclaration declaration,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(declaration, nameof(declaration));
        V10Guard.Required(declaration.HostKind, nameof(declaration.HostKind));
        V10Guard.Required(declaration.HostApp, nameof(declaration.HostApp));
        V10Guard.NotNull(declaration.SupportedTargetTypes, nameof(declaration.SupportedTargetTypes));
        if (declaration.SupportedTargetTypes.Count == 0)
        {
            throw V10Guard.Validation("link.host_targets_required", "F-INFO",
                "A link host declaration must identify the target types it can display meaningfully.");
        }

        var stored = declaration with
        {
            SupportedTargetTypes = declaration.SupportedTargetTypes
                .Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.Ordinal).ToArray()
        };
        if (stored.SupportedTargetTypes.Count == 0)
        {
            throw V10Guard.Validation("link.host_targets_required", "F-INFO",
                "A link host declaration must identify the target types it can display meaningfully.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Hosts[stored.HostKind] = stored;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return stored;
    }

    public async Task<ProportionateLinkOffer> EvaluateOfferAsync(string hostKind, string targetType,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(hostKind, nameof(hostKind));
        V10Guard.Required(targetType, nameof(targetType));
        var declared = await _state.ReadAsync(state =>
            state.Hosts.TryGetValue(hostKind, out var found) ? found : null, ct).ConfigureAwait(false);
        declared ??= Defaults.FirstOrDefault(item => string.Equals(item.HostKind, hostKind, StringComparison.Ordinal));
        if (declared is null)
        {
            return NotOffered(hostKind, string.Empty, targetType,
                "No compatible host is declared that can display this source meaningfully as a live reference.");
        }

        var supported = declared.MeaningfulDisplay && declared.UsefulRelationship &&
                        declared.SupportedTargetTypes.Contains(targetType, StringComparer.Ordinal);
        if (supported)
        {
            return new ProportionateLinkOffer(hostKind, declared.HostApp, targetType, LiveLinkOffered: true,
                "live-link", [], "The host can display the source meaningfully and the relationship is useful.",
                InertLiveLinkControl: false);
        }

        return NotOffered(hostKind, declared.HostApp, targetType,
            "Incompatible destination cannot host a live link; offer a supported independent copy or explicit export instead.");
    }

    public async Task<LinkAppearanceRemoval> RemoveAppearanceAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await _placements.InspectAsync(placementId, ctx, ct).ConfigureAwait(false);
        var removed = await _placements.RemoveAppearanceAsync(placementId, ctx, ct).ConfigureAwait(false);
        var original = await _resources.ResolveAsync(placement.Source.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        var available = original.Availability == ResourceAvailability.Available && original.Resource is not null;
        var removal = new LinkAppearanceRemoval(
            removed.PlacementId,
            removed.State,
            OriginalDeleted: !available,
            placement.Source.WithoutRevision(),
            original.Availability.ToString(),
            available ? original.Resource!.Content : null,
            available ? original.Resource!.Ref.Revision : null,
            DateTimeOffset.UtcNow);
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "link.appearance_removed", new ResourceRef(placementId, ctx.Principal.PrincipalId, "link.appearance"),
                ctx.Principal.PrincipalId, ctx.Scope, available ? "original-preserved" : "original-missing",
                null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
        return removal;
    }

    private static ProportionateLinkOffer NotOffered(string hostKind, string hostApp, string targetType, string reason) =>
        new(hostKind, hostApp, targetType, LiveLinkOffered: false, "independent-copy-or-export",
            ["independent-copy", "export"], reason, InertLiveLinkControl: false);

    private sealed class ProportionateLinkingStore
    {
        public Dictionary<string, LinkHostDeclaration> Hosts { get; set; } = new(StringComparer.Ordinal);
    }
}
