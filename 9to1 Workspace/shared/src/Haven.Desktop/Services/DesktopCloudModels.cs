using Dulche.Runtime;
using Haven.Application;
using HavenOS.Home;
using HavenOS.Home.Core;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

// The app's registered provider owns authentication, discovery and the chat wire.
// A catalogue connection is not an ambient grant to send application context.
internal sealed class DesktopCloudModels(IServiceProvider services, string profile)
{
    internal static readonly string[] Ids = ["openai-compatible", "openai", "openrouter"];
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly AuthenticatedResourceActor? _connectionsOverviewActor;

    // Only the actual admitted Settings host supplies this full original Home actor.
    // Other longstanding model owners keep their existing profile-scoped constructor
    // and cannot use the Settings overview as an actor or execution grant.
    internal DesktopCloudModels(IServiceProvider services, AuthenticatedResourceActor originalActor)
        : this(services, (originalActor ?? throw new ArgumentNullException(nameof(originalActor))).ProfileId)
    {
        _connectionsOverviewActor = originalActor;
    }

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

    // This narrow UI projection contains no raw configuration, compare token, vault
    // value or health result. The original saved-row and transport owners stay separate.
    internal enum ConnectionOverviewState { Missing, Unavailable, NotConnected, Legacy, Configured, Disabled }
    internal sealed record ConnectionOverview(string Id, ConnectionOverviewState State,
        string? Endpoint = null, string? ModelId = null, int? ContextBudget = null);

    internal enum LocalConnectionState { NotRegistered, Missing, Unavailable, Enabled, Disabled }
    internal sealed record LocalConnectionOverview(string Id, LocalConnectionState State, string? Endpoint = null);

    internal enum ConnectionOverviewAvailability { Ready, UnsupportedStore, ActorChanged }
    internal sealed record ConnectionOverviewBatch(ConnectionOverviewAvailability Availability,
        IReadOnlyList<ConnectionOverview> Rows, IReadOnlyList<LocalConnectionOverview> LocalRoutes)
    {
        internal static ConnectionOverviewBatch Unavailable(ConnectionOverviewAvailability availability) =>
            new(availability, Array.Empty<ConnectionOverview>(), Array.Empty<LocalConnectionOverview>());
    }

