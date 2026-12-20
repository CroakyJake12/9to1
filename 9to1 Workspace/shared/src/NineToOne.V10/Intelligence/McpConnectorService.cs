using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>External App Connector MCP server management. Server records are
/// MIP transport configurations separate from model providers. Add server
/// creates configuration without starting processes or network connections;
/// the configuration form references credentials without plaintext. Saving
/// changed configuration stops the connection until re-established.
/// Connection states follow transport/discovery results, failed/stopped
/// servers never present tools ready, reconnect revalidates identity and
/// schemas without replaying side effects, and capability snapshots retain
/// stable server-qualified MIP identities without granting access.</summary>
public sealed class McpConnectorService : IMcpConnectorService
{
    private static readonly string[] Roles = ["client", "server"];
    private static readonly string[] RoleLabels = ["Client", "Server"];
    private static readonly string[] Transports = ["stdio", "streamable-http", "sse"];
    private static readonly string[] TrustStates = ["trusted", "pending", "untrusted"];
    private static readonly string[] CapabilityTypes = ["tool", "resource", "prompt"];
    private static readonly string[] CapabilityTypeLabels = ["Tool", "Resource", "Prompt"];
    private static readonly string[] VisibleConnectionStates =
        ["Connecting", "Ready", "Degraded", "Reconnecting", "Failed", "Stopped"];
    private static readonly string[] ConnectionButtonLabels =
        ["Connect", "Reconnect and revalidate", "Stop connection"];

