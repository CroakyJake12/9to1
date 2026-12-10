using Haven.Application.Games;

namespace Haven.Application;

/// <summary>Private coupling of the configured Files selection issuer and kernel owner. These
/// public interfaces and paths grant nothing; the configured sources recognize SAME objects.</summary>
public interface IDeveloperProjectOriginalPhysicalReadSelectionSource : IDeveloperProjectOriginalReadSelectionSource
{
    void DemandExternalOriginalReadSelectionJoin();
    bool IsIssuedOriginalPhysicalBinding(IDeveloperProjectOriginalReadSelection sameSelection,
        IDeveloperProjectOriginalPhysicalSelection samePhysicalSelection);
    string? GetOriginalProjectPathForReview(IDeveloperProjectOriginalReadSelection sameSelection) => null;
}
public interface IDeveloperProjectOriginalPhysicalSelection : IAsyncDisposable
{
    string OriginalProjectRoot { get; }
    // Reusable directory identity for persistent registered READ trust. Missing native
    // identity must leave existing individual approval available, never reusable trust.
    string? OriginalStableDirectoryIdentity => null;
    Task CloseAndDrainAsync();
}
/// <summary>A live observation of the exact held root of an existing project. This is not
/// a source manifest, an empty-directory assertion, registration permission, or file authority.</summary>
public interface IDeveloperProjectOriginalExistingRootRead : IAsyncDisposable
{
    string OriginalProjectRoot { get; }
    Task RevalidateOriginalAsync(CancellationToken cancellationToken);
    /// <summary>One bounded directory observation, not a file read or navigation authority.
    /// Empty path selects the held root. The next cursor is single-use and live only within
    /// this same root READ and directory; restarting a listing invalidates its previous cursor.</summary>
    Task<DeveloperProjectDirectoryMetadataResult> ReadDirectoryMetadataPageAsync(string relativeDirectory,
        IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken cancellationToken)
        => throw new NotSupportedException("The held native root cannot provide directory metadata pages.");
    /// <summary>Prepares at most one exact file metadata witness under this live root READ.
    /// The returned target is not an authorization to open a stream or disclose file bytes.
    /// Future content READ needs its own Home claim on the SAME privately issued target.</summary>
    Task<DeveloperProjectExactFileReadTargetResult> PrepareExactFileReadTargetAsync(string relativePath,
        CancellationToken cancellationToken)
        => throw new NotSupportedException("The held native root cannot prepare an exact file READ target.");
}

public interface IDeveloperProjectDirectoryMetadataCursor { }
public enum DeveloperProjectDirectoryMetadataKind { File, Directory, Unavailable }
public sealed record DeveloperProjectDirectoryMetadataEntry(string Name, DeveloperProjectDirectoryMetadataKind Kind);
public sealed record DeveloperProjectDirectoryMetadataPage(
    IReadOnlyList<DeveloperProjectDirectoryMetadataEntry> Entries,
    int OmittedUnsafeNames, IDeveloperProjectDirectoryMetadataCursor? Next);

/// <summary>Only bounded page outcomes, never a replacement for source/READ or cleanup failures.
/// Refusals carry no rows, cursor or file authority.</summary>
public abstract record DeveloperProjectDirectoryMetadataResult
{
    private DeveloperProjectDirectoryMetadataResult() { }
    public sealed record Observed(DeveloperProjectDirectoryMetadataPage Page) : DeveloperProjectDirectoryMetadataResult;
    public sealed record Refused(DeveloperProjectDirectoryMetadataRefusal Reason) : DeveloperProjectDirectoryMetadataResult;
}
public enum DeveloperProjectDirectoryMetadataRefusal { InvalidCursor, FolderChanged, UnavailableFolder, DirectoryLimit }

