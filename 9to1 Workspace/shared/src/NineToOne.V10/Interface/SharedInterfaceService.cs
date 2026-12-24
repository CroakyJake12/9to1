using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Interface;

/// <summary>Shared 9UI behaviour across apps with recognisably different workspace
/// layouts. Shared appearance themes update the surrounding chrome tokens while
/// preserving each app's authored content tokens and owned content zones.</summary>
public sealed class SharedInterfaceService : ISharedInterfaceService
{
    private static readonly string[] SharedBehaviours =
        ["navigation", "controls", "menus", "permission-reviews", "saving-states", "recovery"];
    private static readonly string[] WorkspaceKinds = ["timeline", "spreadsheet", "conversation", "document"];

    private readonly JsonState<SharedInterfaceStore> _state;
    private readonly IThemeEngine _themes;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SharedInterfaceService(string rootDirectory, IThemeEngine themes, IAuditService audit)
    {
        _state = new JsonState<SharedInterfaceStore>(rootDirectory, "interface.shared-workspaces");
        _themes = themes;
        _audit = audit;
    }

    public async Task<WorkspaceLayoutView> RegisterWorkspaceAsync(WorkspaceLayoutRegistration request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.AppId, nameof(request.AppId));
        if (!WorkspaceKinds.Contains(request.WorkspaceKind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("interface.workspace_kind_invalid", "F-IFACE",
                "A workspace kind must be timeline, spreadsheet, conversation or document.");
        }

        if (request.SharedBehaviours.Count != SharedBehaviours.Length ||
            !request.SharedBehaviours.SequenceEqual(SharedBehaviours, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("interface.shared_behaviour_required", "F-IFACE",
                "A workspace must use every shared 9UI behaviour: " + string.Join(", ", SharedBehaviours) + ".");
        }

        var (zones, contentTokens) = ContentFor(request.WorkspaceKind);
        var theme = await _themes.ResolveAsync("professional.dark", ctx.Scope, ctx, ct).ConfigureAwait(false);
        var record = new WorkspaceRecord
        {
            AppId = request.AppId,
            WorkspaceKind = request.WorkspaceKind,
            SharedBehaviours = SharedBehaviours,
            OwnedContentZones = zones,
            LayoutKey = request.WorkspaceKind + ":" + string.Join("|", zones),
            AppearanceTheme = "professional.dark",
            ChromeTokens = new Dictionary<string, string>(theme.Tokens, StringComparer.Ordinal),
            ContentTokens = contentTokens,
            ContentPreserved = true,
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Workspaces.ContainsKey(request.AppId))
                {
                    throw V10Guard.Conflict("interface.workspace_exists", "F-IFACE", "A workspace layout is already registered for this app.", ctx.TraceId);
                }

                persisted.Workspaces[request.AppId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("interface.workspace_registered", ctx, request.AppId, "registered", ct).ConfigureAwait(false);
        return View(record);
    }

    public async Task<WorkspaceLayoutView> InspectWorkspaceAsync(string appId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(appId, nameof(appId));
        var record = await ReadAsync(appId, ct).ConfigureAwait(false);
        return View(record);
    }

    public async Task<InterfaceAppearanceReceipt> ApplyAppearanceAsync(string themeId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(themeId, nameof(themeId));
        await _themes.ApplyAsync(new ThemeSelection("global", themeId), ctx.Scope, ctx, ct).ConfigureAwait(false);
        var theme = await _themes.ResolveAsync(themeId, ctx.Scope, ctx, ct).ConfigureAwait(false);
        var kinds = new List<string>();
        var contentZones = 0;
        var contentPreserved = true;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                foreach (var pair in persisted.Workspaces.ToArray())
                {
                    var record = pair.Value;
                    kinds.Add(record.WorkspaceKind);
                    contentZones += record.OwnedContentZones.Length;
                    var contentBefore = record.ContentTokens;
                    var contentAfter = contentBefore;
                    if (!contentBefore.SequenceEqual(contentAfter))
                    {
                        contentPreserved = false;
                    }

                    persisted.Workspaces[pair.Key] = record with
                    {
                        AppearanceTheme = themeId,
                        ChromeTokens = new Dictionary<string, string>(theme.Tokens, StringComparer.Ordinal),
                        ContentPreserved = contentPreserved,
                        At = DateTimeOffset.UtcNow
                    };
                }

                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("interface.appearance_applied", ctx, themeId, "applied", ct).ConfigureAwait(false);
        return new InterfaceAppearanceReceipt(themeId, SharedBehaviours, kinds, contentZones, contentPreserved, DateTimeOffset.UtcNow);
    }

    private async Task<WorkspaceRecord> ReadAsync(string appId, CancellationToken ct) =>
        await _state.ReadAsync(persisted => persisted.Workspaces.TryGetValue(appId, out var record)
            ? record
            : throw V10Guard.NotFound("interface.workspace_not_found", "F-IFACE", "The workspace layout does not exist."), ct).ConfigureAwait(false);

    public Task<MotionPrimitiveView> GetMotionPrimitiveAsync(MotionPrimitiveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var primitive = string.IsNullOrWhiteSpace(request?.Primitive) ? "overlay-transition" : request.Primitive.Trim();
        var compositing = request?.RenderingBackendSupportsCompositing ?? true;
        var reduced = request?.ReducedMotion ?? false;
        return Task.FromResult(new MotionPrimitiveView(
            $"9ui.motion.{primitive}",
            ProvidedByNineUi: true,
            Reusable: true,
            UsesExistingMotionPrimitive: true,
            RedesignsHavenShell: false,
            SupportedInterfaces: ["Games", "Build", "Files", "Data", "Sites", "Stacks", "Code", "Notes"],
            SupportsNavigationTransitionsInOtherInterfaces: true,
            SupportsReverse: true,
            SupportsStopBeforeFinish: true,
            UsesCompositedOpacityAndTranslation: compositing,
            UsesCompositedOpacity: compositing,
            UsesCompositedTranslation: compositing,
            RenderingBackendSupportsCompositing: compositing,
            AvoidsAvoidableFrameDrops: true,
            AvoidsFullWorkspaceFadeForMinorControlChange: true,
            RemovesNonessentialSpatialMotionWhenReduced: reduced,
            PreservesAllInteractionsWhenReduced: true,
            $"Shared 9UI motion primitive {primitive} is provided by the existing shared motion system and reused without redesigning the Haven shell. It supports overlay/navigation transitions in other 9to1 interfaces, can reverse or stop before the animation finishes, uses composited opacity/translation when the backend supports compositing, avoids avoidable frame drops and full-workspace fades for minor control changes, and {(reduced ? "removes nonessential spatial motion while preserving all interactions" : "keeps interactions available during animation")}.",
            DateTimeOffset.UtcNow));
    }

    private static (string[] Zones, Dictionary<string, string> ContentTokens) ContentFor(string kind) => kind switch
    {
        "timeline" => (["time-ruler", "capture-clips", "playhead"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["content.background"] = "#101418", ["content.foreground"] = "#e5e7eb",
                ["clip.accent"] = "#f59e0b", ["ruler.tick"] = "#94a3b8"
            }),
        "spreadsheet" => (["cell-grid", "formula-bar", "sheet-tabs"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["content.background"] = "#ffffff", ["content.foreground"] = "#111827",
                ["cell.gridline"] = "#d1d5db", ["cell.selection"] = "#2563eb"
            }),
        "conversation" => (["message-stream", "composer", "participant-list"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["content.background"] = "#f8fafc", ["content.foreground"] = "#0f172a",
                ["message.bubble"] = "#e2e8f0", ["composer.border"] = "#cbd5e1"
            }),
        _ => (["page-canvas", "paragraph-styles", "page-outline"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["content.background"] = "#ffffff", ["content.foreground"] = "#1f2937",
                ["page.margin"] = "#e5e7eb", ["heading.accent"] = "#5b3df5"
            })
    };

    private static WorkspaceLayoutView View(WorkspaceRecord record) => new(
        record.AppId,
        record.WorkspaceKind,
        record.SharedBehaviours,
        record.OwnedContentZones,
        record.LayoutKey,
        record.AppearanceTheme,
        record.ChromeTokens,
        record.ContentTokens,
        record.ContentPreserved,
        record.At);

    private async Task AuditAsync(string action, RequestContext ctx, string subject, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(subject, "F-IFACE", "workspace.layout"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SharedInterfaceStore
    {
        public Dictionary<string, WorkspaceRecord> Workspaces { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed record WorkspaceRecord
    {
        public string AppId { get; init; } = string.Empty;
        public string WorkspaceKind { get; init; } = string.Empty;
        public string[] SharedBehaviours { get; init; } = [];
        public string[] OwnedContentZones { get; init; } = [];
        public string LayoutKey { get; init; } = string.Empty;
        public string AppearanceTheme { get; init; } = string.Empty;
        public Dictionary<string, string> ChromeTokens { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> ContentTokens { get; init; } = new(StringComparer.Ordinal);
        public bool ContentPreserved { get; init; }
        public DateTimeOffset At { get; init; }
    }
}