    private async Task<bool> IsConnectionsOverviewActorCurrentAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var actor = _connectionsOverviewActor;
        if (actor is null || string.IsNullOrWhiteSpace(profile) || actor.ProfileId != profile ||
            string.IsNullOrWhiteSpace(actor.ActorId) || string.IsNullOrWhiteSpace(actor.AuthenticationRevision))
            return false;
        // A returned null/different actor is an expected admission refusal, not a
        // fault of the owning source. Actual source exceptions/cancellation escape.
        var current = await services.GetRequiredService<IAuthenticatedResourceActorSource>().GetCurrentAsync(token);
        token.ThrowIfCancellationRequested();
        return current == actor;
    }

    // One actual canonical-store observation, not three independent generations.
    // Expected unavailable outcomes carry no rows; real source failures propagate.
    // No compatibility read loop, credential lookup, catalogue or network operation.
    internal async Task<ConnectionOverviewBatch> ReadConnectionsOverviewAsync(CancellationToken token)
    {
        if (!await IsConnectionsOverviewActorCurrentAsync(token))
            return ConnectionOverviewBatch.Unavailable(ConnectionOverviewAvailability.ActorChanged);
        if (Settings is not IProviderConfigurationMutations originalStore)
            return ConnectionOverviewBatch.Unavailable(ConnectionOverviewAvailability.UnsupportedStore);
        var snapshots = await originalStore.ReadAllSnapshotsAsync(token);
        token.ThrowIfCancellationRequested();
        if (snapshots is null || snapshots.Count is < 1 or > 128)
            throw new InvalidDataException("The original connection metadata batch is unavailable or invalid.");
        ProviderConfigurationRevision? revision = null;
        var rows = new Dictionary<string, ProviderConfiguration>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in snapshots)
        {
            token.ThrowIfCancellationRequested();
            if (snapshot is null || snapshot.Configuration is not { } configuration ||
                string.IsNullOrWhiteSpace(snapshot.ProviderId) || snapshot.ProviderId != configuration.Id ||
                snapshot.Revision is not { Generation: >= 0 } observed || observed.StoreId == Guid.Empty ||
                string.IsNullOrWhiteSpace(observed.PrimaryDigest) ||
                string.IsNullOrWhiteSpace(observed.DefaultsDigest) ||
                string.IsNullOrWhiteSpace(observed.LocationBinding) ||
                revision is not null && revision != observed || !rows.TryAdd(snapshot.ProviderId, configuration))
                throw new InvalidDataException("The original connection metadata batch has inconsistent identities or revisions.");
            revision ??= observed;
        }

        // Preserve the three existing native cloud connection owners. Only the
        // narrow device-local allowlist below may also leave this private read.
        var overview = new List<ConnectionOverview>(Ids.Length);
        foreach (var id in Ids)
        {
            token.ThrowIfCancellationRequested();
            var provider = Source(id);
            if (!rows.TryGetValue(id, out var configuration))
            {
                overview.Add(new(id, ConnectionOverviewState.Missing));
                continue;
            }
            if (configuration.Id != id || configuration.IsLocal || configuration.Kind != provider.Kind ||
                configuration.Metadata.TryGetValue("connectedProfile", out var owner) && owner != profile)
            {
                overview.Add(new(id, ConnectionOverviewState.Unavailable));
                continue;
            }
            if (!configuration.Metadata.TryGetValue("connectedProfile", out var connectedProfile) ||
                string.IsNullOrWhiteSpace(connectedProfile))
            {
                // A legacy row has no admitted profile marker. Do not reveal its
                // endpoint/model or imply it was configured by this actor.
                overview.Add(new(id, configuration.IsEnabled
                    ? ConnectionOverviewState.Legacy : ConnectionOverviewState.NotConnected));
                continue;
            }

            string? endpoint = null, modelId = null;
            int? contextBudget = null;
            try
            {
                if (BaseUrl(id, configuration.Endpoint) == configuration.Endpoint &&
                    !HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(configuration.Endpoint))
                    endpoint = configuration.Endpoint;
            }
            catch (ArgumentException) { }
            if (configuration.Metadata.TryGetValue("specifiedModel", out var model) &&
                model is { Length: > 0 and <= 256 } && !UnsafeLabel(model) &&
                !HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(model))
                modelId = model;
            if (configuration.Metadata.TryGetValue("contextBudget", out var budget) &&
                int.TryParse(budget, out var tokens) && tokens > 0)
                contextBudget = tokens;
            overview.Add(new(id, configuration.IsEnabled ? ConnectionOverviewState.Configured :
                ConnectionOverviewState.Disabled, endpoint, modelId, contextBudget));
        }
        var localRoutes = DescribeLocalRoutes(rows, token);
        // The same full actor must still own both projections of this historical
        // snapshot when they return. The outer Settings page re-admits publication.
        if (!await IsConnectionsOverviewActorCurrentAsync(token))
            return ConnectionOverviewBatch.Unavailable(ConnectionOverviewAvailability.ActorChanged);
        return new(ConnectionOverviewAvailability.Ready, Array.AsReadOnly(overview.ToArray()), localRoutes);
    }

    // These are the maintained, explicitly device-local implementations only.
    // A registry name, a local-looking URL or a Mesh peer is not a local owner.
    // Configuration defaults and saved rows share one observation; neither is
    // evidence of a listening endpoint, admitted model, GPU assignment or health.
    private IReadOnlyList<LocalConnectionOverview> DescribeLocalRoutes(
        IReadOnlyDictionary<string, ProviderConfiguration> rows, CancellationToken token)
    {
        if (_connectionsOverviewActor is not { AccountId: null, OrganisationId: null })
            return Array.Empty<LocalConnectionOverview>();
        var registry = services.GetRequiredService<IModelProviderRegistry>();
        string[] ids = [StrataLoopbackModelProvider.ProviderId, DulcheSocketModelProvider.ProviderId, "llama-cpp"];
        var routes = new List<LocalConnectionOverview>(ids.Length);
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            var provider = registry.Find(id);
            var registered = id switch
            {
                StrataLoopbackModelProvider.ProviderId => provider is StrataLoopbackModelProvider,
                DulcheSocketModelProvider.ProviderId => OperatingSystem.IsLinux() && provider is DulcheSocketModelProvider,
                "llama-cpp" => OperatingSystem.IsLinux() && provider is LlamaCppModelProvider,
                _ => false
            };
            if (!registered || provider is not { IsLocal: true, Kind: ModelProviderKind.OpenAICompatible } || provider.Id != id)
            {
                routes.Add(new(id, LocalConnectionState.NotRegistered));
                continue;
            }
            if (!rows.TryGetValue(id, out var configuration))
            {
                routes.Add(new(id, LocalConnectionState.Missing));
                continue;
            }
            if (configuration.Id != id || !configuration.IsLocal || configuration.Kind != provider.Kind ||
                configuration.AllowCloudFallback || configuration.PendingCredential is not null ||
                configuration.Metadata is null ||
                configuration.Metadata.Keys.Any(key => string.Equals(key, "connectedProfile", StringComparison.OrdinalIgnoreCase)))
            {
                routes.Add(new(id, LocalConnectionState.Unavailable));
                continue;
            }

            // Dulche's row is a logical placeholder; llama.cpp also uses an
            // AF_UNIX peer. Never expose either placeholder or a socket path.
            // Accept only the canonical local metadata form; this is not a
            // change to either provider's transport or configuration admission.
            var valid = id switch
            {
                StrataLoopbackModelProvider.ProviderId =>
                    StrataLoopbackModelProvider.IsAllowedEndpoint(configuration.Endpoint) &&
                    IsCanonicalLocalEndpoint(configuration.Endpoint, "/v1/"),
                DulcheSocketModelProvider.ProviderId => configuration.Endpoint == "http://127.0.0.1/",
                "llama-cpp" => IsCanonicalLocalEndpoint(configuration.Endpoint, "/v1/"),
                _ => false
            };
            if (!valid)
            {
                routes.Add(new(id, LocalConnectionState.Unavailable));
                continue;
            }
            routes.Add(new(id, configuration.IsEnabled ? LocalConnectionState.Enabled : LocalConnectionState.Disabled,
                id == StrataLoopbackModelProvider.ProviderId ? configuration.Endpoint : null));
        }
        return Array.AsReadOnly(routes.ToArray());
    }

    private static bool IsCanonicalLocalEndpoint(string endpoint, string path) =>
        endpoint is { Length: > 0 and <= 128 } && !UnsafeLabel(endpoint) &&
        !endpoint.Contains('\\') &&
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" &&
        uri.DnsSafeHost is "127.0.0.1" or "::1" && uri.Port is > 0 and <= 65535 &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath == path && uri.GetLeftPart(UriPartial.Path) == endpoint &&
        !HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(endpoint);

    private static bool UnsafeLabel(string text) => text.Any(c => char.IsControl(c) ||
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    internal string ProfileId => profile;

    internal sealed record DocumentRecipient(IModelProvider Provider, ModelProviderIdentity Model,
        AuthenticatedResourceActor Actor, string Endpoint, DateTimeOffset Revision);

    // Inspect the selected connection locally. No provider discovery or
    // document transfer is required to render the disclosure decision.
    internal async Task<DocumentRecipient> DocumentRecipientAsync(ModelDescriptor model, CancellationToken token)
    {
        await CheckAsync(token, true);
        var actor = await services.GetRequiredService<IAuthenticatedResourceActorSource>().GetCurrentAsync(token);
        if (RuntimeSafetyState.IsSafeMode || actor is null || actor.ProfileId != profile ||
            model.ProviderIdentity is not { IsLocal: false } identity || !Ids.Contains(identity.ProviderId) ||
            model.Name != ProviderModelDescriptor.RequestNameFor(identity.ProviderId, identity.ModelId) ||
            !model.Supports(ToolCapability.Text) ||
            Source(identity.ProviderId) is not OpenAiCompatibleModelProviderBase provider ||
            await ReadAsync(identity.ProviderId, token) is not { IsEnabled: true, PendingCredential: null } row ||
            row.Id != identity.ProviderId || row.Metadata.GetValueOrDefault("connectedProfile") != profile ||
            row.Metadata.TryGetValue("specifiedModel", out var specified) && !string.IsNullOrWhiteSpace(specified) && specified != identity.ModelId ||
            !Uri.TryCreate(row.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.UserInfo.Length + endpoint.Fragment.Length + endpoint.Query.Length != 0)
            throw new UnauthorizedAccessException("Choose a connected model in this profile to share a document.");
        await CheckAsync(token, true);
        return new(provider, identity, actor, row.Endpoint, row.UpdatedAt);
    }

    // Existing Task admission takes its context ceiling before storing the
    // original request. Interactive turns read from the same owner in Chat.
    internal async Task<int> ContextLimitAsync(ModelDescriptor model, int fallback, CancellationToken ct)
    {
        if (model.ProviderIdentity is null) return fallback;
        var preferences = await services.GetRequiredService<IChatModelPreferencesReader>()
            .ReadForChatAsync(model, profile, ct).ConfigureAwait(false);
        return preferences?.ContextFor(model, fallback) ?? fallback;
    }

    internal sealed record Choice(AppAiModelOption Option, string Name, string Endpoint, DateTimeOffset Revision)
    {
        internal int? Capacity { get; init; }
        internal bool Estimated { get; init; }
        internal int? Budget { get; init; }
    }

    internal async Task CheckBudgetAsync(Choice choice, string prompt, int outputTokens, CancellationToken ct)
    {
        await CheckAsync(ct, true);
        var key = HomeModelContextPolicyRepository.ProfileKey(profile,
            new ModelIdentity(choice.Option.ProviderId, choice.Name).StableKey);
        var repository = new HomeModelContextPolicyRepository(services.GetRequiredService<IHomeCoreStateStore>());
        var saved = await repository.GetAsync(key, ct);
        var allocation = HomeModelContextPolicy.ForCurrentWindow(saved, choice.Capacity, true, choice.Estimated);
        var limit = allocation?.EffectiveTokens ?? choice.Budget ?? choice.Capacity;
        // A conservative byte bound also reserves space for instructions and
        // the function schema. Do not infer the provider maximum from a budget.
        if (limit.HasValue && (long)System.Text.Encoding.UTF8.GetByteCount(prompt) + outputTokens + 1800 > limit.Value)
            throw new InvalidDataException("Choose shorter excerpts or review this model’s context limit.");
    }

    private async Task<IReadOnlyList<Choice>> ModelsAsync(ProviderConfiguration cfg, CancellationToken ct)
    {
        if (!cfg.IsEnabled || BaseUrl(cfg.Id, cfg.Endpoint) != cfg.Endpoint ||
            !cfg.Metadata.TryGetValue("connectedProfile", out var owner) || owner != profile) return [];
        await CheckAsync(ct, true);
        var models = await Source(cfg.Id).GetModelsAsync(ct);
        var host = new Uri(cfg.Endpoint).Authority;
        return models.Where(m => m.ProviderId == cfg.Id && !m.IsLocal && m.Supports(ToolCapability.Text) &&
                !string.IsNullOrWhiteSpace(m.Name) && m.Name.Length <= 256 && !UnsafeLabel(m.Name) && !UnsafeLabel(m.Label))
            .DistinctBy(m => m.Key).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new Choice(new(m.Key, m.Label + " · " + host, m.ProviderId, false, true),
                m.Name, cfg.Endpoint, cfg.UpdatedAt)
                {
                    Capacity = m.ContextWindow, Budget = m.Model.InitialCloudBudget,
                    Estimated = m.Model.Evidence?.Context == ModelEvidenceSource.Estimated
                }).ToArray();
    }

    internal async Task<bool> CheckToolsAsync(string id, string model, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (await ReadAsync(id, ct) is not { IsEnabled: true } cfg ||
                Source(id) is not OpenAiCompatibleModelProviderBase provider ||
                !(await ModelsAsync(cfg, ct)).Any(option => option.Name == model))
                throw new InvalidOperationException("Refresh this model before checking tools.");
            await CheckAsync(ct, true);
            var verified = await provider.CheckModelToolsAsync(model, profile, cfg.Endpoint, cfg.UpdatedAt, ct);
            await CheckAsync(ct, true);
            if (!verified) return false;
            // A negative catalogue declaration or ambiguous identity still wins.
            var refreshed = await provider.GetModelsAsync(ct);
            return refreshed.Any(item => item.ProviderId == id && item.Name == model &&
                item.Supports(ToolCapability.Tools));
        }
        finally { Gate.Release(); }
    }

    internal async Task<int> SaveAsync(string id, string endpoint, string key, string model, string title, string contextBudget, bool forget, CancellationToken ct)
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

            if (model.Length > 256 || title.Length > 96 || UnsafeLabel(model) || UnsafeLabel(title) ||
                title.Length > 0 && model.Length == 0 || model.Any(char.IsWhiteSpace) ||
                key.Length > 0 && (title.Contains(key, StringComparison.Ordinal) || model.Contains(key, StringComparison.Ordinal) ||
                    url.Contains(key, StringComparison.Ordinal)) ||
                HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(url + " " + model + " " + title))
                throw new ArgumentException();
            var metadata = new Dictionary<string, string>(current.Metadata) { ["connectedProfile"] = profile };
            metadata.Remove("contextBudget");
            if (contextBudget.Length > 0)
            {
                if (model.Length == 0 || !int.TryParse(contextBudget, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var budget) || budget < 1)
                    throw new ArgumentException();
                metadata["contextBudget"] = budget.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            metadata.Remove("specifiedModel");
            metadata.Remove("specifiedTitle");
            if (model.Length > 0) metadata["specifiedModel"] = model;
            if (title.Length > 0) metadata["specifiedTitle"] = title;
            var saved = current with
            {
                Endpoint = url, IsEnabled = true, AllowCloudFallback = false,
                Metadata = metadata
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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(2), ct)) return [];

        try
        {
            foreach (var id in Ids)
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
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

    private sealed class Lease : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) Gate.Release();
        }
    }

    // The reviewed connection is stable for exactly one authorised Dulche turn.
    internal async Task<IDisposable> AdmitAsync(Choice choice, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var id = choice.Option.ProviderId;
            if (await ReadAsync(id, ct) is not { IsEnabled: true } cfg ||
                cfg.UpdatedAt != choice.Revision || cfg.Endpoint != choice.Endpoint ||
                !cfg.Metadata.TryGetValue("connectedProfile", out var owner) || owner != profile ||
                choice.Option.Id != id + ":" + choice.Name) throw new UnauthorizedAccessException();
            await CheckAsync(ct, true);
            return new Lease();
        }
        catch { Gate.Release(); throw; }
    }
}
