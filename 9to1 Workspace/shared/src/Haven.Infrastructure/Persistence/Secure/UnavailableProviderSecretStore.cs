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
