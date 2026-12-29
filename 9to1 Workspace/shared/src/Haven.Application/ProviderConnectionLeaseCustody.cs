namespace Haven.Application;

/// <summary>The outcome of an optional physical reservation, not provider or egress admission.</summary>
public enum ProviderConnectionPhysicalLeaseDisposition { Acquired, Busy }

/// <summary>Retains only the participating shared physical reservation. It carries no credential,
/// request, actor or permission; ordinary existing provider callers do not hold this reservation.</summary>
public interface IProviderConnectionInFlightLease : IDisposable
{
    string ProviderId { get; }
    ProviderConfigurationRevision ObservedRevision { get; }
}

/// <summary>Retains exclusive admission and exclusive in-flight physical reservations. This does
/// not establish that legacy/uncooperating work has drained, nor grant configuration or key writes.</summary>
public interface IProviderConnectionDrainLease : IDisposable
{
    string ProviderId { get; }
    ProviderConfigurationRevision ObservedRevision { get; }
}

public sealed record ProviderConnectionInFlightLeaseResult(ProviderConnectionPhysicalLeaseDisposition Disposition,
    IProviderConnectionInFlightLease? Lease);
public sealed record ProviderConnectionDrainLeaseResult(ProviderConnectionPhysicalLeaseDisposition Disposition,
    IProviderConnectionDrainLease? Lease);

/// <summary>
/// Non-activating prerequisite on the SAME canonical provider metadata owner; no transport, actor,
/// credential or existing mutator is wired to these locks yet. Wait contention is bounded (50ms–8s).
/// Caller cancellation throws, deadlines return Busy without a lease, stale observations and
/// unsafe/unsupported custody fail distinctly. A returned lease survives caller cancellation and
/// store disposal; only its actual owner disposes it after its associated originals settle.
/// </summary>
public interface IProviderConnectionLeaseCustody
{
    Task<ProviderConnectionInFlightLeaseResult> TryAcquireObservedInFlightAsync(
        ProviderConfigurationSnapshot expected, TimeSpan maximumWait, CancellationToken cancellationToken);
    Task<ProviderConnectionDrainLeaseResult> TryAcquireObservedDrainAsync(
        ProviderConfigurationSnapshot expected, TimeSpan maximumWait, CancellationToken cancellationToken);
}
