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
            LaunchSpaceAsync,
            DeleteSpaceAsync,
            OpenSpaceLayoutAsync,
            _conversations,
            OpenSpaceConversationAsync);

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

    private async Task DeleteSpaceAsync(Guid spaceId)
    {
        var conversations = await _conversations.GetRecentAsync(HavenMode.Chat, int.MaxValue, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        foreach (var conversation in conversations.Where(item => item.SpaceId == spaceId))
            await _conversations.UpsertConversationAsync(conversation with { SpaceId = null, UpdatedAt = now }, CancellationToken.None);

        if (_newChatPage?.CurrentConversation.SpaceId == spaceId)
            await _newChatPage.AssignSpaceAsync(null);

        await SpacesRegistry.DeleteAsync(spaceId, CancellationToken.None);
        if (_nativeChatSidebar is not null)
            await _nativeChatSidebar.ReloadSpaceScopeAsync();
    }

    private async Task OpenSpaceConversationAsync(Conversation conversation)
    {
        if (conversation.Mode == HavenMode.Tasks && conversation.SpaceId is not null)
        {
            await OpenOriginalSpaceTaskConversationAsync(conversation);
            return;
        }
        var page = CreateNewChatPage();
        await ConfigureAddMenuAsync(page);
        await page.LoadConversationAsync(conversation);
        AddOrSelectTab(
            $"space-chat-{conversation.Id:N}",
            conversation.Title,
            page,
            false,
            HavenSurface.Spaces,
            forceNewTab: true);
        page.FocusComposer();
        ApplyShellVisualState();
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
