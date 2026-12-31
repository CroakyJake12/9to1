using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private sealed record PublishedOrganisationRoute(SpacesOrganisationPage Page, AppContentAddress Address,
        SpacesHomeSelection Selection, SpaceDefinition Space, HistoryHomeAuthority Authority, HomeNativeWindowsComposition Composition,
        NewChatPage? PriorChat, Guid? PriorConversationId);
    private PublishedOrganisationRoute? _publishedOrganisationRoute;
    private readonly List<SpacesOrganisationPage> _ownedOrganisations = [];
    private readonly List<Haven.Desktop.Views.Pages.Chat.ChatSpacePage> _ownedTeamChats = [];

    private bool IsOrganisationCurrent(SpacesOrganisationPage page) => IsPublicationCurrent &&
        _activeDetailsPreparation is null && _publishedOrganisationRoute is { } route && ReferenceEquals(route.Page, page) &&
        ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, page) &&
        ReferenceEquals(_spacesPage.Controller.State.Selection, route.Selection);

    private async Task<SpacesOrganisationReadAuthority?> AdmitOrganisationAsync(SpacesOrganisationPage page, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOrganisationCurrent(page)) return null;
        var route = _publishedOrganisationRoute!;
        if (!ReferenceEquals(_services.GetRequiredService<HomeNativeWindowsComposition>(), route.Composition)) return null;
        try
        {
            var authority = await ReadHistoryHomeAuthorityAsync(token);
            var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(route.Space.Id, token);
            var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
            if (!IsOrganisationCurrent(page) || !ReferenceEquals(_publishedOrganisationRoute, route) ||
                authority.Actor != route.Authority.Actor || finalAuthority != authority || space is not { IsArchived: false } ||
                space.Revision != route.Space.Revision) return null;
            return new(route.Composition, authority.Actor, authority.ServicesRevision);
        }
        catch (SpacesHistoryAuthorityRefusal) { return null; } // Expected denial; genuine source failures still propagate.
    }

    private async Task OpenOrganisationOnUiAsync(Guid spaceId, SpacesOrganisationKind kind, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var home = _spacesPage ?? throw new SpacesWorkspaceActionRefusal("The original Spaces sidebar is unavailable.");
        var selected = home.Controller.State.Selection;
        if (selected is null || selected.Id != spaceId || !SpacesHomePage.SupportsOrganisationDestinations(spaceId))
            throw new SpacesWorkspaceActionRefusal("Choose a supported conversation Space before opening this catalogue.");
#if !ANDROID
        if (_publishedAssistantRoute is not null)
            throw new SpacesWorkspaceActionRefusal("Return from the Assistant workspace before opening this conversation catalogue.");
#endif
        var epoch = _routeEpoch;
        var authority = await ReadHistoryHomeAuthorityAsync(token);
        var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(spaceId, token);
        if (space is null || space.IsArchived)
            throw new SpacesWorkspaceActionRefusal("The selected Space is unavailable.");
        var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
        token.ThrowIfCancellationRequested(); DemandAlive();
        if (!ReferenceEquals(home, _spacesPage) || !ReferenceEquals(home.Controller.State.Selection, selected) ||
            _routeEpoch != epoch || authority != finalAuthority)
            throw new SpacesWorkspaceActionRefusal("The Space or profile changed before this catalogue could open.");
        var priorChat = _publishedOrganisationRoute?.PriorChat ?? _chatPage;
        if (priorChat?.CurrentConversation.SpaceId != spaceId) priorChat = null;
        var priorId = priorChat?.ConversationId;
        SpacesOrganisationPage? page = null;
        bool Current() => page is not null && IsOrganisationCurrent(page);
        Task<SpacesOrganisationReadAuthority?> Admit(CancellationToken caller) => page is null
            ? Task.FromResult<SpacesOrganisationReadAuthority?>(null) : AdmitOrganisationAsync(page, caller);
        async Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> Conversation(
            HomeModelPickerSpecialistSelection? choice, CancellationToken caller)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (priorChat is null || priorId is null || !Current() || priorChat.ConversationId != priorId)
                return new(false, "ConversationUnavailable", "The original conversation changed. Return to it and reopen Specialists.");
            var currentAuthority = await Admit(caller);
            if (currentAuthority is null)
                return new(false, "ConversationUnavailable", "The original Space or Home authority changed. Reopen Specialists.");
            return await priorChat.ReadModelPickerConversationAsync(_services.GetRequiredService<ICatalogRepository>(),
                _services.GetRequiredService<HomeNativeWindowsComposition>().Profiles, authority.Actor, priorId.Value,
                () => Current() && priorChat.ConversationId == priorId && _ownedChats.Contains(priorChat) &&
                    currentAuthority.Composition.Runtime.Current.Revision == currentAuthority.ServicesRevision, choice, caller);
        }
        page = new(kind, spaceId, _services.GetRequiredService<IContainerRepository>(),
            _services.GetRequiredService<IConversationRepository>(), _services.GetRequiredService<IContainerResourceRepository>(),
            _services.GetRequiredService<ICatalogRepository>(), Current, Admit,
            () => page is not null && ReturnFromOrganisation(page),
            _hostQueueNavigation is null ? null : (member, settlement, caller) => QueueOrganisationMemberAsync(page!, member, settlement, caller),
            priorChat is null ? null : Conversation, _interfaceTheme);
        _ownedOrganisations.Add(page); // Capture before mounting or activating any real source.
        var address = AppContentAddress.Parse($"9to1://spaces/selected/{spaceId:D}/{(kind == SpacesOrganisationKind.Groups ? "groups" : "specialists")}");
        try
        {
            if (!home.TryMountSpaceWorkspace(page))
                throw new SpacesWorkspaceActionRefusal("The original Spaces workspace region is unavailable.");
            SetRootContent(home);
            lock (_gate)
            {
                _publishedOrganisationRoute = new(page, address, selected, space, authority,
                    _services.GetRequiredService<HomeNativeWindowsComposition>(), priorChat, priorId);
                _publishedChatRoute = null; _chatPage = null; _publishedDetailsRoute = null; _publishedBuilderRoute = null;
                _address = address; _routeEpoch++;
            }
            home.NotifyNavigationPublished(); PublishStateChanged();
            await page.ActivateAsync(token);
        }
        catch (Exception failure)
        {
            // An activated page retains its genuine failed source and close custody.
            // A constructor/mount failure that acquired no source is retired immediately.
            if (page.OriginalInitialization is null)
            {
                try { await page.CloseAndDrainAsync(); }
                catch (Exception cleanupFailure)
                { throw new AggregateException("The organisation destination failed and its original cleanup also failed.", failure, cleanupFailure); }
                _ownedOrganisations.Remove(page);
                if (ReferenceEquals(home.SpaceWorkspaceContent, page)) home.ClearSpaceWorkspace(page);
            }
            throw;
        }
    }

    private bool ReturnFromOrganisation(SpacesOrganisationPage page)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOrganisationCurrent(page) || _publishedOrganisationRoute is not { } route || _spacesPage is not { } home)
            return false;
        if (route.PriorChat is { } chat)
        {
            if (!_ownedChats.Contains(chat) || chat.ConversationId != route.PriorConversationId)
                return false; // Never restore a replacement conversation under a retained target.
            lock (_gate) PublishChatPage(chat);
        }
        else
        {
            home.ClearSpaceWorkspace(page); DeactivatePublishedOrganisation();
            lock (_gate) { _routeEpoch++; UpdateAddress(home.Controller.State.Selection?.Id); }
            SetRootContent(home);
        }
        PublishStateChanged(); return true;
    }

    private async Task<bool> QueueOrganisationMemberAsync(SpacesOrganisationPage page, SpacesGroupMember member,
        Task settlement, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_hostQueueNavigation is null) return false;
        var authority = await AdmitOrganisationAsync(page, token);
        if (authority is null) return false;
        var route = _publishedOrganisationRoute!;
        var groups = await _services.GetRequiredService<IContainerRepository>().GetByModeAsync(HavenMode.Chat, token);
        if (groups.Count(group => group.Id == member.Group.Id) != 1) return false;
        var group = groups.Single(group => group.Id == member.Group.Id);
        var row = await _services.GetRequiredService<IConversationRepository>().GetAsync(member.Conversation.Id, token);
        var finalGroups = await _services.GetRequiredService<IContainerRepository>().GetByModeAsync(HavenMode.Chat, token);
        if (await AdmitOrganisationAsync(page, token) != authority || !ReferenceEquals(_publishedOrganisationRoute, route) ||
            finalGroups.Count(item => item.Id == group.Id) != 1 || finalGroups.Single(item => item.Id == group.Id) != group ||
            group.IsArchived || group.Mode != HavenMode.Chat || SpacesOrganisationPage.GroupTarget(group) != member.Group ||
            row != member.Conversation || row is null || row.ContainerId != group.Id || row.IsArchived || row.IsTemporary ||
            row.Mode != HavenMode.Chat || row.Kind != ConversationKind.Chat ||
            !(row.SpaceId == route.Space.Id || row.SpaceId is null && route.Space.Id == SpaceRegistry.ChatSpaceId)) return false;
        var address = AppContentAddress.Parse(row.SpaceId is { } spaceId
            ? $"9to1://spaces/selected/{spaceId:D}/chat/{row.Id:D}" : $"9to1://spaces/chat/{row.Id:D}");
        // The host waits for the real page action and loader before admitting the destination.
        // A new tab preserves the original conversation, input and active run in this tab.
        return _hostQueueNavigation(new(_request.TabId, address, OpenInNewTab: true), settlement);
    }

    private void DeactivatePublishedOrganisation()
    {
        if (_publishedOrganisationRoute is not { } current) return;
        current.Page.Deactivate(); _publishedOrganisationRoute = null;
    }

    private Task BeginOrganisationRetirementAsync(List<Exception> failures) => OnUiAsync(() =>
    {
        // Signal the same page owners before joining a close preparation that may itself
        // be waiting for a real catalogue read to acknowledge their cancellation.
        foreach (var page in _ownedOrganisations.ToArray())
            try { page.RequestRetirement(); }
            catch (Exception failure) { failures.Add(failure); }
        return Task.CompletedTask;
    });

    private async Task<bool> TryRestoreRequestedOrganisationAsync(CancellationToken token)
    {
        var parts = _request.Address.ResourceSegments;
        if (parts.Count < 3 || parts[0] != "selected" || parts[2] is not ("groups" or "specialists" or "team-chat")) return false;
        if (!Guid.TryParseExact(parts[1], "D", out var spaceId) || spaceId == Guid.Empty)
            throw new FormatException("The saved Spaces organisation address is invalid.");
        if (parts[2] == "team-chat")
        {
            if (!SpacesHomePage.SupportsTeamChatDestination(spaceId))
                throw new SavedConversationUnavailable("Team chat is only available in the built-in Chat Space.", spaceTarget: true);
            Guid? conversationId = null;
            if (parts.Count == 4 && Guid.TryParseExact(parts[3], "D", out var requested) && requested != Guid.Empty)
                conversationId = requested;
            else if (parts.Count != 3)
                throw new SavedConversationUnavailable("The saved Team chat address is invalid.", spaceTarget: true);
            await OpenTeamChatOnUiAsync(spaceId, token, conversationId);
        }
        else
        {
            if (parts.Count != 3) throw new FormatException("The saved Spaces organisation address is invalid.");
            await OpenOrganisationOnUiAsync(spaceId, parts[2] == "groups" ? SpacesOrganisationKind.Groups : SpacesOrganisationKind.Specialists, token);
        }
        return true;
    }

    private async Task OpenTeamChatOnUiAsync(Guid spaceId, CancellationToken token, Guid? conversationId = null,
        ChatConversationMode? initialMode = null, string? initialDraft = null,
        NewChatPage? alreadyPreparedOutgoing = null, HistoryOpenTicket? history = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var home = _spacesPage ?? throw new SpacesWorkspaceActionRefusal("The original Spaces sidebar is unavailable.");
        var selected = home.Controller.State.Selection;
        if (selected is null || selected.Id != spaceId || !SpacesHomePage.SupportsTeamChatDestination(spaceId))
            throw new SpacesWorkspaceActionRefusal("Choose the built-in Chat Space before opening Team chat.");
#if !ANDROID
        if (_publishedAssistantRoute is not null)
            throw new SpacesWorkspaceActionRefusal("Return from the Assistant workspace before opening Team chat.");
#endif
        if (ActiveTeamNavigation(spaceId) is { } current)
        {
            if (conversationId is { } target && current.Navigation.Observe().ConversationId != target)
                await NavigateTeamChatOnUiAsync(current, target, null, token);
            current.Page.ApplyHostedInitialMode(initialMode);
            return; // the exact existing page is already mounted
        }
        var epoch = _routeEpoch;
        var registry = _services.GetRequiredService<SpaceRegistry>();
        var authority = await ReadHistoryHomeAuthorityAsync(token);
        var registered = await registry.ReadExistingAsync(spaceId, token);
        if (registered is not { IsBuiltIn: true, IsArchived: false })
            throw new SpacesWorkspaceActionRefusal("The built-in Chat Space is unavailable.");
        if (conversationId is { } id)
        {
            var row = await _services.GetRequiredService<IConversationRepository>().GetAsync(id, token);
            if (row is null || !IsTeamHistoryMember(row, spaceId))
                throw new SavedConversationUnavailable("The saved Team conversation is unavailable in this Chat Space.", spaceTarget: true);
        }
        var outgoing = _chatPage;
        if (outgoing is not null && !ReferenceEquals(outgoing, alreadyPreparedOutgoing))
            await outgoing.PrepareWorkspaceNavigationAsync();
        var confirmed = await registry.ReadExistingAsync(spaceId, token);
        var finalAuthority = await ReadHistoryHomeAuthorityAsync(token);
        token.ThrowIfCancellationRequested(); DemandAlive();
        if (confirmed is not { IsBuiltIn: true, IsArchived: false } || confirmed.Id != registered.Id ||
            confirmed.Revision != registered.Revision ||
            !ReferenceEquals(home, _spacesPage) || !ReferenceEquals(home.Controller.State.Selection, selected) ||
            !ReferenceEquals(outgoing, _chatPage) || _routeEpoch != epoch || authority != finalAuthority)
            throw new SpacesWorkspaceActionRefusal("The Chat Space or profile changed before Team chat could open.");

        if (history is not null) DemandCurrentHistoryOpen(history);
        var acquired = _retainedTeamRoute;
        var created = acquired is null;
        if (acquired is null)
        {
            var context = new SpacesContext(SpacesModel.BuiltIns.Single(item => item.Scope == SpaceScope.Chat), confirmed);
            var actualPage = TeamChatPageFactory.CreateScoped(_services, context, registry, conversationId);
            _ownedTeamChats.Add(actualPage);
            var navigation = actualPage.BindHostedNavigation();
            if (_services.GetService<ConversationLayoutService>() is { } layout &&
                layout.For(finalAuthority.Actor) is { } column)
                actualPage.BindHostedReadingWidth(column, () => IsPublicationCurrent &&
                    _historyOriginalActor == finalAuthority.Actor && ReferenceEquals(layout.For(finalAuthority.Actor), column) &&
                    _publishedTeamRoute is { } current && current.Authority == finalAuthority &&
                    ReferenceEquals(current.Page, actualPage) && ReferenceEquals(current.Navigation, navigation) &&
                    ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, actualPage) && navigation.IsCurrent,
                    layout.DiagnosticsFor(finalAuthority.Actor));
            actualPage.BindHostedOptions(CreateOptionsOwner(target =>
            {
                var shown = actualPage.Controller.State;
                return _publishedTeamRoute is { } active && ReferenceEquals(active.Page, actualPage) &&
                    navigation.IsCurrent && !shown.IsLoading && !shown.IsSafetyLocked &&
                    active.PublishedConversationId == target.Conversation.Id &&
                    shown.Conversation?.Id == target.Conversation.Id && shown.Conversation.CurrentBranchId == target.Branch.Id &&
                    ReferenceEquals(shown.ThreadSettings?.Original, target);
            }), OptionsLinks(actualPage));
            if (_hostQueueNavigation is { } queue)
                actualPage.OpenModelSetup = settlement =>
                    IsPublicationCurrent && !TeamNavigationInFlight && _historyOriginalActor == finalAuthority.Actor &&
                    _publishedTeamRoute is { } current && current.Authority == finalAuthority &&
                    ReferenceEquals(current.Page, actualPage) && ReferenceEquals(current.Navigation, navigation) &&
                    ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, actualPage) && navigation.IsCurrent &&
                    current.PublishedConversationId == navigation.Observe().ConversationId &&
                    queue(new(_request.TabId, AppContentAddress.Parse("browse://home/models"), OpenInNewTab: true), settlement);
            actualPage.RefreshHostedModelLabel = RefreshTeamModelLabel;
            actualPage.BindHostedSingleModelReturn(convId => ReturnToSingleModelFromTeamAsync(actualPage, convId));
            actualPage.BindHostedInitialCoordination((saveWithAdmit, scope) =>
                ExecuteHostedInitialCoordinationAsync(actualPage, saveWithAdmit, scope));
            acquired = new(actualPage, navigation, confirmed, finalAuthority);
            navigation.Changed += OnTeamNavigationChanged;
            _retainedTeamRoute = acquired;
        }
        else if (acquired.Space.Id != spaceId || acquired.Space.Revision != confirmed.Revision ||
            acquired.Authority != finalAuthority)
            throw new SpacesWorkspaceActionRefusal("The retained Team workspace no longer matches this Chat Space or profile. Reopen this tab.");

        var route = acquired;
        var page = route.Page;
        Interlocked.Increment(ref _teamNavigationDepth);
        try
        {
            if (!home.TryMountSpaceWorkspace(page))
                throw new SpacesWorkspaceActionRefusal("The original Spaces workspace region is unavailable.");
            SetRootContent(home);
            lock (_gate)
            {
                DeactivatePublishedOrganisation();
                _publishedChatRoute = null;
                _chatPage = null;
                _publishedDetailsRoute = null;
                _publishedBuilderRoute = null;
                _publishedAtlasRoute = null;
                _publishedTaskRoute = null;
                _publishedResearchRoute = null;
                _publishedShoppingRoute = null;
                _publishedTeamRoute = route;
                _routeEpoch++;
                epoch = _routeEpoch;
            }
            await page.ActivateAsync(token);
            // Retained pages must reread the original conversation. Ordinary Chat
            // can change text, attachments, tools or branch without changing ID.
            // Use the same admitted navigation read as an explicit history open.
            if (!created && conversationId is { } switchTarget)
            {
                var transition = await NavigateTeamChatOnUiAsync(route, switchTarget, null, token, expectedEpoch: epoch);
                DemandExactTeamTransition(transition, route, selected, finalAuthority, confirmed, switchTarget);
                epoch = transition.Epoch;
            }
            else if (!created && conversationId is null && route.Navigation.Observe().ConversationId is not null)
            {
                var transition = await ClearTeamChatToEmptyOnUiAsync(route, token, expectedEpoch: epoch);
                DemandExactTeamTransition(transition, route, selected, finalAuthority, confirmed, null);
                epoch = transition.Epoch;
            }
            var receipt = route.Navigation.Observe();
            if (page.Controller.State.Status.Tone == HavenOS.Apps.Spaces.Chat.ChatSpaceStatusTone.Error ||
                page.Controller.State.IsLoading || conversationId is { } expected && receipt.ConversationId != expected ||
                receipt.ConversationId is not null && receipt.BranchId is null)
                throw new SavedConversationUnavailable("The requested Team conversation could not be restored.", spaceTarget: true);
            if (conversationId is null && !string.IsNullOrWhiteSpace(initialDraft) &&
                string.IsNullOrWhiteSpace(page.Controller.State.Composer.Draft))
                page.Controller.UpdateDraft(initialDraft);
            page.ApplyHostedInitialMode(initialMode);
            await DemandTeamHistoryTargetAsync(route, receipt.ConversationId, selected, epoch, token);
            PublishTeamNavigation(route, receipt.ConversationId, initial: true, expectedEpoch: epoch);
            await RefreshSpacesConversationsAsync(token);
        }
        catch (Exception failure)
        {
            if (ReferenceEquals(home.SpaceWorkspaceContent, page)) home.ClearSpaceWorkspace(page);
            if (ReferenceEquals(_publishedTeamRoute, route)) DeactivatePublishedTeamNavigation();
            if (created)
            {
                route.Navigation.Changed -= OnTeamNavigationChanged;
                // Failed retirement stays owned by the original host.
                try { await page.CloseAndDrainAsync(); }
                catch (Exception cleanupFailure) { throw new AggregateException("Team chat failed and its original cleanup also failed.", failure, cleanupFailure); }
                _ownedTeamChats.Remove(page);
                _retainedTeamRoute = null;
            }
            throw;
        }
        finally { EndTeamNavigation(route); }
    }

    private ValueTask SwitchModeFromOrdinaryChatAsync(NewChatPage chat, ChatConversationMode mode)
    {
        if (mode == ChatConversationMode.SingleModel) return ValueTask.CompletedTask;
        var task = RunModeSwitchAsync(async token =>
        {
            if (!ReferenceEquals(_chatPage, chat) || !chat.CanRestoreWorkspace) return;
            if (chat.IsSending)
                throw new SpacesWorkspaceActionRefusal("Finish the active response before switching modes.");
            if (chat.IsTemporary)
                throw new SpacesWorkspaceActionRefusal("Save this temporary chat locally before switching to Team or Swarm.");
            await WithCurrentEditorPreparationAsync(async () =>
            {
                await chat.PrepareWorkspaceNavigationAsync();
                token.ThrowIfCancellationRequested();
                DemandAlive();
                if (!ReferenceEquals(_chatPage, chat) || !chat.CanRestoreWorkspace) return;
                if (chat.IsSending)
                    throw new SpacesWorkspaceActionRefusal("Finish the active response before switching modes.");
                if (chat.IsTemporary)
                    throw new SpacesWorkspaceActionRefusal("Save this temporary chat locally before switching to Team or Swarm.");
                Guid? targetConversationId = null;
                if (chat.HasStarted)
                {
                    targetConversationId = chat.ConversationId;
                }
                else if (chat.HasSavedConversationRoute)
                {
                    var saved = await _services.GetRequiredService<IConversationRepository>()
                        .GetAsync(chat.ConversationId, token);
                    if (saved is not null && IsTeamHistoryMember(saved, SpaceRegistry.ChatSpaceId))
                        targetConversationId = saved.Id;
                }
                var initialDraft = targetConversationId is null ? chat.ComposerInput.Text : null;
                await OpenTeamChatOnUiAsync(SpaceRegistry.ChatSpaceId, token, targetConversationId, mode, initialDraft,
                    alreadyPreparedOutgoing: chat);
            }, token);
        });
        ObserveQueuedSpaceAction(task);
        return ValueTask.CompletedTask;
    }

    private ValueTask ReturnToSingleModelFromTeamAsync(ChatSpacePage teamPage, Guid? conversationId)
    {
        var task = RunModeSwitchAsync(async token =>
        {
            if (!ReferenceEquals(_publishedTeamRoute?.Page, teamPage)) return;
            if (conversationId is { } activeId && teamPage.Controller.HasConversationWork(activeId))
                throw new SpacesWorkspaceActionRefusal("Finish this Team response before returning to Single Model.");
            var route = _publishedTeamRoute;
            var unboundDraft = conversationId is null &&
                route?.Page.Controller.State is { Conversation: null, Composer.Attachments.Count: 0 } state &&
                !string.IsNullOrEmpty(state.Composer.Draft)
                ? state.Composer.Draft
                : null;
            await PrepareMountedTeamDepartureAsync(token, allowUnboundDraft: conversationId is null);
            if (conversationId is not { } id)
            {
                DeactivatePublishedTeamNavigation();
                await NewConversationOnUiAsync(SpaceRegistry.ChatSpaceId, token);
                if (unboundDraft is not null && _chatPage is { HasStarted: false } newChat)
                {
                    newChat.SetDraft(unboundDraft);
                    route?.Navigation.ClearUnboundDraftIfMatches(unboundDraft);
                }
                return;
            }
            var spaceId = SpaceRegistry.ChatSpaceId;
            var originalAuthority = await ReadHistoryHomeAuthorityAsync(token);
            var conversations = _services.GetRequiredService<IConversationRepository>();
            var row = await conversations.GetAsync(id, token)
                ?? throw new SpacesWorkspaceActionRefusal("The selected conversation is no longer available.");
            if (!IsTeamHistoryMember(row, spaceId))
                throw new SpacesWorkspaceActionRefusal("That conversation is not available in Single Model Chat.");
            var chat = await NewChatSessionFactory().RestoreAsync(id, token)
                ?? throw new SpacesWorkspaceActionRefusal("The selected conversation is no longer available.");
            _ownedChats.Add(chat);
            var published = false;
            try
            {
                token.ThrowIfCancellationRequested(); DemandAlive();
                if (await ReadHistoryHomeAuthorityAsync(token) != originalAuthority)
                    throw new SpacesHistoryAuthorityRefusal("Home authority changed before returning to Single Model.");
                lock (_gate)
                {
                    DeactivatePublishedTeamNavigation();
                    PublishChatPage(chat);
                    _chatsBySpace[spaceId] = chat;
                    ObserveConversationRoute(chat);
                    published = true;
                }
                PublishStateChanged();
                await RefreshSpacesConversationsAsync(token);
            }
            finally
            {
                if (!published)
                {
#if !ANDROID
                    UnwireChatAssistants(chat);
#endif
                    await chat.DisposeAsync(); _ownedChats.Remove(chat);
                }
            }
        });
        ObserveQueuedSpaceAction(task);
        return ValueTask.CompletedTask;
    }

    private async Task RunModeSwitchAsync(Func<CancellationToken, Task> action)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_token);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                linked.Token.ThrowIfCancellationRequested();
                DemandAlive();
                try { await action(linked.Token); }
                catch (SpacesWorkspaceActionRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
                catch (SpacesHistoryAuthorityRefusal refusal) { ReportWorkspaceActionRefusal(refusal.Message); }
            });
        }
        finally { _commandSerial.Release(); }
    }
}
