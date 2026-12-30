using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private bool CanUseModelControls(AuthenticatedResourceActor actor) =>
        IsPublicationCurrent && _activeDetailsPreparation is null && _historyOriginalActor == actor &&
        _request.ProfileId == actor.ProfileId && _request.Privacy == BrowserTabPrivacy.Standard;

    // Retained chats may be hidden behind another Space. These are exact
    // owners already in memory. Never restore or create content to apply a default.
    internal void ApplyProfileSelection(AuthenticatedResourceActor actor, HavenModelProjectionSnapshot? snapshot)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanUseModelControls(actor)) return;
#if !ANDROID
        if (_assistantPage?.OriginalSurface is { IsRetiring: false } assistants)
            assistants.Bindings.RefreshToolbarSelection();
#endif
        RefreshInheritedTeamModel();
        var targets = _ownedChats.Where(page => page.CanRestoreWorkspace)
            .Select(page => new OriginalModelTarget(page, page.ConversationId, page.ModelSelectionRevision)).ToArray();
        foreach (var target in targets)
        {
            if (!CanUseModelControls(actor)) return;
            if (!_ownedChats.Contains(target.Page) || target.Page.ConversationId != target.ConversationId) continue;
            target.Page.ApplyCommittedHomeModelRoute(snapshot, actor, target.SelectionRevision);
        }
    }

    // The current team's inventory and the authenticated toolbar snapshot
    // can arrive in either order at startup. Reconcile only their exact owners
    // after publication. This is a selection, never a send or a model load.
    private void RefreshInheritedTeamModel()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_publishedTeamRoute is not { } route || !CanUseModelControls(route.Authority.Actor) ||
            !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, route.Page) ||
            _spacesPage.Controller.State.Selection?.Id != route.Space.Id ||
            route.Page.ObserveHostedModel() is not { } target ||
            route.PublishedConversationId != target.Navigation.ConversationId ||
            _services.GetService<UserPreferencesService>()?.CurrentHomeModel(route.Authority.Actor) is not { } model) return;
        route.Page.ApplyHostedDefault(target, model);
    }

    internal IReadOnlyList<ModelWorkSnapshot> ObserveModelWork(AuthenticatedResourceActor actor)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanUseModelControls(actor)) return [];
        return _ownedChats.Select(page => page.ObserveModelWork()).OfType<ModelWorkSnapshot>().ToArray();
    }

    private sealed record ReturnToModelWork(NewChatPage Page, ModelWorkSnapshot Work,
        AuthenticatedResourceActor Actor, long RouteEpoch);

    internal Task? ControlModelWork(AuthenticatedResourceActor actor, ModelWorkSnapshot work,
        ModelWorkCommand command, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (!CanUseModelControls(actor)) return null;
            var page = _ownedChats.FirstOrDefault(chat => chat.ObserveModelWork() == work);
            if (page is null) return null;
            if (command != ModelWorkCommand.Open) return page.ControlModelWork(work, command);
            if (ReferenceEquals(_publishedChatRoute?.Page, page)) return Task.CompletedTask;
            var ticket = new ReturnToModelWork(page, work, actor, _routeEpoch);
            return AdmitWorkspaceDriver((start, execution) => ExecuteWorkspaceCommandDriverAsync(start, execution,
                "spaces.return-to-activity", ticket, token));
        }
    }

    private async Task OpenModelWorkAsync(ReturnToModelWork ticket, CancellationToken token)
    {
        bool Current() => CanUseModelControls(ticket.Actor) && _ownedChats.Contains(ticket.Page) &&
            ticket.Page.ObserveModelWork()?.Id == ticket.Work.Id;
        if (!Current() || _routeEpoch != ticket.RouteEpoch || _spacesPage is not { } home)
            throw new SpacesWorkspaceActionRefusal("This activity has changed. Open the model menu again.");
        var spaceId = ticket.Page.CurrentConversation.SpaceId ?? SpaceRegistry.ChatSpaceId;
        var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(spaceId, token);
        if (space is null || space.IsArchived || !Current() || ticket.RouteEpoch != _routeEpoch)
            throw new SpacesWorkspaceActionRefusal("This conversation is no longer available.");
        if (_chatPage is { } outgoing) await outgoing.PrepareWorkspaceNavigationAsync();
        if (!Current() || ticket.RouteEpoch != _routeEpoch)
            throw new SpacesWorkspaceActionRefusal("The workspace changed while saving your draft.");
#if !ANDROID
        await RetireAssistantPresentationOnUiAsync();
#endif
        var previous = home.Controller.State.Selection?.Id;
        if (spaceId != previous && (!Current() || !await home.Controller.SelectSpaceAsync(spaceId, token)))
            throw new SpacesWorkspaceActionRefusal("This Space is no longer available.");
        var opened = false;
        try
        {
            opened = Current() && await TryRestoreRetainedSpaceChatAsync(space, token, ticket.Page, Current);
            if (!opened) throw new SpacesWorkspaceActionRefusal("The original activity is no longer available.");
        }
        finally
        {
            if (!opened && previous is { } prior && prior != spaceId && home.Controller.State.Selection?.Id == spaceId &&
                IsPublicationCurrent && !ReferenceEquals(_publishedChatRoute?.Page, ticket.Page))
                await home.Controller.SelectSpaceAsync(prior, token);
        }
    }
}
