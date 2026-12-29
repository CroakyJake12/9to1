using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Low-level, compare-bound disabled-only metadata preparation on the existing configuration
/// owner. A pending reference is neither a saved key nor permission; this prerequisite never
/// disables an enabled provider, claims a legacy row, changes endpoints, or activates anything.
/// </summary>
public interface IProviderCredentialStagingStore
{
    Task<ProviderConfigurationSnapshot> BeginDisabledStageAsync(ProviderConfigurationSnapshot expected,
        PendingProviderCredentialBinding binding, CancellationToken cancellationToken);
}

public sealed class ProviderCredentialStagingConflictException(string message) : InvalidOperationException(message) { }

public enum ProviderCredentialSlotCreation { Created, AlreadyExists, Retired, Busy }
public enum ProviderCredentialSlotAcquisition { Acquired, Missing, Retired, Busy }
public enum ProviderCredentialSlotRetirement { Retired, AlreadyRetired, Missing, Busy }

/// <summary>
/// An opaque retained physical storage exclusion, not an admitted model/HTTP request lease.
/// No credential material can be retrieved from this prerequisite.
/// </summary>
public interface IProviderCredentialSlotLease : IDisposable
{
    ProviderCredentialSlotId Slot { get; }
}

public sealed record ProviderCredentialSlotLeaseResult(
    ProviderCredentialSlotAcquisition Disposition, IProviderCredentialSlotLease? Lease);

/// <summary>
/// Optional immutable slot capability on the SAME protected platform credential owner.
/// Existing generic secret consumers remain on IProviderSecretStore, which must not access the
/// reserved versioned namespace. Unsupported/unavailable owners do not implement this capability.
/// This storage prerequisite has no live connection/transport callers or actor authority.
/// </summary>
public interface IProviderCredentialSlotCustody
{
    Task<ProviderCredentialSlotCreation> CreateStagedSlotAsync(ProviderCredentialSlotId slot,
        string suppliedValue, CancellationToken cancellationToken);
    Task<ProviderCredentialSlotLeaseResult> AcquireStagedSlotLeaseAsync(ProviderCredentialSlotId slot,
        CancellationToken cancellationToken);
    Task<ProviderCredentialSlotRetirement> RetireStagedSlotAsync(ProviderCredentialSlotId slot,
        CancellationToken cancellationToken);
}
