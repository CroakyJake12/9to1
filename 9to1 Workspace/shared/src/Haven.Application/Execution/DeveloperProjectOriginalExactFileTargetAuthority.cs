namespace Haven.Application;

/// <summary>Same-object metadata target authority of the configured native Files owner.
/// A caller's target implementation, path, size or successful self-report is not evidence.
/// No content READ or WRITE is issued here. A separate Home exact-file claim is still required.</summary>
public interface IDeveloperProjectOriginalExactFileReadTargetAuthority
{
    /// <summary>Pure private issuer pairing. This is not a live native or permission validation.</summary>
    bool IsIssuedOriginalExactFileReadTarget(IDeveloperProjectOriginalExistingRootRead sameRootRead,
        IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameMetadataRead,
        IDeveloperProjectOriginalExactFileReadTarget sameTarget);

    /// <summary>Reobserves the same retained regular unaliased descriptor before and after
    /// the original actor/configuration/metadata READ validation. Native version mismatch
    /// returns false; lost custody or wrong owner/READ is rejected, never silently rebound.
    /// This can support later exact approval, but cannot stand in for that approval.</summary>
    Task<bool> RevalidateOriginalExactFileReadTargetAsync(IDeveloperProjectOriginalExistingRootRead sameRootRead,
        IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameMetadataRead,
        IDeveloperProjectOriginalExactFileReadTarget sameTarget, CancellationToken cancellationToken);
}

/// <summary>All four original objects must be confirmed by the configured Files and native
/// issuer, never by caller-provided validation.</summary>
public sealed record DeveloperExactFileReadBinding(IDeveloperProjectOriginalReadSelection Selection,
    IDeveloperProjectOriginalExistingRootRead Root, IDeveloperProjectOriginalReadAdmission MetadataRead,
    IDeveloperProjectOriginalExactFileReadTarget Target);

public interface IDeveloperExactFileContentSelectionSource
{
    bool IsIssuedOriginalExactFileBinding(DeveloperExactFileReadBinding binding);
    Task<bool> RevalidateOriginalExactFileBindingAsync(DeveloperExactFileReadBinding binding, CancellationToken token);
}

public interface IDeveloperExactFileContentAdmissionSource
{
    Task ValidateExactFileContentAdmissionAsync(DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission contentAdmission, CancellationToken token);
}

/// <summary>Content chunks are bounded individually. Bytes never flow under the metadata-only
/// admission. The genuine native owner rejects stale original file identity and scrubbed paths.</summary>
public interface IDeveloperExactFileChunkSource
{
    Task<byte[]> ReadOriginalExactFileChunkAsync(DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission contentAdmission, long offset, int length, CancellationToken token);
}

/// <summary>The same retained selected file demonstrably changed before a section write began.</summary>
public sealed class DeveloperOriginalLargeSourceChangedException() : IOException("The reviewed source changed before writing began.");

public sealed record DeveloperLargeSourceSectionEdit(long Offset, string OriginalSection, string ReplacementSection);

/// <summary>A review of one precise range in the same retained original file.
/// A caller-created record or hash is not a native witness or permission.</summary>
public sealed record DeveloperLargeSourceSectionReview(long OriginalBytes, long ReplacementBytes, string OriginalSha256,
    string ReplacementSha256, DeveloperLargeSourceSectionEdit Edit);

public interface IDeveloperLargeSourceSectionReviewSource
{
    Task<DeveloperLargeSourceSectionReview> PrepareOriginalLargeSourceReviewAsync(DeveloperExactFileReadBinding exact,
        IDeveloperProjectOriginalReadAdmission exactContentRead, DeveloperLargeSourceSectionEdit edit, CancellationToken token);
    bool IsIssuedOriginalLargeSourceReview(DeveloperExactFileReadBinding exact,
        IDeveloperProjectOriginalReadAdmission exactContentRead, DeveloperLargeSourceSectionReview review);
}
