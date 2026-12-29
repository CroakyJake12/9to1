using Avalonia.Threading;
#if !ANDROID
using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Spaces;
using HavenOS.Home.Core;
#endif
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Spaces;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private NativeSpacesPage? _spacesPage;
    private SpaceRegistry? _spaceRegistry;

    // The original shell retains the same registry supplied to its native sidebar.
    // Never construct a second registry (and independent mutation gate) over the same settings.
    private SpaceRegistry SpacesRegistry => _spaceRegistry
        ?? throw new InvalidOperationException("The original Spaces registry is unavailable.");

    private async Task OpenSpacesAsync()
    {
        var services = Haven.Desktop.App.Services;
        // Native and authored Builder share the exact registered owner. An
        // alternate host with no such owner keeps the same restricted
        // dependency-free activation path, never a substituted validator.
        ISpaceDraftActivationValidator? validator = services is not null &&
            ReferenceEquals(services.GetService<SpaceRegistry>(), SpacesRegistry)
            ? new OriginalSpaceDraftActivationValidator(services, SpacesRegistry) : null;
        _spacesPage ??= new NativeSpacesPage(
            SpacesRegistry,
            new SpaceGeneratedSurfaceRenderer(
                _genUiRouter,
                _genUiInstances,
                _checklistTemplate,
                _dataGridTemplate,
                _cardDeckTemplate,
                _dashboardTemplate,
                _assessmentTemplate,
                _workflowTemplate,
                _customTemplate),
            new SpaceEditPlanner(_ollama, () => _preferences.DefaultModel),
            launchSpace: LaunchSpaceAsync,
            manageLayout: OpenSpaceLayoutAsync,
            conversations: _conversations,
            activationValidator: validator,
            reportCloseRefusal: reason => _notifications.Show("Space details", reason, ToastKind.Warning, TimeSpan.FromSeconds(6)),
            openObservedConversation: OpenSpaceConversationAsync);

        AddOrSelectTab("spaces", "Spaces", _spacesPage, false, HavenSurface.Spaces);
        await _spacesPage.ActivateAsync(CancellationToken.None);
        ApplyShellVisualState();
    }

    private async Task LaunchSpaceAsync(SpaceDefinition space)
    {
        if (space.Id == SpaceRegistry.AgentSpaceId)
        {
#if !ANDROID
            try
            {
                await OpenOriginalRegisteredAssistantsAsync();
            }
            catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException
                || (exception is AggregateException aggregate && aggregate.InnerExceptions.All(
                    inner => inner is InvalidOperationException or UnauthorizedAccessException)))
            {
                // The original Assistants route needs the actual Avalonia App owners,
                // which this CUI host does not always compose. Fail loudly (the rail
                // path otherwise swallowed this into an invisible generic failure and
                // the destination looked dead) and rethrow so scope rollback and the
                // caller's status reporting still run.
                _notifications.Show("Assistants unavailable", "The Assistants workspace could not be opened in this host. Your existing data is preserved.", ToastKind.Warning, TimeSpan.FromSeconds(6));
                throw;
            }
#else
            _notifications.Show("Assistants setup required", "This host has no configured Assistant owner. Your existing data is preserved.", ToastKind.Warning, TimeSpan.FromSeconds(6));
#endif
            return;
        }
        if (space.Kind == SpaceKind.Tasks)
        {
            await OpenOriginalCanonicalTaskSpaceAsync(space.Id);
            return;
        }
        var plan = SpaceLaunchPolicy.Resolve(space);
        if (plan.Destination == SpaceLaunchDestination.StudyProduct)
        {
            await OpenStudyHomeAsync();
            return;
        }

        // MainView construction always creates the original native sidebar. It owns
        // Space selection, history admission and navigation; an unavailable original
        // cannot be replaced with a second unguarded history/model-selection path.
        var sidebar = _nativeChatSidebar
            ?? throw new InvalidOperationException("The original Chat sidebar is unavailable.");
        sidebar.SetMode(HavenMode.Chat);
        await sidebar.SelectSpaceFromShellAsync(space.Id);
        ApplyShellVisualState();
    }

    private async Task<string?> OpenSpaceConversationAsync(NativeSpacesPage manager, SpaceConversationOpenRequest request, Func<bool> isManagerCurrent)
    {
        var conversation = request.Row;
        if (conversation.Mode == HavenMode.Tasks && conversation.SpaceId is not null)
        {
            await OpenOriginalSpaceTaskConversationAsync(conversation);
            return null;
        }

        const string changed = "This chat or Space changed. Refresh Spaces before opening it.";
        if (IsDisposed) return changed;
        return await _originalShellWork.RunAsync<string?>(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed);
            Dispatcher.UIThread.VerifyAccess();
            if (_spaceRegistry is not { } registry) return changed;
            bool IsCurrent() => original.IsPublicationCurrent &&
                ReferenceEquals(manager, _spacesPage) && ReferenceEquals(SelectedTab?.Page, manager) &&
                ReferenceEquals(registry, _spaceRegistry) && isManagerCurrent();

            if (!IsCurrent() || request.Space.SpaceId == Guid.Empty ||
                conversation.Id == Guid.Empty || conversation.SpaceId != request.Space.SpaceId ||
                conversation.IsTemporary || conversation.IsArchived)
                return changed;

            // The exact saved-chat organisation and this original history opening
            // share one existing coordinator. Reserve before the new scoped read and
            // retain the same receipt through actual acquisition and tab publication.
            using var opening = _nativeOrganisationSessions?.TryBeginOriginalConversationOpening(conversation.Id);
            if (opening is null)
                return "Wait for the current saved chat action to finish before opening it.";

            async Task<Conversation?> ReadExactCurrentAsync()
            {
                if (!IsCurrent()) return null;
                var space = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => registry.ReadExistingAsync(request.Space.SpaceId, original.Token)));
                if (!IsCurrent() || space is null || space.Id != request.Space.SpaceId ||
                    space.Revision != request.Space.Revision) return null;
                var scoped = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => _conversations.GetBySpaceAsync(request.Space.SpaceId, 500, original.Token)));
                if (!IsCurrent()) return null;
                var rows = scoped.Where(row => row.Id == conversation.Id).Take(2).ToArray();
                if (rows.Length != 1 || rows[0] != conversation ||
                    rows[0].SpaceId != request.Space.SpaceId || rows[0].IsTemporary || rows[0].IsArchived)
                    return null;
                // The registry has its own mutation owner; a changed Space
                // during the scoped history read is not the observed selection.
                var confirmed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => registry.ReadExistingAsync(request.Space.SpaceId, original.Token)));
                return IsCurrent() && confirmed is not null && confirmed.Id == space.Id &&
                    confirmed.Revision == space.Revision ? rows[0] : null;
            }

            if (await ReadExactCurrentAsync() is null) return changed;
            NewChatPage? page = null;
            bool publicationAttempted = false;
            bool published = false;
            try
            {
                if (!IsCurrent()) return changed;
                DemandCanonicalPageAcquisition();
                page = AcquireOriginalShellSynchronous(original, CreateNewChatPage);
                await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.JoinAdmittedOriginalWorkAsync));
                if (!IsCurrent()) return changed;
                // Same catalogue and actual shell-owned callbacks, including the
                // Android installed catalogue, with the existing joined source owner.
                await original.AwaitAsync(ConfigureOriginalCanonicalTaskCatalogueAsync(original, page));
                var current = await ReadExactCurrentAsync();
                if (current is null) return changed;
                await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => page.LoadConversationAsync(current)));

                // A late selection/row/revision cannot publish a different target.
                if (await ReadExactCurrentAsync() is not { } final || page.CurrentConversation != final)
                    return changed;
                await PublishOriginalCanonicalTabAsync(original, () =>
                {
                    if (!IsCurrent() || page.CurrentConversation != final) return;
                    publicationAttempted = true;
                    var key = $"space-chat-{final.Id:N}";
                    AddOrSelectTab(
                        key,
                        final.Title,
                        page,
                        false,
                        HavenSurface.Spaces,
                        forceNewTab: true);
                    published = OpenTabs.Any(tab => tab.Key == key && ReferenceEquals(tab.Page, page));
                    if (published && ReferenceEquals(SelectedTab?.Page, page))
                    {
                        page.FocusComposer();
                        ApplyShellVisualState();
                    }
                });
                return published ? null : changed;
            }
            finally
            {
                if (page is not null && !published)
                {
                    // After any tab publication attempt a partial native owner may
                    // already retain the page. Never retire that uncertain mount here.
                    if (publicationAttempted) RetainOriginalCanonicalPage(page);
                    else
                    {
                        try { await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.CloseAndDrainAsync)); }
                        catch
                        {
                            // Preserve the failed close and its actual page for the
                            // shell's existing external retirement cohort.
                            RetainOriginalCanonicalPage(page);
                            throw;
                        }
                    }
                }
            }
        });
    }
    private Task OpenSpaceLayoutAsync(SpaceDefinition space)
    {
        var page = new SpaceLayoutEditorPage(SpacesRegistry, space);
        AddOrSelectTab(
            $"space-layout-{space.Id:N}",
            $"{space.Name} layout",
            page,
            true,
            HavenSurface.Spaces,
            forceNewTab: true);
        ApplyShellVisualState();
        return Task.CompletedTask;
    }

