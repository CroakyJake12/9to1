#if !ANDROID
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
        _originalAppWork.RunAsync<AssistantCatalogueObservation>(async original =>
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
            void Retain(Task actual)
            {
                lock (_actualStartupAcquisitionGate) _actualAssistantAcquisitionSources.Add(actual);
            }
            DemandCurrent();
            var dependency = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                () => ObserveOriginalAssistantSpacesDependencyAsync(original, services, home, token)));
            DemandCurrent();
            if (!dependency.IsObserved) return NotReady("Complete Spaces setup in this Home profile.");
            var actor = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                () => home.Profiles.GetCurrentAsync(Scope, Retain, token).AsTask()));
            DemandCurrent();
            if (actor is null || actor.AccountId is not null || actor.OrganisationId is not null ||
                !ReferenceEquals(host, services.GetRequiredService<OriginalAssistantPersonalDenHost>()))
                throw new UnauthorizedAccessException("A verified personal Home profile is required for this roster.");

            // Selecting Team is a read. Do not create a Den, import ownership or
            // subscribe to a page-owned controller just to discover definitions.
            if (!AcquireOriginalAppSynchronous(original, host.HasManifest))
                return NotReady("Create an assistant to get started.");
            await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                () => host.OpenExistingWithinOriginalSourceAsync(Scope, Retain, token)));
            DemandCurrent();
            var factory = AcquireOriginalAppSynchronous(original, services.GetRequiredService<HomePersonalDenFactory>);
            var result = await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
                () => DenAssistantCanonicalBridge.ReadRosterAsync(factory, actor, Scope, Retain, token)));
            DemandCurrent();
            return result;
        });

    private static AssistantCatalogueObservation NotReady(string reason) =>
        new([], [new("Definitions", AssistantSupportState.NotConfigured, reason)]);
}
#endif
