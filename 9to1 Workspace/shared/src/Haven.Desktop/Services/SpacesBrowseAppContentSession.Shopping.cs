using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Shopping;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

// Shopping workspace routing (Specification s4.B.a.ii.6). The Shopping
// Space opens its dedicated workspace in the shared Spaces region;
// product candidates appear only when a provider supplies them, so
// the surface honestly shows the spec's result-free state meanwhile.
internal sealed partial class SpacesBrowseAppContentSession
{
    private ShoppingWorkspacePage? _shoppingPage;
    private long _shoppingPublishedEpoch;
    private sealed record PublishedShoppingRoute(ShoppingWorkspacePage Page, AppContentAddress Address);
    private PublishedShoppingRoute? _publishedShoppingRoute;

    private bool IsShoppingMountedCurrent() => !_closing && !_token.IsCancellationRequested && _shoppingPage is { } page &&
        _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ShoppingSpaceId &&
        ReferenceEquals(_spacesPage.SpaceWorkspaceContent, page) && _shoppingPublishedEpoch == _routeEpoch;

    private Task<IReadOnlyList<SpacesHomeSidebarRow>> ReadShoppingSidebarAsync(SpacesHomeSelection selection, CancellationToken token)
    {
        _ = token;
        IReadOnlyList<SpacesHomeSidebarRow> rows = selection.Id != SpaceRegistry.ShoppingSpaceId ? [] :
        [
            new("shopping:candidates", "Candidates", "cart", "Shopping", "candidates", true),
            new("shopping:compare", "Compare selected", "columns", "Shopping", "compare", true),
            new("shopping:shortlists", "Saved shortlists", "bookmark", "Shopping", "shortlists", true),
            new("shopping:settings", "Space settings", "settings", "Shopping", "settings", true)
        ];
        return Task.FromResult(rows);
    }

    private async Task OpenShoppingSidebarAsync(string id, CancellationToken token)
    {
        switch (id)
        {
            case "shopping:candidates":
                await OpenShoppingWorkspaceAsync("candidates", token);
                return;
            case "shopping:compare":
            case "shopping:shortlists":
                await OpenShoppingWorkspaceAsync("compare", token);
                return;
            case "shopping:settings":
                _spacesPage?.Controller.ReportWorkspaceActionRefusal("Open Space settings from the sliders menu at the bottom of the sidebar.");
                return;
            default:
                throw new SpacesWorkspaceActionRefusal("This Shopping sidebar destination is unavailable.");
        }
    }

    private async Task OpenShoppingWorkspaceAsync(string view, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        var selection = _spacesPage?.Controller.State.Selection;
        if (selection?.Id != SpaceRegistry.ShoppingSpaceId)
            throw new SpacesWorkspaceActionRefusal("Select Shopping before opening its workspace.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var space = await registry.ReadExistingAsync(SpaceRegistry.ShoppingSpaceId, token);
        if (space is null || space.IsArchived || space.Kind != SpaceKind.Shopping)
            throw new SpacesWorkspaceActionRefusal("The Shopping Space is unavailable.");

        if (_shoppingPage is null)
        {
            _shoppingPage = new ShoppingWorkspacePage(
                _services.GetRequiredService<IVersionedSettingsStore>(),
                () => !_closing && !_token.IsCancellationRequested &&
                    _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ShoppingSpaceId);
            var available = await _shoppingPage.ShowAsync(
                Haven.Desktop.Views.Pages.Spaces.SpacesHomePage.ImmediateReadinessInstance, token);
            if (available.State != CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException(available.Message);
        }

        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (_spacesPage?.Controller.State.Selection?.Id != SpaceRegistry.ShoppingSpaceId ||
            !ReferenceEquals(_spacesPage.Controller.State.Selection, selection))
            throw new SpacesWorkspaceActionRefusal("The Shopping selection changed before its workspace could open.");

        _shoppingPage.SetView(view);
        await _shoppingPage.RefreshAsync(token);

        var address = AppContentAddress.Parse("9to1://spaces/shopping");
        lock (_gate)
        {
            DemandAlive();
            token.ThrowIfCancellationRequested();
            if (_spacesPage is null || !_spacesPage.TryMountSpaceWorkspace(_shoppingPage))
                throw new InvalidOperationException("The shared Shopping workspace mount is unavailable.");
            SetRootContent(_spacesPage);
            _publishedChatRoute = null;
            _publishedDetailsRoute = null;
            _publishedBuilderRoute = null;
            _publishedTaskRoute = null;
            _publishedResearchRoute = null;
#if !ANDROID
            _publishedAssistantRoute = null;
#endif
            _routeEpoch++;
            _shoppingPublishedEpoch = _routeEpoch;
            _publishedShoppingRoute = new(_shoppingPage, address);
            UpdateAddress(SpaceRegistry.ShoppingSpaceId);
            _spacesPage.NotifyNavigationPublished();
        }
        PublishStateChanged();
    }
}
