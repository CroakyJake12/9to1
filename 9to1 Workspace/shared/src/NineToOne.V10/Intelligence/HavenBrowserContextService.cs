using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Haven and browser contextual-agent context. Uses the one shared
/// composer and contextual option filtering; renders explicit rounded context
/// pills (tab, Group, workspace, artifact) with item-type icon before title,
/// distinct removal/details, separate browser operation choices, captured
/// source/scope details, and stale-target recovery preserving the instruction.</summary>
public sealed class HavenBrowserContextService : IHavenBrowserContextService
{
    private static readonly string[] TargetKinds = ["tab", "group", "workspace", "artifact"];
    private static readonly string[] PermissionLevels = ["ask", "read-only", "allow-actions"];

    private readonly JsonState<HavenBrowserContextStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HavenBrowserContextService(string rootDirectory, IResourceRegistry resources,
        IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<HavenBrowserContextStore>(rootDirectory, "intel.haven-browser-context");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<HavenBrowserContextView> StartAsync(HavenBrowserContextStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ContextId, nameof(request.ContextId));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        V10Guard.Required(request.DraftId, nameof(request.DraftId));
        V10Guard.Required(request.DraftInstruction, nameof(request.DraftInstruction));
        V10Guard.NotNull(request.Targets, nameof(request.Targets));
        if (request.Targets.Count == 0)
        {
            throw V10Guard.Validation("haven-context.targets_required", "F-TRUST",
                "Open Haven's contextual agent with at least one explicit tab, Group, workspace or artifact pill.");
        }

        var permission = NormalizePermission(request.PermissionLevel);
        if (!string.Equals(request.Entry, "haven-contextual-agent", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("haven-context.entry_invalid", "F-TRUST",
                "Haven and browser context is owned by the canonical haven-contextual-agent entry.");
        }

        var targets = new List<StoredTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in request.Targets)
        {
            V10Guard.NotNull(input, nameof(input));
            var kind = NormalizeKind(input.Kind);
            V10Guard.Required(input.ItemId, nameof(input.ItemId));
            V10Guard.Required(input.Title, nameof(input.Title));
            var pillId = kind + ":" + input.ItemId.Trim();
            if (!seen.Add(pillId))
            {
                throw V10Guard.Validation("haven-context.target_duplicate", "F-TRUST",
                    "Each browser-context target pill must identify a distinct item.");
            }

            targets.Add(new StoredTarget
            {
                PillId = pillId,
                Kind = kind,
                ItemId = input.ItemId.Trim(),
                Title = input.Title.Trim(),
                Resource = input.Resource,
                CapturedRevision = string.IsNullOrWhiteSpace(input.CapturedRevision)
                    ? "captured-r1"
                    : input.CapturedRevision.Trim(),
                CapturedSource = input.CapturedSource ??
                    $"Captured source for {kind} '{input.Title.Trim()}'.",
                Stale = false,
                NeedsFreshTarget = false,
                StaleExplanation = null
            });
        }

        var stored = new StoredContext
        {
            ContextId = request.ContextId,
            PrincipalId = ctx.Principal.PrincipalId,
            ConversationId = request.ConversationId,
            DraftId = request.DraftId,
            DraftInstruction = request.DraftInstruction,
            Entry = request.Entry,
            PermissionLevel = permission,
            ReadPage = request.ReadPage,
            ControlCurrentTab = request.ControlCurrentTab,
            OperateSelectedTabs = request.OperateSelectedTabs,
            Targets = targets,
            FreshTargetRequested = false,
            StaleMessage = null,
            Message = "Haven contextual agent opened in the shared composer with explicit browser context pills.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Contexts.ContainsKey(stored.ContextId))
                {
                    throw V10Guard.Conflict("haven-context.exists", "F-TRUST",
                        "A Haven browser context with this identity already exists.", ctx.TraceId);
                }

                persisted.Contexts[stored.ContextId] = stored;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("haven_context.opened", ctx, stored, "opened", ct).ConfigureAwait(false);
        return await ToViewAsync(stored, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> InspectAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        return await ToViewAsync(current, ctx, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HavenBrowserContextCandidate>> FilterContextOptionsAsync(string contextId,
        IReadOnlyList<HavenBrowserContextCandidate> candidates, string? query, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.NotNull(candidates, nameof(candidates));
        _ = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        var text = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var filtered = new List<HavenBrowserContextCandidate>();
        foreach (var candidate in candidates)
        {
            if (candidate is null) continue;
            if (!TargetKinds.Contains(candidate.Kind, StringComparer.Ordinal)) continue;
            if (string.IsNullOrWhiteSpace(candidate.ItemId) || string.IsNullOrWhiteSpace(candidate.Title)) continue;
            if (!seen.Add(candidate.Kind + ":" + candidate.ItemId)) continue;
            if (text is not null &&
                !candidate.Title.Contains(text, StringComparison.OrdinalIgnoreCase) &&
                !candidate.ItemId.Contains(text, StringComparison.OrdinalIgnoreCase) &&
                !candidate.Kind.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(new HavenBrowserContextCandidate(candidate.Kind, candidate.ItemId.Trim(), candidate.Title.Trim()));
        }

        return filtered
            .OrderBy(item => item.Kind == "tab" ? 0 : item.Kind == "group" ? 1 : item.Kind == "workspace" ? 2 : 3)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ItemId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<HavenContextTargetDetails> OpenTargetDetailsAsync(string contextId, string pillId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(pillId, nameof(pillId));
        var current = await ReadOwnedAsync(contextId, ctx, ct).ConfigureAwait(false);
        var target = current.Targets.FirstOrDefault(item => string.Equals(item.PillId, pillId, StringComparison.Ordinal));
        if (target is null)
        {
            throw V10Guard.NotFound("haven-context.target_not_found", "F-TRUST",
                "The contextual target pill does not exist.");
        }

        var (scope, state) = await AccessAsync(target, ctx, ct).ConfigureAwait(false);
        var operations = SelectedOperationLabels(current);
        return new HavenContextTargetDetails(
            current.ContextId,
            target.PillId,
            target.Kind,
            target.ItemId,
            target.Title,
            state == "denied" ? null : target.CapturedSource,
            target.CapturedRevision,
            scope,
            state,
            GrantsSourceAccess: false,
            target.Stale,
            target.NeedsFreshTarget,
            target.StaleExplanation,
            operations,
            DateTimeOffset.UtcNow);
    }

    public async Task<HavenBrowserContextView> RemoveTargetAsync(string contextId, string pillId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(pillId, nameof(pillId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var removed = current.Targets.RemoveAll(item =>
                string.Equals(item.PillId, pillId, StringComparison.Ordinal));
            if (removed == 0)
            {
                throw V10Guard.NotFound("haven-context.target_not_found", "F-TRUST",
                    "The contextual target pill does not exist.");
            }

            current.FreshTargetRequested = current.Targets.Any(item => item.NeedsFreshTarget);
            current.StaleMessage = current.Targets.Any(item => item.Stale)
                ? "One or more context targets are stale; choose a fresh target. Your instruction is preserved."
                : null;
            current.Message = "Context pill removed without opening its details or changing the instruction.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.target_removed", ctx, updated, pillId, ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> SelectOperationsAsync(string contextId, bool readPage,
        bool controlCurrentTab, bool operateSelectedTabs, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            current.ReadPage = readPage;
            current.ControlCurrentTab = controlCurrentTab;
            current.OperateSelectedTabs = operateSelectedTabs;
            current.Message = "Browser operation choices updated separately: page reading, current-tab control and selected-tab operation remain distinct.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.operations_selected", ctx, updated,
            $"read={readPage};current={controlCurrentTab};selected={operateSelectedTabs}", ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> InvalidateTargetAsync(string contextId, string pillId,
        string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(pillId, nameof(pillId));
        V10Guard.Required(reason, nameof(reason));
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var target = current.Targets.FirstOrDefault(item =>
                string.Equals(item.PillId, pillId, StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("haven-context.target_not_found", "F-TRUST",
                    "The contextual target pill does not exist.");
            target.Stale = true;
            target.NeedsFreshTarget = true;
            target.StaleExplanation =
                $"Navigation invalidated {target.Kind} target '{target.Title}' ({reason.Trim()}); choose a fresh target. Your instruction is preserved.";
            current.FreshTargetRequested = true;
            current.StaleMessage = "A context target is stale after navigation; choose a fresh target. Your instruction is preserved.";
            current.Message = "Target marked stale; the draft instruction was preserved and a fresh target is requested.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.target_stale", ctx, updated, pillId, ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> RefreshTargetAsync(string contextId, string pillId,
        HavenContextTargetInput replacement, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(pillId, nameof(pillId));
        V10Guard.NotNull(replacement, nameof(replacement));
        V10Guard.Required(replacement.ItemId, nameof(replacement.ItemId));
        V10Guard.Required(replacement.Title, nameof(replacement.Title));
        var kind = NormalizeKind(replacement.Kind);
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            var index = current.Targets.FindIndex(item =>
                string.Equals(item.PillId, pillId, StringComparison.Ordinal));
            if (index < 0)
            {
                throw V10Guard.NotFound("haven-context.target_not_found", "F-TRUST",
                    "The contextual target pill does not exist.");
            }

            current.Targets[index] = new StoredTarget
            {
                PillId = kind + ":" + replacement.ItemId.Trim(),
                Kind = kind,
                ItemId = replacement.ItemId.Trim(),
                Title = replacement.Title.Trim(),
                Resource = replacement.Resource,
                CapturedRevision = string.IsNullOrWhiteSpace(replacement.CapturedRevision)
                    ? "captured-r1"
                    : replacement.CapturedRevision.Trim(),
                CapturedSource = replacement.CapturedSource ??
                    $"Captured source for {kind} '{replacement.Title.Trim()}'.",
                Stale = false,
                NeedsFreshTarget = false,
                StaleExplanation = null
            };
            current.FreshTargetRequested = current.Targets.Any(item => item.NeedsFreshTarget);
            current.StaleMessage = current.Targets.Any(item => item.Stale)
                ? "One or more context targets are stale; choose a fresh target. Your instruction is preserved."
                : null;
            current.Message = "Fresh context target selected; the user's instruction is preserved.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.target_refreshed", ctx, updated, pillId, ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> AddTargetAsync(string contextId, HavenContextTargetInput target,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (target is null || string.IsNullOrWhiteSpace(target.ItemId) ||
            string.IsNullOrWhiteSpace(target.Title))
        {
            throw V10Guard.Validation("haven-context.target_invalid", "F-TRUST",
                "An explicit context target requires its kind, item identity and title.");
        }

        var kind = NormalizeKind(target.Kind);
        var itemId = target.ItemId.Trim();
        var pillId = kind + ":" + itemId;
        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            if (current.Targets.Any(item => string.Equals(item.PillId, pillId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("haven-context.target_exists", "F-TRUST",
                    "A contextual target pill with this identity already exists.", ctx.TraceId);
            }

            current.Targets.Add(new StoredTarget
            {
                PillId = pillId,
                Kind = kind,
                ItemId = itemId,
                Title = target.Title.Trim(),
                Resource = target.Resource,
                CapturedRevision = string.IsNullOrWhiteSpace(target.CapturedRevision)
                    ? "captured-r1"
                    : target.CapturedRevision.Trim(),
                CapturedSource = target.CapturedSource ??
                    $"Captured source for {kind} '{target.Title.Trim()}'.",
                Stale = false,
                NeedsFreshTarget = false,
                StaleExplanation = null
            });
            current.FreshTargetRequested = current.Targets.Any(item => item.NeedsFreshTarget);
            current.StaleMessage = current.Targets.Any(item => item.Stale)
                ? "One or more context targets are stale; choose a fresh target. Your instruction is preserved."
                : null;
            current.Message =
                $"Added explicit {kind} context pill '{target.Title.Trim()}' ({pillId}); the shared composer retains its draft instruction and existing context targets, while source access remains permission-checked.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.target_added", ctx, updated, pillId, ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> UpdateDraftInstructionAsync(string contextId,
        string draftInstruction, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (draftInstruction is null)
        {
            throw V10Guard.Validation("haven-context.draft_instruction_invalid", "F-TRUST",
                "A draft instruction update requires the typed shared-composer text.");
        }

        var updated = await MutateOwnedAsync(contextId, ctx, current =>
        {
            current.DraftInstruction = draftInstruction;
            current.Message =
                "Shared-composer draft instruction updated; existing context pills, captured source and scope, fresh-target state and separate operation choices remain intact.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_context.draft_instruction_updated", ctx, updated,
            updated.ContextId, ct).ConfigureAwait(false);
        return await ToViewAsync(updated, ctx, ct).ConfigureAwait(false);
    }

    private static string NormalizeKind(string? kind)
    {
        var match = TargetKinds.FirstOrDefault(item =>
            string.Equals(item, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("haven-context.target_kind_invalid", "F-TRUST",
                "A browser-context target must be a selected tab, Group, workspace or artifact.");
        }

        return match;
    }

    private static string NormalizePermission(string? permission)
    {
        var match = PermissionLevels.FirstOrDefault(item =>
            string.Equals(item, permission?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("haven-context.permission_level_invalid", "F-TRUST",
                "Permission level must be ask, read-only or allow-actions.");
        }

        return match;
    }

    private static string IconFor(string kind) => kind switch
    {
        "tab" => "browser-tab",
        "group" => "group",
        "workspace" => "workspace",
        "artifact" => "artifact",
        _ => "browser"
    };

    private async Task<(string Scope, string State)> AccessAsync(StoredTarget target, RequestContext ctx,
        CancellationToken ct)
    {
        if (target.Resource is null || string.IsNullOrWhiteSpace(target.Resource.ResourceId))
        {
            return ("target-only", "available");
        }

        var reference = target.Resource.WithoutRevision();
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                reference, ctx.Scope, ["read"], EffectClass.LocalRead),
            ctx, ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            return ("denied", "denied");
        }

        var resolved = await _resources.ResolveAsync(reference, ctx, ct).ConfigureAwait(false);
        return resolved.Availability switch
        {
            ResourceAvailability.Available => ("available", "available"),
            ResourceAvailability.Denied => ("denied", "denied"),
            ResourceAvailability.Stale => ("stale", "stale"),
            _ => ("missing", "missing")
        };
    }

    private static IReadOnlyList<string> SelectedOperationLabels(StoredContext current)
    {
        var labels = new List<string>();
        if (current.ReadPage) labels.Add("Read the page");
        if (current.ControlCurrentTab) labels.Add("Control the current tab");
        if (current.OperateSelectedTabs) labels.Add("Operate selected tabs");
        return labels;
    }

    private static IReadOnlyList<HavenBrowserOperationChoice> OperationChoices(StoredContext current) =>
    [
        new HavenBrowserOperationChoice("read-page", "Read the page", current.ReadPage,
            "Read the visible page content as captured context."),
        new HavenBrowserOperationChoice("control-current-tab", "Control the current tab", current.ControlCurrentTab,
            "Allow the request to control only the active browser tab."),
        new HavenBrowserOperationChoice("operate-selected-tabs", "Operate selected tabs", current.OperateSelectedTabs,
            "Allow operations across the explicitly selected tabs only.")
    ];

    private async Task<HavenBrowserContextView> ToViewAsync(StoredContext current, RequestContext ctx,
        CancellationToken ct)
    {
        var pills = new List<HavenBrowserContextPill>();
        foreach (var target in current.Targets)
        {
            var (scope, state) = await AccessAsync(target, ctx, ct).ConfigureAwait(false);
            pills.Add(new HavenBrowserContextPill(
                target.PillId,
                target.Kind,
                target.ItemId,
                target.Title,
                IconFor(target.Kind),
                IconBeforeTitle: true,
                Rounded: true,
                ItemIdentity: target.Kind + ":" + target.ItemId,
                RemoveAction: new AssumptionActionView("remove-context", "Remove", "x", true, true),
                OpenDetailsAction: new AssumptionActionView("open-context-details", "Details", "info", true, false),
                RemovalDistinctFromDetails: true,
                target.Stale,
                target.NeedsFreshTarget,
                target.StaleExplanation,
                target.CapturedRevision,
                state == "denied" ? null : target.CapturedSource,
                scope,
                state,
                GrantsSourceAccess: false,
                current.At));
        }

        var choices = OperationChoices(current);
        var controls = new[]
        {
            new HavenComposerControl("plus", "Plus", "button", "leading"),
            new HavenComposerControl("Aa", "Aa", "toggle", "leading"),
            new HavenComposerControl("emoji", "Emoji", "button", "leading"),
            new HavenComposerControl("permission-level", "Permission level", "select", "trailing"),
            new HavenComposerControl("action-stack", "Action stack", "stack", "trailing")
        };
        return new HavenBrowserContextView(
            current.ContextId,
            current.PrincipalId,
            current.ConversationId,
            current.DraftId,
            current.DraftInstruction,
            current.Entry,
            "shared-canonical-composer",
            "same-as-spaces",
            controls,
            current.PermissionLevel,
            "s4.B.a.i.3.a:contextual",
            pills,
            choices,
            current.ReadPage,
            current.ControlCurrentTab,
            current.OperateSelectedTabs,
            current.FreshTargetRequested,
            InstructionPreserved: true,
            current.StaleMessage,
            current.Message,
            current.At);
    }

    private async Task<StoredContext> ReadOwnedAsync(string contextId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Contexts.TryGetValue(contextId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null ||
            !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("haven-context.not_found", "F-TRUST",
                "The Haven browser context does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredContext> MutateOwnedAsync(string contextId, RequestContext ctx,
        Func<StoredContext, StoredContext> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Contexts.TryGetValue(contextId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("haven-context.not_found", "F-TRUST",
                        "The Haven browser context does not exist for this principal.");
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

    private async Task AuditAsync(string action, RequestContext ctx, StoredContext current, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(current.ContextId, current.PrincipalId, "context.browser"),
                current.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class HavenBrowserContextStore
    {
        public Dictionary<string, StoredContext> Contexts { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredContext
    {
        public string ContextId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string DraftId { get; set; } = string.Empty;
        public string DraftInstruction { get; set; } = string.Empty;
        public string Entry { get; set; } = "haven-contextual-agent";
        public string PermissionLevel { get; set; } = "ask";
        public bool ReadPage { get; set; } = true;
        public bool ControlCurrentTab { get; set; }
        public bool OperateSelectedTabs { get; set; }
        public List<StoredTarget> Targets { get; set; } = [];
        public bool FreshTargetRequested { get; set; }
        public string? StaleMessage { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredTarget
    {
        public string PillId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public ResourceRef? Resource { get; set; }
        public string CapturedRevision { get; set; } = "captured-r1";
        public string CapturedSource { get; set; } = string.Empty;
        public bool Stale { get; set; }
        public bool NeedsFreshTarget { get; set; }
        public string? StaleExplanation { get; set; }
    }
}
