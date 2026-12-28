using Haven.Core;

namespace Haven.Application;

/// <summary>The durable acknowledgement of the exact protected SQLite detach. It is
/// persisted in the SAME transaction as membership changes, not a claim of a
/// corresponding registry commit. No conversation content is stored in the receipt.</summary>
public sealed record SpaceConversationDetachReceipt(
    int SchemaVersion, SettingsStoreIdentity RegistryStoreIdentity,
    ResourceStoreIdentity StoreIdentity, string ProfileId,
    Guid OperationId, Guid SpaceId, long ArchivedRevision, DateTimeOffset RequestedAt,
    DateTimeOffset CommittedAt, IReadOnlyList<Guid> ConversationIds);

public sealed record SpaceConversationDetachResult(
    ConversationSpaceCommitStatus Status, SpaceConversationDetachReceipt? Receipt = null);

/// <summary>Unlike the general membership-write context, deletion must bind its
/// actual pending operation and previously durable receipt (if recovering).</summary>
public sealed record SpaceDeletionConversationAdmissionContext(
    ResourceStoreIdentity StoreIdentity, Guid SpaceId, SpaceDeletionOperation? Operation,
    IReadOnlyList<ConversationSpaceChange> Changes, SpaceConversationDetachReceipt? PreviousReceipt,
    ConversationSpaceCommitPhase Phase, ISpaceDeletionWriteClaim? OriginalClaim);

/// <summary>Trusted scoped host admission for one actual actor/store/Space
/// operation. Read admission has a null operation and no effect. The callback
/// must confirm the current Home actor and exact store/resource authority,
/// pending registry operation and retained-page preflight for writes; it may
/// not re-enter the protected SQLite store or claim a generic ownership receipt
/// is sufficient for a scoped mutation. A false result means no new effect.</summary>
public interface ISpaceDeletionConversationAdmission
{
    ValueTask<bool> CheckAsync(SpaceDeletionConversationAdmissionContext context, CancellationToken token);
}

/// <summary>Bound to the actual original repository/physical store, actor, and
/// trusted scoped admission. This is a deletion-only capability, not general
/// assignment, conversation creation, or arbitrary row deletion.</summary>
public interface ISpaceDeletionConversationSource
{
    ResourceStoreIdentity StoreIdentity { get; }
    string ProfileId { get; }
    AuthenticatedResourceActor Actor { get; }
    Guid SpaceId { get; }
    Task<ConversationSpaceMembershipPage> ReadMembershipAsync(Guid spaceId, CancellationToken token);
    Task<SpaceConversationDetachResult> DetachAsync(SpaceDeletionOperation operation,
        IReadOnlyList<Conversation> expectedRows, ISpaceDeletionWriteClaim actualClaim, CancellationToken token);
}
