using Haven.Core;

namespace Haven.Application;

/// <summary>The stable owner of a saved choice. A fresh Home authentication
/// revision is still required on every write and is never stored here.</summary>
public sealed record ConversationOptionsOwner(string ActorId, string ProfileId, Guid? AccountId, Guid? OrganisationId)
{
    public static ConversationOptionsOwner From(AuthenticatedResourceActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(actor.AuthenticationRevision))
            throw new UnauthorizedAccessException("Reopen this chat with your current profile.");
        var owner = new ConversationOptionsOwner(actor.ActorId, actor.ProfileId, actor.AccountId, actor.OrganisationId);
        owner.Validate();
        return owner;
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ActorId) || string.IsNullOrWhiteSpace(ProfileId) ||
            AccountId == Guid.Empty || OrganisationId == Guid.Empty)
            throw new InvalidDataException("The saved chat settings owner is invalid.");
    }
}

/// <summary>Restrictions and presentation only. This record grants neither tool
/// access nor approval. Revision zero denotes the absence of a stored row.</summary>
public sealed record ConversationComposerOptions(Guid ConversationId, Guid BranchId, long Revision,
    ChatActionMode ActionMode, GenerativeUiResponseMode ResponseMode, ConversationOptionsOwner? Owner)
{
    public static ConversationComposerOptions Initial(Guid conversationId, Guid branchId) =>
        new(conversationId, branchId, 0, ChatActionMode.AllowBasicActions, GenerativeUiResponseMode.Auto, null);

    public void Validate()
    {
        if (ConversationId == Guid.Empty || BranchId == Guid.Empty || Revision < 0 ||
            ActionMode is not (ChatActionMode.JustChat or ChatActionMode.AllowBasicActions) ||
            !Enum.IsDefined(ResponseMode) || (Revision == 0 ? this != Initial(ConversationId, BranchId) : Owner is null))
            throw new InvalidDataException("The saved chat settings are invalid. Reopen the chat before continuing.");
        Owner?.Validate();
    }

    public void DemandOwner(AuthenticatedResourceActor actor, Guid conversationId, Guid branchId)
    {
        Validate();
        var principal = ConversationOptionsOwner.From(actor);
        if (ConversationId != conversationId || BranchId != branchId || Owner is not null && Owner != principal)
            throw new UnauthorizedAccessException("These settings belong to a different profile or chat branch.");
    }
}

public sealed record ConversationComposerOptionsChange(Conversation Conversation, ConversationBranch Branch,
    AuthenticatedResourceActor Actor, ConversationComposerOptions Expected,
    ChatActionMode ActionMode, GenerativeUiResponseMode ResponseMode);

public sealed class ConversationComposerOptionsConflictException() : InvalidOperationException(
    "The chat or its options changed. Reopen it to continue.") { }

/// <summary>The original conversation repository owns the compare-and-exchange.
/// The callback rechecks only the original host and Home actor. It must not
/// acquire another conversation database lease during the writer transaction.</summary>
public interface IConversationComposerOptionsRepository
{
    Task DemandCurrentComposerOptionsAsync(
        Conversation chat, ConversationBranch branch, AuthenticatedResourceActor actor,
        ConversationComposerOptions expected, CancellationToken cancellationToken);

    Task<ConversationComposerOptions> CompareExchangeComposerOptionsAsync(
        ConversationComposerOptionsChange change,
        Func<CancellationToken, Task<AuthenticatedResourceActor>> observeOriginalActor,
        CancellationToken cancellationToken);
}

/// <summary>Recheck a displayed saved Chat before leaving its branch for a new
/// Task. This read neither authorises the Task nor refreshes the caller's draft.</summary>
public interface IChatTaskOriginReader
{
    Task DemandCurrentTaskOriginAsync(Conversation chat, ConversationBranch branch,
        ConversationComposerOptions displayed, ConversationDraftWriteOwner draft,
        CancellationToken cancellationToken);
}
