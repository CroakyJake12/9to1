using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Only provider-owned HTTPS locations. No redirects, ambient credentials,
/// stored response bodies, account enumeration on startup or model access.</summary>
public sealed class ConnectorReadClient(IProviderSecretStore secrets, IAuthenticatedResourceActorSource profiles,
    IPrivacyPreferenceStore privacy, IExternalConnectionRepository repository) : IConnectorReadClient
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip,
        ConnectTimeout = TimeSpan.FromSeconds(8), PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    }) { Timeout = TimeSpan.FromSeconds(16), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    public async Task<ConnectorObservation> ReadAsync(ExternalConnection connection, CancellationToken token)
    {
        var actor = await profiles.GetCurrentAsync(token) ?? throw new UnauthorizedAccessException();
        var preset = ConnectorCatalogue.Check(connection, actor.ProfileId);
        if (preset.IsMcp || !connection.IsEnabled || connection.State is not
            (ExternalConnectionState.Connecting or ExternalConnectionState.Reconnecting))
            throw new UnauthorizedAccessException();
        var config = JsonSerializer.Deserialize<ServiceConnectionConfiguration>(connection.ConfigurationJson)!;
        var address = preset.Destination(config.Target);
        var key = config.Access.TokenSlot is { } slot
            ? await secrets.GetAsync(ExternalConnectionNaming.SecretProviderId(connection.Id),
                ConnectorCatalogue.SecretName(slot), token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException()
            : null;
        async Task<JsonElement> Get(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (request.RequestUri is not { Scheme: "https", IsDefaultPort: true } uri || uri.IdnHost != preset.Host ||
                privacy.Current.LocalOnlyMode || await profiles.GetCurrentAsync(token) != actor ||
                await repository.GetAsync(connection.Id, token).ConfigureAwait(false) != connection)
                throw new UnauthorizedAccessException();
            request.Headers.UserAgent.ParseAdd("9to1-Connectors/1.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (key != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            using var content = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 48 });
            return content.RootElement.Clone();
        }

        string Text(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var field) ||
                field.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
            var value = field.ToString();
            if (key != null) value = value.Replace(key, "[hidden]", StringComparison.Ordinal);
            return new string(value.Take(180).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        }

        var root = await Get(address).ConfigureAwait(false);
        var lines = new List<string>();
        switch (preset.Key)
        {
            case "github":
            {
                var repo = Text(root, "full_name");
                if (!repo.Equals(config.Target, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                lines.Add("Default branch · " + Text(root, "default_branch"));
                lines.Add("Stars · " + Text(root, "stargazers_count"));
                try
                {
                    var commits = await Get(address + "/commits?per_page=5").ConfigureAwait(false);
                    foreach (var row in commits.EnumerateArray().Take(5))
                    {
                        var sha = Text(row, "sha");
                        if (sha.Length >= 7 && row.TryGetProperty("commit", out var part))
                            lines.Add(sha[..7] + " · " + Text(part, "message"));
                    }
                }
                catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or
                    HttpStatusCode.Conflict or HttpStatusCode.NotFound)
                { lines.Add("No visible commits. Check repository contents access or the default branch."); }
                return new(repo, lines);
            }
            case "gitlab":
            {
                var project = Text(root, "path_with_namespace");
                if (!project.Equals(config.Target, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                lines.Add("Default branch · " + Text(root, "default_branch"));
                lines.Add("Visibility · " + Text(root, "visibility"));
                lines.Add("Last activity · " + Text(root, "last_activity_at"));
                return new(project, lines);
            }
            case "cloudflare":
            {
                if (!root.GetProperty("success").GetBoolean()) throw new InvalidDataException();
                var result = root.GetProperty("result");
                foreach (var row in result.EnumerateArray().Take(20))
                    lines.Add(Text(row, "name") + " · " + Text(row, "status"));
                return new(lines.Count == 0 ? "No zones visible to this token." :
                    lines.Count == 1 ? "1 zone" : $"{lines.Count} zones shown", lines);
            }
            case "huggingface":
            {
                var model = Text(root, "id");
                if (!model.Equals(config.Target, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                lines.Add("Task · " + Text(root, "pipeline_tag"));
                lines.Add("Downloads · " + Text(root, "downloads"));
                if (root.TryGetProperty("siblings", out var files) && files.ValueKind == JsonValueKind.Array)
                    lines.AddRange(files.EnumerateArray().Take(16).Select(f => Text(f, "rfilename")));
                return new(model, lines);
            }
            default: throw new InvalidOperationException();
        }
    }
}