#if !ANDROID
    // The actual App's existing primary native route supplies these same owner
    // references and lifetimes. A secondary/transient MainView cannot acquire them
    // from the global service provider or manufacture a profile or route grant.
    private sealed record OriginalTeamChatHost(IServiceProvider Provider, HomeNativeWindowsComposition Home,
        MainWindow Window, SpaceRegistry Registry, CancellationToken AppLifetime, CancellationToken WindowLifetime);
    private OriginalTeamChatHost? _originalTeamChatHost;

    internal void ConfigureOriginalTeamChatRoute(IServiceProvider provider, HomeNativeWindowsComposition home,
        MainWindow window, CancellationToken appLifetime, CancellationToken windowLifetime)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsWindows() || _originalTeamChatHost is not null || !ReferenceEquals(provider, App.Services) ||
            !ReferenceEquals(window.DataContext, this) || !appLifetime.CanBeCanceled || !windowLifetime.CanBeCanceled ||
            appLifetime.IsCancellationRequested || windowLifetime.IsCancellationRequested ||
            _spaceRegistry is not { } registry || !ReferenceEquals(provider.GetService<SpaceRegistry>(), registry) ||
            !registry.HasOriginalSettingsStore(_versionedSettings))
            return; // Only this optional Team route remains unavailable.
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(provider, home);
        // The scoped factory uses these same published service owners, never an
        // unrelated store or a second model/session/safety composition.
        if (!ReferenceEquals(provider.GetService<IConversationRepository>(), _conversations) ||
            !ReferenceEquals(provider.GetService<IConversationVersioningService>(), _conversationVersioning) ||
            !ReferenceEquals(provider.GetService<IProviderModelClient>(), _ollama) ||
            !ReferenceEquals(provider.GetService<UserPreferencesService>(), _preferences) ||
            !ReferenceEquals(provider.GetService<ChatSessionService>(), _sessions) ||
            !ReferenceEquals(provider.GetService<IConversationSafetyService>(), _conversationSafety))
            return; // No substitute owner, and do not disable unrelated original product routes.
        _originalTeamChatHost = new(provider, home, window, registry, appLifetime, windowLifetime);
    }

    private bool IsOriginalTeamChatHomeCurrent(OriginalTeamChatHost host) =>
        !IsDisposed && ReferenceEquals(_originalTeamChatHost, host) && ReferenceEquals(App.Services, host.Provider) &&
        ReferenceEquals(_spaceRegistry, host.Registry) && !host.AppLifetime.IsCancellationRequested &&
        !host.WindowLifetime.IsCancellationRequested && host.Window.IsVisible &&
        ReferenceEquals(host.Window.DataContext, this) && ReferenceEquals(TopLevel.GetTopLevel(this), host.Window) &&
        host.Home.OriginalStartTask is { IsCompletedSuccessfully: true } &&
        host.Home.OriginalCloseTask is null && host.Home.OriginalProcessRetirementRequestTask is null;

    private static bool HasOriginalTeamChatServices(OriginalTeamChatHost host)
    {
        // A synchronous availability hint only. The actual action performs the
        // canonical original readiness and authenticated actor checks again.
        var services = host.Home.Runtime.Current.Services;
        return new[] { "home.core", "home.state", "permissions.trust" }.All(id =>
            services.Count(service => service.ServiceId == id) == 1 &&
            services.Any(service => service.ServiceId == id && service.IsAvailable &&
                service.State == HomeServiceLifecycleState.Ready));
    }
