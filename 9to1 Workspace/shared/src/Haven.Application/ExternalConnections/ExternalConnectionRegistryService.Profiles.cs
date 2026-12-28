using System.Net;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed record ConnectorCheck(ExternalConnection Connection, ConnectorObservation? Result, McpServerDiscovery? Discovery);

/// <summary>Profile-bound drawer operations on the original external_connections store.
/// Only a caller's Connect action performs discovery. Results and tool arguments
/// are transient. Saved credentials are opaque references in the provider store.</summary>
public sealed partial class ExternalConnectionRegistryService
{
    // Keep a bounded list of local transitions on this exact record. No
    // request data, endpoint parameters, tokens or remote results go here.
    private static ExternalConnection Record(ExternalConnection row, string label)
    {
        var access = ConnectorCatalogue.Access(row)!;
        var next = access with { History = [new(row.UpdatedAt, label), .. access.History.Take(7)] };
        return row with
        {
            ConfigurationJson = row.Kind == ExternalConnectionKind.Mcp
                ? JsonSerializer.Serialize(JsonSerializer.Deserialize<McpConnectionConfiguration>(row.ConfigurationJson)! with { Access = next })
                : JsonSerializer.Serialize(JsonSerializer.Deserialize<ServiceConnectionConfiguration>(row.ConfigurationJson)! with { Access = next })
        };
    }

    private async Task DemandAsync(AuthenticatedResourceActor owner, CancellationToken token,
        ExternalConnection? current = null, bool request = false)
    {
        token.ThrowIfCancellationRequested();
        if (profiles == null || !repository.SupportsGuardedPublication ||
            string.IsNullOrWhiteSpace(owner.ProfileId) || await profiles.GetCurrentAsync(token) != owner)
            throw new UnauthorizedAccessException();
        if (current == null) return;
        var preset = ConnectorCatalogue.Check(current, owner.ProfileId);
        if (request && !preset.IsLocal && privacy?.Current.LocalOnlyMode != false)
            throw new InvalidDataException("Local-only mode is on. Use a local connector or review Privacy settings.");
        if (await repository.GetAsync(current.Id, token).ConfigureAwait(false) != current)
            throw new InvalidDataException("This connection changed. Refresh and review the current settings.");
    }

    public async Task<ExternalConnection[]> ListForProfileAsync(AuthenticatedResourceActor owner, CancellationToken token)
    {
        await DemandAsync(owner, token);
        var rows = await repository.GetAllAsync(token).ConfigureAwait(false);
        await DemandAsync(owner, token);
        return rows.Where(r => ConnectorCatalogue.Access(r)?.Profile == owner.ProfileId &&
            r.ProviderKey == ConnectorCatalogue.ProviderKey(r.PresetKey)).ToArray();
    }

    public async Task<ExternalConnection> SaveForProfileAsync(AuthenticatedResourceActor owner, string provider,
        string name, string target, string? supplied, ExternalConnection? previous, CancellationToken token)
    {
        await DemandAsync(owner, token, previous);
        var preset = ConnectorCatalogue.Get(provider);
        if (previous != null && previous.PresetKey != preset.Key) throw new UnauthorizedAccessException();
        name = name.Trim();
        if (name.Length is < 1 or > 72 || name.Any(char.IsControl) || name.Contains("://", StringComparison.Ordinal))
            throw new InvalidDataException("Use a short display name without a URL.");
        var key = supplied?.Trim();
        var slot = previous == null ? null : ConnectorCatalogue.Access(previous)!.TokenSlot;
        var old = slot;
        var id = previous?.Id ?? Guid.NewGuid();
        if (!string.IsNullOrEmpty(key))
        {
            if (secrets == null || !preset.AcceptsToken || key.Length is < 8 or > 4096 ||
                key.Any(c => c < 33 || c > 126) || name.Contains(key, StringComparison.Ordinal) ||
                target.Contains(key, StringComparison.Ordinal))
                throw new InvalidDataException("Use the private token field only. Check the token and remove spaces.");
            slot = Guid.NewGuid();
        }
        if (previous != null && preset.Access == ConnectorAccess.LocalKey && old == slot &&
            JsonSerializer.Deserialize<McpConnectionConfiguration>(previous.ConfigurationJson)?.Endpoint != ConnectorCatalogue.LocalEndpoint(target))
            throw new InvalidDataException("Enter the connector key again for a different local address.");
        if (preset.RequiresToken && slot == null)
            throw new InvalidDataException("Enter a personal token for this service.");
        var access = new ConnectorScope(owner.ProfileId, slot, [])
        {
            History = previous == null ? [] : ConnectorCatalogue.Access(previous)!.History
        };
        var json = preset.IsMcp ? JsonSerializer.Serialize(ConnectorCatalogue.Server(preset, target, access)) :
            JsonSerializer.Serialize(new ServiceConnectionConfiguration(ConnectorCatalogue.Target(preset, target), access));
        var now = DateTimeOffset.UtcNow;
        var item = new ExternalConnection(id, name, ConnectorCatalogue.ProviderKey(preset.Key),
            preset.IsMcp ? ExternalConnectionKind.Mcp : ExternalConnectionKind.ReadOnlyService,
            preset.Key, false, ExternalConnectionState.Stopped, "Saved. Connect when ready.",
            json, null, null, null, previous?.CreatedAt ?? now, now);
        ConnectorCatalogue.Check(item, owner.ProfileId);
        item = Record(item, previous == null ? "Setup saved" : "Setup changed");
        if (slot != old)
            await secrets!.SetAsync(ExternalConnectionNaming.SecretProviderId(id),
                ConnectorCatalogue.SecretName(slot!.Value), key!, token).ConfigureAwait(false);
        var saved = false;
        try
        {
            await DemandAsync(owner, token, previous);
            saved = await repository.CompareExchangeAsync(previous, item, token).ConfigureAwait(false);
            if (!saved) throw new InvalidDataException("The connection changed. Refresh before saving.");
        }
        finally
        {
            if (slot != old && (saved ? old : slot) is { } unused)
                await secrets!.DeleteAsync(ExternalConnectionNaming.SecretProviderId(id),
                    ConnectorCatalogue.SecretName(unused), CancellationToken.None).ConfigureAwait(false);
        }
        return item;
    }

