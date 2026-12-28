using System.Runtime.CompilerServices;
using Haven.Core;

namespace Haven.Application;

public enum SpaceDeletionCommitStage { BeginRegistry, DetachConversations, VerifyCompletedDetach, CompleteRegistry, ClearSelection }

/// <summary>Pure source-issued pairing. A caller-created interface implementation,
/// detached membership payload or copied receipt is not an original observation.</summary>
public interface ISpaceDeletionConversationSourceIssuer
{
    bool IsIssuedOriginalSpaceDeletionSource(ISpaceDeletionConversationSource source,
        ISpaceDeletionWriteAuthority sameAdmissionAuthority);
    bool IsIssuedOriginalMembershipPage(ISpaceDeletionConversationSource source, ConversationSpaceMembershipPage page);
    bool IsIssuedOriginalDetachReceipt(ISpaceDeletionConversationSource source, SpaceConversationDetachReceipt receipt);
}

/// <summary>The actual application's complete retained-owner scope authority.
/// The scope lease must be issued by this SAME owner; a caller assertion that
/// no pages are mounted does not constitute admission.</summary>
public interface ISpaceDeletionRetainedOwnerIssuer
{
    bool IsIssuedOriginalDeletionLease(ISpaceDeletionRetainedOwnerLease lease);
}

/// <summary>Opaque in-process intent, created only after the actual complete
/// membership observation and original scope preparation have been admitted.
/// Titles/rows are kept in the original producer; the Home review binds their
/// exact fingerprint rather than transferring conversation contents.</summary>
public sealed class SpaceDeletionOriginalIntent
{
    internal SpaceDeletionOriginalIntent(SpaceDefinition space, Guid operationId,
        SpaceDeletionAuthorityBinding binding, AuthenticatedResourceActor actor,
        ConversationSpaceMembershipPage membership, SpaceDeletionOperation? recovery)
    {
        Space = space;
        OperationId = operationId;
        Binding = binding;
        Actor = actor;
        Membership = membership;
        Recovery = recovery;
    }
    public SpaceDefinition Space { get; }
    public Guid OperationId { get; }
    public SpaceDeletionAuthorityBinding Binding { get; }
    public AuthenticatedResourceActor Actor { get; }
    public ConversationSpaceMembershipPage Membership { get; }
    public SpaceDeletionOperation? Recovery { get; }
}

/// <summary>Single trusted producer for the SAME registry/settings, conversation
/// repository issuer and complete retained-owner issuer. No model or request
/// can mint an intent from an ID, boolean or copied membership page.</summary>
public sealed class SpaceDeletionOriginalIntentIssuer
{
    private readonly SpaceRegistry _registry;
    private readonly IVersionedSettingsStore _settings;
    private readonly ISpaceDeletionConversationSourceIssuer _conversationIssuer;
    private readonly ISpaceDeletionRetainedOwnerIssuer _retainedIssuer;
    private readonly object _bindingGate = new();
    private ISpaceDeletionWriteAuthorityIssuer? _writeIssuer;
    private readonly ConditionalWeakTable<SpaceDeletionOriginalIntent, Original> _issued = new();
    private sealed record Original(ISpaceDeletionConversationSource Conversations,
        ISpaceDeletionRetainedOwnerLease Owners, ISpaceDeletionWriteAuthority WriteAuthority);

    public SpaceDeletionOriginalIntentIssuer(SpaceRegistry sameRegistry, IVersionedSettingsStore sameSettings,
        ISpaceDeletionConversationSourceIssuer sameConversationIssuer, ISpaceDeletionRetainedOwnerIssuer sameRetainedIssuer)
    {
        _registry = sameRegistry ?? throw new ArgumentNullException(nameof(sameRegistry));
        _settings = sameSettings ?? throw new ArgumentNullException(nameof(sameSettings));
        _conversationIssuer = sameConversationIssuer ?? throw new ArgumentNullException(nameof(sameConversationIssuer));
        _retainedIssuer = sameRetainedIssuer ?? throw new ArgumentNullException(nameof(sameRetainedIssuer));
        if (!_registry.HasOriginalSettingsStore(_settings) || _settings is not IVersionedSettingsGuardedCompareExchange)
            throw new UnauthorizedAccessException("Use the SAME canonical guarded Spaces settings owner.");
    }

