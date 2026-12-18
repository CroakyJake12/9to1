using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Versioned PF-03 ownership catalogue with one declared owner and provider per capability.</summary>
public sealed class RuntimeOwnershipRegistry : IRuntimeOwnershipRegistry
{
    private readonly JsonState<OwnershipState> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RuntimeOwnershipRegistry(string rootDirectory)
    {
        _state = new JsonState<OwnershipState>(rootDirectory, "platform.ownership");
    }

    public async Task<OwnershipRegistrationReceipt> RegisterAsync(CapabilityDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.Required(descriptor.CapabilityId, nameof(descriptor.CapabilityId));
        V10Guard.Required(descriptor.Owner, nameof(descriptor.Owner));
        V10Guard.Required(descriptor.Provider, nameof(descriptor.Provider));
        _ = SemVer.Parse(descriptor.Version);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Capabilities.TryGetValue(descriptor.CapabilityId, out var existing) &&
                    !string.Equals(existing.Owner, descriptor.Owner, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("platform.capability_duplicate_owner", "F-PLAT", $"Capability '{descriptor.CapabilityId}' already declares owner '{existing.Owner}'.", ctx.TraceId);
                }

                state.Capabilities[descriptor.CapabilityId] = descriptor;
                return true;
            }, ct).ConfigureAwait(false);
            return new OwnershipRegistrationReceipt(descriptor.CapabilityId, descriptor.Owner, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CapabilityDescriptor?> GetAsync(string capabilityId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(capabilityId, nameof(capabilityId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Capabilities.TryGetValue(capabilityId, out var found) ? found : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CapabilityDescriptor>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Capabilities.Values.OrderBy(item => item.CapabilityId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OwnershipValidationResult> ValidateAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var issues = new List<string>();
                var duplicateOwners = state.Capabilities.Values
                    .GroupBy(item => item.Owner, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key)
                    .ToArray();
                foreach (var descriptor in state.Capabilities.Values)
                {
                    if (string.IsNullOrWhiteSpace(descriptor.Owner) || string.IsNullOrWhiteSpace(descriptor.Provider))
                    {
                        issues.Add($"{descriptor.CapabilityId}: owner/provider missing");
                    }

                    if (!SemVer.TryParse(descriptor.Version, out _))
                    {
                        issues.Add($"{descriptor.CapabilityId}: contract version is not SemVer");
                    }

                    if (descriptor.EntryPoints.Count == 0)
                    {
                        issues.Add($"{descriptor.CapabilityId}: no registered entry point");
                    }

                    if (descriptor.Effects.Count == 0)
                    {
                        issues.Add($"{descriptor.CapabilityId}: no declared effect class");
                    }

                    if (descriptor.RequiredScopes.Count == 0)
                    {
                        issues.Add($"{descriptor.CapabilityId}: no required scope");
                    }

                    if (descriptor.PlatformMatrix.Count == 0 || descriptor.BackendMatrix.Count == 0)
                    {
                        issues.Add($"{descriptor.CapabilityId}: platform/backend matrix incomplete");
                    }
                }

                foreach (var capability in state.Capabilities.Values.Select(item => item.Owner).Where(id => id.StartsWith("CAP-", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal))
                {
                    issues.Add($"ownership owner '{capability}' uses a capability identifier as an owner");
                }

                return new OwnershipValidationResult(issues.Count == 0, issues, duplicateOwners);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class OwnershipState
    {
        public Dictionary<string, CapabilityDescriptor> Capabilities { get; set; } = new(StringComparer.Ordinal);
    }
}