    private readonly JsonState<McpConnectorStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public McpConnectorService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<McpConnectorStore>(rootDirectory, "intel.mcp-connectors");
        _audit = audit;
    }

    public async Task<McpServerView> AddServerAsync(McpServerRegisterRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var normalized = ValidateConfiguration(request, requireServerId: true);
        StoredServer? stored = null;
        var updated = await MutateWorkspaceAsync(ctx, workspace =>
        {
            if (workspace.Servers.ContainsKey(normalized.ServerId))
            {
                throw V10Guard.Conflict("mcp-connector.exists", "F-INTEL",
                    "An MCP server configuration with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredServer
            {
                ServerId = normalized.ServerId,
                PrincipalId = ctx.Principal.PrincipalId,
                Name = normalized.Name,
                Role = normalized.Role,
                Transport = normalized.Transport,
                Endpoint = normalized.Endpoint,
                ProcessCommand = normalized.ProcessCommand,
                CredentialReference = normalized.CredentialReference,
                Owner = normalized.Owner,
                AuthorisedScopes = normalized.AuthorisedScopes,
                Trust = normalized.Trust,
                ConfigSaved = false,
                ConnectionState = "Stopped",
                Message =
                    $"Added server configuration {normalized.Name} ({normalized.ServerId}) as a MIP transport configuration separate from model provider records, without starting a process or network connection; save the configuration before Connect, Reconnect and revalidate, or Stop connection are presented.",
                At = DateTimeOffset.UtcNow
            };
            workspace.Servers[stored.ServerId] = stored;
            return workspace;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.server_added", ctx, stored!, stored!.ServerId, ct).ConfigureAwait(false);
        return ToView(stored!);
    }

    public async Task<McpServerListView> ListServersAsync(string? search, string? connectionState,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var stateFilter = NormalizeConnectionStateFilter(connectionState);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        var owned = workspace.Servers.Values.OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(server => server.ServerId, StringComparer.Ordinal).ToArray();
        var filtered = owned
            .Where(server => stateFilter is null || string.Equals(server.ConnectionState, stateFilter, StringComparison.Ordinal))
            .Where(server => text is null || Matches(server, text))
            .ToArray();
        var views = filtered.Select(ToView).ToArray();
        var message = text is null && stateFilter is null
            ? $"External App Connector server registry shows all {views.Length} MIP transport configuration(s) separate from model provider records."
            : $"External App Connector server registry narrowed to {views.Length} of {owned.Length} server configuration(s) by search '{text ?? "(none)"}' and connection state '{stateFilter ?? "(all)"}'; records and lifecycle were not changed.";
        return new(
            ctx.Principal.PrincipalId,
            views,
            owned.Length,
            views.Length,
            text,
            stateFilter,
            Layout.AddServerButtonLabel,
            Layout.AddServerButtonIcon,
            Layout.AddServerButtonPosition,
            Layout.AddServerButtonPersistent,
            Layout.ExternalConnectorsIcon,
            Layout.ExternalConnectorsPosition,
            Layout.LifecycleOnlyInConnectorDetail,
            Layout,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<McpServerView> OpenServerAsync(string serverId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        return ToView(await ReadOwnedServerAsync(serverId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<McpServerView> UpdateConfigurationAsync(string serverId, McpServerRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        var normalized = ValidateConfiguration(request, requireServerId: true);
        if (!string.Equals(normalized.ServerId, serverId.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("mcp-connector.config_invalid", "F-INTEL",
                "Editing a server configuration cannot change its server identity.");
        }

        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            var previous = server.ConnectionState;
            server.Name = normalized.Name;
            server.Role = normalized.Role;
            server.Transport = normalized.Transport;
            server.Endpoint = normalized.Endpoint;
            server.ProcessCommand = normalized.ProcessCommand;
            server.CredentialReference = normalized.CredentialReference;
            server.Owner = normalized.Owner;
            server.AuthorisedScopes = normalized.AuthorisedScopes;
            server.Trust = normalized.Trust;
            server.ConfigSaved = false;
            server.ConnectionFailureReason = null;
            server.ConnectionState = "Stopped";
            foreach (var capability in server.Capabilities)
            {
                capability.Ready = false;
            }

            if (previous != "Stopped")
            {
                server.ConnectionEvents.Add(NewEvent(server.ServerId, previous, "Stopped", null,
                    "Configuration changed; connection stopped until the configuration is saved."));
            }

            server.Message =
                $"Updated configuration for server {server.Name} ({server.ServerId}); connection is Stopped and the Connection card shows the save instruction instead of buttons. Capability snapshot entries are not ready until the configuration is saved and the connection is re-established.";
            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.configuration_updated", ctx, updated, updated.ServerId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<McpServerView> SaveConfigurationAsync(string serverId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            server.ConfigSaved = true;
            server.ConnectionState = "Stopped";
            server.ConnectionFailureReason = null;
            foreach (var capability in server.Capabilities)
            {
                capability.Ready = false;
            }

            server.Message =
                $"Saved configuration for server {server.Name} ({server.ServerId}); connection remains Stopped until it is explicitly re-established with Connect or Reconnect and revalidate. Credentials are referenced from credential storage and no plaintext secret is displayed.";
            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.configuration_saved", ctx, updated, updated.ServerId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<McpServerView> ConnectAsync(string serverId, McpTransportResult result,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        if (result is null)
        {
            throw V10Guard.Validation("mcp-connector.connection_invalid", "F-INTEL",
                "A connection attempt requires its transport and discovery result.");
        }

        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            if (!server.ConfigSaved)
            {
                throw V10Guard.Conflict("mcp-connector.config_unsaved", "F-INTEL",
                    "Save the server configuration before connecting; the Connection card currently shows only the save instruction.", ctx.TraceId);
            }

            if (server.ConnectionState is "Ready" or "Degraded")
            {
                throw V10Guard.Conflict("mcp-connector.already_connected", "F-INTEL",
                    "The server is already connected; use Reconnect and revalidate to check identity and schemas again.", ctx.TraceId);
            }

            var previous = server.ConnectionState;
            var capabilities = ValidateConnectedResult(result, server);
            var finalState = !result.Connected ? "Failed" : result.Degraded ? "Degraded" : "Ready";
            var failure = !result.Connected
                ? result.FailureReason!.Trim()
                : null;
            server.ConnectionEvents.Add(NewEvent(server.ServerId, "Connecting", finalState, failure,
                result.Connected
                    ? result.Degraded
                        ? "Transport connected in a degraded state; discovery results are recorded."
                        : "Transport and capability discovery succeeded."
                    : "Transport or discovery failed."));
            server.ConnectionState = finalState;
            server.ConnectionFailureReason = failure;
            if (!result.Connected)
            {
                foreach (var capability in server.Capabilities)
                {
                    capability.Ready = false;
                }

                server.Message =
                    $"Connection failed: {failure}; the server cannot present its tools as ready and its previous capability snapshot remains unavailable.";
            }
            else
            {
                server.SnapshotRevision++;
                server.NegotiatedProtocol = result.Protocol!.Trim();
                server.Capabilities = capabilities!;
                server.Message = result.Degraded
                    ? $"Connection is Degraded after transport/discovery results; capability snapshot revision {server.SnapshotRevision} uses negotiated protocol {server.NegotiatedProtocol} and follows the actual degraded result."
                    : $"Connection is Ready from actual transport and discovery results; capability snapshot revision {server.SnapshotRevision} uses negotiated protocol {server.NegotiatedProtocol}.";
            }

            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.connected", ctx, updated,
            $"{updated.ConnectionState}:{updated.SnapshotRevision}", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<McpServerView> ReconnectAsync(string serverId, McpTransportResult result,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        if (result is null)
        {
            throw V10Guard.Validation("mcp-connector.connection_invalid", "F-INTEL",
                "A reconnect attempt requires its identity, schema and transport result.");
        }

        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            if (!server.ConfigSaved)
            {
                throw V10Guard.Conflict("mcp-connector.config_unsaved", "F-INTEL",
                    "Save the server configuration before reconnecting and revalidating.", ctx.TraceId);
            }

            var previous = server.ConnectionState;
            if (!result.IdentityMatches || !result.SchemasMatch)
            {
                var reason = !result.IdentityMatches
                    ? string.IsNullOrWhiteSpace(result.FailureReason)
                        ? "Server identity did not match the configured server."
                        : result.FailureReason.Trim()
                    : string.IsNullOrWhiteSpace(result.FailureReason)
                        ? "Server schemas did not match the negotiated capability schemas."
                        : result.FailureReason.Trim();
                server.ConnectionState = "Failed";
                server.ConnectionFailureReason = reason;
                foreach (var capability in server.Capabilities)
                {
                    capability.Ready = false;
                }

                server.ConnectionEvents.Add(NewEvent(server.ServerId, "Reconnecting", "Failed", reason,
                    "Identity/schema revalidation failed; availability was not restored and no completed side effects were replayed."));
                server.Message =
                    $"Reconnect failed: {reason}; server identity and schemas were not revalidated, availability did not return, and no completed side effects were replayed.";
                server.At = DateTimeOffset.UtcNow;
                return server;
            }

            var capabilities = ValidateConnectedResult(result, server);
            var finalState = !result.Connected ? "Failed" : result.Degraded ? "Degraded" : "Ready";
            var failure = !result.Connected ? result.FailureReason!.Trim() : null;
            server.ConnectionEvents.Add(NewEvent(server.ServerId, "Reconnecting", finalState, failure,
                result.Connected
                    ? "Server identity and schemas were revalidated before availability returned; no completed side effects were replayed."
                    : "Transport or discovery failed during reconnect."));
            server.ConnectionState = finalState;
            server.ConnectionFailureReason = failure;
            if (!result.Connected)
            {
                foreach (var capability in server.Capabilities)
                {
                    capability.Ready = false;
                }

                server.Message =
                    $"Reconnect failed: {failure}; server identity and schemas matched, but availability did not return and no completed side effects were replayed.";
            }
            else
            {
                server.SnapshotRevision++;
                server.NegotiatedProtocol = result.Protocol!.Trim();
                server.Capabilities = capabilities!;
                server.Message =
                    $"Reconnected and revalidated server identity and schemas before availability returned; capability snapshot revision {server.SnapshotRevision} uses negotiated protocol {server.NegotiatedProtocol}, and no completed side effects were replayed.";
            }

            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.reconnected", ctx, updated,
            $"{updated.ConnectionState}:{updated.SnapshotRevision}", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<McpServerView> StopConnectionAsync(string serverId, string reason, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw V10Guard.Validation("mcp-connector.stop_reason_required", "F-INTEL",
                "Stopping a connection requires a reason for its event history.");
        }

        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            if (!server.ConfigSaved)
            {
                throw V10Guard.Conflict("mcp-connector.config_unsaved", "F-INTEL",
                    "Save the server configuration before changing its connection.", ctx.TraceId);
            }

            if (server.ConnectionState == "Stopped")
            {
                server.Message = $"Connection is already Stopped; the server cannot present its tools as ready.";
                server.At = DateTimeOffset.UtcNow;
                return server;
            }

            var previous = server.ConnectionState;
            server.ConnectionState = "Stopped";
            server.ConnectionFailureReason = null;
            foreach (var capability in server.Capabilities)
            {
                capability.Ready = false;
            }

            server.ConnectionEvents.Add(NewEvent(server.ServerId, previous, "Stopped", null, reason.Trim()));
            server.Message =
                $"Connection stopped: {reason.Trim()}; the server cannot present its tools as ready until it is connected again, and its capability snapshot remains inspectable but unavailable.";
            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync("mcp_connector.connection_stopped", ctx, updated, updated.ServerId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<McpServerView> SetCapabilityEnabledAsync(string serverId, string capabilityId, bool enabled,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serverId, nameof(serverId));
        V10Guard.Required(capabilityId, nameof(capabilityId));
        var updated = await MutateServerAsync(serverId.Trim(), ctx, server =>
        {
            if (server.NegotiatedProtocol is null)
            {
                throw V10Guard.Conflict("mcp-connector.no_capabilities", "F-INTEL",
                    "No capability snapshot is available until the connection has been negotiated.", ctx.TraceId);
            }

            var capability = server.Capabilities.FirstOrDefault(item =>
                string.Equals(item.CapabilityId, capabilityId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("mcp-connector.capability_not_found", "F-INTEL",
                    "The capability does not exist in this server's snapshot.");
            capability.Enabled = enabled;
            capability.Ready = server.ConnectionState is "Ready" or "Degraded" && enabled;
            server.Message = enabled
                ? $"Enabled capability {capability.QualifiedName}; its schema and Disable action remain visible without hovering, and availability follows the actual connection state."
                : $"Disabled capability {capability.QualifiedName}; it remains visible with its schema and Enable action without hovering, and is not presented as ready.";
            server.At = DateTimeOffset.UtcNow;
            return server;
        }, ct).ConfigureAwait(false);
        await AuditAsync(enabled ? "mcp_connector.capability_enabled" : "mcp_connector.capability_disabled",
            ctx, updated, capabilityId.Trim(), ct).ConfigureAwait(false);
        return ToView(updated);
    }

    private static (string ServerId, string Name, string Role, string Transport, string? Endpoint,
        string? ProcessCommand, string CredentialReference, string Owner, List<string> AuthorisedScopes,
        string Trust) ValidateConfiguration(McpServerRegisterRequest request, bool requireServerId)
    {
        if (request is null || (requireServerId && string.IsNullOrWhiteSpace(request.ServerId)) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Role) ||
            string.IsNullOrWhiteSpace(request.Transport) ||
            string.IsNullOrWhiteSpace(request.CredentialReference) ||
            string.IsNullOrWhiteSpace(request.Owner) || request.AuthorisedScopes is null ||
            request.AuthorisedScopes.Count == 0 || string.IsNullOrWhiteSpace(request.Trust))
        {
            throw V10Guard.Validation("mcp-connector.config_invalid", "F-INTEL",
                "Server configuration requires identity, name, role, transport, endpoint URL or process command, credential reference, owner, authorised scope and Trust.");
        }

        var role = NormalizeChoice(request.Role, Roles, "mcp-connector.role_invalid",
            "Server role must be Client or Server.");
        var transport = NormalizeChoice(request.Transport, Transports, "mcp-connector.transport_invalid",
            "Server transport must be stdio, streamable-http or sse.");
        var trust = NormalizeChoice(request.Trust, TrustStates, "mcp-connector.trust_invalid",
            "Server Trust must be trusted, pending or untrusted.");
        var credential = request.CredentialReference.Trim();
        if (!credential.StartsWith("credential:", StringComparison.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("mcp-connector.credential_reference_invalid", "F-INTEL",
                "Credentials are referenced from credential storage; the form does not accept or display a plaintext secret.");
        }

        var scopes = Distinct(request.AuthorisedScopes.Select(scope =>
        {
            if (string.IsNullOrWhiteSpace(scope))
            {
                throw V10Guard.Validation("mcp-connector.config_invalid", "F-INTEL",
                    "Authorised scopes must be non-empty.");
            }

            return scope.Trim();
        }));
        var endpoint = string.IsNullOrWhiteSpace(request.Endpoint) ? null : request.Endpoint.Trim();
        var processCommand = string.IsNullOrWhiteSpace(request.ProcessCommand)
            ? null
            : request.ProcessCommand.Trim();
        if (transport == "stdio")
        {
            if (processCommand is null)
            {
                throw V10Guard.Validation("mcp-connector.config_invalid", "F-INTEL",
                    "A stdio server configuration requires its process command.");
            }
        }
        else if (endpoint is null)
        {
            throw V10Guard.Validation("mcp-connector.config_invalid", "F-INTEL",
                "A streamable-http or sse server configuration requires its endpoint URL.");
        }

        return (
            request.ServerId?.Trim() ?? string.Empty,
            request.Name.Trim(),
            role,
            transport,
            endpoint,
            processCommand,
            credential,
            request.Owner.Trim(),
            scopes,
            trust);
    }

    private static List<StoredCapability>? ValidateConnectedResult(McpTransportResult result, StoredServer server)
    {
        if (result.Connected)
        {
            if (result.Capabilities is null)
            {
                throw V10Guard.Validation("mcp-connector.capabilities_required", "F-INTEL",
                    "A connected server must report its capability snapshot.");
            }

            if (string.IsNullOrWhiteSpace(result.Protocol))
            {
                throw V10Guard.Validation("mcp-connector.protocol_required", "F-INTEL",
                    "A connected server must report its negotiated protocol.");
            }

            return NormalizeCapabilities(result.Capabilities, server);
        }

        if (string.IsNullOrWhiteSpace(result.FailureReason))
        {
            throw V10Guard.Validation("mcp-connector.connection_failure_required", "F-INTEL",
                "A failed connection must record its failure reason.");
        }

        return null;
    }

    private static List<StoredCapability> NormalizeCapabilities(IReadOnlyList<McpCapabilityInput> inputs,
        StoredServer server)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var capabilities = new List<StoredCapability>();
        foreach (var input in inputs)
        {
            if (input is null || string.IsNullOrWhiteSpace(input.Type) ||
                string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.QualifiedName) ||
                string.IsNullOrWhiteSpace(input.Description))
            {
                throw V10Guard.Validation("mcp-connector.capability_invalid", "F-INTEL",
                    "Each capability requires type, name, server-qualified identity and description.");
            }

            var type = NormalizeChoice(input.Type, CapabilityTypes, "mcp-connector.capability_invalid",
                "Capability type must be Tool, Resource or Prompt.");
            var qualified = input.QualifiedName.Trim();
            var identity = $"{server.ServerId}:{type}:{qualified}";
            if (!identities.Add(identity))
            {
                throw V10Guard.Validation("mcp-connector.capability_invalid", "F-INTEL",
                    "Capabilities within a server snapshot must have distinct typed identities.");
            }

            var schema = string.IsNullOrWhiteSpace(input.InputSchema) ? null : input.InputSchema.Trim();
            var uri = string.IsNullOrWhiteSpace(input.ResourceUri) ? null : input.ResourceUri.Trim();
            if (type == "tool" && schema is null)
            {
                throw V10Guard.Validation("mcp-connector.capability_invalid", "F-INTEL",
                    "A Tool capability requires its input schema.");
            }

            if (type == "resource" && uri is null)
            {
                throw V10Guard.Validation("mcp-connector.capability_invalid", "F-INTEL",
                    "A Resource capability requires its resource URI.");
            }

            if (type == "prompt" && schema is null && uri is null)
            {
                throw V10Guard.Validation("mcp-connector.capability_invalid", "F-INTEL",
                    "A Prompt capability requires its input schema or resource URI.");
            }

            capabilities.Add(new StoredCapability
            {
                CapabilityId = identity,
                Type = type,
                Name = input.Name.Trim(),
                QualifiedName = qualified,
                Description = input.Description.Trim(),
                InputSchema = schema,
                ResourceUri = uri,
                Enabled = input.Enabled,
                Ready = true
            });
        }

        return capabilities;
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation(code, "F-INTEL", message);
    }

    private static string? NormalizeConnectionStateFilter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = VisibleConnectionStates.FirstOrDefault(item =>
            string.Equals(item, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("mcp-connector.state_invalid", "F-INTEL",
            "Connection state must be Connecting, Ready, Degraded, Reconnecting, Failed or Stopped.");
    }

    private static string RoleLabel(string role) =>
        RoleLabels[Math.Max(0, Array.IndexOf(Roles, role))];

    private static string CapabilityLabel(string type) =>
        CapabilityTypeLabels[Math.Max(0, Array.IndexOf(CapabilityTypes, type))];

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(seen.Add).ToList();
    }

    private static bool Matches(StoredServer server, string search) =>
        Matches(server.Name, search) || Matches(server.ServerId, search) ||
        Matches(server.Role, search) || Matches(server.Transport, search) ||
        Matches(server.Endpoint, search) || Matches(server.ProcessCommand, search) ||
        Matches(server.Owner, search) || Matches(server.Trust, search) ||
        server.AuthorisedScopes.Any(scope => Matches(scope, search));

    private static bool Matches(string? value, string search) =>
        value is not null && value.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static StoredEvent NewEvent(string serverId, string previousState, string newState,
        string? failureReason, string detail) =>
        new()
        {
            EventId = $"mcp-event-{Guid.NewGuid():N}",
            ServerId = serverId,
            Transition = $"{previousState} -> {newState}",
            PreviousState = previousState,
            NewState = newState,
            FailureReason = failureReason,
            Detail = detail,
            At = DateTimeOffset.UtcNow
        };

    private static string DiscoveryStateOf(StoredServer server)
    {
        if (!server.ConfigSaved)
        {
            return "available";
        }

        return server.ConnectionState switch
        {
            "Ready" or "Degraded" => "ready",
            "Failed" => "failed",
            _ => "configured"
        };
    }

    private static string ConnectionBadge(string state) => state;

    private static McpCapabilityView ToCapabilityView(StoredServer server, StoredCapability capability)
    {
        var connectionReady = server.ConnectionState is "Ready" or "Degraded";
        var ready = connectionReady && capability.Enabled;
        var typeLabel = CapabilityLabel(capability.Type);
        return new(
            server.ServerId,
            server.Name,
            capability.CapabilityId,
            capability.Type,
            typeLabel,
            typeLabel,
            capability.Name,
            capability.QualifiedName,
            $"{server.Name}/{capability.QualifiedName}",
            capability.Description,
            capability.InputSchema,
            capability.ResourceUri,
            capability.Enabled,
            ready,
            !capability.Enabled ? "Disabled" : ready ? "Enabled" : "Unavailable",
            capability.Enabled ? "Disable action" : "Enable action",
            capability.Enabled ? "disable-capability" : "enable-capability",
            ActionEnabled: true,
            SchemaDisplayedWithoutHover: true,
            ActionVisibleWithoutHover: true,
            capability.CapabilityId);
    }

    private static McpServerView ToView(StoredServer server)
    {
        var column = Layout.ConnectionCardColumn;
        var actions = server.ConfigSaved
            ? new[]
            {
                new AssumptionActionView("connect", ConnectionButtonLabels[0], "play",
                    server.ConnectionState is not ("Ready" or "Degraded"), false),
                new AssumptionActionView("reconnect", ConnectionButtonLabels[1], "refresh", true, false),
                new AssumptionActionView("stop-connection", ConnectionButtonLabels[2], "stop",
                    server.ConnectionState != "Stopped", false)
            }
            : [];
        var connectionMessage = !server.ConfigSaved
            ? "Save configuration before connecting. The Connection card displays this save instruction in place of Connect, Reconnect and revalidate, and Stop connection."
            : server.ConnectionState is "Failed" or "Stopped"
                ? $"Connection is {server.ConnectionState}; the server cannot present its tools as ready, and state values follow actual transport and discovery results."
                : $"Connection is {server.ConnectionState}; state values follow actual transport and discovery results.";
        var connection = new McpConnectionView(
            server.ServerId,
            server.ConnectionState,
            ConnectionBadge(server.ConnectionState),
            Layout.ConnectionCardColumn,
            Layout.ConnectionCardPosition,
            Layout.ConnectionStateBadgePosition,
            Layout.ConnectionButtonOrder,
            Layout.ConnectionButtonLayout,
            ButtonsVisible: server.ConfigSaved,
            ShowsSaveInstructionInsteadOfButtons: !server.ConfigSaved,
            SaveInstruction: server.ConfigSaved ? null : "Save configuration before connecting.",
            actions,
            ButtonsRemainVisibleAfterSave: true,
            StateFollowsTransport: true,
            SideEffectsReplayed: false,
            VisibleConnectionStates,
            FailedOrStoppedToolsReady: false,
            connectionMessage);
        McpCapabilitySnapshotView? snapshot = null;
        if (server.NegotiatedProtocol is not null)
        {
            var entries = server.Capabilities.Select(capability => ToCapabilityView(server, capability)).ToArray();
            var reachable = server.ConnectionState is "Ready" or "Degraded";
            var snapshotMessage = reachable
                ? $"Capability snapshot revision {server.SnapshotRevision} uses negotiated protocol {server.NegotiatedProtocol}; enumeration projects stable MIP identities without registering a second authority or granting access."
                : $"Capability snapshot revision {server.SnapshotRevision} retains negotiated protocol {server.NegotiatedProtocol} from the last successful discovery; connection is {server.ConnectionState}, so entries are not presented as ready and no authority or access was granted.";
            snapshot = new(
                server.SnapshotRevision,
                server.NegotiatedProtocol,
                entries,
                Layout.CapabilitySnapshotPosition,
                Layout.CapabilityHeaderOrder,
                Layout.CapabilityCardListLayout,
                Layout.CapabilityCardsRounded,
                Layout.CapabilityNameTopLeft,
                Layout.CapabilityBadgeTopRight,
                Layout.CapabilityDescriptionAboveSchema,
                Layout.CapabilitySchemaShadedFixedWidth,
                Layout.CapabilityStateBadgeAtBottom,
                Layout.CapabilityActionAtBottom,
                Layout.CapabilityVisibleWithoutHover,
                StableMipIdentities: true,
                RegistersSecondAuthority: false,
                GrantsAccessOnEnumeration: false,
                snapshotMessage,
                DateTimeOffset.UtcNow);
        }

        return new(
            server.ServerId,
            server.PrincipalId,
            server.Name,
            server.Role,
            RoleLabel(server.Role),
            server.Transport,
            server.Endpoint,
            server.ProcessCommand,
            server.CredentialReference,
            CredentialPlaintextShown: false,
            server.Owner,
            server.AuthorisedScopes.ToArray(),
            server.Trust,
            DiscoveryStateOf(server),
            server.ConfigSaved,
            ModelProviderRecord: false,
            SeparateFromModelProviders: true,
            server.ConnectionState,
            server.ConnectionFailureReason,
            connection,
            snapshot,
            server.ConnectionEvents.Select(ToEventView).ToArray(),
            Layout,
            server.Message,
            server.At);
    }

    private static McpConnectionEventView ToEventView(StoredEvent item) =>
        new(
            item.EventId,
            item.ServerId,
            item.Transition,
            item.PreviousState,
            item.NewState,
            item.FailureReason,
            item.Detail,
            HasShortVerticalRule: true,
            TimestampStyle: "smaller muted",
            item.At);

    private static readonly McpServerLayoutView Layout = new(
        ServerCardLayout: "rounded-bordered-card: server-name-first, connection/role/transport badges in one wrapping row, then endpoint-or-process, owner, authorised-scope, discovery-state",
        ServerCardsTwoColumnsDesktop: true,
        ServerCardsStackOnMobile: true,
        ServerCardRoundedBordered: true,
        ServerNameFirst: true,
        ServerCardBadgeRow: "connection-state, role, transport",
        BadgeRowWraps: true,
        ServerCardInfoOrder: "endpoint-or-process, owner, authorised-scope, discovery-state",
        ConfigureButtonLabel: "Configure and inspect",
        ConfigureButtonIcon: "plug",
        ConfigureButtonPosition: "lower-left",
        AddServerButtonLabel: "Add server",
        AddServerButtonIcon: "plus",
        AddServerButtonPosition: "upper-right-of-page-heading",
        AddServerButtonPersistent: true,
        AddServerCreatesConfigOnly: true,
        AddServerStartsProcessOrNetwork: false,
        ExternalConnectorsIcon: "plug",
        ExternalConnectorsPosition: "directly below Actions & Skills",
        LifecycleOnlyInConnectorDetail: true,
        McpFirstLifecycle: false,
        ConfigFormLayout: "wider-left-column",
        ConfigFieldOrder: "Server name, Role, Transport, Endpoint URL or process command, Credential reference, Owner, Authorised scope, Trust",
        ConfigFieldOrderAfterName: "Role and Transport share a row; Endpoint URL or process command, Credential reference, Owner, Authorised scope and Trust run vertically in that order",
        ServerNameSpansCard: true,
        RoleTransportShareRow: true,
        ConfigRemainingOrder: "Endpoint URL or process command, Credential reference, Owner, Authorised scope, Trust",
        SaveConfigurationButtonPosition: "below Trust",
        LabelsAboveRoundedInputs: true,
        PairedRoleTransportStackOnMobile: true,
        CredentialReferenceFromStorage: true,
        CredentialPlaintextShown: false,
        AllServersBackLabel: "All servers",
        AllServersBackIcon: "arrow-left",
        AllServersBackPosition: "upper-right-of-page-heading",
        ConnectionCardColumn: "narrower-right-column",
        ConnectionCardPosition: "upper-card",
        ConnectionStateBadgePosition: "above-buttons",
        ConnectionButtonOrder: "Connect, Reconnect and revalidate, Stop connection",
        ConnectionButtonLayout: "three vertically stacked text buttons",
        ConnectionButtonsVisibleAfterSave: true,
        ConnectionEventsCardPosition: "directly below Connection card",
        ConnectionEventLayout: "each event beside a short vertical rule with its timestamp in smaller muted text",
        ConnectionEventVerticalRule: true,
        ConnectionEventTimestampStyle: "smaller muted",
        CapabilitySnapshotPosition: "below Server configuration in left column",
        CapabilityHeaderOrder: "revision, negotiated protocol",
        CapabilityCardListLayout: "vertical list of rounded capability cards",
        CapabilityCardsRounded: true,
        CapabilityNameTopLeft: true,
        CapabilityBadgeTopRight: true,
        CapabilityDescriptionAboveSchema: true,
        CapabilitySchemaShadedFixedWidth: true,
        CapabilityStateBadgeAtBottom: true,
        CapabilityActionAtBottom: true,
        CapabilityVisibleWithoutHover: true);

    private async Task<StoredServer> ReadOwnedServerAsync(string serverId, RequestContext ctx, CancellationToken ct)
    {
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        return workspace.Servers.TryGetValue(serverId, out var server)
            ? server
            : throw V10Guard.NotFound("mcp-connector.not_found", "F-INTEL",
                "The MCP server configuration does not exist for this principal.");
    }

    private async Task<StoredWorkspace> ReadWorkspaceAsync(RequestContext ctx, CancellationToken ct)
    {
        var workspace = await _state.ReadAsync(persisted =>
            persisted.Workspaces.TryGetValue(ctx.Principal.PrincipalId, out var found) ? found : null,
            ct).ConfigureAwait(false);
        return workspace ?? new StoredWorkspace { PrincipalId = ctx.Principal.PrincipalId };
    }

    private async Task<StoredServer> MutateServerAsync(string serverId, RequestContext ctx,
        Func<StoredServer, StoredServer> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Workspaces.TryGetValue(ctx.Principal.PrincipalId, out var workspace))
                {
                    workspace = new StoredWorkspace { PrincipalId = ctx.Principal.PrincipalId };
                    persisted.Workspaces[ctx.Principal.PrincipalId] = workspace;
                }

                if (!workspace.Servers.TryGetValue(serverId, out var current))
                {
                    throw V10Guard.NotFound("mcp-connector.not_found", "F-INTEL",
                        "The MCP server configuration does not exist for this principal.");
                }

                var updated = update(current);
                workspace.Servers[serverId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredWorkspace> MutateWorkspaceAsync(RequestContext ctx,
        Func<StoredWorkspace, StoredWorkspace> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Workspaces.TryGetValue(ctx.Principal.PrincipalId, out var workspace))
                {
                    workspace = new StoredWorkspace { PrincipalId = ctx.Principal.PrincipalId };
                }

                var updated = update(workspace);
                persisted.Workspaces[ctx.Principal.PrincipalId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredServer server, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(server.ServerId, server.PrincipalId, "mcp.server"),
                server.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class McpConnectorStore
    {
        public Dictionary<string, StoredWorkspace> Workspaces { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredWorkspace
    {
        public string PrincipalId { get; set; } = string.Empty;
        public Dictionary<string, StoredServer> Servers { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredServer
    {
        public string ServerId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Role { get; set; } = "client";
        public string Transport { get; set; } = "streamable-http";
        public string? Endpoint { get; set; }
        public string? ProcessCommand { get; set; }
        public string CredentialReference { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
        public List<string> AuthorisedScopes { get; set; } = [];
        public string Trust { get; set; } = "pending";
        public bool ConfigSaved { get; set; }
        public string ConnectionState { get; set; } = "Stopped";
        public string? ConnectionFailureReason { get; set; }
        public int SnapshotRevision { get; set; }
        public string? NegotiatedProtocol { get; set; }
        public List<StoredCapability> Capabilities { get; set; } = [];
        public List<StoredEvent> ConnectionEvents { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCapability
    {
        public string CapabilityId { get; set; } = string.Empty;
        public string Type { get; set; } = "tool";
        public string Name { get; set; } = string.Empty;
        public string QualifiedName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? InputSchema { get; set; }
        public string? ResourceUri { get; set; }
        public bool Enabled { get; set; } = true;
        public bool Ready { get; set; }
    }

    private sealed class StoredEvent
    {
        public string EventId { get; set; } = string.Empty;
        public string ServerId { get; set; } = string.Empty;
        public string Transition { get; set; } = string.Empty;
        public string PreviousState { get; set; } = string.Empty;
        public string NewState { get; set; } = string.Empty;
        public string? FailureReason { get; set; }
        public string? Detail { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
