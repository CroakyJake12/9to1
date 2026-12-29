using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Exact observed state of the canonical provider configuration store. Generation zero is a valid
/// legacy array (or a new profile); once committed, Generation advances with every mutation.
/// PrimaryDigest is a digest of provider metadata, never a key/secret. DefaultsDigest also binds
/// synthesized defaults (including the configured local environment) to the observation.
/// LocationBinding is an in-memory metadata-root identity, not written to the custody journal:
/// copies of an entire profile must not accept compare tokens issued for another directory.
/// </summary>
public sealed record ProviderConfigurationRevision(Guid StoreId, long Generation, string PrimaryDigest,
    string DefaultsDigest, string LocationBinding);

public sealed record ProviderConfigurationSnapshot(
    string ProviderId, ProviderConfiguration? Configuration, ProviderConfigurationRevision Revision);

public sealed record ProviderRoutingPolicyPatch(
    bool AllowCloudFallback, string? FallbackChain, string? InputPricePerMillion,
    string? OutputPricePerMillion, string? CachedPricePerMillion, string? ReasoningPricePerMillion,
    string? PricingCurrency);

/// <summary>
/// The existing explicit local-console command may alter only the endpoint and enabled/local/fallback
/// flags of its exact maintained local provider. This is metadata configuration, not socket or
/// inference admission, and does not carry a credential.
/// </summary>
public sealed record LocalProviderConfigurationPatch(string Endpoint);

/// <summary>
/// A new metadata operation never falls back to an unconditional store write. The existing
/// IProviderConfigurationStore registration exposes this optional capability on the SAME owner.
/// Callers retain their existing actor, route and permission checks. A snapshot is a compare token,
/// not an actor credential or a new provider/egress permission.
/// </summary>
public interface IProviderConfigurationMutations
{
    Task<IReadOnlyList<ProviderConfigurationSnapshot>> ReadAllSnapshotsAsync(CancellationToken cancellationToken);
    Task<ProviderConfigurationSnapshot> ReadSnapshotAsync(string providerId, CancellationToken cancellationToken);
    Task<ProviderConfigurationSnapshot> UpdateRoutingAsync(ProviderConfigurationSnapshot expected,
        ProviderRoutingPolicyPatch patch, CancellationToken cancellationToken);
    Task<ProviderConfigurationSnapshot> ConfigureLocalAsync(ProviderConfigurationSnapshot expected,
        LocalProviderConfigurationPatch patch, CancellationToken cancellationToken);
    /// <summary>Absent exact maintained local bootstrap only; this tranche does not create new cloud connections.</summary>
    Task<ProviderConfigurationSnapshot> CreateIfAbsentAsync(ProviderConfigurationSnapshot expected,
        ProviderConfiguration configuration, CancellationToken cancellationToken);
}

public sealed class ProviderConfigurationConflictException()
    : InvalidOperationException("Provider settings changed after they were opened. Refresh, review the current settings, and try again.")
{ }

/// <summary>Original persisted configuration or its custody cannot be proved; no defaults, backup or
/// older enabled configuration is substituted. Preserve the profile and obtain authorised recovery.</summary>
public sealed class ProviderConfigurationRecoveryException(string reason, Exception? inner = null)
    : IOException(reason + " Provider settings are unavailable; preserve the configuration and custody files and obtain authorised recovery. Older backups are not applied.", inner)
{ }
