using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>Reference checks over the actual registered native graph. This creates no Home,
/// model client, task producer, resource authority or native configuration.</summary>
internal sealed class GamesOriginalProjectTaskOwners
{
    private readonly IServiceProvider _provider;
    private readonly HomeNativeWindowsComposition _home;
    internal readonly ChatSessionService Chat;
    internal readonly TaskExecutionCoordinator Tasks;
    internal readonly HomeColdProjectReadReconciliation ProjectInputs;
    internal readonly SqliteTaskRunColdRecoveryJournal Journal;
    internal readonly HostLocalTaskActorSource TaskActors;
    internal readonly DeveloperTaskWorkspaceService Development;
    internal readonly IDeveloperWorkspaceStore Workspaces;
    internal readonly IContainerRepository Containers;
    internal readonly SpaceRegistry Spaces;
    internal readonly IModelProviderRegistry Models;
    internal readonly CapabilityRegistryService Capabilities;

    private GamesOriginalProjectTaskOwners(IServiceProvider provider, HomeNativeWindowsComposition home)
    {
        _provider = provider; _home = home;
        Chat = provider.GetRequiredService<ChatSessionService>();
        Tasks = provider.GetRequiredService<TaskExecutionCoordinator>();
        ProjectInputs = provider.GetRequiredService<HomeColdProjectReadReconciliation>();
        Journal = provider.GetRequiredService<SqliteTaskRunColdRecoveryJournal>();
        TaskActors = provider.GetRequiredService<HostLocalTaskActorSource>();
        Development = provider.GetRequiredService<DeveloperTaskWorkspaceService>();
        Workspaces = provider.GetRequiredService<IDeveloperWorkspaceStore>();
        Containers = provider.GetRequiredService<IContainerRepository>();
        Spaces = provider.GetRequiredService<SpaceRegistry>();
        Models = provider.GetRequiredService<IModelProviderRegistry>();
        Capabilities = provider.GetRequiredService<CapabilityRegistryService>();
    }

    internal static (GamesOriginalProjectTaskOwners? Owners, string Message) Inspect(
        IServiceProvider provider, HomeNativeWindowsComposition home)
    {
        // Missing configuration is an explicit unavailable capability. A mismatched graph is
        // reported too; neither case falls back to personal Chat or a newly constructed owner.
        try
        {
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(provider, home);
            if (provider.GetService<ITaskRunColdProjectResourceSource>() is null)
                return (null, "Project agents are not configured in this native host. The original project resource owner is unavailable.");
            var actual = new GamesOriginalProjectTaskOwners(provider, home);
            actual.DemandSame();
            return (actual, "Bind the saved project, load configured models and review the instruction before starting a task.");
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            return (null, "Project agents are unavailable in this native host: " + error.Message);
        }
    }

