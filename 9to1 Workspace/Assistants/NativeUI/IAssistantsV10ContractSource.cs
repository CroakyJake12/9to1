namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Optional read-only V10 Assistant contract projection supplied by a host that owns
/// canonical V10 composition. A host without the source renders no V10 panel rather than inventing one.</summary>
public sealed record AssistantsV10ContractProjection(
    bool Available,
    string Status,
    string Catalogue,
    string Conversation,
    string Configuration,
    string Proactivity,
    string Lifecycle,
    string SecondaryConversations,
    string Outcome);

/// <summary>Refreshes the V10 Assistant contract projection from the canonical runtime.
/// Returns null when the host owner is unavailable; failures propagate to the caller.</summary>
public interface IAssistantsV10ContractSource
{
    AssistantsV10ContractProjection? Projection { get; }
    Task<AssistantsV10ContractProjection?> RefreshAsync(string action, CancellationToken cancellationToken = default);
}
