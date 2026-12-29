using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Chat;
using HavenOS.Apps.Spaces.Home;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    // The original outer sidebar, scoped backend and mounted Team page form one
    // navigation owner. The retained page is reused when the owner returns to Team
    // chat; it is never replaced by a second controller merely to select a thread.
    private sealed class TeamNavigationRoute(ChatSpacePage page, ChatSpacePage.HostedNavigation navigation,
        SpaceDefinition space, HistoryHomeAuthority authority)
    {
        internal ChatSpacePage Page => page;
        internal ChatSpacePage.HostedNavigation Navigation => navigation;
        internal SpaceDefinition Space => space;
        internal HistoryHomeAuthority Authority => authority;
        internal Guid? PublishedConversationId { get; set; }
    }

    private TeamNavigationRoute? _retainedTeamRoute;
    private TeamNavigationRoute? _publishedTeamRoute;
    private bool _teamNavigationInFlight;

    private TeamNavigationRoute? ActiveTeamNavigation(Guid spaceId)
    {
        lock (_gate)
            return _publishedTeamRoute is { } route && route.Space.Id == spaceId &&
                route.Navigation.IsCurrent ? route : null;
    }

    // This mirrors the backend's existing, narrow built-in-Chat membership
    // predicate for *history presentation*. The real backend repeats admission
    // for every operation, including legacy unassigned Chat. No ID is rewritten.
    private static bool IsTeamHistoryMember(Conversation row, Guid spaceId) =>
        spaceId == SpaceRegistry.ChatSpaceId && !row.IsArchived && !row.IsTemporary &&
        row.Mode == HavenMode.Chat && row.Kind == ConversationKind.Chat &&
        (row.SpaceId == spaceId || row.SpaceId is null && ConversationScope.GeneralChat.Matches(row));

    private static AppContentAddress TeamConversationAddress(Guid spaceId, Guid? conversationId) =>
        AppContentAddress.Parse(conversationId is { } id
            ? $"9to1://spaces/selected/{spaceId:D}/team-chat/{id:D}"
            : $"9to1://spaces/selected/{spaceId:D}/team-chat");

    private void DeactivatePublishedTeamNavigation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_publishedTeamRoute is not { } route) return;
        _publishedTeamRoute = null;
        route.Page.Deactivate();
    }

    private void PublishTeamNavigation(TeamNavigationRoute route, Guid? conversationId, bool initial = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(_publishedTeamRoute, route) ||
            !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, route.Page))
            throw new SpacesWorkspaceActionRefusal("The original Team workspace changed before publication.");
        lock (_gate)
        {
            if (!initial && route.PublishedConversationId != conversationId) _routeEpoch++;
            route.PublishedConversationId = conversationId;
            _address = TeamConversationAddress(route.Space.Id, conversationId);
        }
        _spacesPage?.NotifyNavigationPublished();
        PublishStateChanged();
    }

    private async Task DemandTeamHistoryTargetAsync(TeamNavigationRoute route, Guid? conversationId,
        SpacesHomeSelection selection, long epoch, CancellationToken token)
    {
        // All host comparisons and final publication are made on the original UI owner.
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested(); DemandAlive();
        if (!ReferenceEquals(_publishedTeamRoute, route) || _routeEpoch != epoch ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) ||
            !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, route.Page) || !route.Navigation.IsCurrent)
            throw new SpacesWorkspaceActionRefusal("The Team chat selection changed before navigation.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var space = await registry.ReadExistingAsync(route.Space.Id, token);
        var authority = await ReadHistoryHomeAuthorityAsync(token);
        if (conversationId is { } id)
        {
            var row = await _services.GetRequiredService<IConversationRepository>().GetAsync(id, token);
            if (row is null || !IsTeamHistoryMember(row, route.Space.Id))
                throw new SpacesWorkspaceActionRefusal("That conversation is no longer available in this Team chat.");
            if (_ownedChats.Any(chat => chat.ConversationId == id && chat.IsSending))
                throw new SpacesWorkspaceActionRefusal("Finish this conversation's ordinary Chat response before opening it in Team chat.");
        }
        // Re-observe authority after the asynchronous target read. The caller still
        // must consume the exact controller receipt, not merely the requested ID.
        var finalSpace = await registry.ReadExistingAsync(route.Space.Id, token);
        var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested(); DemandAlive();
        if (space is not { IsArchived: false, IsBuiltIn: true } ||
            finalSpace is not { IsArchived: false, IsBuiltIn: true } ||
            space.Id != route.Space.Id || finalSpace.Id != space.Id ||
            space.Revision != route.Space.Revision || finalSpace.Revision != space.Revision ||
            authority != route.Authority || finalAuthority != authority ||
            !ReferenceEquals(_publishedTeamRoute, route) || _routeEpoch != epoch ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection) ||
            !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, route.Page) || !route.Navigation.IsCurrent)
            throw new SpacesWorkspaceActionRefusal("The Chat Space or profile changed before Team navigation.");
    }

    private async Task NavigateTeamChatOnUiAsync(TeamNavigationRoute route, Guid? conversationId,
        HistoryOpenTicket? ticket, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var selection = _spacesPage?.Controller.State.Selection
            ?? throw new SpacesWorkspaceActionRefusal("The original Team sidebar selection is unavailable.");
        var epoch = _routeEpoch;
        if (ticket is not null) DemandCurrentHistoryOpen(ticket);
        await DemandTeamHistoryTargetAsync(route, conversationId, selection, epoch, token);
        if (ticket is not null) DemandCurrentHistoryOpen(ticket);
        var original = route.Navigation.Observe();
        _teamNavigationInFlight = true;
        try
        {
            // The controller invokes this again after its draft save and before
            // loaded-state publication. Return to the original UI owner for each
            // actor/registry check, rather than granting permission from a bool.
            Task AdmitCurrent(CancellationToken scope) => OnUiAsync(async () =>
            {
                try { await DemandTeamHistoryTargetAsync(route, conversationId, selection, epoch, scope); }
                catch (SpacesHistoryAuthorityRefusal denial) { throw new SpacesWorkspaceActionRefusal(denial.Message); }
            });
            ChatSpaceController.NavigationReceipt result;
            try
            {
                result = await route.Navigation.NavigateAsync(conversationId, create: !conversationId.HasValue,
                    original, AdmitCurrent, token);
            }
            catch (InvalidOperationException failure) { throw new SpacesWorkspaceActionRefusal(failure.Message); }
            if (result.ConversationId is not { } committed || result.BranchId is null ||
                conversationId is { } requested && committed != requested ||
                conversationId is null && committed == original.ConversationId || route.Navigation.Observe() != result)
                throw new SpacesWorkspaceActionRefusal("The Team conversation was not opened.");
            await DemandTeamHistoryTargetAsync(route, committed, selection, epoch, token);
            PublishTeamNavigation(route, committed);
            await RefreshSpacesConversationsAsync(token);
        }
        finally { _teamNavigationInFlight = false; }
    }

    private Task AdmitInitialCoordinationOnUiAsync(ChatSpacePage teamPage, CancellationToken scope) => OnUiAsync(async () =>
    {
        if (_publishedTeamRoute is not { } route || !ReferenceEquals(route.Page, teamPage) ||
            _spacesPage?.Controller.State.Selection is not { } selection || selection.Id != route.Space.Id)
            throw new SpacesWorkspaceActionRefusal("The Team chat selection changed before saving the roster.");
        try { await DemandTeamHistoryTargetAsync(route, null, selection, _routeEpoch, scope); }
        catch (SpacesHistoryAuthorityRefusal denial) { throw new SpacesWorkspaceActionRefusal(denial.Message); }
    });

    private async Task ClearTeamChatToEmptyOnUiAsync(TeamNavigationRoute route, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var selection = _spacesPage?.Controller.State.Selection
            ?? throw new SpacesWorkspaceActionRefusal("The original Team sidebar selection is unavailable.");
        var epoch = _routeEpoch;
        await DemandTeamHistoryTargetAsync(route, null, selection, epoch, token);
        var original = route.Navigation.Observe();
        _teamNavigationInFlight = true;
        try
        {
            Task AdmitCurrent(CancellationToken scope) => OnUiAsync(async () =>
            {
                try { await DemandTeamHistoryTargetAsync(route, null, selection, epoch, scope); }
                catch (SpacesHistoryAuthorityRefusal denial) { throw new SpacesWorkspaceActionRefusal(denial.Message); }
            });
            ChatSpaceController.NavigationReceipt result;
            try { result = await route.Navigation.ClearToEmptyAsync(original, AdmitCurrent, token); }
            catch (InvalidOperationException failure) { throw new SpacesWorkspaceActionRefusal(failure.Message); }
            if (result.ConversationId is not null || route.Navigation.Observe() != result)
                throw new SpacesWorkspaceActionRefusal("The Team chat could not be reset for a new conversation.");
            await DemandTeamHistoryTargetAsync(route, null, selection, epoch, token);
            PublishTeamNavigation(route, null);
            await RefreshSpacesConversationsAsync(token);
        }
        finally { _teamNavigationInFlight = false; }
    }

    private async Task PrepareMountedTeamDepartureAsync(CancellationToken token, bool allowUnboundDraft = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_publishedTeamRoute is not { } route) return;
        var selection = _spacesPage?.Controller.State.Selection;
        // A Spaces rail selection may already have changed by the time its
        // navigation driver arrives. The actual outgoing page/actor still own
        // its original draft; do not bind it to the incoming Space.
        var epoch = _routeEpoch;
        var authority = await ReadHistoryHomeAuthorityAsync(token);
        var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(route.Space.Id, token);
        if (authority != route.Authority || space is not { IsArchived: false, IsBuiltIn: true } ||
            space.Id != route.Space.Id || space.Revision != route.Space.Revision ||
            !ReferenceEquals(_publishedTeamRoute, route) || _routeEpoch != epoch ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection))
            throw new SpacesWorkspaceActionRefusal("The original Team draft owner changed before leaving.");
        try { await route.Navigation.PrepareDepartureAsync(token, allowUnboundDraft); }
        catch (InvalidOperationException refusal) { throw new SpacesWorkspaceActionRefusal(refusal.Message); }
        if (await ReadHistoryHomeAuthorityAsync(token) != authority ||
            !ReferenceEquals(_publishedTeamRoute, route) || _routeEpoch != epoch ||
            !ReferenceEquals(_spacesPage?.Controller.State.Selection, selection))
            throw new SpacesWorkspaceActionRefusal("The Team draft owner changed while saving. Try again.");
    }

    private void OnTeamNavigationChanged(ChatSpacePage.HostedNavigation navigation)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closing || !_published || _activeDetailsPreparation is not null || _teamNavigationInFlight ||
            _publishedTeamRoute is not { } route || !ReferenceEquals(route.Navigation, navigation) ||
            _spacesPage?.Controller.State.Selection is not { } selected || selected.Id != route.Space.Id) return;
        var epoch = _routeEpoch;
        var receipt = navigation.Observe();
        var observation = PublishObservedTeamNavigationAsync(route, selected, epoch, receipt);
        lock (_gate) { _commands.RemoveAll(task => task.IsCompletedSuccessfully); _commands.Add(observation); }
        ObserveQueuedSpaceAction(observation);
    }

    private async Task PublishObservedTeamNavigationAsync(TeamNavigationRoute route, SpacesHomeSelection selected,
        long epoch, ChatSpaceController.NavigationReceipt receipt)
    {
        try
        {
            await DemandTeamHistoryTargetAsync(route, receipt.ConversationId, selected, epoch, _token);
            if (_teamNavigationInFlight || route.Navigation.Observe() != receipt) return;
            // A draft edit does not change the address. This also covers the
            // controller's real conversation creation on the first file/send.
            PublishTeamNavigation(route, receipt.ConversationId);
            await RefreshSpacesConversationsAsync(_token);
        }
        catch (SpacesWorkspaceActionRefusal) { /* Retired or stale original observation. */ }
        catch (SpacesHistoryAuthorityRefusal) { /* Authority changed; publish no metadata. */ }
        catch (OperationCanceledException) when (_closing || _token.IsCancellationRequested) { }
    }
}