/// <summary>Metadata only. Lifetime is owned by the original root READ; there is deliberately
/// no public stream, handle, content method, write, or approval on this target.</summary>
public interface IDeveloperProjectOriginalExactFileReadTarget
{
    string RelativePath { get; }
    long ObservedSizeBytes { get; }
    Task<bool> IsOriginalVersionCurrentAsync(CancellationToken cancellationToken);
}
public abstract record DeveloperProjectExactFileReadTargetResult
{
    private DeveloperProjectExactFileReadTargetResult() { }
    public sealed record Prepared(IDeveloperProjectOriginalExactFileReadTarget Target) : DeveloperProjectExactFileReadTargetResult;
    public sealed record Refused(DeveloperProjectExactFileTargetRefusal Reason) : DeveloperProjectExactFileReadTargetResult;
}
public enum DeveloperProjectExactFileTargetRefusal { AnotherTargetHeld, UnavailableFile, ChangedFile }

/// <summary>Owned native readback only. The configured Files owner keeps the SAME
/// original acquisition private; implementing this interface cannot mint a claim.</summary>
public interface IDeveloperProjectOriginalGamesHudPrelude : IAsyncDisposable
{
    void DemandCurrentPrelude();
    /// <summary>Review-only observation. False means a definite changed native
    /// precondition; an indeterminate observation throws. This grants nothing.</summary>
    bool IsOriginalPreludeCurrentForReview()
    {
        DemandCurrentPrelude();
        return true;
    }
    /// <summary>Compare only the original four native targets against the
    /// retained ordered effect record. No contents, write or phase token
    /// leaves this lease. A matching unrecorded effect remains diagnostic.</summary>
    GamesHudRecoveryProgress InspectOwnedProgress(IReadOnlyList<GamesHudRecoveryFileEffect> exactFootprint,
        GamesHudRecoveryJournalCursor recorded) => GamesHudRecoveryProgress.Hold;
}

