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
