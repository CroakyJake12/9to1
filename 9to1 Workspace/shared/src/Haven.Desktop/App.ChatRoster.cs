#if !ANDROID
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Assistants.Canonical;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    /// <summary>Read the current personal catalogue from the process-owned Home
    /// lease. Opening or retiring an Assistants page cannot issue or revoke it.</summary>
    internal Task<AssistantCatalogueObservation> ReadChatRosterAsync(CancellationToken caller) =>
        ReadAssistantDataAsync<AssistantCatalogueObservation>(caller, DenAssistantCanonicalBridge.ReadRosterAsync,
            missing => new([], [new("Definitions", AssistantSupportState.NotConfigured,
                missing ? "Create an assistant to get started." : "Complete Spaces setup in this Home profile.")]));

    internal Task<(AssistantCatalogueObservation Roster, CapabilityOriginalCatalogueObservation? Tools)>
        ReadTeamSourcesAsync(bool includeTools, CancellationToken caller) =>
        ReadAssistantDataAsync<(AssistantCatalogueObservation, CapabilityOriginalCatalogueObservation?)>(
            caller, async (factory, actor, scope, retain, token) =>
            {
                var roster = await DenAssistantCanonicalBridge.ReadRosterAsync(factory, actor, scope, retain, token)
                    .ConfigureAwait(false);
                if (!includeTools) return (roster, null);
                var actual = await ReadProtectedChatToolsAsync(actor, scope, retain, token).ConfigureAwait(false);
                return (roster, actual);
            }, _ => throw new InvalidOperationException("Open the Assistants catalogue in the current Home profile."));

    // Composer discovery borrows the existing read-only Home lease even
    // when there is no active team. Do not initialize a missing store or
    // inspect unrelated Assistant definitions to populate an Add menu.
    internal Task<IReadOnlyList<CapabilityDefinition>> ReadChatToolChoicesAsync(CancellationToken caller) =>
        ReadAssistantDataAsync<IReadOnlyList<CapabilityDefinition>>(caller, async (_, actor, scope, retain, token) =>
        {
            var catalogue = await ReadProtectedChatToolsAsync(actor, scope, retain, token).ConfigureAwait(false);
            return catalogue.Definitions;
        }, _ => []);

    private async Task<CapabilityOriginalCatalogueObservation> ReadProtectedChatToolsAsync(
        AuthenticatedResourceActor actor, Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        var services = _services ?? throw new InvalidOperationException("Home closed while resolving tools.");
        var registry = services.GetRequiredService<CapabilityRegistryService>();
        var catalogue = services.GetRequiredService<ICapabilityOriginalRepositoryReadSource>();
        var actual = await registry.DiscoverWithinOriginalSourceAsync(catalogue, actor,
            CapabilityRegistryCatalog.CurrentPlatform, scope, retain, token).ConfigureAwait(false);
        if (!registry.IsIssuedOriginalCatalogue(actual) || actual.Actor != actor)
            throw new UnauthorizedAccessException("The current profile did not issue this tool catalogue.");
        return actual;
    }

    internal Task<IReadOnlySet<Guid>> ReadAssistantChatIdsAsync(CancellationToken caller) =>
        ReadAssistantDataAsync<IReadOnlySet<Guid>>(caller, DenAssistantCanonicalBridge.ReadReservedChatsAsync,
            missing => missing ? new HashSet<Guid>() :
                throw new InvalidOperationException("Home cannot verify the ownership of older conversations."));

    private Task<T> ReadAssistantDataAsync<T>(CancellationToken caller,
        Func<HomePersonalDenFactory, AuthenticatedResourceActor, Action<Action>, Action<Task>, CancellationToken, Task<T>> read,
        Func<bool, T> unavailable) =>
        _originalAppWork.RunAsync<T>(async original =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            var token = lifetime.Token;
            var services = _services ?? throw new InvalidOperationException("Haven is still starting.");
            var home = _actualWindowsHome ?? throw new InvalidOperationException("Home is still starting.");
            var host = _actualAssistantPersonalDen ?? throw new InvalidOperationException("The personal Den is unavailable.");
            void DemandCurrent()
            {
                token.ThrowIfCancellationRequested();
                original.DemandPublication();
                if (!ReferenceEquals(services, _services) || !ReferenceEquals(home, _actualWindowsHome) ||
                    !ReferenceEquals(host, _actualAssistantPersonalDen) || home.OriginalStartTask?.IsCompletedSuccessfully != true ||
                    home.OriginalCloseTask is not null || home.OriginalProcessRetirementRequestTask is not null)
                    throw new UnauthorizedAccessException("The Assistants catalogue is not current. Reopen the roster.");
                WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home);
            }
            void Scope(Action body) => AcquireOriginalAppSynchronous(original, () =>
            {
                DemandCurrent();
                body();
                return true;
            });
            var reads = new List<Task>();
            void Retain(Task actual)
            {
                lock (_actualStartupAcquisitionGate)
                    if (_actualAssistantAcquisitionSources.Add(actual)) reads.Add(actual);
            }
            try
            {
                DemandCurrent();
                var dependency = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                    () => ObserveOriginalAssistantSpacesDependencyAsync(original, services, home, token)));
                DemandCurrent();
                if (!dependency.IsObserved) return unavailable(false);
                var actor = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                    () => home.Profiles.GetCurrentAsync(Scope, Retain, token).AsTask()));
                DemandCurrent();
                if (actor is null || actor.AccountId is not null || actor.OrganisationId is not null ||
                    !ReferenceEquals(host, services.GetRequiredService<OriginalAssistantPersonalDenHost>()))
                    throw new UnauthorizedAccessException("A verified personal Home profile is required for this roster.");

                // Selecting Team is a read. Do not create a Den, import ownership or
                // subscribe to a page-owned controller just to discover definitions.
                if (!AcquireOriginalAppSynchronous(original, host.HasManifest))
                    return unavailable(true);
                await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                    () => host.OpenExistingWithinOriginalSourceAsync(Scope, Retain, token)));
                DemandCurrent();
                var factory = AcquireOriginalAppSynchronous(original, services.GetRequiredService<HomePersonalDenFactory>);
                var result = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                    () => read(factory, actor, Scope, Retain, token)));
                DemandCurrent();
                return result;
            }
            finally
            {
                // Keep faults and pending tasks for the original close owner. Do
                // not retain a complete copy of every successfully read catalogue.
                lock (_actualStartupAcquisitionGate)
                    foreach (var readSource in reads)
                        if (readSource.IsCompletedSuccessfully) _actualAssistantAcquisitionSources.Remove(readSource);
            }
        });
}
#endif
