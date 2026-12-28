using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public enum ConnectorAccess { Public, OptionalToken, Token, OAuth, Local, LocalKey }

public sealed record ConnectorPreset(string Key, string Name, string Label, string Host,
    ConnectorAccess Access, string Guidance, string? Endpoint = null)
{
    public bool IsMcp => Endpoint != null;
    public bool HasTarget => !IsMcp && Key != "cloudflare";
    public bool HasEndpoint => Key is "uefn" or "local" or "haven";
    public bool IsLocal => Access is ConnectorAccess.Local or ConnectorAccess.LocalKey;
    public bool RequiresToken => Access is ConnectorAccess.Token or ConnectorAccess.LocalKey;
    public bool AcceptsToken => RequiresToken || Access == ConnectorAccess.OptionalToken;
    public string Destination(string target) => Key switch
    {
        "github" => $"https://api.github.com/repos/{target}",
        "gitlab" => "https://gitlab.com/api/v4/projects/" + Uri.EscapeDataString(target),
        "huggingface" => $"https://huggingface.co/api/models/{target}",
        "cloudflare" => "https://api.cloudflare.com/client/v4/zones?per_page=20",
        _ => throw new InvalidOperationException()
    };
}

/// <summary>Service presets own their origins and allowed credential types. There is
/// no free-form URL paired with a token, command line, or automatic network request.</summary>
public static class ConnectorCatalogue
{
    public static IReadOnlyList<ConnectorPreset> All { get; } = Array.AsReadOnly<ConnectorPreset>(
    [
        new("github", "GitHub", "Repository", "api.github.com", ConnectorAccess.OptionalToken,
            "Read one repository and its latest commits. Use owner/repository. Public repositories need no token."),
        new("cloudflare", "Cloudflare", "Zones", "api.cloudflare.com", ConnectorAccess.Token,
            "List up to 20 zones and their status. Use a Cloudflare API token with Zone Read for the zones you choose."),
        new("uefn", "UEFN", "Local editor", "This device", ConnectorAccess.Local,
            "Start MCP in the editor. Enter the loopback URL from the generated client configuration. Use the editor on this device.",
            McpConnectionConfiguration.UefnDefault.Endpoint),
        new("gitlab", "GitLab", "Project", "gitlab.com", ConnectorAccess.OptionalToken,
            "Read one project using group/project. Nested groups are supported. A public project needs no token."),
        new("huggingface", "Hugging Face", "Model details", "huggingface.co", ConnectorAccess.OptionalToken,
            "Read model details and file names using owner/model. No weights are downloaded."),
        new("learn", "Microsoft Learn", "Documentation tools", "learn.microsoft.com", ConnectorAccess.Public,
            "Discover Microsoft’s public documentation tools. Only a reviewed search sends your question.",
            "https://learn.microsoft.com/api/mcp"),
        new("cloudflare-docs", "Cloudflare Docs", "Documentation tools", "docs.mcp.cloudflare.com", ConnectorAccess.Public,
            "Discover Cloudflare’s public documentation tools. No account or zone access is required.",
            "https://docs.mcp.cloudflare.com/mcp"),
        new("github-tools", "GitHub MCP", "Repository tools", "api.githubcopilot.com", ConnectorAccess.Token,
            "Use a fine-grained token for selected repositories. The client requests read-only tools.",
            "https://api.githubcopilot.com/mcp/"),
        new("cloudflare-tools", "Cloudflare MCP", "Browser sign-in", "mcp.cloudflare.com", ConnectorAccess.OAuth,
            "Authorise Cloudflare in your browser. Review the account and scopes there. Tools require separate approval.",
            "https://mcp.cloudflare.com/mcp"),
        new("haven", "9to1 Connector", "Local workspaces", "This device", ConnectorAccess.LocalKey,
            "Use the address and key of your local 9to1 Connector. Only workspaces configured on that server are available.",
            "http://127.0.0.1:7148/mcp"),
        new("local", "Local MCP", "On this device", "Loopback only", ConnectorAccess.Local,
            "Enter the HTTP address of a running MCP server on this device. Discovery never starts an executable.",
            "http://127.0.0.1:8000/mcp")
    ]);

    public static ConnectorPreset Get(string key) => All.FirstOrDefault(p => p.Key == key)
        ?? throw new InvalidDataException("Choose a supported connector.");

