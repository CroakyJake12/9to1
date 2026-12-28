namespace Haven.Application;

/// <summary>The actual individually accepted private Home write claim for one
/// source-issued operation. Each owning-store effect acquires a fresh final
/// Home fence from THIS claim before its transaction; it may not reuse a held
/// entry across distinct stores. Terminal audit follows actual release.</summary>
public interface ISpaceDeletionWriteClaim : IAsyncDisposable
{
    SpaceDeletionOriginalIntent Intent { get; }
    Task<ISpaceDeletionCommitFence?> CaptureFenceAsync(SpaceDeletionCommitStage stage,
        SpaceDeletionOperation? operation, SpaceConversationDetachReceipt? receipt, CancellationToken token);
    Task SettleAsync(SpaceDeletionWorkflowResult? actualOutcome, CancellationToken token);
}

/// <summary>The actual owner-first Home lease for one exact effect. Capture
/// precedes the owning-store transaction. Validation acquires retained Home
/// state while the owner transaction is held. DemandCurrent is pure and may
/// be used by the protected SQLite commit without recursive actor/store I/O.</summary>
public interface ISpaceDeletionCommitFence : IAsyncDisposable
{
    SpaceDeletionCommitStage Stage { get; }
    ValueTask<bool> ValidateAsync(CancellationToken token);
    void DemandCurrent();
}

public interface ISpaceDeletionWriteAuthority
{
    Task<ISpaceDeletionWriteClaim?> AcquireOriginalWriteAsync(SpaceDeletionOriginalIntent intent, CancellationToken token);
    bool IsIssuedOriginalWriteClaim(ISpaceDeletionWriteClaim claim, SpaceDeletionOriginalIntent intent);
}

/// <summary>Pure pairing to the single actual Home producer and its own
/// privately issued scope admission session. Constructor-supplied arbitrary
/// authority implementations are not an original Home WRITE source.</summary>
public interface ISpaceDeletionWriteAuthorityIssuer
{
    bool IsIssuedOriginalWriteAuthority(ISpaceDeletionWriteAuthority authority,
        SpaceDeletionAuthorityBinding binding, AuthenticatedResourceActor actor, ISpaceDeletionRetainedOwnerLease owners);
}