    /// <summary>Trusted original App composition only, once. No operation or
    /// request payload can replace the actual Home claim issuer.</summary>
    public void BindOriginalWriteAuthorityIssuer(ISpaceDeletionWriteAuthorityIssuer actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        lock (_bindingGate)
        {
            if (_writeIssuer is not null) throw new InvalidOperationException("The original Home Space deletion WRITE issuer is already bound.");
            _writeIssuer = actual;
        }
    }

    public bool HasOriginalRegistry(SpaceRegistry registry) =>
        ReferenceEquals(registry, _registry) && _registry.HasOriginalSettingsStore(_settings);

    public bool HasOriginalRegistry(SpaceRegistry registry, IVersionedSettingsStore settings) =>
        ReferenceEquals(registry, _registry) && ReferenceEquals(settings, _settings) &&
        _registry.HasOriginalSettingsStore(settings);

    public bool IsIssuedOriginalScope(ISpaceDeletionRetainedOwnerLease owners, Guid spaceId) =>
        owners is not null && spaceId != Guid.Empty && owners.SpaceId == spaceId && owners.IsCurrent &&
        _retainedIssuer.IsIssuedOriginalDeletionLease(owners);

    public async Task<bool> RevalidateScopeAsync(SpaceDeletionAuthorityBinding binding, Guid spaceId,
        ISpaceDeletionRetainedOwnerLease owners, CancellationToken token)
    {
        if (!binding.IsValid || !IsIssuedOriginalScope(owners, spaceId)) return false;
        var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
        var space = await _registry.ReadExistingAsync(spaceId, token).ConfigureAwait(false);
        return snapshot.StoreIdentity == binding.RegistryStore && space is not null && Eligible(space) &&
            IsIssuedOriginalScope(owners, spaceId);
    }

    internal async Task<SpaceDeletionOriginalIntent> IssueAsync(SpaceDefinition space, Guid operationId,
        SpaceDeletionAuthorityBinding binding, ISpaceDeletionConversationSource conversations,
        ConversationSpaceMembershipPage membership, ISpaceDeletionRetainedOwnerLease owners,
        ISpaceDeletionWriteAuthority actualWriteAuthority, SpaceDeletionOperation? recovery, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(conversations);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(actualWriteAuthority);
        var writeIssuer = _writeIssuer;
        if (operationId == Guid.Empty || !binding.IsValid || !Eligible(space) ||
            writeIssuer is null || !writeIssuer.IsIssuedOriginalWriteAuthority(actualWriteAuthority, binding, conversations.Actor, owners) ||
            !_conversationIssuer.IsIssuedOriginalSpaceDeletionSource(conversations, actualWriteAuthority) ||
            !_conversationIssuer.IsIssuedOriginalMembershipPage(conversations, membership) ||
            !_retainedIssuer.IsIssuedOriginalDeletionLease(owners) || !owners.IsCurrent ||
            owners.SpaceId != space.Id || conversations.SpaceId != space.Id ||
            membership.SpaceId != space.Id || membership.HasMore ||
            membership.Status != ConversationSpaceReadStatus.Available ||
            membership.StoreIdentity != binding.ConversationStore ||
            conversations.StoreIdentity != binding.ConversationStore ||
            conversations.Actor.ProfileId != binding.ProfileId ||
            conversations.Actor.AccountId is not null || conversations.Actor.OrganisationId is not null ||
            membership.Rows.Count > 1000 ||
            membership.Rows.Any(row => row.Id == Guid.Empty || row.SpaceId != space.Id || row.IsTemporary ||
                row.Mode != HavenMode.Chat || row.Kind != ConversationKind.Chat || row.LessonId is not null) ||
            membership.Rows.Select(row => row.Id).Distinct().Count() != membership.Rows.Count)
            throw new UnauthorizedAccessException("The actual complete settled personal Space deletion observation is unavailable.");

        var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
        if (snapshot.StoreIdentity != binding.RegistryStore)
            throw new UnauthorizedAccessException("The actual original Spaces settings identity changed.");
        var current = await _registry.ReadExistingAsync(space.Id, token).ConfigureAwait(false);
        var operation = await _registry.ReadDeletionAsync(operationId, token).ConfigureAwait(false);
        if (current is null || !Matches(current, space) || operation != recovery ||
            recovery is not null && !MatchesOperation(recovery, space, operationId, binding, recovery) ||
            !owners.IsCurrent || !_retainedIssuer.IsIssuedOriginalDeletionLease(owners))
            throw new UnauthorizedAccessException("The exact Space, durable operation or retained owner changed before review.");
        var intent = new SpaceDeletionOriginalIntent(space, operationId, binding, conversations.Actor, membership, recovery);
        _issued.Add(intent, new(conversations, owners, actualWriteAuthority));
        return intent;
    }