    public static string Target(ConnectorPreset preset, string input)
    {
        if (!preset.HasTarget) return "";
        var value = input.Trim();
        var parts = value.Split('/');
        if (parts.Length < 2 || parts.Length > (preset.Key == "gitlab" ? 8 : 2) || value.Length > 256 ||
            parts.Any(s => s.Length is < 1 or > 128 || s is "." or ".." ||
                s.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))))
            throw new InvalidDataException("Use a name like owner/project. Leave out links, passwords and query strings.");
        return value;
    }

    public static string LocalEndpoint(string? value)
    {
        var raw = value?.Trim() ?? "";
        if (raw.Length is 0 or > 256 || raw.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ':' or '/' or '-' or '_' or '.' or '[' or ']')) ||
            raw.Contains("..", StringComparison.Ordinal) || !Uri.TryCreate(raw, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || !address.IsLoopback ||
            address.Host is not ("127.0.0.1" or "localhost" or "[::1]") || address.Port is < 1 or > 65535)
            throw new InvalidDataException("Use the local MCP URL on localhost, 127.0.0.1 or [::1], without a key or query string.");
        return address.AbsoluteUri;
    }

    public static McpConnectionConfiguration Server(ConnectorPreset preset, string? endpoint, ConnectorScope access)
    {
        if (!preset.IsMcp) throw new InvalidDataException();
        if (preset.Access == ConnectorAccess.LocalKey && new Uri(LocalEndpoint(endpoint)).Host is not ("127.0.0.1" or "[::1]"))
            throw new InvalidDataException("Use the loopback IP address for a private connector key.");
        return new(McpTransportKind.StreamableHttp, preset.HasEndpoint ? LocalEndpoint(endpoint) : preset.Endpoint,
            LocalOnly: preset.IsLocal, SerializeInvocations: true,
            TimeoutSeconds: preset.HasEndpoint ? 10 : 30, UseOAuth: preset.Access == ConnectorAccess.OAuth)
            { Access = access };
    }

    public static string ProviderKey(string key) => key == "uefn" ? "epic.uefn" : "9to1.connector." + key;
    public static string SecretName(Guid slot) => "connector." + slot.ToString("N");

    public static ConnectorScope? Access(ExternalConnection item)
    {
        try
        {
            return item.Kind switch
            {
                ExternalConnectionKind.Mcp => JsonSerializer.Deserialize<McpConnectionConfiguration>(item.ConfigurationJson)?.Access,
                ExternalConnectionKind.ReadOnlyService => JsonSerializer.Deserialize<ServiceConnectionConfiguration>(item.ConfigurationJson)?.Access,
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    public static ConnectorPreset Check(ExternalConnection item, string profile)
    {
        var preset = Get(item.PresetKey);
        var access = Access(item);
        if (item.ProviderKey != ProviderKey(preset.Key) || string.IsNullOrWhiteSpace(profile) ||
            access == null || access.Profile != profile || access.EnabledTools == null ||
            access.TokenSlot == Guid.Empty || access.TokenSlot != null && !preset.AcceptsToken ||
            access.TokenSlot == null && preset.RequiresToken ||
            item.Kind != (preset.IsMcp ? ExternalConnectionKind.Mcp : ExternalConnectionKind.ReadOnlyService))
            throw new UnauthorizedAccessException();
        if (preset.IsMcp)
        {
            var config = JsonSerializer.Deserialize<McpConnectionConfiguration>(item.ConfigurationJson)!;
            if (Server(preset, config.Endpoint, access) != (config with { Access = access }))
                throw new UnauthorizedAccessException();
        }
        else
        {
            var config = JsonSerializer.Deserialize<ServiceConnectionConfiguration>(item.ConfigurationJson)!;
            if (Target(preset, config.Target) != config.Target) throw new UnauthorizedAccessException();
        }
        return preset;
    }

    public static bool ToolSelected(ExternalConnection item, string tool, string version)
    {
        if (item.Kind != ExternalConnectionKind.Mcp) return false;
        var config = JsonSerializer.Deserialize<McpConnectionConfiguration>(item.ConfigurationJson);
        return config != null && (config.Access == null || item.CapabilitySnapshotVersion == version &&
            config.Access.EnabledTools.Contains(tool, StringComparer.Ordinal));
    }
}
