using Haven.Core;

namespace Haven.Application;

public enum SavedConversationOrganisationAction { Rename, Archive, Delete }
public enum SavedConversationOrganisationStatus { Applied, Conflict, Refused }

/// <summary>A receipt from the actual existing conversation store, not a UI prediction.
/// For Delete, Applied has no remaining conversation; rename/archive return the exact committed row.</summary>
public sealed record SavedConversationOrganisationResult(
    SavedConversationOrganisationStatus Status, Conversation? Conversation, string Message)
{
    public bool Applied => Status == SavedConversationOrganisationStatus.Applied;
    public static SavedConversationOrganisationResult Refused(string message) =>
        new(SavedConversationOrganisationStatus.Refused, null, message);
    public static SavedConversationOrganisationResult Conflict() =>
        new(SavedConversationOrganisationStatus.Conflict, null, "This chat changed. Refresh its history and try again.");
}

/// <summary>Conditional organisation operations over an existing, exact saved active row.
/// This capability does not authorize a caller, select a Space, or create a conversation.
/// The actual route owner must admit the observed scope and any live page operation first.
/// Current ordinary admission is registered Space membership only; ambiguous unassigned
/// history requires a separate authoritative ownership proof before it can be supported.</summary>
public interface ISavedConversationOrganisationStore
{
    Task<SavedConversationOrganisationResult> TryOrganiseSavedConversationAsync(
        Conversation expected, SavedConversationOrganisationAction action, string? title,
        CancellationToken cancellationToken);
}
