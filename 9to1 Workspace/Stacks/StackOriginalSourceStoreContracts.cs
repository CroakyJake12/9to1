namespace HavenOS.Apps.Stacks;

/// <summary>Opaque receipt issued by the same actual store. It is neither a Home grant nor a persisted identity.</summary>
public interface IStackOriginalSourceRevision { }

public sealed record StackOriginalSourceLoad(StackManifest Manifest, IStackOriginalSourceRevision Revision);

/// <summary>Optional full-source CAS path. Existing non-files test/provider stores keep their existing contract.</summary>
public interface IStackOriginalSourceProjectStore : IStackProjectStore
{
    Task<StackOriginalSourceLoad> LoadOriginalAsync(CancellationToken cancellationToken = default);
    Task ValidateOriginalRevisionAsync(IStackOriginalSourceRevision originalRevision, CancellationToken cancellationToken = default);
    Task ValidateOriginalRevisionPairAsync(IStackOriginalSourceRevision current, IStackOriginalSourceRevision observed,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new StackFailureException(StackFailureCode.CapabilityUnavailable,
            "This store cannot validate paired original source receipts.", "original-source"));
    Task<IStackOriginalSourceRevision> SaveOriginalAsync(StackManifest manifest,
        IStackOriginalSourceRevision originalRevision, CancellationToken cancellationToken = default);
}

/// <summary>Storage-only observation through an existing writer fence. This cannot attest Home or Files admission.</summary>
public interface IStackBorrowedOriginalSourceProjectStore : IStackOriginalSourceProjectStore
{
    Task<StackOriginalSourceLoad> LoadBorrowedOriginalAsync(CancellationToken cancellationToken = default);

    /// <summary>Compare two borrowed observations on the same no-create/no-recovery fence.</summary>
    Task ValidateBorrowedOriginalRevisionPairAsync(IStackOriginalSourceRevision current, IStackOriginalSourceRevision observed,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new StackFailureException(StackFailureCode.CapabilityUnavailable,
            "This store cannot compare paired borrowed source receipts.", "original-source"));
}
