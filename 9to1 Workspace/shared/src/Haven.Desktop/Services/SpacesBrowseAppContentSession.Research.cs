using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Research;
using Haven.Desktop.Views.Pages.Spaces;
using Haven.Core;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

// Research workspace routing (Specification s4.B.a.ii.5). The Research
// Space opens its dedicated workspace mounted in the shared Spaces
// region; the research conversation itself stays the canonical retained
// chat page, published into the same region when its tab is selected.
internal sealed partial class SpacesBrowseAppContentSession
{
    private ResearchWorkspacePage? _researchPage;
    private long _researchPublishedEpoch;
    private sealed record PublishedResearchRoute(ResearchWorkspacePage Page, AppContentAddress Address, NewChatPage Chat);
    private PublishedResearchRoute? _publishedResearchRoute;

    private bool IsResearchMountedCurrent() => !_closing && !_token.IsCancellationRequested && _researchPage is { } page &&
        _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ResearchSpaceId &&
        ReferenceEquals(_spacesPage.SpaceWorkspaceContent, page) && _researchPublishedEpoch == _routeEpoch;

    private Task<IReadOnlyList<SpacesHomeSidebarRow>> ReadResearchSidebarAsync(SpacesHomeSelection selection, CancellationToken token)
    {
        _ = token;
        IReadOnlyList<SpacesHomeSidebarRow> rows = selection.Id != SpaceRegistry.ResearchSpaceId ? [] :
        [
            new("research:new", "New research", "plus", "Research", "new", true),
            new("research:list", "My research", "folder", "Research", "list", true),
            new("research:current", "Current workspace", "panel", "Research", "current", true),
            new("research:settings", "Space settings", "settings", "Research", "settings", true)
        ];
        return Task.FromResult(rows);
    }

    private async Task OpenResearchSidebarAsync(string id, CancellationToken token)
    {
        switch (id)
        {
            case "research:new":
                await NavigateResearchAsync("new-research", null, token);
                return;
            case "research:list":
                await OpenResearchWorkspaceAsync("list", null, null, token);
                return;
            case "research:current":
                await OpenResearchWorkspaceAsync("plan", null, null, token);
                return;
            case "research:settings":
                _spacesPage?.Controller.ReportWorkspaceActionRefusal("Open Space settings from the sliders menu at the bottom of the sidebar.");
                return;
            default:
                throw new SpacesWorkspaceActionRefusal("This Research sidebar destination is unavailable.");
        }
    }

