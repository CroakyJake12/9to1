using Haven.Application;
using HavenOS.Apps.Assistants.Contracts;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Maps the canonical Assistants catalogue onto a collaborative roster for one
/// conversation. Only enabled, non-archived Assistant definitions participate (Specialists are
/// a distinct catalogue kind and are not team members here); identity is the stable
/// namespace/definition id, memory scope is private per assistant, and saved tool ids are
/// preferences only — the coordinator still intersects them with the conversation grant and
/// collaborative execution grants nothing by itself.</summary>
public static class ChatSpaceCollaborativeRoster
{
    internal static IReadOnlyList<AssistantDefinitionSnapshot> Eligible(AssistantCatalogueObservation catalogue)
    {
        var members = catalogue.Definitions
            .Where(d => d.Kind == ConfiguredIdentityKind.Assistant && d.Configuration.Enabled && !d.Configuration.Archived)
            .ToArray();
        if (members.GroupBy(ParticipantKey, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Two assistants share an identity. Refresh the assistant catalogue.");
        return members;
    }

    internal static string DisplayName(AssistantDefinitionSnapshot member) =>
        string.IsNullOrWhiteSpace(member.Configuration.Name) ? "Unnamed assistant" : member.Configuration.Name.Trim();

    public static CollaborativeConversation? Build(Guid conversationId, AssistantCatalogueObservation catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var participants = Eligible(catalogue)
            .Select(Map)
            .ToArray();
        return participants.Length == 0
            ? null
            : new CollaborativeConversation(conversationId.ToString("D"), participants);
    }

    /// <summary>Resolve the ordered chat roster. A missing coordinator
    /// cannot fall back to a broadcast or another Assistant.</summary>
    public static CollaborativeConversation? Build(Guid conversationId, AssistantCatalogueObservation catalogue,
        AssistantTeam team) => Build(conversationId, catalogue, team, null);

    internal static CollaborativeConversation? Build(Guid conversationId, AssistantCatalogueObservation catalogue,
        AssistantTeam team, Func<AssistantDefinitionSnapshot, IEnumerable<string>>? currentTools,
        IEnumerable<string>? modelTools = null)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(team);
        if (team.ConversationId is { } bound && bound != conversationId)
            throw new UnauthorizedAccessException("The saved team belongs to another conversation.");
        if (team.CoordinationMode is not (CollaborativeCoordinationMode.Automatic or CollaborativeCoordinationMode.DesignatedLeader))
            throw new InvalidOperationException("The saved collaborative coordination mode is unavailable.");
        var eligible = Eligible(catalogue)
            .ToDictionary(ParticipantKey, StringComparer.Ordinal);
        var models = team.ModelInstances.ToDictionary(item => item.ParticipantId, StringComparer.Ordinal);
        if (models.Count != 0 && team.ConversationId != conversationId)
            throw new InvalidOperationException("Save the models in this conversation before using them.");
        var participants = team.ParticipantIds
            .Distinct(StringComparer.Ordinal)
            .Where(id => models.ContainsKey(id) || eligible.ContainsKey(id))
            .Select(id => models.TryGetValue(id, out var instance)
                ? instance.AsParticipant(conversationId, modelTools)
                : Map(eligible[id], currentTools?.Invoke(eligible[id])))
            .ToArray();
        if (models.Count != 0 && participants.GroupBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1 && group.Any(p => models.ContainsKey(p.ParticipantId))))
            throw new InvalidOperationException("Choose a distinct name for each chat model so @mentions have one recipient.");
        var designated = team.CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader;
        if (designated && (string.IsNullOrWhiteSpace(team.LeaderParticipantId) ||
            !participants.Any(participant => participant.ParticipantId == team.LeaderParticipantId)))
            throw new InvalidOperationException("The saved lead coordinator is unavailable. Choose an eligible lead or explicitly switch to Team mode before sending.");
        if (participants.Length == 0) return null;
        return new CollaborativeConversation(
            conversationId.ToString("D"), participants, team.CoordinationMode,
            designated ? team.LeaderParticipantId : null,
            team.AssistantAssistantVisibility, team.MaximumRounds);
    }

    public static async Task<CollaborativeConversation?> CreateAsync(
        IAssistantCanonicalBridge bridge, Guid conversationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        var catalogue = await bridge.ListAsync(cancellationToken).ConfigureAwait(false);
        return Build(conversationId, catalogue);
    }

    /// <summary>Store-backed resolution: a team bound to this conversation defines the roster;
    /// an absent saved roster never expands to every enabled assistant.</summary>
    public static async Task<CollaborativeConversation?> CreateAsync(
        IAssistantCanonicalBridge bridge, IAssistantTeamStore teamStore, Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(teamStore);
        var team = await teamStore.FindByConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        if (team is null) return null;
        var catalogue = await bridge.ListAsync(cancellationToken).ConfigureAwait(false);
        return Build(conversationId, catalogue, team);
    }

    /// <summary>Factory shape consumed by <see cref="ChatSpacePage"/>: resolves the current
    /// enabled Assistants catalogue through the canonical bridge at send time. Returns null
    /// when no eligible assistant exists, which the page surfaces as an explicit failure.</summary>
    public static Func<Guid, CancellationToken, Task<CollaborativeConversation?>> Factory(IAssistantCanonicalBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        return (conversationId, token) => CreateAsync(bridge, conversationId, token);
    }

    /// <summary>Production factory: the persistent team bound to the conversation (resolved
    /// through <paramref name="teamStore"/> at send time) defines the roster when one exists.</summary>
    public static Func<Guid, CancellationToken, Task<CollaborativeConversation?>> Factory(
        IAssistantCanonicalBridge bridge, IAssistantTeamStore teamStore)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(teamStore);
        return (conversationId, token) => CreateAsync(bridge, teamStore, conversationId, token);
    }

    /// <summary>Late-binding factory for hosts whose Assistants acquisition may initialize after
    /// the Chat Space page was first constructed. Returns null when no canonical bridge is active.</summary>
    public static Func<Guid, CancellationToken, Task<CollaborativeConversation?>> Factory(
        Func<IAssistantCanonicalBridge?> bridgeProvider, IAssistantTeamStore? teamStore = null)
    {
        ArgumentNullException.ThrowIfNull(bridgeProvider);
        return (conversationId, token) =>
        {
            var bridge = bridgeProvider();
            if (bridge is null) return Task.FromResult<CollaborativeConversation?>(null);
            return teamStore is null
                ? CreateAsync(bridge, conversationId, token)
                : CreateAsync(bridge, teamStore, conversationId, token);
        };
    }

    internal static string ParticipantKey(AssistantDefinitionSnapshot definition) =>
        $"{definition.Identity.NamespaceId}:{definition.Identity.DefinitionId}";

    private static CollaborativeParticipant Map(AssistantDefinitionSnapshot definition) => Map(definition, null);

    private static CollaborativeParticipant Map(AssistantDefinitionSnapshot definition, IEnumerable<string>? tools)
    {
        var configuration = definition.Configuration;
        var instructions = FirstNonBlank(configuration.Instructions, configuration.Purpose, configuration.Description, configuration.Role);
        return CollaborativeParticipant.Create(
            ParticipantKey(definition),
            DisplayName(definition),
            string.IsNullOrWhiteSpace(configuration.Role) ? definition.Kind.ToString() : configuration.Role,
            instructions,
            $"assistant:{definition.Identity.NamespaceId}:{definition.Identity.DefinitionId}",
            tools ?? configuration.ToolIds,
            modelId: configuration.Model.ModelId);
    }

    private static string FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
}
