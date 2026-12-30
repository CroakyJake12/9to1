using Dulche.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Home;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>Read only the current actor's canonical model profiles. Resolving
/// these owners lazily keeps the provider registry out of Home startup.</summary>
internal sealed class DesktopCapabilityPreferences(IServiceProvider services) : IDulcheCapabilityPreferences, IChatModelPreferencesReader
{
    public async Task<SelectedCloudModel?> SelectedCloudAsync(CancellationToken token)
    {
        if (services.GetService<IPrivacyPreferenceStore>() is not { } privacy || privacy.Current.LocalOnlyMode ||
            services.GetService<IAuthenticatedResourceActorSource>() is not { } actors ||
            services.GetService<HomeModelSelectionSource>() is not { } selection) return null;
        var actor = await actors.GetCurrentAsync(token).ConfigureAwait(false);
        if (actor is null || string.IsNullOrWhiteSpace(actor.ProfileId) ||
            string.IsNullOrWhiteSpace(actor.AuthenticationRevision)) return null;

        // The configured projection reads the saved primary only. Full route
        // resolution would recursively request provider catalogues and fallbacks.
        var row = await selection.ResolveConfiguredAsync(0, token).ConfigureAwait(false);
        if (row is not { ScopeName: "User", RouteRevision: > 0, LocalityKnown: true, IsLocal: false,
                ProviderId: { Length: > 0 }, ModelId: { Length: > 0 and <= 256 } } ||
            row.ModelId.Any(char.IsControl) || row.Actor != actor || row.ScopeId != actor.ProfileId ||
            row.AuthenticationRevision != actor.AuthenticationRevision ||
            actor != await actors.GetCurrentAsync(token).ConfigureAwait(false) || privacy.Current.LocalOnlyMode)
            return null;
        return new(actor, row.ProviderId, row.ModelId, row.RouteId, row.RouteRevision);
    }

    public async Task<ChatModelPreferences?> ReadForChatAsync(ModelDescriptor model, string? expectedProfile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model.ProviderIdentity is not { } id) return null;
        var home = services.GetService<IHomeCoreStateStore>();
        var actors = services.GetService<IAuthenticatedResourceActorSource>();
        if (home is null || actors is null)
        {
            if (expectedProfile is not null) throw new UnauthorizedAccessException("The active profile is unavailable.");
            return null;
        }
        var actor = await actors.GetCurrentAsync(token).ConfigureAwait(false);
        if (expectedProfile is not null && (actor?.ProfileId != expectedProfile || string.IsNullOrWhiteSpace(expectedProfile)))
            throw new UnauthorizedAccessException("The active profile changed. Reopen the conversation.");
        if (actor is null || string.IsNullOrWhiteSpace(actor.ProfileId)) return null;
        var profile = actor.ProfileId;
        var key = new ModelIdentity(id.ProviderId, id.ModelId).StableKey;
        var contexts = new HomeModelContextPolicyRepository(home);
        var responses = new HomeModelResponseSettingsRepository(home);
        var context = await contexts.GetAsync(HomeModelContextPolicyRepository.ProfileKey(profile, key), token)
            .ConfigureAwait(false);
        var settings = await responses.GetAsync(HomeModelResponseSettingsRepository.ProfileKey(profile, key), token)
            .ConfigureAwait(false);
        if (actor != await actors.GetCurrentAsync(token).ConfigureAwait(false) ||
            settings is not null && (settings.ProfileId != profile || settings.ModelStableKey != key))
            throw new UnauthorizedAccessException("The current model profile changed during the read.");
        var learned = services.GetService<DulcheCapabilityResolver>()?.LearnedContext(model);
        var allocation = HomeModelContextPolicy.ForCurrentWindow(context, learned ?? model.ReportedContextWindow,
            remote: !id.IsLocal, estimated: learned is null && model.Evidence?.Context == ModelEvidenceSource.Estimated);
        return new ChatModelPreferences(id, allocation?.EffectiveTokens, checked((int?)settings?.OutputLimitTokens),
            (double?)settings?.Temperature, (double?)settings?.RepetitionPenalty, settings?.RepeatReasoning == true)
            { LearnedContextLimit = learned };
    }

    public async Task<IReadOnlyDictionary<string, ModelCapabilityPreference>> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<string, ModelCapabilityPreference>(StringComparer.Ordinal);
        if (services.GetService<IHomeCoreStateStore>() is not { } home ||
            services.GetService<IAuthenticatedResourceActorSource>() is not { } actors) return result;
        var actor = await actors.GetCurrentAsync(token).ConfigureAwait(false);
        if (actor is null || string.IsNullOrWhiteSpace(actor.ProfileId)) return result;
        var profiles = await new HomeModelProfileRepository(home).ListAsync(actor.ProfileId, token).ConfigureAwait(false);
        if (actor != await actors.GetCurrentAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("The active model profile changed during discovery.");
        foreach (var profile in profiles)
        {
            if (profile.ProfileId != actor.ProfileId || profile.CapabilityPreference is not { } preference) continue;
            if (!result.TryAdd(preference.Route, preference))
                throw new InvalidDataException("Multiple model profiles requested overrides for one route.");
        }
        return result;
    }
}
