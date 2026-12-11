using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Local provider credentials that the maintained Linux custody owner refused to
/// adopt. The owner root is insecure, and existing insecure state is never read,
/// rewritten or silently repaired. The refusal is reported on use so unrelated
/// native apps (Games, editors, Files) still start; it never fabricates a secret
/// and never falls back to a different store.
/// </summary>
public sealed class UnavailableProviderSecretStore(string reason) : IProviderSecretStore
{
    public string Reason { get; } = reason;

    private UnauthorizedAccessException Failure() =>
        new("Local provider credentials are unavailable: " + Reason);

    public Task SetAsync(string providerId, string secretName, string secret, CancellationToken cancellationToken) =>
        Task.FromException(Failure());

    public Task<string?> GetAsync(string providerId, string secretName, CancellationToken cancellationToken) =>
        Task.FromException<string?>(Failure());

    public Task DeleteAsync(string providerId, string secretName, CancellationToken cancellationToken) =>
        Task.FromException(Failure());
}

/// <summary>The one capability gate every Linux desktop composition uses when resolving
/// <see cref="IProviderSecretStore"/>: the genuine platform store when custody acquires,
/// otherwise the typed-unavailable store. Only a custody refusal (UnauthorizedAccess,
/// alone or as the sole leaves of an AggregateException) is gated; every other failure
/// propagates unchanged and is never swallowed.</summary>
public static class ProviderSecretStoreGate
{
    /// <summary>Platform credential store when custody acquires, otherwise the typed-unavailable store.</summary>
    public static IProviderSecretStore AcquireOrUnavailable(Func<IProviderSecretStore> acquire, string unavailableReason)
    {
        try { return acquire(); }
        catch (Exception error) when (error is UnauthorizedAccessException ||
            (error is AggregateException aggregate && aggregate.Flatten().InnerExceptions.Count > 0 &&
             aggregate.Flatten().InnerExceptions.All(inner => inner is UnauthorizedAccessException)))
        {
            return new UnavailableProviderSecretStore(unavailableReason);
        }
    }
}
