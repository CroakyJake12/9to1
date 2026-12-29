using CakeOS.Cui.Themes;
using Haven.Desktop.Views.Pages.Tasks;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using HavenOS.Home.Core;
using Avalonia.Controls;

namespace Haven.Desktop.Services;

/// <summary>Optional original selected-native-app observation supplied by the
/// actual unified host, with no route or action authority.</summary>
internal sealed class OriginalSpacesQuestionVisitSource
{
    private readonly Func<SpacesBrowseAppContentSession, BrowseAppContentRequest, AuthenticatedResourceActor, long,
        BrowseNativeWorkspace.OriginalSelectedNativeAppVisit?> _capture;
    private readonly Func<SpacesBrowseAppContentSession, BrowseAppContentRequest, AuthenticatedResourceActor, long,
        BrowseNativeWorkspace.OriginalSelectedNativeAppVisit, bool> _isCurrent;

    internal OriginalSpacesQuestionVisitSource(
        Func<SpacesBrowseAppContentSession, BrowseAppContentRequest, AuthenticatedResourceActor, long,
            BrowseNativeWorkspace.OriginalSelectedNativeAppVisit?> capture,
        Func<SpacesBrowseAppContentSession, BrowseAppContentRequest, AuthenticatedResourceActor, long,
            BrowseNativeWorkspace.OriginalSelectedNativeAppVisit, bool> isCurrent)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _isCurrent = isCurrent ?? throw new ArgumentNullException(nameof(isCurrent));
    }

    // Typed observation and recheck from the actual original unified host only.
    // Neither callback supplies authority, changes selection or opens a route.
    internal BrowseNativeWorkspace.OriginalSelectedNativeAppVisit? Capture(SpacesBrowseAppContentSession owner,
        BrowseAppContentRequest request, AuthenticatedResourceActor actor, long homeRevision) =>
        _capture(owner, request, actor, homeRevision);
    internal bool IsCurrent(SpacesBrowseAppContentSession owner, BrowseAppContentRequest request,
        AuthenticatedResourceActor actor, long homeRevision, BrowseNativeWorkspace.OriginalSelectedNativeAppVisit visit) =>
        _isCurrent(owner, request, actor, homeRevision, visit);
}

/// <summary>Native Haven presentation for the real Spaces surface. It borrows the
/// shared Home services and creates one distinct Spaces view owner per tab.</summary>
internal sealed class SpacesBrowseAppContentFactory : IBrowseAppContentFactory
{
    private readonly IServiceProvider _services;
    private readonly CancellationToken _hostLifetime, _appLifetime;
    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly Func<SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness> _bindTaskFrame;
    // The same typed host navigation contract the Home launcher already uses. Spaces reuses it rather
    // than inventing a second channel, so tab ownership, origin checks and retirement stay host-owned.
    private readonly Func<BrowseNavigationIntent, Task, bool>? _queueNavigation;
    private readonly Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>>? _openModelPicker;
    private readonly App? _actualApp;
    private readonly Window? _actualWindow;
    private OriginalSpacesQuestionVisitSource? _questionVisitSource;

    private SpacesBrowseAppContentFactory(IServiceProvider services, CancellationToken appLifetime, CancellationToken hostLifetime,
        Func<BrowseNavigationIntent, Task, bool>? queueNavigation,
        Func<SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness> bindTaskFrame,
        App? actualApp = null, Window? actualWindow = null, CuiThemePreferenceContext? interfaceTheme = null,
        Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>>? openModelPicker = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _appLifetime = appLifetime;
        _hostLifetime = hostLifetime;
        _queueNavigation = queueNavigation;
        _openModelPicker = openModelPicker;
        _actualApp = actualApp;
        _actualWindow = actualWindow;
        _interfaceTheme = interfaceTheme;
        _bindTaskFrame = bindTaskFrame;
    }

    internal static SpacesBrowseAppContentFactory BindOriginalSameProcess(IServiceProvider originalProvider,
        HomeNativeWindowsComposition sameHome, CancellationToken originalAppLifetime,
        CancellationToken originalHostLifetime,
        Func<BrowseNavigationIntent, Task, bool>? queueNavigation = null,
        App? actualApp = null, Window? actualWindow = null, CuiThemePreferenceContext? interfaceTheme = null,
        Func<CancellationToken, Task<Haven.Application.Haven.HavenSharedOpenResult>>? openModelPicker = null)
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(originalProvider, sameHome);
        ArgumentNullException.ThrowIfNull(originalProvider);
        originalAppLifetime.ThrowIfCancellationRequested();
        originalHostLifetime.ThrowIfCancellationRequested();
        if (!originalAppLifetime.CanBeCanceled || !originalHostLifetime.CanBeCanceled)
            throw new ArgumentException("Retain the actual native app and host lifetimes.");
        if ((actualApp is null) != (actualWindow is null))
            throw new ArgumentException("Retain the same actual App and native Window together.");
        return new(originalProvider, originalAppLifetime, originalHostLifetime, queueNavigation,
            page => NativeCanonicalTaskSceneReadiness.BindOriginalSameProcess(page, originalProvider, sameHome,
                originalProvider.GetRequiredService<HostLocalTaskActorSource>(), originalAppLifetime, originalHostLifetime),
            actualApp, actualWindow, interfaceTheme, openModelPicker);
    }

    /// <summary>Optional same-process read-only selected visit source. Existing
    /// compatibility/standalone constructors supply none and cannot observe one.</summary>
    internal void BindOriginalQuestionVisitSource(OriginalSpacesQuestionVisitSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_actualApp is null || _actualWindow is null)
            throw new InvalidOperationException("The original unified App and window are required for a selected question visit.");
        if (Interlocked.CompareExchange(ref _questionVisitSource, source, null) is not null)
            throw new InvalidOperationException("The original question visit source cannot be replaced.");
    }

    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _appLifetime.ThrowIfCancellationRequested();
        _hostLifetime.ThrowIfCancellationRequested();
        if (request.TabId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId))
            throw new UnauthorizedAccessException("Retain the original tab and authenticated Home profile.");
        if (request.Privacy != BrowserTabPrivacy.Standard)
            throw new NotSupportedException("Spaces is not available in a private browser session.");
        var session = new SpacesBrowseAppContentSession(request, _services, _hostLifetime, _queueNavigation, _bindTaskFrame, _appLifetime,
            _actualApp, _actualWindow, _interfaceTheme, _openModelPicker);
        if (Volatile.Read(ref _questionVisitSource) is { } source) session.BindOriginalQuestionVisitSource(source);
        return session;
    }
}
