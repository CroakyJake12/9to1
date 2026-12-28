using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

/// <summary>Compose the shared editor coordinator with the authenticated
/// Home owner, existing model catalogue, route store and execution graph.</summary>
internal static class DesktopEditorAi
{
    internal static IAppAiCoordinatorFactory? Create(IServiceProvider services,
        HomeNativeWindowsComposition home, AuthenticatedResourceActor actor)
    {
        if (services.GetService<IAppAiCoordinatorFactory>() is { } registered) return registered;
        var providers = services.GetService<IModelProviderRegistry>();
        var graph = services.GetService<IExecutionEventRepository>();
        var modes = services.GetService<IModeRegistry>();
        var extensions = services.GetService<IExtensionRepository>();
        if (providers is null || graph is null || modes is null || extensions is null) return null;
        var caller = new HomePermissionCallerIdentity(
            actor.ActorId, actor.ActorId, actor.ProfileId, actor.AuthenticationRevision, true).Validate();
        var routes = new HomePersonalModelRoutes(
            home.Profiles, new HomeVersionedModelRouteRepository(home.StateStore), home.Resources);
        return new HomeAppAiServices(providers, home.StateStore, caller, graph,
            new HomeInvocationCatalogue(modes, extensions),
            personalRoutes: routes,
            modelSelectionSource: services.GetService<HomeModelSelectionSource>());
    }
}
