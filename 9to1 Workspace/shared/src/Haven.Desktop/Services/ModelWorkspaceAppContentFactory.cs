#if !ANDROID
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Views.Pages.Training;
using Haven.Desktop.Views.Pages.Voice;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>Registers concrete first-party model workspaces on the same
/// profile, original-tab lifetime and route policy as other native apps.</summary>
internal sealed class ModelWorkspaceAppContentFactory : IBrowseAppContentFactory
{
    private readonly IServiceProvider _services;
    private readonly HomeNativeWindowsComposition _home;
    private readonly CancellationToken _app, _host;
    private readonly ModeDefinition _mode;
    private Func<AuthenticatedResourceActor, WorkspaceAction, BrowseAppContentRequest, ILocalWorkspaceContent>? LocalPage { get; init; }
    private Func<AuthenticatedResourceActor, WorkspaceAction, Guid?, ILocalWorkspaceContent>? PlannerPage { get; init; }
    private Func<BrowseAppContentRequest, OriginalWorkspaceTab.CreatePage>? NativePage { get; init; }

    private static bool IsRoot(BrowseAppContentRequest request) =>
        request.Privacy == BrowserTabPrivacy.Standard &&
        request.Address.Namespace == AppContentNamespace.NativeApp && request.Address.ResourceSegments.Count == 0;

    internal static NativeAppContentRegistration Native(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host, string key, string title, HavenAppRouteKind kind,
        Func<BrowseAppContentRequest, OriginalWorkspaceTab.CreatePage> open)
    {
        var mode = BuiltInModeSeed.Modes.Single(item => item.Key == key);
        return new(mode.Id, mode.Key, kind,
            new ModelWorkspaceAppContentFactory(services, home, app, host, mode with { Name = title }) { NativePage = open })
        {
            RecognizesRequest = request => IsRoot(request) && request.Address.Authority == key
        };
    }

    internal static NativeAppContentRegistration Planner(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host,
        Func<AuthenticatedResourceActor, WorkspaceAction, Guid?, ILocalWorkspaceContent> open)
    {
        var mode = BuiltInModeSeed.Modes.Single(item => item.Key == "plan");
        return new(mode.Id, mode.Key, HavenAppRouteKind.Plan,
            new ModelWorkspaceAppContentFactory(services, home, app, host, mode with { Name = "Planner" }) { PlannerPage = open })
        {
            // The registry can prove no owner was acquired for an invalid Planner
            // route or private request. The actual factory independently enforces
            // the very same grammar and the original local-profile admission.
            RecognizesRequest = request => request.Privacy == BrowserTabPrivacy.Standard &&
                PlannerTaskAddress.TryReadRoute(request.Address, out _)
        };
    }

    internal static NativeAppContentRegistration Local(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host, string key, string title, HavenAppRouteKind kind,
        Func<AuthenticatedResourceActor, WorkspaceAction, ILocalWorkspaceContent> open) =>
        Local(services, home, app, host, key, title, kind, (actor, run, _) => open(actor, run));

    internal static NativeAppContentRegistration Local(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host, string key, string title, HavenAppRouteKind kind,
        Func<AuthenticatedResourceActor, WorkspaceAction, BrowseAppContentRequest, ILocalWorkspaceContent> open)
    {
        var mode = BuiltInModeSeed.Modes.Single(item => item.Key == key);
        return new(mode.Id, mode.Key, kind,
            new ModelWorkspaceAppContentFactory(services, home, app, host, mode with { Name = title }) { LocalPage = open })
            { RecognizesRequest = IsRoot };
    }

    private ModelWorkspaceAppContentFactory(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host, ModeDefinition mode)
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home);
        if (!app.CanBeCanceled || !host.CanBeCanceled)
            throw new ArgumentException("Retain the application and window lifetimes.");
        _services = services;
        _home = home;
        _app = app;
        _host = host;
        _mode = mode;
    }

    internal static NativeAppContentRegistration Train(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host)
    {
        var mode = BuiltInModeSeed.Modes.Single(item => item.Key == "train");
        return new(mode.Id, mode.Key, HavenAppRouteKind.Training,
            new ModelWorkspaceAppContentFactory(services, home, app, host, mode)) { RecognizesRequest = IsRoot };
    }

    internal static NativeAppContentRegistration Voice(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken app, CancellationToken host)
    {
        var mode = BuiltInModeSeed.Modes.Single(item => item.Key == "vision");
        return new(mode.Id, mode.Key, HavenAppRouteKind.Vision,
            new ModelWorkspaceAppContentFactory(services, home, app, host, mode)) { RecognizesRequest = IsRoot };
    }

    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _app.ThrowIfCancellationRequested();
        _host.ThrowIfCancellationRequested();
        if (request.TabId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId) ||
            request.Privacy != BrowserTabPrivacy.Standard || request.Address.Namespace != AppContentNamespace.NativeApp ||
            request.Address.Authority != _mode.Key)
            throw new NotSupportedException("Open this workspace from Apps in a standard tab.");
        Guid? initialTask = null;
        // Only the registered Planner owner admits its exact task resource grammar.
        // All other model workspaces keep their root-only restriction.
        if (PlannerPage is not null ? !PlannerTaskAddress.TryReadRoute(request.Address, out initialTask)
            : request.Address.ResourceSegments.Count != 0)
            throw new NotSupportedException("That workspace destination is unavailable.");
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
        if (NativePage is not null)
            return new OriginalWorkspaceTab(request, _services, _home, _app, _host, _mode.Name, _mode.IconKey, NativePage(request));
        return new OriginalWorkspaceTab(request, _services, _home, _app, _host, _mode.Name, _mode.IconKey,
            (ledger, actor, retain) => ledger.Invoke(() =>
            {
                var host = new LocalWorkspaceContent(_home.Profiles, actor, run => PlannerPage?.Invoke(actor, run, initialTask)
                    ?? LocalPage?.Invoke(actor, run, request) ?? _mode.Key switch
                {
                    "vision" => new VoiceWorkspace(_services.GetRequiredService<IProviderModelClient>(),
                        _services.GetRequiredService<ICallCoordinator>(), _services.GetRequiredService<ISpeechModelManager>(), run),
                    "train" => new TrainPage(_services.GetRequiredService<DulcheLocalClient>(),
                        _services.GetRequiredService<IAppPaths>())
                    {
                        RunInTab = run,
                        WorkflowApproval = new TrainWorkflowApproval(_home, actor,
                            _services.GetRequiredService<HomeNativeApprovalWindowOwner>())
                    },
                    _ => throw new NotSupportedException("This workspace has no registered implementation.")
                });
                retain(host);
                return host;
            }));
    }
}
#endif
