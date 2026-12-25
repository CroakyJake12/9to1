using Avalonia.Threading;
using Haven.Core;
using HavenOS.Home;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Opens a recorded permission activity receipt in its Home Permissions destination.
/// The router only navigates to the receipt owner; it never grants, edits or widens access.</summary>
internal sealed class HomeEventsPermissionLinkRouter(
    Func<CancellationToken, Task> admit,
    Func<bool> isCurrent,
    Func<AppContentAddress, Task, bool> queue,
    Func<Task> actionsIdle) : IHomeDeepLinkRouter
{
    internal static readonly AppContentAddress PermissionsAddress =
        AppContentAddress.Parse("browse://home/settings/settings-permissions");

    public async Task<HomeFeatureNavigationResult> OpenAsync(HomeDeepLink link, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var request = new HomeFeatureNavigationRequest(link.TargetRouteId ?? string.Empty, link.OwnerApp,
            link.ObjectId, link.Action);
        if (link.Destination != HomeRoute.Permissions ||
            link.TargetRouteId != HomeFeatureRouteIds.Permissions ||
            link.OwnerApp != "home.permissions")
            return new(false, "EventUnavailable", "This activity has no available linked object.", request, false);
        var dispatch = Dispatcher.UIThread.InvokeAsync<Task<HomeFeatureNavigationResult>>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await admit(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!isCurrent())
                return new HomeFeatureNavigationResult(false, "Unavailable",
                    "The Home profile changed. Reopen Home to view this activity.", request);
            var accepted = queue(PermissionsAddress, actionsIdle());
            return new HomeFeatureNavigationResult(accepted, accepted ? "Queued" : "NavigationRefused",
                accepted ? "Opening Permissions in Home." : "The browser cannot open Permissions right now.",
                request, !accepted);
        }).GetTask();
        var actual = await dispatch.ConfigureAwait(false);
        return await actual.ConfigureAwait(false);
    }
}
