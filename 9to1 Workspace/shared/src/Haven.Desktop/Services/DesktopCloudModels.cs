using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

// The app's registered provider owns authentication, discovery and the chat wire.
// A catalogue connection is not an ambient grant to send application context.
internal sealed class DesktopCloudModels(IServiceProvider services, string profile)
{
    internal static readonly string[] Ids = ["openai-compatible", "openai", "openrouter"];
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private IProviderConfigurationStore Settings => services.GetRequiredService<IProviderConfigurationStore>();
    private IProviderSecretStore Secrets => services.GetRequiredService<IProviderSecretStore>();
    private IModelProvider Source(string id)
    {
        if (!Ids.Contains(id)) throw new InvalidOperationException();
        var provider = services.GetRequiredService<IModelProviderRegistry>().GetRequired(id);
        return !provider.IsLocal && provider.Id == id ? provider : throw new InvalidOperationException();
    }

    private async Task CheckAsync(CancellationToken ct, bool network)
    {
        ct.ThrowIfCancellationRequested();
        var who = await services.GetRequiredService<IAuthenticatedResourceActorSource>().GetCurrentAsync(ct);
        if (who == null || who.ProfileId != profile || string.IsNullOrWhiteSpace(profile))
            throw new UnauthorizedAccessException();
        if (network && services.GetRequiredService<IPrivacyPreferenceStore>().Current.LocalOnlyMode)
            throw new InvalidOperationException("Local-only mode is on.");
    }

    internal static string BaseUrl(string id, string input)
    {
        var address = id switch
        {
            "openai" => "https://api.openai.com/v1/",
            "openrouter" => "https://openrouter.ai/api/v1/",
            "openai-compatible" => input.Trim(),
            _ => throw new ArgumentException()
        };
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Host.Length == 0 ||
            !(url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            address.Contains('\\') || address.Any(char.IsControl))
            throw new ArgumentException();
        var path = url.AbsoluteUri.TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/models" })
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) path = path[..^suffix.Length];
        return path + "/";
    }

    internal async Task<ProviderConfiguration?> ReadAsync(string id, CancellationToken ct)
    {
        await CheckAsync(ct, false);
        var source = Source(id);
        var cfg = await Settings.GetAsync(id, ct);
        if (cfg != null && (cfg.IsLocal || cfg.Kind != source.Kind ||
            cfg.Metadata.TryGetValue("connectedProfile", out var owner) && owner != profile))
            throw new UnauthorizedAccessException();
        return cfg;
    }

    internal sealed record Choice(AppAiModelOption Option, string Name, string Endpoint, DateTimeOffset Revision);

    private async Task<IReadOnlyList<Choice>> ModelsAsync(ProviderConfiguration cfg, CancellationToken ct)
    {
        if (!cfg.IsEnabled || BaseUrl(cfg.Id, cfg.Endpoint) != cfg.Endpoint ||
            !cfg.Metadata.TryGetValue("connectedProfile", out var owner) || owner != profile) return [];
        await CheckAsync(ct, true);
        var models = await Source(cfg.Id).GetModelsAsync(ct);
        var host = new Uri(cfg.Endpoint).Authority;
        return models.Where(m => m.ProviderId == cfg.Id && !m.IsLocal && m.Supports(ToolCapability.Text) &&
                !string.IsNullOrWhiteSpace(m.Name) && m.Name.Length <= 256 && !m.Name.Any(char.IsControl))
            .DistinctBy(m => m.Key).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new Choice(new(m.Key, m.Name + " · " + host, m.ProviderId, false, true),
                m.Name, cfg.Endpoint, cfg.UpdatedAt)).ToArray();
    }

    internal async Task<int> SaveAsync(string id, string endpoint, string key, bool forget, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var current = await ReadAsync(id, ct) ?? throw new InvalidOperationException();
            if (forget)
            {
                await Settings.UpsertAsync(current with { IsEnabled = false, AllowCloudFallback = false }, ct);
                await Secrets.DeleteAsync(id, "api-key", CancellationToken.None);
                return 0;
            }
            await CheckAsync(ct, true);
            var url = BaseUrl(id, endpoint);
            if (current.IsEnabled && current.Endpoint != url)
                throw new InvalidOperationException("Disconnect before changing endpoints.");
            if (key.Length == 0 && (!current.IsEnabled || current.Endpoint != url))
                throw new ArgumentException();
            if (key.Any(char.IsWhiteSpace) || key.Any(char.IsControl)) throw new ArgumentException();

            var saved = current with
            {
                Endpoint = url, IsEnabled = true, AllowCloudFallback = false,
                Metadata = new Dictionary<string, string>(current.Metadata) { ["connectedProfile"] = profile }
            };
            // Disable the old route before touching its key. A failed write can never
            // leave the new secret attached to the previous destination.
            if (key.Length > 0)
            {
                await Settings.UpsertAsync(saved with { IsEnabled = false }, ct);
                await Secrets.SetAsync(id, "api-key", key, ct);
            }
            await CheckAsync(ct, true);
            await Settings.UpsertAsync(saved, ct);
            return (await ModelsAsync(saved, ct)).Count;
        }
        finally { Gate.Release(); }
    }

    internal async Task<Choice[]> ListAsync(CancellationToken ct)
    {
        var options = new List<Choice>();
        await Gate.WaitAsync(ct);
        try
        {
            foreach (var id in Ids)
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(TimeSpan.FromSeconds(12));
                    if (await ReadAsync(id, limit.Token) is { IsEnabled: true } cfg)
                        options.AddRange(await ModelsAsync(cfg, limit.Token));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* A broken connection must not hide the remaining providers. */ }
            }
            return options.ToArray();
        }
        finally { Gate.Release(); }
    }

    // Only used by a reviewed TeamStart. No route fallback, project snapshot,
    // tools, transcripts or implicit workspace attachments are added here.
    internal async Task<string?> AskAsync(Choice choice, string prompt, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var id = choice.Option.ProviderId;
            if (await ReadAsync(id, ct) is not { IsEnabled: true } cfg ||
                cfg.UpdatedAt != choice.Revision || cfg.Endpoint != choice.Endpoint ||
                !cfg.Metadata.TryGetValue("connectedProfile", out var owner) || owner != profile ||
                choice.Option.Id != id + ":" + choice.Name) return null;
            await CheckAsync(ct, true);
            var response = await Source(id).CompleteAsync(new OllamaChatRequest(choice.Name,
                [new OllamaMessage("user", prompt)], EffortLevel.Medium), ct);
            return response?.Trim();
        }
        finally { Gate.Release(); }
    }
}
