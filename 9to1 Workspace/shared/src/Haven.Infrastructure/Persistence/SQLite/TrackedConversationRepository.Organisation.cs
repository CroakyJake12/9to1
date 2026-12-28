using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class UsageTrackingConversationRepository : ISavedConversationOrganisationStore
{
    // Forward the same existing store's actual CAS acknowledgement. Metadata
    // organisation does not replay usage recording or provider capture.
    public Task<SavedConversationOrganisationResult> TryOrganiseSavedConversationAsync(
        Conversation expected, SavedConversationOrganisationAction action, string? title,
        CancellationToken cancellationToken) =>
        inner.TryOrganiseSavedConversationAsync(expected, action, title, cancellationToken);
}
