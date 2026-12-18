using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Interface;

/// <summary>Shared 9UI semantic token and theme engine. User-authored content styles remain document-owned.</summary>
public sealed class ThemeEngine : IThemeEngine
{
    private readonly JsonState<ThemeState> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ThemeEngine(string rootDirectory)
    {
        _state = new JsonState<ThemeState>(rootDirectory, "interface.themes");
    }

    public async Task<ThemeDefinition> DefineThemeAsync(ThemeDefinition definition, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(definition, nameof(definition));
        V10Guard.Required(definition.ThemeId, nameof(definition.ThemeId));
        V10Guard.Required(definition.Name, nameof(definition.Name));
        if (definition.TokenBindings.Count == 0)
        {
            throw V10Guard.Validation("interface.theme_tokens_required", "F-IFACE", "A theme must define semantic token bindings.");
        }

        if (definition.TokenBindings.Keys.Any(key => !key.StartsWith("color.") && !key.StartsWith("typography.") && !key.StartsWith("spacing.") && !key.StartsWith("radius.") && !key.StartsWith("elevation.") && !key.StartsWith("motion.") && !key.StartsWith("focus.") && !key.StartsWith("density.")))
        {
            throw V10Guard.Validation("interface.token_namespace_invalid", "F-IFACE", "Theme tokens must use the published semantic namespaces.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.Themes[definition.ThemeId] = definition;
                return definition;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ThemeDefinition>> ListThemesAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Themes.Values.OrderBy(item => item.ThemeId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TokenSet> ResolveAsync(string themeId, Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(themeId, nameof(themeId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var selection = SelectionFor(state, scope);
                var effectiveId = selection?.ThemeId ?? themeId;
                if (!state.Themes.TryGetValue(effectiveId, out var theme))
                {
                    if (!state.Themes.TryGetValue(themeId, out theme))
                    {
                        throw V10Guard.NotFound("interface.theme_not_found", "F-IFACE", "The requested theme is not defined.");
                    }

                    effectiveId = themeId;
                }

                var tokens = new Dictionary<string, string>(theme.TokenBindings, StringComparer.Ordinal);
                if (selection?.Overrides is not null)
                {
                    foreach (var pair in selection.Overrides)
                    {
                        if (tokens.ContainsKey(pair.Key))
                        {
                            tokens[pair.Key] = pair.Value;
                        }
                    }
                }

                return new TokenSet(effectiveId, theme.Variant, tokens, $"{scope.WorkspaceId}|{scope.PrincipalId}");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThemeReceipt> ApplyAsync(ThemeSelection selection, Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(selection, nameof(selection));
        V10Guard.Required(selection.ThemeId, nameof(selection.ThemeId));
        if (selection.ScopeKind is not ("global" or "window" or "embedded-surface"))
        {
            throw V10Guard.Validation("interface.theme_scope_invalid", "F-IFACE", "A theme scope must be global, window or embedded-surface.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Themes.TryGetValue(selection.ThemeId, out var theme))
                {
                    throw V10Guard.NotFound("interface.theme_not_found", "F-IFACE", "The requested theme is not defined.");
                }

                var previous = SelectionFor(state, scope);
                var previousTokens = previous is not null && state.Themes.TryGetValue(previous.ThemeId, out var previousTheme)
                    ? previousTheme.TokenBindings
                    : new Dictionary<string, string>();
                state.Selections[SelectionKey(selection.ScopeKind, scope)] = selection with
                {
                    InheritedFrom = selection.ScopeKind == "window" && selection.InheritedFrom is null ? "global" : selection.InheritedFrom
                };
                var changed = theme.TokenBindings
                    .Where(pair => !previousTokens.TryGetValue(pair.Key, out var oldValue) || oldValue != pair.Value)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                return new ThemeReceipt(selection.ThemeId, selection.ScopeKind, DateTimeOffset.UtcNow, changed);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThemeReceipt> ResetScopeAsync(string scopeKind, Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeKind, nameof(scopeKind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var key = SelectionKey(scopeKind, scope);
                var removed = state.Selections.Remove(key, out var previous);
                var inherited = removed ? SelectionFor(state, scope)?.ThemeId ?? "global-default" : "unchanged";
                var tokens = removed && previous is not null && state.Themes.TryGetValue(previous.ThemeId, out var theme)
                    ? theme.TokenBindings.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                    : new Dictionary<string, string>();
                return new ThemeReceipt(inherited, scopeKind, DateTimeOffset.UtcNow, tokens);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ThemeSelection?> GetSelectionAsync(string scopeKind, Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeKind, nameof(scopeKind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Selections.TryGetValue(SelectionKey(scopeKind, scope), out var found) ? found : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string SelectionKey(string scopeKind, Scope scope) => $"{scope.WorkspaceId}|{scope.PrincipalId}|{scopeKind}";

    private static ThemeSelection? SelectionFor(ThemeState state, Scope scope)
    {
        foreach (var kind in new[] { "window", "global", "embedded-surface" })
        {
            if (state.Selections.TryGetValue(SelectionKey(kind, scope), out var selection))
            {
                return selection;
            }
        }

        return null;
    }

    private sealed class ThemeState
    {
        public Dictionary<string, ThemeDefinition> Themes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ThemeSelection> Selections { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>One registered handler per command; toolbar, menu, shortcut, AI and automation all resolve here.</summary>
public sealed class CommandRegistry : ICommandRegistry
{
    private readonly JsonState<CommandState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CommandRegistration> _registrations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ICommandHandler> _handlers = new(StringComparer.Ordinal);

    public CommandRegistry(string rootDirectory, IPermissionAuthority permissions, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<CommandState>(rootDirectory, "interface.commands");
        _permissions = permissions;
        _operations = operations;
        _audit = audit;
    }

    public async Task<CommandDescriptor> RegisterAsync(CommandRegistration registration, ICommandHandler handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(registration, nameof(registration));
        V10Guard.NotNull(handler, nameof(handler));
        V10Guard.Required(registration.CommandId, nameof(registration.CommandId));
        V10Guard.Required(registration.OwningOwner, nameof(registration.OwningOwner));
        V10Guard.Required(registration.RequiredCapability, nameof(registration.RequiredCapability));
        V10Guard.Required(registration.RequiredScope, nameof(registration.RequiredScope));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_registrations.ContainsKey(registration.CommandId))
            {
                throw V10Guard.Conflict("interface.command_duplicate", "F-IFACE", $"Command '{registration.CommandId}' is already registered with another handler.", ctx.TraceId);
            }

            _registrations[registration.CommandId] = registration;
            _handlers[registration.CommandId] = handler;
            var descriptor = await DescriptorAsync(registration, null, ctx, ct).ConfigureAwait(false);
            await _audit.AppendAsync(
                new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "command.registered", new ResourceRef(registration.CommandId, registration.OwningOwner, "command"), registration.OwningOwner, ctx.Scope, "allowed", null, null, new Dictionary<string, string>()),
                ctx,
                ct).ConfigureAwait(false);
            return descriptor;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CommandDescriptor>> QueryAsync(CommandContext context, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(context, nameof(context));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = new List<CommandDescriptor>();
            foreach (var registration in _registrations.Values.OrderBy(item => item.CommandId, StringComparer.Ordinal))
            {
                result.Add(await DescriptorAsync(registration, context, ctx, ct).ConfigureAwait(false));
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommandInvocationReceipt> InvokeAsync(string commandId, CommandContext context, string argsJson, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commandId, nameof(commandId));
        V10Guard.NotNull(context, nameof(context));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_registrations.TryGetValue(commandId, out var registration) || !_handlers.TryGetValue(commandId, out var handler))
            {
                throw V10Guard.NotFound("interface.command_not_found", "F-IFACE", "The command is not registered.");
            }

            var descriptor = await DescriptorAsync(registration, context, ctx, ct).ConfigureAwait(false);
            if (!descriptor.Available)
            {
                throw V10Guard.Denied("interface.command_unavailable", "F-IFACE", "The command is unavailable in this context.", ctx.TraceId);
            }

            var target = context.Target ?? new ResourceRef(context.SurfaceId, "surface", "surface");
            var operation = new OperationEnvelope(
                $"op-{Guid.NewGuid():N}",
                ctx.Principal,
                "command.invoke",
                V10Contract.Version,
                target,
                target.Revision,
                ctx.Scope,
                EffectClass.LocalWrite,
                $"command|{commandId}|{Guid.NewGuid():N}",
                context.ApprovalRef,
                argsJson,
                registration.CommandId,
                registration.RequiresReview ? RiskClass.High : RiskClass.Low,
                ctx.SessionId);
            var dispatch = await _operations.ExecuteAsync(
                operation,
                argsJson,
                new CommandOperationHandler(handler, descriptor, context, argsJson),
                ctx,
                ct).ConfigureAwait(false);
            return new CommandInvocationReceipt($"command-{Guid.NewGuid():N}", commandId, dispatch, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BindingReceipt> RebindAsync(string workspaceId, string commandId, IReadOnlyList<string> bindings, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        V10Guard.Required(commandId, nameof(commandId));
        V10Guard.NotNull(bindings, nameof(bindings));
        if (bindings.Count == 0)
        {
            throw V10Guard.Validation("interface.binding_empty", "F-IFACE", "A command must retain at least one binding or an explicit unbound state.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_registrations.ContainsKey(commandId))
            {
                throw V10Guard.NotFound("interface.command_not_found", "F-IFACE", "The command is not registered.");
            }

            var conflicts = new List<string>();
            foreach (var registration in _registrations.Values)
            {
                if (registration.CommandId == commandId)
                {
                    continue;
                }

                var existing = await EffectiveBindingsAsync(workspaceId, registration, ct).ConfigureAwait(false);
                conflicts.AddRange(bindings.Where(binding => existing.Contains(binding, StringComparer.OrdinalIgnoreCase)).Select(binding => $"{binding}:{registration.CommandId}"));
            }

            if (conflicts.Count > 0)
            {
                return new BindingReceipt(false, commandId, await EffectiveBindingsAsync(workspaceId, _registrations[commandId], ct).ConfigureAwait(false), conflicts, DateTimeOffset.UtcNow);
            }

            await _state.MutateAsync(state =>
            {
                state.Overrides[$"{workspaceId}|{commandId}"] = bindings.ToArray();
                return true;
            }, ct).ConfigureAwait(false);
            return new BindingReceipt(true, commandId, bindings.ToArray(), [], DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<BindingReceipt>> GetBindingsAsync(string workspaceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = new List<BindingReceipt>();
            foreach (var registration in _registrations.Values.OrderBy(item => item.CommandId, StringComparer.Ordinal))
            {
                result.Add(new BindingReceipt(true, registration.CommandId, await EffectiveBindingsAsync(workspaceId, registration, ct).ConfigureAwait(false), [], DateTimeOffset.UtcNow));
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CommandDescriptor> DescriptorAsync(CommandRegistration registration, CommandContext? context, RequestContext ctx, CancellationToken ct)
    {
        var did = context ?? new CommandContext("unavailable", ctx.Principal, ctx.Scope);
        var target = did.Target ?? new ResourceRef(did.SurfaceId, "surface", "surface");
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                "command.invoke",
                V10Contract.Version,
                target,
                ctx.Scope,
                [registration.RequiredScope],
                EffectClass.LocalWrite,
                Risk: registration.RequiresReview ? RiskClass.High : RiskClass.Low),
            ctx,
            ct).ConfigureAwait(false);
        var available = decision.Kind == PolicyDecisionKind.Allow;
        var reason = available ? null : decision.ReasonCode;
        var bindings = await EffectiveBindingsAsync(ctx.Scope.WorkspaceId, registration, ct).ConfigureAwait(false);
        return new CommandDescriptor(registration.CommandId, registration.Title, registration.OwningOwner, available, reason, bindings, registration.Context, registration.RequiresReview);
    }

    private async Task<IReadOnlyList<string>> EffectiveBindingsAsync(string workspaceId, CommandRegistration registration, CancellationToken ct)
    {
        var key = $"{workspaceId}|{registration.CommandId}";
        var overrideBindings = await _state.ReadAsync(state => state.Overrides.TryGetValue(key, out var found) ? found : null, ct).ConfigureAwait(false);
        return overrideBindings ?? registration.DefaultBindings.ToArray();
    }

    private sealed class CommandOperationHandler : IOperationHandler
    {
        private readonly ICommandHandler _handler;
        private readonly CommandDescriptor _descriptor;
        private readonly CommandContext _context;
        private readonly string _argsJson;

        public CommandOperationHandler(ICommandHandler handler, CommandDescriptor descriptor, CommandContext context, string argsJson)
        {
            _handler = handler;
            _descriptor = descriptor;
            _context = context;
            _argsJson = argsJson;
        }

        public Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct) =>
            _handler.ExecuteAsync(_descriptor, _context, input ?? _argsJson, ctx, ct);
    }

    private sealed class CommandState
    {
        public Dictionary<string, string[]> Overrides { get; set; } = new(StringComparer.Ordinal);
    }
}
