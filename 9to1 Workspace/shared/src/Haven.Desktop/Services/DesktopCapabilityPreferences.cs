using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Home;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>Read only the current actor's canonical model profiles. Resolving
/// these owners lazily keeps the provider registry out of Home startup.</summary>
internal sealed class DesktopCapabilityPreferences(IServiceProvider services) : IDulcheCapabilityPreferences
{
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