    public async Task<ConnectorCheck> ConnectForProfileAsync(AuthenticatedResourceActor owner,
        ExternalConnection item, CancellationToken token)
    {
        await DemandAsync(owner, token, item, true);
        var preset = ConnectorCatalogue.Check(item, owner.ProfileId);
        var pending = item with
        {
            State = item.IsEnabled ? ExternalConnectionState.Reconnecting : ExternalConnectionState.Connecting,
            IsEnabled = true, Status = "Checking connection…", UpdatedAt = DateTimeOffset.UtcNow
        };
        pending = Record(pending, item.IsEnabled ? "Reconnecting" : "Connecting");
        if (!await repository.CompareExchangeAsync(item, pending, token).ConfigureAwait(false))
            throw new InvalidDataException("Refresh the connection and try again.");
        McpServerDiscovery? discovery = null;
        ConnectorObservation? result = null;
        ExternalConnection next;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(preset.Access == ConnectorAccess.OAuth ? 310 : preset.HasEndpoint ? 14 : 35));
            var ct = deadline.Token;
            var config = pending.ConfigurationJson;
            if (preset.IsMcp)
            {
                discovery = await mcp.DiscoverCapabilitiesAsync(pending, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(discovery.SnapshotVersion) || string.IsNullOrWhiteSpace(discovery.Identity.Name) ||
                    discovery.Identity.Name.Length > 100 || discovery.Identity.Name.Any(char.IsControl) ||
                    preset.Key == "uefn" && !discovery.Identity.Name.Equals("unreal-mcp", StringComparison.OrdinalIgnoreCase) ||
                    item.ServerName != null && item.ServerName != discovery.Identity.Name ||
                    discovery.Tools.Any(t => t.Name.Length is < 1 or > 128 ||
                        !t.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')) ||
                    discovery.Tools.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count() != discovery.Tools.Count)
                    throw new InvalidDataException("The server identity or tool list changed. Check the endpoint before reconnecting.");
                if (item.CapabilitySnapshotVersion != discovery.SnapshotVersion)
                {
                    var server = JsonSerializer.Deserialize<McpConnectionConfiguration>(config)!;
                    config = JsonSerializer.Serialize(server with { Access = server.Access! with { EnabledTools = [] } });
                }
            }
            else
            {
                if (readClient == null) throw new InvalidOperationException();
                result = await readClient.ReadAsync(pending, ct).ConfigureAwait(false);
            }
            await DemandAsync(owner, ct, pending, true);
            next = pending with
            {
                State = ExternalConnectionState.Ready, Status = result == null
                    ? $"{discovery!.Tools.Count} tools · {discovery.Resources?.Count ?? 0} resources · {discovery.Prompts?.Count ?? 0} prompts"
                    : "Read access verified.",
                ConfigurationJson = config, UpdatedAt = DateTimeOffset.UtcNow,
                ServerName = discovery?.Identity.Name, ServerVersion = discovery?.Identity.Version,
                ProtocolVersion = discovery?.Identity.ProtocolVersion ?? "HTTPS",
                CapabilitySnapshotVersion = discovery?.SnapshotVersion
            };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var status = error switch
            {
                OperationCanceledException when token.IsCancellationRequested => "Cancelled. You can reconnect.",
                OperationCanceledException => "Connection timed out. Check the service and try again.",
                HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Not found. Check the project name and token access.",
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                    or UnauthorizedAccessException => "Check your profile, token and permissions.",
                HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "The service is busy. Try again later.",
                _ when preset.Key == "uefn" => "Open UEFN, start MCP and check the local URL and server identity.",
                _ when preset.HasEndpoint => "Check the local URL and start the correct MCP server.",
                _ when preset.IsMcp => "Connection failed. Check the service, sign-in and server identity.",
                _ => "Couldn’t read this service. Check the connection and access."
            };
            var failed = pending with { State = ExternalConnectionState.Failed, Status = status, UpdatedAt = DateTimeOffset.UtcNow };
            failed = Record(failed, token.IsCancellationRequested ? "Check cancelled" : "Connection failed");
            if (!await repository.CompareExchangeAsync(pending, failed, CancellationToken.None).ConfigureAwait(false))
                throw new InvalidDataException("This connection changed. Refresh before trying again.");
            token.ThrowIfCancellationRequested();
            return new(failed, null, null);
        }
        next = Record(next, "Access verified");
        if (!await repository.CompareExchangeAsync(pending, next, CancellationToken.None).ConfigureAwait(false))
            throw new InvalidDataException("The connection changed. Refresh before continuing.");
        return new(next, result, discovery);
    }

    public async Task<ExternalConnection> StopForProfileAsync(AuthenticatedResourceActor owner,
        ExternalConnection item, CancellationToken token)
    {
        await DemandAsync(owner, token, item);
        var stopped = item with
        {
            IsEnabled = false, State = ExternalConnectionState.Stopped,
            UpdatedAt = DateTimeOffset.UtcNow, Status = "Reconnect to use this service."
        };
        stopped = Record(stopped, "Stopped");
        if (!await repository.CompareExchangeAsync(item, stopped, token).ConfigureAwait(false))
            throw new InvalidDataException("The connection changed before stopping.");
        return stopped;
    }

    public async Task DeleteForProfileAsync(AuthenticatedResourceActor owner, ExternalConnection item, CancellationToken token)
    {
        var stopped = await StopForProfileAsync(owner, item, token);
        var access = ConnectorCatalogue.Access(stopped)!;
        var provider = ExternalConnectionNaming.SecretProviderId(item.Id);
        if (access.TokenSlot is { } slot)
            await secrets!.DeleteAsync(provider, ConnectorCatalogue.SecretName(slot), token).ConfigureAwait(false);
        if (ConnectorCatalogue.Get(stopped.PresetKey).Access == ConnectorAccess.OAuth)
            await secrets!.DeleteAsync(provider, ExternalConnectionNaming.OAuthTokenSecretName, token).ConfigureAwait(false);
        if (!await repository.CompareDeleteAsync(stopped, token).ConfigureAwait(false))
            throw new InvalidDataException("Refresh the list. The stopped connection was changed.");
    }

    public async Task<ExternalConnection> ToggleToolAsync(AuthenticatedResourceActor owner, ExternalConnection item,
        McpServerDiscovery snapshot, string tool, CancellationToken token)
    {
        await DemandAsync(owner, token, item);
        if (item.State != ExternalConnectionState.Ready || snapshot.SnapshotVersion != item.CapabilitySnapshotVersion ||
            !snapshot.Tools.Any(t => t.Name == tool)) throw new UnauthorizedAccessException();
        var config = JsonSerializer.Deserialize<McpConnectionConfiguration>(item.ConfigurationJson)!;
        var access = config.Access!;
        var selected = access.EnabledTools.ToHashSet(StringComparer.Ordinal);
        if (!selected.Add(tool)) selected.Remove(tool);
        var updated = item with
        {
            UpdatedAt = DateTimeOffset.UtcNow,
            ConfigurationJson = JsonSerializer.Serialize(config with { Access = access with { EnabledTools = selected.Order().ToArray() } })
        };
        updated = Record(updated, selected.Contains(tool) ? "Tool enabled" : "Tool disabled");
        if (!await repository.CompareExchangeAsync(item, updated, token).ConfigureAwait(false))
            throw new InvalidDataException("The server changed. Review the current tools.");
        return updated;
    }
}
