namespace Haven.Application;

/// <summary>Opaque SAME configured Files issuer selection for one root-only registration.
/// It is neither the earlier native READ receipt nor a permission, path or restart token.</summary>
public interface IDeveloperProjectOriginalRootRegistrationSelection { }

/// <summary>Trusted Files observation of the exact live selection and retained native receipt.
/// These values are observations, not an authority. Only the configured issuer can recover the
/// same original objects, validate store/configuration/parent/root identity, and attest that the
/// selected registration remains eligible to publish. Refuse on replacement, retirement, or
/// a conflicting registration; no directory enumeration or source manifest is required.</summary>
public sealed record DeveloperProjectOriginalRootRegistrationObservation(
    DeveloperProjectSetupIntent Intent,
    IDeveloperProjectOriginalReadSelection ReadSelection,
    IDeveloperProjectOriginalReadAdmission ReadAdmission,
    IDeveloperProjectOriginalExistingRootRead RootWitness,
    Guid FilesStoreId, string FilesConfigurationDigest,
    Guid DestinationFolderId, string DestinationFolderRevision,
    string RootReadReference, string RootReadDigest, DeveloperProjectSetupRootIdentity NativeRootIdentity);

public interface IDeveloperProjectOriginalRootRegistrationSelectionSource
{
    bool IsIssuedOriginalRootRegistration(IDeveloperProjectOriginalRootRegistrationSelection sameSelection);
    Task<DeveloperProjectOriginalRootRegistrationObservation> ObserveCurrentOriginalRootRegistrationAsync(
        IDeveloperProjectOriginalRootRegistrationSelection sameSelection,
        AuthenticatedResourceActor sameActor, CancellationToken cancellationToken);
}

/// <summary>Kernel-owned observation from the exact held native root READ. The stable
/// identity can be persisted for comparison; the live receipt cannot be reissued from it.</summary>
public sealed record DeveloperOriginalRootRegistrationIdentityObservation(
    string RootPath, string ReadReference, string ReadDigest, DeveloperProjectSetupRootIdentity NativeIdentity);

public interface IDeveloperOriginalRootRegistrationReadAuthority
{
    // Finite native-only recheck under a separately held Home WRITE entry. It
    // neither acquires permissions nor invokes any Home/Files asynchronous source.
    void DemandOriginalRootFolderCommitCurrent(IDeveloperProjectOriginalPhysicalSelection samePhysical,
        IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameRead,
        IDeveloperProjectOriginalExistingRootRead sameRoot, DeveloperProjectSetupRootIdentity expectedIdentity)
        => throw new NotSupportedException("No exact root folder commit currentness is available.");

    Task<DeveloperOriginalRootRegistrationIdentityObservation> ObserveOriginalRootRegistrationReadAsync(
        IDeveloperProjectOriginalPhysicalSelection samePhysical,
        IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameRead,
        IDeveloperProjectOriginalExistingRootRead sameRoot, CancellationToken token);
}

/// <summary>Only a known native count bound selects root-only review. This is neither
/// a source capture nor any setup permission; all other legacy refusal reasons remain distinct.</summary>
public enum DeveloperOriginalLegacyManifestLimitObservation { NotEstablished, FileCount, FolderCount, FileBytes, TotalBytes }

public interface IDeveloperOriginalLegacyManifestLimitSource
{
    Task<DeveloperOriginalLegacyManifestLimitObservation> ObserveLegacyManifestCountLimitAsync(
        IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection logical,
        IDeveloperProjectOriginalReadAdmission read, CancellationToken token);
}
