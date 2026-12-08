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