#endif

    private bool IsOriginalTeamChatHostAvailable()
    {
#if ANDROID
        // Android has no authenticated desktop Home profile source. Do not
        // substitute the seven-argument extension backend for an admitted Space.
        return false;
#else
        return _originalTeamChatHost is { } host && IsOriginalTeamChatHomeCurrent(host) &&
            HasOriginalTeamChatServices(host) && _edition == HavenShellEdition.New &&
            CurrentSurface == HavenSurface.Chat && !IsSplitView &&
            _nativeChatSidebar is not null && ReferenceEquals(NativeSidebarHost?.Content, _nativeChatSidebar) &&
            CaptureShellConversation()?.New is { } page && page.CanRestoreWorkspace &&
            page.CurrentConversation.Mode == HavenMode.Chat &&
            page.CurrentConversation.SpaceId == SpaceRegistry.ChatSpaceId && !page.CurrentConversation.IsArchived;
#endif
    }

    /// <summary>Open Team Chat only from the currently admitted built-in Chat Space
    /// on the actual primary Home-backed shell. Keep the extension backend ABI,
    /// but never use its unregistered history as an implicit UI fallback.</summary>
    internal async Task OpenChatSpacePageAsync(Guid? conversationId = null)
    {
        void Report(string reason)
        {
            if (!IsDisposed) _notifications.Show("Team Chat unavailable", reason, ToastKind.Warning, TimeSpan.FromSeconds(6));
        }
#if ANDROID
        Report("Team Chat needs an authenticated Home profile, which is not available on this host.");
        await Task.CompletedTask;
#else
        const string refusal = "Team Chat requires the current built-in Chat Space and authenticated Home. Select Chat again if its selection changed.";
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOriginalTeamChatHostAvailable() || _originalTeamChatHost is not { } host ||
            _nativeChatSidebar is not { } sidebar || sidebar.CaptureTeamChatSelection() is not { } selection ||
            CaptureShellConversation() is not { New: { } outgoing } target)
        {
            Report(refusal);
            return;
        }

        var result = await _originalShellWork.RunAsync<string?>(async original =>
        {
            // The actual readiness source can do background reads; only the UI
            // continuation checks the original selected surface and scene.
            original.BindPublicationGuard(() => !IsDisposed && !host.AppLifetime.IsCancellationRequested &&
                !host.WindowLifetime.IsCancellationRequested);
            using var scope = original.CreateOwnedLinkedScope(host.AppLifetime, host.WindowLifetime);
            var token = scope.Token;
            bool Current() => original.IsPublicationCurrent && IsOriginalTeamChatHostAvailable() &&
                ReferenceEquals(_originalTeamChatHost, host) && ReferenceEquals(_nativeChatSidebar, sidebar) &&
                IsCurrentShellConversation(target) && sidebar.CaptureTeamChatSelection() == selection;
            if (!Current()) return refusal;

            // An explicit saved target, if ever supplied by the original caller,
            // must be the same registered Chat row and reserve its original open.
            using var opening = conversationId is { } id
                ? _nativeOrganisationSessions?.TryBeginOriginalConversationOpening(id) : null;
            if (conversationId is not null && opening is null)
                return "Wait for the current saved chat action before opening it.";

            async Task<SpaceDefinition?> ReadScopeAsync()
            {
                if (!Current()) return null;
                if (await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Registry.GetCurrentSpaceIdAsync(token))) != SpaceRegistry.ChatSpaceId || !Current())
                    return null;
                var space = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Registry.ReadExistingAsync(SpaceRegistry.ChatSpaceId, token)));
                if (!Current() || space is not { IsBuiltIn: true, IsArchived: false } ||
                    space.Id != SpaceRegistry.ChatSpaceId || space.Revision != selection.SpaceRevision)
                    return null;
                if (await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Registry.GetCurrentSpaceIdAsync(token))) != space.Id || !Current())
                    return null;
                var final = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Registry.ReadExistingAsync(space.Id, token)));
                return Current() && final is { IsBuiltIn: true, IsArchived: false } &&
                    final.Id == space.Id && final.Revision == space.Revision ? final : null;
            }

            async Task<Conversation?> ReadTargetAsync()
            {
                if (conversationId is not { } expected || !Current()) return null;
                var rows = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => _conversations.GetBySpaceAsync(SpaceRegistry.ChatSpaceId, 500, token)));
                var matches = rows.Where(row => row.Id == expected).Take(2).ToArray();
                return Current() && matches.Length == 1 && matches[0].SpaceId == SpaceRegistry.ChatSpaceId &&
                    matches[0].Mode == HavenMode.Chat && matches[0].Kind == ConversationKind.Chat &&
                    !matches[0].IsArchived && !matches[0].IsTemporary ? matches[0] : null;
            }

            // Home startup already established the real OS-local identity. Do
            // not initialize a missing identity for a Team Chat action.
            var profile = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Home.StateStore.ReadAsync(token)));
            if (!profile.IsSuccess || profile.State is null)
                throw new InvalidDataException("The canonical Home profile state is unavailable; preserve it for recovery.");
            if (!Current() || profile.State.Records.Count(row => row.RecordId == "home.local-profile") != 1)
                return refusal;
            var actor = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Home.Profiles.GetCurrentAsync(token).AsTask()));
            if (actor is null || actor.AccountId is not null || actor.OrganisationId is not null ||
                string.IsNullOrWhiteSpace(actor.ActorId) || string.IsNullOrWhiteSpace(actor.ProfileId) ||
                string.IsNullOrWhiteSpace(actor.AuthenticationRevision) || !Current()) return refusal;
            var servicesRevision = host.Home.Runtime.Current.Revision;

            async Task<bool> SameActorAsync()
            {
                if (!Current() || host.Home.Runtime.Current.Revision != servicesRevision) return false;
                var read = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Home.StateStore.ReadAsync(token)));
                if (!read.IsSuccess || read.State is null)
                    throw new InvalidDataException("The canonical Home profile state is unavailable; preserve it for recovery.");
                var allowed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Home.Profiles.CheckAsync(read.State, actor, HomeStateCommitPhase.Publication, token).AsTask()));
                return allowed && Current() && host.Home.Runtime.Current.Revision == servicesRevision;
            }

            if (!await SameActorAsync()) return refusal;
            void OwnSource(Action action) => AcquireOriginalShellSynchronous(original, () => { action(); return true; });
            var readiness = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => WindowsHomeSameProcessRuntimeObservation.CheckAsync(host.Provider, host.Home,
                    host.AppLifetime, host.WindowLifetime, OwnSource, original.DemandPublication, token)));
            if (readiness.State != CuiSceneAvailabilityState.Ready || !await SameActorAsync() ||
                await ReadScopeAsync() is null) return refusal;
            // Do not even read an explicit scoped history row before the same
            // actual Home actor and service admission has been confirmed.
            var requested = await ReadTargetAsync();
            if (conversationId is not null && requested is null)
                return "The saved conversation is unavailable in the registered Chat Space.";
            if (!await SameActorAsync()) return refusal;

            // The same visible outgoing draft owner is prepared, without moving
            // its text, submitting it, or retiring the chat.
            async Task<bool> PrepareOutgoingAsync()
            {
                try { await outgoing.PrepareWorkspaceNavigationAsync(); return true; }
                catch (ConversationDraftConflictException) { return false; }
            }
            if (!await original.AwaitAsync(AcquireOriginalShellSynchronous(original, PrepareOutgoingAsync)))
                return "Your existing draft changed. Keep it open and resolve the draft conflict before opening Team Chat.";
            if (!await SameActorAsync() || conversationId is not null && await ReadTargetAsync() != requested ||
                await ReadScopeAsync() is not { } confirmed)
                return refusal;

            ChatSpacePage? page = null;
            bool publicationAttempted = false;
            bool published = false;
            try
            {
                if (!Current() || WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(
                    host.Provider, host.Home, readiness).State != CuiSceneAvailabilityState.Ready) return refusal;
                DemandCanonicalPageAcquisition();
                var context = new SpacesContext(SpacesModel.BuiltIns.Single(item => item.Scope == SpaceScope.Chat), confirmed);
                page = AcquireOriginalShellSynchronous(original,
                    () => TeamChatPageFactory.CreateScoped(host.Provider, context, host.Registry, conversationId));
                RetainOriginalCanonicalPage(page); // Capture the actual page before later reads or mounting callbacks.
                if (!await SameActorAsync() || conversationId is not null && await ReadTargetAsync() != requested ||
                    await ReadScopeAsync() is not { } final || final.Id != confirmed.Id || final.Revision != confirmed.Revision ||
                    !await SameActorAsync() || await ReadScopeAsync() is not { } last ||
                    last.Id != confirmed.Id || last.Revision != confirmed.Revision)
                    return refusal;

                await PublishOriginalCanonicalTabAsync(original, () =>
                {
                    if (!Current() || host.Home.Runtime.Current.Revision != servicesRevision ||
                        WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(
                            host.Provider, host.Home, readiness).State != CuiSceneAvailabilityState.Ready) return;
                    publicationAttempted = true;
                    var key = conversationId is { } targetId
                        ? $"space-chat-cui-{targetId:N}" : $"space-chat-cui-{Guid.NewGuid():N}";
                    AddOrSelectTab(key, "Team Chat", page, true, HavenSurface.Spaces, forceNewTab: true);
                    published = OpenTabs.Any(tab => tab.Key == key && ReferenceEquals(tab.Page, page));
                    // ApplySelectedTab owns the one actual activation. Do not
                    // start a second ChatSpacePage.Show on the same native mount.
                    if (published && ReferenceEquals(SelectedTab?.Page, page)) ApplyShellVisualState();
                });
                return published ? null : refusal;
            }
            finally
            {
                // A failed/uncertain tab publication remains with the original
                // retained shell cohort. Retire only a definitely unpublished page.
                if (page is not null && !publicationAttempted)
                    await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.CloseAndDrainAsync));
            }
        });
        if (result is not null) Report(result);
#endif
    }
}
