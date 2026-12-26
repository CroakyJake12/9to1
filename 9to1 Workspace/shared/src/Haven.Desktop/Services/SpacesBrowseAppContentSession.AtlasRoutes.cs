using Haven.Core;
using Avalonia.Threading;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private sealed record PublishedAtlasRoute(
        SpacesAtlasSurfacePage Page,
        SpacesAtlasSurfaceKind Kind,
        AppContentAddress Address);

    private PublishedAtlasRoute? _publishedAtlasRoute;

    internal static AppContentAddress CreateAtlasSurfaceRouteAddress(SpacesAtlasSurfaceKind kind) =>
        AppContentAddress.Parse($"9to1://spaces/atlas/{SpacesAtlasSurfacePage.GetCanonicalSurfaceId(kind)}");

    internal static bool TryReadAtlasSurfaceRoute(AppContentAddress address, out SpacesAtlasSurfaceKind kind)
    {
        kind = default;
        var segments = address.ResourceSegments;
        if (segments.Count == 0 || !string.Equals(segments[0], "atlas", StringComparison.Ordinal))
            return false;
        if (segments.Count != 2 || !SpacesAtlasSurfacePage.TryParseCanonicalSurfaceId(segments[1], out kind))
            throw new FormatException("The requested Spaces Atlas surface route is invalid.");
        return true;
    }

    private Task<bool> TryRestoreRequestedAtlasSurfaceAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!TryReadAtlasSurfaceRoute(_request.Address, out var kind))
            return Task.FromResult(false);
        OpenAtlasSurfaceOnUi(kind, SpacesAtlasSurfaceSnapshot.Empty, dispatch: null);
        return Task.FromResult(true);
    }

    internal SpacesAtlasSurfacePage OpenAtlasSurfaceOnUi(
        SpacesAtlasSurfaceKind kind,
        SpacesAtlasSurfaceSnapshot? snapshot = null,
        Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        var home = _spacesPage ?? throw new InvalidOperationException("The retained Spaces workspace region is unavailable for Atlas surfaces.");
        var page = new SpacesAtlasSurfacePage(kind, snapshot, dispatch);
        if (!home.TryMountSpaceWorkspace(page))
            throw new InvalidOperationException("The retained Spaces workspace region refused the Atlas surface mount.");
        SetRootContent(home);
        var address = CreateAtlasSurfaceRouteAddress(kind);
        lock (_gate)
        {
            _publishedAtlasRoute = new(page, kind, address);
            _publishedDetailsRoute = null;
            _publishedBuilderRoute = null;
            _publishedChatRoute = null;
#if !ANDROID
            _publishedAssistantRoute = null;
#endif
            _publishedTaskRoute = null;
            _publishedResearchRoute = null;
            _publishedShoppingRoute = null;
            _chatPage = null;
            _address = address;
            _routeEpoch++;
        }
        if (ReferenceEquals(_root.Content, home) && ReferenceEquals(home.SpaceWorkspaceContent, page))
            home.NotifyNavigationPublished();
        PublishStateChanged();
        return page;
    }
}