    public bool IsIssuedOriginalIntent(SpaceDeletionOriginalIntent intent) =>
        intent is not null && _issued.TryGetValue(intent, out var actual) &&
        _writeIssuer?.IsIssuedOriginalWriteAuthority(actual.WriteAuthority, intent.Binding, intent.Actor, actual.Owners) == true &&
        _conversationIssuer.IsIssuedOriginalSpaceDeletionSource(actual.Conversations, actual.WriteAuthority) &&
        _conversationIssuer.IsIssuedOriginalMembershipPage(actual.Conversations, intent.Membership) &&
        _retainedIssuer.IsIssuedOriginalDeletionLease(actual.Owners) &&
        actual.Owners.IsCurrent && actual.Owners.SpaceId == intent.Space.Id &&
        actual.Conversations.Actor == intent.Actor && actual.Conversations.SpaceId == intent.Space.Id;

    public bool MatchesOriginalScope(SpaceDeletionOriginalIntent intent, ISpaceDeletionRetainedOwnerLease actual) =>
        IsIssuedOriginalIntent(intent) && _issued.TryGetValue(intent, out var owner) &&
        ReferenceEquals(owner.Owners, actual);

    /// <summary>Pure current producer/retained-lease proof. May run while an
    /// actual Home/SQLite/settings entry is held; never performs owner reads.</summary>
    public void DemandOriginalCommit(SpaceDeletionOriginalIntent intent)
    {
        if (!IsIssuedOriginalIntent(intent))
            throw new UnauthorizedAccessException("The exact original Space deletion intent or its retained scope was withdrawn.");
    }

    public async Task<bool> RevalidateReviewAsync(SpaceDeletionOriginalIntent intent, CancellationToken token)
    {
        if (!IsIssuedOriginalIntent(intent) || !_issued.TryGetValue(intent, out var actual)) return false;
        var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
        var space = await _registry.ReadExistingAsync(intent.Space.Id, token).ConfigureAwait(false);
        var operation = await _registry.ReadDeletionAsync(intent.OperationId, token).ConfigureAwait(false);
        if (snapshot.StoreIdentity != intent.Binding.RegistryStore || space is null ||
            !Matches(space, intent.Space) || operation != intent.Recovery) return false;
        var page = await actual.Conversations.ReadMembershipAsync(intent.Space.Id, token).ConfigureAwait(false);
        return _conversationIssuer.IsIssuedOriginalMembershipPage(actual.Conversations, page) &&
            page.Status == ConversationSpaceReadStatus.Available && !page.HasMore &&
            page.StoreIdentity == intent.Binding.ConversationStore && page.SpaceId == intent.Space.Id &&
            page.Rows.OrderBy(row => row.Id).SequenceEqual(intent.Membership.Rows.OrderBy(row => row.Id)) &&
            IsIssuedOriginalIntent(intent);
    }