public interface IDeveloperProjectOriginalPhysicalCaptureSource
{
    /// <summary>Uses the SAME configured kernel's existing descriptor engine. A source lacking
    /// that capability refuses saved-project operations; callers never fall back to path-only IO.</summary>
    IDeveloperOriginalRegisteredProjectNativeSource CreateOriginalRegisteredProjectNativeSource(
        Func<IDeveloperOriginalRegisteredProjectSelectionSource> sameSelections,
        IDeveloperProjectOriginalWorkspaceMetadataStore sameConfiguredStore)
        => throw new NotSupportedException("The SAME kernel has no registered-project metadata custody.");
    /// <summary>Hold the SAME Linux parent descriptors for two fixed HUD leaves. Observes
    /// absence only; there is no path selection, byte effect, edit pin or grant.</summary>
    Task<IDeveloperProjectOriginalGamesHudPrelude> HoldOriginalGamesHudPreludeAsync(
        IDeveloperProjectOriginalExistingSourceCapture sameCapture, CancellationToken cancellationToken)
        => throw new NotSupportedException("The configured native source cannot observe reviewed Games HUD targets.");
    Task ValidateOriginalCreateTargetAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        string projectRelativePath, CancellationToken cancellationToken)
        => throw new NotSupportedException("The native source cannot verify absent-target CREATE.");
    /// <summary>Retains the existing parent descriptor and probes actual native absence. No
    /// caller path check or remembered absence can authorize the final no-replace publication.</summary>
    Task<IDeveloperProjectOriginalEditCurrentnessPin> AcquireOriginalCreateCurrentnessPinAsync(
        IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        string projectRelativePath, string reviewedAfterSha256, CancellationToken cancellationToken)
        => throw new NotSupportedException("The native source has no absent-target currentness owner.");
    Task<string> ApplyOriginalCapturedFileCreateAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        IDeveloperProjectOriginalReadAdmission sameReadAdmission,
        IDeveloperProjectOriginalEditAdmission sameCreateAdmission,
        string projectRelativePath, string reviewedAfterText, CancellationToken cancellationToken)
        => throw new NotSupportedException("The native source does not implement reviewed absent-target CREATE.");
    Task<IDeveloperProjectOriginalPhysicalSelection> OpenOriginalSelectionAsync(
        string sameConfiguredFilesRoot, string explicitlySelectedExistingProjectRoot, CancellationToken cancellationToken);
    bool IsIssuedOriginalSelection(IDeveloperProjectOriginalPhysicalSelection sameSelection);
    Task RevalidateOriginalSelectionAsync(IDeveloperProjectOriginalPhysicalSelection sameSelection, CancellationToken cancellationToken);
    Task<IDeveloperProjectOriginalExistingSourceCapture> CaptureOriginalAsync(
        IDeveloperProjectOriginalPhysicalSelection samePhysicalSelection,
        IDeveloperProjectOriginalReadSelection sameSelection,
        IDeveloperProjectOriginalReadAdmission sameReadAdmission, CancellationToken cancellationToken);
    /// <summary>Run only a directory identity check through the SAME active original READ.
    /// No child enumeration or source bytes, and no transferable authority.</summary>
    Task<IDeveloperProjectOriginalExistingRootRead> CaptureOriginalRootReadAsync(
        IDeveloperProjectOriginalPhysicalSelection samePhysicalSelection,
        IDeveloperProjectOriginalReadSelection sameSelection,
        IDeveloperProjectOriginalReadAdmission sameReadAdmission, CancellationToken cancellationToken)
        => throw new NotSupportedException("The native source has no exact existing project root-only READ.");
    bool IsIssuedOriginalCapture(IDeveloperProjectOriginalSourceCapture sameCapture,
        IDeveloperProjectOriginalPhysicalSelection samePhysicalSelection, IDeveloperProjectOriginalReadSelection sameSelection);
    Task RevalidateOriginalCaptureAsync(IDeveloperProjectOriginalSourceCapture sameCapture, CancellationToken cancellationToken);
    Task CloseOriginalCaptureAsync(IDeveloperProjectOriginalSourceCapture sameCapture);
    /// <summary>Synchronous, pure native-metadata probe on the retained captured file handle. It
    /// returns false when the SAME capture is no longer issued or its exact project-relative retained
    /// handle no longer matches the captured native identity (dev/inode/size/mtime/ctime/version).
    /// Safe to run beneath a held Home entry; it never reenters async or public Home/Files/store
    /// APIs. This is the genuine retained physical-state check a manual-edit currentness pin uses
    /// immediately before the finite swap.</summary>
    bool IsOriginalCapturedFileCurrentNative(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        string projectRelativePath);
    /// <summary>Genuine confined re-read of one captured source file's complete text. It requires the
    /// SAME returned admission validated at capture, and reads the retained captured handle under
    /// <see cref="IDeveloperProjectOriginalReadAdmission.RunOriginalRead"/> — never raw path IO. It
    /// returns null when the exact project-relative file is not part of this capture; a stale or
    /// mutated captured source is refused on its recorded size/hash, never truncated.</summary>
    Task<string?> ReadOriginalCapturedFileTextAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        IDeveloperProjectOriginalReadAdmission sameReadAdmission, string projectRelativePath,
        CancellationToken cancellationToken);

    /// <summary>Genuine confined reviewed WRITE of one captured source file under a SAME WRITE
    /// admission (never the READ admission alone). It revalidates the SAME read + edit admissions
    /// and capture, refuses unless the current captured text hash equals <paramref name="expectedSha256"/>,
    /// applies the exact replacement through the shared atomic engine under the edit admission, then
    /// re-reads under the read admission and verifies the resulting hash equals the after hash. It
    /// returns the post-write SHA-256. No raw editor/layer filesystem writer is used.</summary>
    Task<string> ApplyOriginalCapturedFileEditAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
        IDeveloperProjectOriginalReadAdmission sameReadAdmission,
        IDeveloperProjectOriginalEditAdmission sameEditAdmission,
        string projectRelativePath, string expectedSha256, string newText, CancellationToken cancellationToken);
    void RequestOriginalCaptureRetirement();
    void DemandExternalOriginalJoin();
    Task CloseAndDrainOriginalCapturesAsync();
}

/// <summary>Pure actual Home read-owner dependency guard; no effect/read approval. Strict
/// capture cannot return its close from a source callback joining the same admitted read.</summary>
public interface IDeveloperProjectOriginalReadAdmissionJoinGuard
{
    void DemandExternalOriginalReadAdmissionJoin();
}
