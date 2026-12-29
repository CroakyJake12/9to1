using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>
/// One Team Chat composition owner. This factory acquires only a new page; the caller retains
/// its own actual navigation, selected-Space/profile admission, publication, activation and
/// retirement. In particular, an admitted selected Space must never fall back to general Chat.
/// </summary>
internal static class TeamChatPageFactory
{
    /// <summary>The old MainView command has the original Chat-only extension boundary.
    /// Retain its shell-injected owners and the actual seven-argument backend constructor.</summary>
    internal static ChatSpacePage CreateLegacyChat(IServiceProvider services,
        IConversationRepository conversations, IConversationVersioningService versioning,
        IProviderModelClient modelClient, UserPreferencesService preferences,
        ChatSessionService sessions, IConversationSafetyService safety, Guid? conversationId = null) =>
        Create(services, conversations, versioning, modelClient, preferences, sessions, safety,
            conversationId, context: null, registry: null);

    /// <summary>The live host supplies the exact admitted immutable scope and registry from
    /// its selected Space, after checking its selection, profile, and original owner. This
    /// factory does not replace those checks with a new provider, permission or route grant.
    /// The backend re-reads genuine membership on each conversation operation.</summary>
    internal static ChatSpacePage CreateScoped(IServiceProvider services, SpacesContext admittedContext,
        SpaceRegistry registry, Guid? conversationId = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(admittedContext);
        ArgumentNullException.ThrowIfNull(registry);
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(services.GetRequiredService<SpaceRegistry>(), registry))
            throw new UnauthorizedAccessException("Team Chat requires the same admitted Space registry.");
        return Create(services, services.GetRequiredService<IConversationRepository>(),
            services.GetRequiredService<IConversationVersioningService>(), services.GetRequiredService<IProviderModelClient>(),
            services.GetRequiredService<UserPreferencesService>(), services.GetRequiredService<ChatSessionService>(),
            services.GetRequiredService<IConversationSafetyService>(), conversationId, admittedContext, registry);
    }

    private static ChatSpacePage Create(IServiceProvider services, IConversationRepository conversations,
        IConversationVersioningService versioning, IProviderModelClient modelClient,
        UserPreferencesService preferences, ChatSessionService sessions, IConversationSafetyService safety,
        Guid? conversationId, SpacesContext? context, SpaceRegistry? registry)
    {
        ArgumentNullException.ThrowIfNull(services);
        Dispatcher.UIThread.VerifyAccess();
        var production = services.GetRequiredService<IConversationProductionRepository>();
        var attachments = services.GetRequiredService<IMessageAttachmentService>();
        var models = new HavenChatSpaceModelCatalog(modelClient, preferences);
        var turns = new HavenChatSpaceTurnExecutor(sessions, preferences,
            capabilities: services.GetService<ICapabilityRepository>(), attachments: attachments)
            { Production = production };
        var backend = context is null
            ? new HavenChatSpaceBackend(conversations, production, versioning, attachments, models, turns, safety)
            : new HavenChatSpaceBackend(conversations, production, versioning, attachments, models, turns, safety,
                context, registry ?? throw new InvalidOperationException("A scoped Team Chat requires its admitted Space registry."));

        // Read the current personal Assistants catalogue through the process-owned Home lease
        // so Team/Swarm setup works on cold launch without opening or keeping an Assistants tab.
        Func<CancellationToken, Task<AssistantCatalogueObservation>> catalogueReader = token =>
        {
#if !ANDROID
            if (global::Avalonia.Application.Current is global::Haven.Desktop.App app)
                return app.ReadChatRosterAsync(token);
#endif
            return Task.FromResult(new AssistantCatalogueObservation(
                [], [new("Definitions", AssistantSupportState.NotConfigured, "Home Assistants catalogue is unavailable.")]));
        };
        var collaborativeTeams = services.GetService<IAssistantTeamStore>();
        if (context is not null && collaborativeTeams is not null)
            collaborativeTeams = new ScopedTeamStore(collaborativeTeams, backend, safety, registry!, context);

        // One canonical store (or its scope admission adapter) serves advanced/unbound edits;
        // bound conversation mode & roster commits go through ChatSpaceController.SaveCoordinationAsync.
        var teamEditor = collaborativeTeams is null ? null
            : new AssistantTeamsPanel(collaborativeTeams, catalogueReader, conversationId);
        try
        {
            return new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, conversationId,
                clipboard: services.GetService<IPlatformShellService>(), avatarResolver: ResolveChatSpaceAvatar,
                collaborativeRoster: null,
                teamEditor: teamEditor, remediations: services.GetService<RemediationCoordinator>(),
                catalogueReader: catalogueReader);
        }
        catch
        {
            teamEditor?.Dispose();
            throw;
        }
    }

    private static (bool Visible, string? Source) ResolveChatSpaceAvatar(MessageRole role)
    {
        var havenSide = role == MessageRole.Assistant;
        var enabled = havenSide ? Haven.Desktop.HavenUI.Tokens.HavenPersonalisation.HavenAvatarEnabled
            : Haven.Desktop.HavenUI.Tokens.HavenPersonalisation.UserAvatarEnabled;
        var available = AvatarStore.Current?.Has(havenSide ? HavenAvatarKind.Haven : HavenAvatarKind.User) == true;
        if (!enabled || !available) return (false, null);
        return (true, havenSide ? Haven.Desktop.HavenUI.Backend.HavenDesktopImageResolver.HavenAvatarSource
            : Haven.Desktop.HavenUI.Backend.HavenDesktopImageResolver.UserAvatarSource);
    }

    /// <summary>
    /// The team editor accepts a conversation ID from text input, so merely scoping the backend
    /// does not scope team bindings. This adapter forwards to the existing canonical team store;
    /// it never creates persistence. Bound teams can be observed or changed only after the SAME
    /// backend admits their conversation. Unbound reusable rosters remain available. The existing
    /// store does not offer a cross-repository CAS; the last observed scope and team revision are
    /// rechecked before each effect, but a future atomic ownership contract remains necessary for
    /// races with independently moving conversations or rebinding teams in another host.
    /// </summary>
    private sealed class ScopedTeamStore(IAssistantTeamStore store, HavenChatSpaceBackend backend,
        IConversationSafetyService safety, SpaceRegistry registry, SpacesContext context) : IAssistantTeamStore
    {
        private async Task DemandScopeAsync(CancellationToken token)
        {
            var actual = await registry.ReadExistingAsync(backend.SpaceId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (actual is null || actual.Id != backend.SpaceId || actual.IsArchived ||
                actual.IsBuiltIn != context.Definition.IsBuiltIn)
                throw new InvalidOperationException("The selected Space is no longer available.");
        }

        private async Task<bool> IsVisibleAsync(AssistantTeam team, CancellationToken token)
        {
            if (team.ConversationId is not { } id) return true;
            // The backend's safety read admits membership without loading messages or creating a
            // branch. Foreign and stale targets are filtered; unexpected source faults are not.
            try
            {
                var actual = await backend.GetSafetySnapshotAsync(id, token).ConfigureAwait(false);
                return actual.ConversationId == id;
            }
            catch (KeyNotFoundException) { return false; }
            catch (InvalidOperationException error) when (error.Message == "The conversation is not available in the selected Space.")
            { return false; }
        }

        private async Task DemandBoundAsync(Guid conversationId, string? operation, CancellationToken token)
        {
            var actual = await backend.GetSafetySnapshotAsync(conversationId, token).ConfigureAwait(false);
            if (actual.ConversationId != conversationId)
                throw new InvalidOperationException("The team conversation changed before it was admitted.");
            if (operation is not null)
            {
                await safety.EnsureMayActAsync(conversationId, operation, token).ConfigureAwait(false);
                actual = await backend.GetSafetySnapshotAsync(conversationId, token).ConfigureAwait(false);
                if (actual.ConversationId != conversationId || actual.State != ConversationSafetyState.Active)
                    throw new InvalidOperationException("The team conversation changed or became safety-locked.");
            }
        }

        public async Task<IReadOnlyList<AssistantTeam>> ListAsync(CancellationToken cancellationToken = default)
        {
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            var rows = await store.ListAsync(cancellationToken).ConfigureAwait(false);
            var visible = new List<AssistantTeam>();
            foreach (var row in rows)
                if (await IsVisibleAsync(row, cancellationToken).ConfigureAwait(false)) visible.Add(row);
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            return visible;
        }

        public async Task<AssistantTeam?> GetAsync(Guid teamId, CancellationToken cancellationToken = default)
        {
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            var row = await store.GetAsync(teamId, cancellationToken).ConfigureAwait(false);
            var visible = row is not null && await IsVisibleAsync(row, cancellationToken).ConfigureAwait(false);
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            return visible ? row : null;
        }

        public async Task<AssistantTeam?> FindByConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
        {
            await DemandBoundAsync(conversationId, null, cancellationToken).ConfigureAwait(false);
            var row = await store.FindByConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
            await DemandBoundAsync(conversationId, null, cancellationToken).ConfigureAwait(false);
            if (row is not null && row.ConversationId != conversationId)
                throw new InvalidOperationException("The bound team no longer names the admitted conversation.");
            return row;
        }

        public async Task<AssistantTeam> SaveAsync(AssistantTeam team, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(team);
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            var previous = await store.GetAsync(team.TeamId, cancellationToken).ConfigureAwait(false);
            if (previous?.ConversationId is { } oldId)
                await DemandBoundAsync(oldId, "chat.team-save", cancellationToken).ConfigureAwait(false);
            if (team.ConversationId is { } newId && newId != previous?.ConversationId)
                await DemandBoundAsync(newId, "chat.team-save", cancellationToken).ConfigureAwait(false);
            await DemandUnchangedTeamAsync(team.TeamId, previous, cancellationToken).ConfigureAwait(false);
            return await store.SaveAsync(team, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default)
        {
            await DemandScopeAsync(cancellationToken).ConfigureAwait(false);
            var previous = await store.GetAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (previous is null) return false;
            if (previous.ConversationId is { } id)
                await DemandBoundAsync(id, "chat.team-delete", cancellationToken).ConfigureAwait(false);
            await DemandUnchangedTeamAsync(teamId, previous, cancellationToken).ConfigureAwait(false);
            return await store.DeleteAsync(teamId, cancellationToken).ConfigureAwait(false);
        }

        private async Task DemandUnchangedTeamAsync(Guid teamId, AssistantTeam? previous, CancellationToken token)
        {
            var actual = await store.GetAsync(teamId, token).ConfigureAwait(false);
            if (actual?.TeamId != previous?.TeamId || actual?.Revision != previous?.Revision ||
                actual?.ConversationId != previous?.ConversationId)
                throw new InvalidOperationException("The team changed. Refresh teams before retrying.");
            await DemandScopeAsync(token).ConfigureAwait(false);
        }
    }
}