    private async Task OpenResearchWorkspaceAsync(string tab, Guid? conversationId, NewChatPage? chatPage, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        var selection = _spacesPage?.Controller.State.Selection;
        if (selection?.Id != SpaceRegistry.ResearchSpaceId)
            throw new SpacesWorkspaceActionRefusal("Select Research before opening its workspace.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var space = await registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token);
        if (space is null || space.IsArchived || space.Kind != SpaceKind.Research)
            throw new SpacesWorkspaceActionRefusal("The Research Space is unavailable.");

        var chat = chatPage;
        if (chat is null && conversationId is { } wanted)
        {
            chat = _chatsBySpace.TryGetValue(SpaceRegistry.ResearchSpaceId, out var retained) && retained.ConversationId == wanted
                ? retained
                : await OpenResearchConversationByIdAsync(wanted, token);
        }
        if (chat is null)
        {
            var retainedSpace = await registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token);
            if (retainedSpace is not null && await TryRestoreRetainedSpaceChatAsync(retainedSpace, token))
                chat = _chatsBySpace[SpaceRegistry.ResearchSpaceId];
            else
            {
                chat = await CreateFreshSpaceChatAsync(space, token);
                _ownedChats.Add(chat);
                lock (_gate)
                {
                    _chatsBySpace[SpaceRegistry.ResearchSpaceId] = chat;
                    _chatPage = chat;
                }
                ObserveConversationRoute(chat);
            }
        }

        if (_researchPage is null)
        {
            _researchPage = new ResearchWorkspacePage(registry,
                _services.GetRequiredService<IVersionedSettingsStore>(),
                _services.GetRequiredService<IConversationRepository>(),
                NavigateResearchAsync,
                () => !_closing && !_token.IsCancellationRequested &&
                    _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.ResearchSpaceId);
            var available = await _researchPage.ShowAsync(
                Haven.Desktop.Views.Pages.Spaces.SpacesHomePage.ImmediateReadinessInstance, token);
            if (available.State != CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException(available.Message);
        }

        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (_spacesPage?.Controller.State.Selection?.Id != SpaceRegistry.ResearchSpaceId ||
            !ReferenceEquals(_spacesPage.Controller.State.Selection, selection))
            throw new SpacesWorkspaceActionRefusal("The Research selection changed before its workspace could open.");

        // An unsent conversation gets a new identity on every launch, so
        // its project state lives in the stable draft slot until the
        // conversation is saved (Refresh then migrates draft -> saved).
        _researchPage.SetConversation(
            chat.HasSavedConversationRoute ? chat.ConversationId : Guid.Empty,
            chat.CurrentConversation.Title);
        _researchPage.SetTab(tab);
        await _researchPage.RefreshAsync(token);

        var address = chat.ConversationId != Guid.Empty
            ? AppContentAddress.Parse($"9to1://spaces/research/{chat.ConversationId:N}")
            : AppContentAddress.Parse("9to1://spaces/research");
        lock (_gate)
        {
            DemandAlive();
            token.ThrowIfCancellationRequested();
            if (_spacesPage is null || !_spacesPage.TryMountSpaceWorkspace(_researchPage))
                throw new InvalidOperationException("The shared Research workspace mount is unavailable.");
            SetRootContent(_spacesPage);
            _publishedChatRoute = null;
            _publishedDetailsRoute = null;
            _publishedBuilderRoute = null;
            _publishedTaskRoute = null;
#if !ANDROID
            _publishedAssistantRoute = null;
#endif
            _routeEpoch++;
            _researchPublishedEpoch = _routeEpoch;
            _publishedResearchRoute = new(_researchPage, address, chat);
            UpdateAddress(SpaceRegistry.ResearchSpaceId);
            _spacesPage.NotifyNavigationPublished();
        }
        PublishStateChanged();
    }

    private async Task NavigateResearchAsync(string kind, Guid? conversationId, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var space = await registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token)
            ?? throw new SpacesWorkspaceActionRefusal("The Research Space is unavailable.");
        if (space.IsArchived || space.Kind != SpaceKind.Research)
            throw new SpacesWorkspaceActionRefusal("The Research Space is unavailable.");
        switch (kind)
        {
            case "conversation":
            {
                var chat = conversationId is { } wanted
                    ? (_chatsBySpace.TryGetValue(SpaceRegistry.ResearchSpaceId, out var retained) && retained.ConversationId == wanted
                        ? retained
                        : await OpenResearchConversationByIdAsync(wanted, token))
                    : _chatsBySpace.TryGetValue(SpaceRegistry.ResearchSpaceId, out var current) ? current : _chatPage;
                if (chat is null)
                {
                    await OpenResearchWorkspaceAsync("plan", null, null, token);
                    return;
                }
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    DemandAlive();
                    PublishChatPage(chat);
                    _chatsBySpace[SpaceRegistry.ResearchSpaceId] = chat;
                }
                PublishStateChanged();
                return;
            }
            case "new-research":
            {
                var fresh = await CreateFreshSpaceChatAsync(space, token);
                _ownedChats.Add(fresh);
                lock (_gate)
                {
                    _chatsBySpace[SpaceRegistry.ResearchSpaceId] = fresh;
                    _chatPage = fresh;
                }
                ObserveConversationRoute(fresh);
                if (_researchPage is not null) await _researchPage.NewDraftAsync(token);
                await OpenResearchWorkspaceAsync("plan", fresh.ConversationId, fresh, token);
                return;
            }
            case "open-project":
            {
                if (conversationId is not { } wanted)
                    throw new SpacesWorkspaceActionRefusal("Choose a research project to open.");
                var chat = await OpenResearchConversationByIdAsync(wanted, token);
                await OpenResearchWorkspaceAsync("plan", wanted, chat, token);
                return;
            }
            default:
                throw new SpacesWorkspaceActionRefusal("This Research navigation is unavailable.");
        }
    }

    private async Task<NewChatPage> OpenResearchConversationByIdAsync(Guid conversationId, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var authority = await ReadHistoryHomeAuthorityAsync(token);
        var conversations = _services.GetRequiredService<IConversationRepository>();
        var row = await conversations.GetAsync(conversationId, token)
            ?? throw new SpacesWorkspaceActionRefusal("That research conversation is no longer available.");
        if (row.IsArchived || row.IsTemporary || row.SpaceId != SpaceRegistry.ResearchSpaceId)
            throw new SpacesWorkspaceActionRefusal("That conversation is not available in Research.");
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var space = await registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token);
        if (space is null || space.IsArchived || space.Kind != SpaceKind.Research)
            throw new SpacesWorkspaceActionRefusal("The Research Space is unavailable.");
        if (await ReadHistoryHomeAuthorityAsync(token) != authority)
            throw new SpacesHistoryAuthorityRefusal("Home authority changed before opening that conversation.");
        var chat = await NewChatSessionFactory().RestoreAsync(conversationId, token)
            ?? throw new SpacesWorkspaceActionRefusal("That research conversation is no longer available.");
        _ownedChats.Add(chat);
        var published = false;
        try
        {
            Dispatcher.UIThread.VerifyAccess();
            if (await ReadHistoryHomeAuthorityAsync(token) != authority)
                throw new SpacesHistoryAuthorityRefusal("Home authority changed before opening that conversation.");
            token.ThrowIfCancellationRequested();
            DemandAlive();
#if !ANDROID
            await RetireAssistantPresentationOnUiAsync();
#endif
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                DemandAlive();
                var home = _services.GetRequiredService<HomeNativeWindowsComposition>();
                DemandHistoryServicesCurrent(home);
                if (home.Runtime.Current.Revision != authority.ServicesRevision)
                    throw new SpacesHistoryAuthorityRefusal("Home services changed before opening that conversation.");
                PublishChatPage(chat);
                _chatsBySpace[SpaceRegistry.ResearchSpaceId] = chat;
                ObserveConversationRoute(chat);
                published = true;
            }
            PublishStateChanged();
            await RefreshSpacesConversationsAsync(token);
            return chat;
        }
        catch
        {
            if (!published)
            {
                _ownedChats.Remove(chat);
                await chat.DisposeAsync();
            }
            throw;
        }
    }
}
