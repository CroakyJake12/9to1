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
    public static CollaborativeConversation? Build(Guid conversationId, AssistantCatalogueObservation catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var participants = catalogue.Definitions
            .Where(definition => definition.Kind == ConfiguredIdentityKind.Assistant)
            .Where(definition => definition.Configuration.Enabled && !definition.Configuration.Archived)
            .Select(Map)
            .ToArray();
        return participants.Length == 0
            ? null
            : new CollaborativeConversation(conversationId.ToString("D"), participants);
    }

    public static async Task<CollaborativeConversation?> CreateAsync(
        IAssistantCanonicalBridge bridge, Guid conversationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        var catalogue = await bridge.ListAsync(cancellationToken).ConfigureAwait(false);
        return Build(conversationId, catalogue);
    }

    /// <summary>Factory shape consumed by <see cref="ChatSpacePage"/>: resolves the current
    /// enabled Assistants catalogue through the canonical bridge at send time. Returns null
    /// when no eligible assistant exists, which the page surfaces as an explicit failure.</summary>
    public static Func<Guid, CancellationToken, Task<CollaborativeConversation?>> Factory(IAssistantCanonicalBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        return (conversationId, token) => CreateAsync(bridge, conversationId, token);
    }

    private static CollaborativeParticipant Map(AssistantDefinitionSnapshot definition)
    {
        var configuration = definition.Configuration;
        var instructions = FirstNonBlank(configuration.Instructions, configuration.Purpose, configuration.Description, configuration.Role);
        return CollaborativeParticipant.Create(
            $"{definition.Identity.NamespaceId}:{definition.Identity.DefinitionId}",
            string.IsNullOrWhiteSpace(configuration.Name) ? definition.Identity.DefinitionId : configuration.Name,
            string.IsNullOrWhiteSpace(configuration.Role) ? definition.Kind.ToString() : configuration.Role,
            instructions,
            $"assistant:{definition.Identity.NamespaceId}:{definition.Identity.DefinitionId}",
            configuration.ToolIds,
            modelId: configuration.Model.ModelId);
    }

    private static string FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
}