    internal void DemandSame()
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_provider, _home);
        if (!ReferenceEquals(_provider.GetService<ChatSessionService>(), Chat)
            || !ReferenceEquals(_provider.GetService<TaskExecutionCoordinator>(), Tasks)
            || !ReferenceEquals(_provider.GetService<HomeColdProjectReadReconciliation>(), ProjectInputs)
            || !ReferenceEquals(_provider.GetService<ITaskRunColdProjectResourceSource>(), ProjectInputs)
            || !ReferenceEquals(_provider.GetService<SqliteTaskRunColdRecoveryJournal>(), Journal)
            || !ReferenceEquals(_provider.GetService<HostLocalTaskActorSource>(), TaskActors)
            || !ReferenceEquals(_provider.GetService<DeveloperTaskWorkspaceService>(), Development)
            || !ReferenceEquals(_provider.GetService<IDeveloperWorkspaceStore>(), Workspaces)
            || !ReferenceEquals(_provider.GetService<IContainerRepository>(), Containers)
            || !ReferenceEquals(_provider.GetService<SpaceRegistry>(), Spaces)
            || !ReferenceEquals(_provider.GetService<IModelProviderRegistry>(), Models)
            || !ReferenceEquals(_provider.GetService<CapabilityRegistryService>(), Capabilities)
            || !Tasks.HasOriginalColdRecoveryComposition(Journal, Journal)
            || !Tasks.HasOriginalColdResumeComposition(Chat)
            || !ReferenceEquals(Journal.RequireOriginalProjectResourceSource(), ProjectInputs)
            || !Journal.HasOriginalProjectResourceSource(ProjectInputs)
            || !ProjectInputs.HasOriginalColdProjectComposition(Journal, TaskActors)
            || !Development.IsBoundToOriginalCanonicalOwner(Tasks))
            throw new UnauthorizedAccessException("The original Games project, task, model or Home owners changed. Reopen Games before submitting a task.");
    }

    internal Task PresentOriginalProjectReadAsync(string requestId, AuthenticatedResourceActor expectedActor,
        Action demandCurrent, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(expectedActor); ArgumentNullException.ThrowIfNull(demandCurrent);
        return Dispatcher.UIThread.InvokeAsync<Task>(() =>
        {
            token.ThrowIfCancellationRequested(); DemandSame(); demandCurrent();
            var approvals = _provider.GetService<HomeNativeApprovalWindowOwner>();
            if (approvals is null || !approvals.IsBoundToOriginalComposition(_home))
                throw new InvalidOperationException("The original Home project READ review window is unavailable. Reopen Games in the configured native host.");
            // The original Home source supplied this ID and actor. Do not choose from
            // unrelated pending requests or decide/extend a grant in Games.
            return approvals.OpenOriginalAsync(requestId, token, expectedActor: expectedActor);
        }, DispatcherPriority.Normal, token).GetTask().Unwrap();
    }

    internal Func<string, CancellationToken, Task<DeveloperProjectReference>>? CreateRegistration(
        CancellationToken hostLifetime)
    {
        var selections = _provider.GetService<FilesDeveloperOriginalSourceSelection>();
        var reads = _provider.GetService<IDeveloperProjectOriginalReadAdmissionSource>();
        var scopes = _provider.GetService<FilesDeveloperOriginalSetupScopeSource>();
        var journal = _provider.GetService<HomeDeveloperProjectSetupJournal>();
        var permissions = _provider.GetService<IDeveloperProjectOriginalSetupPermissionSource>();
        var producer = _provider.GetService<FilesDeveloperOriginalFolderSetupProducer>();
        var files = _provider.GetService<NativeFilesWorkspaceService>();
        if (selections is null || reads is null || scopes is null || journal is null
            || permissions is null || producer is null || files is null) return null;
        var approvals = _provider.GetService<HomeNativeApprovalWindowOwner>();
        // The maintained adapter retains one registration attempt and its actual identities
        // across uncertain outcomes. It does not copy the owner's source into another project.
        var registration = new DeveloperManualProjectEntryAdapter(selections, reads, scopes, journal,
            permissions, producer, Workspaces, approvals is null ? null : PresentReviewAsync);
        return async (root, token) =>
        {
            DemandSame(); hostLifetime.ThrowIfCancellationRequested();
            var configuration = await files.GetConfigurationAsync(token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
            DemandSame(); hostLifetime.ThrowIfCancellationRequested();
            if (!configuration.AppFolders.TryGetValue("write", out var destination) || destination.Value == Guid.Empty)
                throw new InvalidOperationException("The configured Files workspace has no canonical registration destination.");
            return await registration.RegisterExistingFolderAsync(configuration.StoreId, destination.Value, root, token)
                .ConfigureAwait(false);
        };

        Task PresentReviewAsync(string requestId, CancellationToken token) =>
            Dispatcher.UIThread.InvokeAsync<Task>(() =>
            {
                token.ThrowIfCancellationRequested(); hostLifetime.ThrowIfCancellationRequested(); DemandSame();
                if (!approvals!.IsBoundToOriginalComposition(_home))
                    throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                return approvals.OpenOriginalAsync(requestId, hostLifetime);
            }, DispatcherPriority.Normal, token).GetTask().Unwrap();
    }
}
