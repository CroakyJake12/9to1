using Avalonia.Threading;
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

    /// <summary>Open the retained Chat-only Team Chat tab through the canonical page factory.
    /// This legacy shell still owns tab publication and the original page retirement cohort.</summary>
    internal async Task OpenChatSpacePageAsync(Guid? conversationId = null)
    {
        var services = Haven.Desktop.App.Services
            ?? throw new InvalidOperationException("The Chat Space backend requires the original services.");
        DemandCanonicalPageAcquisition();
        var page = TeamChatPageFactory.CreateLegacyChat(services, _conversations, _conversationVersioning,
            _ollama, _preferences, _sessions, _conversationSafety, conversationId);
        // A fresh page per open is not reachable from a shell field, so it must join the retained
        // cohort or its retirement would never be joined and the native CUI host would leak.
        RetainOriginalCanonicalPage(page);
        AddOrSelectTab(
            conversationId is { } id ? $"space-chat-cui-{id:N}" : $"space-chat-cui-{Guid.NewGuid():N}",
            "Team Chat",
            page,
            true,
            HavenSurface.Spaces,
            forceNewTab: true);
        await page.ActivateAsync(CancellationToken.None);
        ApplyShellVisualState();
    }
}
