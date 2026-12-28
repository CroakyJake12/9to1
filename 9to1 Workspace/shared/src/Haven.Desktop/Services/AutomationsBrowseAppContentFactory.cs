#if !ANDROID
using Avalonia.Controls;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Views.Pages.Automations;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>Mounts the existing protected Automation library/graph editor as a native tab.
/// Its canonical repository, Home reviews and scheduler remain process-owned.</summary>
internal sealed class AutomationsBrowseAppContentFactory : IBrowseAppContentFactory
{
    private readonly IServiceProvider _provider;
    private readonly HomeNativeWindowsComposition _home;
    private readonly Window _window;
    private readonly CancellationToken _appLifetime, _hostLifetime;
    private AutomationsBrowseAppContentFactory(IServiceProvider provider, HomeNativeWindowsComposition home,
        Window window, CancellationToken appLifetime, CancellationToken hostLifetime)
    { _provider = provider; _home = home; _window = window; _appLifetime = appLifetime; _hostLifetime = hostLifetime; }

    internal static AutomationsBrowseAppContentFactory BindOriginalSameProcess(IServiceProvider provider,
        HomeNativeWindowsComposition home, Window window, CancellationToken appLifetime, CancellationToken hostLifetime)
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(provider, home);
        ArgumentNullException.ThrowIfNull(window);
        if (!appLifetime.CanBeCanceled || !hostLifetime.CanBeCanceled)
            throw new ArgumentException("Retain the actual App and window lifetimes.");
        appLifetime.ThrowIfCancellationRequested(); hostLifetime.ThrowIfCancellationRequested();
        return new(provider, home, window, appLifetime, hostLifetime);
    }

    internal static NativeAppContentRegistration Registration(IBrowseAppContentFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var mode = BuiltInModeSeed.Modes.Single(value => value.Key == "automations");
        return new(mode.Id, mode.Key, HavenAppRouteKind.Automations, factory);
    }

    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _appLifetime.ThrowIfCancellationRequested(); _hostLifetime.ThrowIfCancellationRequested();
        if (request.TabId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId))
            throw new UnauthorizedAccessException("Retain the original Automation tab and Home profile.");
        if (request.Privacy != BrowserTabPrivacy.Standard)
            throw new NotSupportedException("Device-local Automations is unavailable in private tabs.");
        if (request.Address.Namespace != AppContentNamespace.NativeApp || request.Address.Authority != "automations" ||
            request.Address.ResourceSegments.Count != 0)
            throw new NotSupportedException("Open the canonical 9to1://automations workspace.");
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_provider, _home);
        return new OriginalWorkspaceTab(request, _provider, _home, _appLifetime, _hostLifetime,
            "Automations", "automation", (ledger, actor, retain) =>
            {
                var source = ledger.Invoke(_provider.GetRequiredService<ICanonicalAutomationLibraryOriginalReadSource>);
                var writer = ledger.Invoke(_provider.GetRequiredService<ICanonicalAutomationDefinitionOriginalProcessSource>);
                var library = ledger.Invoke(_provider.GetRequiredService<App.ToolLibrarySource>);
                return ledger.Invoke(() => OriginalAutomationLibraryDesktopPage.BindOriginal(source, _home.Profiles,
                    _window, _appLifetime, _hostLifetime, retain, writer, expectedActor: actor, library: library));
            });
    }
}
#endif