    /// <summary>Before owner transaction/Home held-entry acquisition only.
    /// Actual pending/complete registry receipt and source-issued SQLite receipt
    /// must agree with the SAME privately reviewed operation.</summary>
    public async Task<bool> RevalidateStageAsync(SpaceDeletionOriginalIntent intent, SpaceDeletionCommitStage stage,
        SpaceDeletionOperation? operation, SpaceConversationDetachReceipt? receipt, CancellationToken token)
    {
        if (!IsIssuedOriginalIntent(intent) || !_issued.TryGetValue(intent, out var actual)) return false;
        if (stage == SpaceDeletionCommitStage.BeginRegistry)
            return intent.Recovery is null && operation is null && receipt is null &&
                await RevalidateReviewAsync(intent, token).ConfigureAwait(false);
        var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
        var current = await _registry.ReadExistingAsync(intent.Space.Id, token).ConfigureAwait(false);
        var stored = await _registry.ReadDeletionAsync(intent.OperationId, token).ConfigureAwait(false);
        if (snapshot.StoreIdentity != intent.Binding.RegistryStore || operation is null || stored != operation ||
            current is null || !MatchesOperation(operation, current, intent.OperationId, intent.Binding, intent.Recovery))
            return false;
        if (intent.Recovery is null && operation.ArchivedRevision != checked(intent.Space.Revision + 1))
            return false;
        if (stage == SpaceDeletionCommitStage.DetachConversations ||
            stage == SpaceDeletionCommitStage.VerifyCompletedDetach)
            return receipt is null &&
                operation.Stage == (stage == SpaceDeletionCommitStage.DetachConversations
                    ? SpaceDeletionStage.AwaitingConversationDetach : SpaceDeletionStage.Complete) &&
                IsIssuedOriginalIntent(intent);
        if (receipt is null || !_conversationIssuer.IsIssuedOriginalDetachReceipt(actual.Conversations, receipt) ||
            receipt.OperationId != intent.OperationId || receipt.SpaceId != intent.Space.Id ||
            receipt.ArchivedRevision != operation.ArchivedRevision ||
            receipt.RegistryStoreIdentity != intent.Binding.RegistryStore ||
            receipt.StoreIdentity != intent.Binding.ConversationStore || receipt.ProfileId != intent.Binding.ProfileId)
            return false;
        return (stage == SpaceDeletionCommitStage.CompleteRegistry ||
                stage == SpaceDeletionCommitStage.ClearSelection && operation.Stage == SpaceDeletionStage.Complete) &&
            IsIssuedOriginalIntent(intent);
    }

    internal void Retire(SpaceDeletionOriginalIntent intent) => _issued.Remove(intent);

    private static bool Eligible(SpaceDefinition space) => !space.IsBuiltIn && space.Origin == SpaceOrigin.UserCreated &&
        (space.Kind is SpaceKind.General or SpaceKind.Chat) && space.Shares is not { Count: > 0 };

    private static bool Matches(SpaceDefinition stored, SpaceDefinition expected) =>
        Eligible(stored) && stored.Id == expected.Id && stored.Revision == expected.Revision &&
        stored.ActiveConfigurationRevision == expected.ActiveConfigurationRevision &&
        stored.DraftConfigurationRevision == expected.DraftConfigurationRevision &&
        stored.DraftBaseActiveRevision == expected.DraftBaseActiveRevision &&
        stored.UpdatedAt == expected.UpdatedAt && stored.IsArchived == expected.IsArchived &&
        stored.Kind == expected.Kind && stored.ParentSpaceId == expected.ParentSpaceId;

    private static bool MatchesOperation(SpaceDeletionOperation operation, SpaceDefinition archived,
        Guid id, SpaceDeletionAuthorityBinding binding, SpaceDeletionOperation? recovery) =>
        Eligible(archived) && archived.IsArchived && archived.Id == operation.SpaceId &&
        archived.Revision == operation.ArchivedRevision && operation.OperationId == id &&
        operation.Authority == binding && (recovery is null ||
            recovery.OperationId == operation.OperationId && recovery.ArchivedRevision == operation.ArchivedRevision &&
            recovery.RequestedAt == operation.RequestedAt);
}
