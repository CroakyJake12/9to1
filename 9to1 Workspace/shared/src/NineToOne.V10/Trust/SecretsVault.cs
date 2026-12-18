using System.Security.Cryptography;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Encrypted secret vault. Values are decrypted only for an admitted consumer callback and never returned or logged.</summary>
public sealed class SecretsVault : ISecretsVault
{
    private readonly JsonState<VaultState> _state;
    private readonly byte[] _key;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SecretsVault(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<VaultState>(rootDirectory, "trust.vault");
        _audit = audit;
        _key = LoadOrCreateKey(rootDirectory);
    }

    public async Task<SecretWriteReceipt> PutAsync(
        string secretId,
        string vaultNamespace,
        string name,
        string value,
        Classification classification,
        string owner,
        IReadOnlyList<string> allowedConsumers,
        string rotationPolicy,
        RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(secretId, nameof(secretId));
        V10Guard.Required(name, nameof(name));
        if (string.IsNullOrEmpty(value))
        {
            throw V10Guard.Validation("trust.secret.empty", "F-TRUST", "A secret value is required.");
        }

        if (!string.Equals(owner, ctx.Principal.PrincipalId, StringComparison.Ordinal) && ctx.Principal.Kind != PrincipalKind.Organisation)
        {
            throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "Only the owner or an organisation authority may store this secret.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                var existing = state.Secrets.TryGetValue(secretId, out var stored) ? stored : null;
                var version = existing is null ? 1 : existing.VersionNumber + 1;
                var metadata = new SecretMetadata(
                    secretId,
                    vaultNamespace,
                    name,
                    version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    classification,
                    owner,
                    allowedConsumers.Count == 0 ? [owner] : allowedConsumers.Distinct(StringComparer.Ordinal).ToArray(),
                    rotationPolicy,
                    DateTimeOffset.UtcNow,
                    [$"audit-{Guid.NewGuid():N}"]);
                state.Secrets[secretId] = new SecretState
                {
                    Metadata = metadata,
                    VersionNumber = version,
                    CipherText = VaultCipher.Encrypt(_key, value)
                };
                return new SecretWriteReceipt($"secret-write-{Guid.NewGuid():N}", metadata, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("secret.stored", ctx, secretId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SecretMetadata> GetMetadataAsync(string secretId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(secretId, nameof(secretId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Secrets.TryGetValue(secretId, out var stored))
                {
                    throw V10Guard.NotFound("trust.secret_unavailable", "F-TRUST", "The secret is not available.");
                }

                if (!MayReadMetadata(stored.Metadata, ctx))
                {
                    throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "The secret metadata is not available to this principal.", ctx.TraceId);
                }

                return stored.Metadata;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SecretUseResult<T>> UseAsync<T>(
        string secretId,
        string consumerCapability,
        string purpose,
        Func<string, CancellationToken, Task<T>> consumer,
        RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(secretId, nameof(secretId));
        V10Guard.Required(consumerCapability, nameof(consumerCapability));
        V10Guard.Required(purpose, nameof(purpose));
        V10Guard.NotNull(consumer, nameof(consumer));

        string plaintext;
        SecretMetadata metadata;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            (plaintext, metadata) = await _state.ReadAsync(state =>
            {
                if (!state.Secrets.TryGetValue(secretId, out var stored))
                {
                    throw V10Guard.NotFound("trust.secret_unavailable", "F-TRUST", "The secret is not available.");
                }

                if (!MayUse(stored.Metadata, consumerCapability, ctx))
                {
                    throw V10Guard.Denied("trust.secret_use_denied", "F-TRUST", "This principal or consumer is not admitted to use the secret for the stated purpose.", ctx.TraceId);
                }

                return (VaultCipher.Decrypt(_key, stored.CipherText), stored.Metadata);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        T result;
        try
        {
            result = await consumer(plaintext, ct).ConfigureAwait(false);
        }
        finally
        {
            plaintext = string.Empty;
        }

        var receipt = new SecretUseReceipt($"secret-use-{Guid.NewGuid():N}", secretId, metadata.Version, consumerCapability, purpose, DateTimeOffset.UtcNow);
        await AuditAsync("secret.used", ctx, secretId, "allowed", ct).ConfigureAwait(false);
        return new SecretUseResult<T>(result, receipt);
    }

    public async Task<RotationReceipt> RotateAsync(string secretId, string newValue, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(secretId, nameof(secretId));
        if (string.IsNullOrEmpty(newValue))
        {
            throw V10Guard.Validation("trust.secret.empty", "F-TRUST", "A secret value is required.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Secrets.TryGetValue(secretId, out var stored))
                {
                    throw V10Guard.NotFound("trust.secret_unavailable", "F-TRUST", "The secret is not available.");
                }

                if (!MayReadMetadata(stored.Metadata, ctx))
                {
                    throw V10Guard.Denied("trust.secret_use_denied", "F-TRUST", "Only the owner may rotate this secret.", ctx.TraceId);
                }

                var version = stored.VersionNumber + 1;
                var metadata = stored.Metadata with
                {
                    Version = version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    LastRotatedAt = DateTimeOffset.UtcNow
                };
                state.Secrets[secretId] = new SecretState { Metadata = metadata, VersionNumber = version, CipherText = VaultCipher.Encrypt(_key, newValue) };
                return new RotationReceipt($"rotation-{Guid.NewGuid():N}", secretId, metadata.Version, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("secret.rotated", ctx, secretId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeletionReceipt> DeleteAsync(string secretId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(secretId, nameof(secretId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Secrets.TryGetValue(secretId, out var stored))
                {
                    return new DeletionReceipt($"secret-delete-{Guid.NewGuid():N}", secretId, "vault", DateTimeOffset.UtcNow, true, [new OwnerOutcome("vault", "not_present")], []);
                }

                if (!MayReadMetadata(stored.Metadata, ctx))
                {
                    throw V10Guard.Denied("trust.secret_use_denied", "F-TRUST", "Only the owner may delete this secret.", ctx.TraceId);
                }

                state.Secrets.Remove(secretId);
                return new DeletionReceipt(
                    $"secret-delete-{Guid.NewGuid():N}",
                    secretId,
                    "vault",
                    DateTimeOffset.UtcNow,
                    true,
                    [new OwnerOutcome("vault", "deleted")],
                    ["already-delivered values cannot be recalled", "backup copies follow the vault retention policy"]);
            }, ct).ConfigureAwait(false);
            await AuditAsync("secret.deleted", ctx, secretId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool MayReadMetadata(SecretMetadata metadata, RequestContext ctx) =>
        ctx.Principal.Kind == PrincipalKind.Organisation ||
        string.Equals(metadata.Owner, ctx.Principal.PrincipalId, StringComparison.Ordinal) ||
        metadata.AllowedConsumers.Contains(ctx.Principal.PrincipalId, StringComparer.Ordinal) ||
        metadata.AllowedConsumers.Contains("*", StringComparer.Ordinal);

    private static bool MayUse(SecretMetadata metadata, string consumerCapability, RequestContext ctx)
    {
        if (!MayReadMetadata(metadata, ctx))
        {
            return false;
        }

        return metadata.AllowedConsumers.Contains(consumerCapability, StringComparer.Ordinal) ||
               metadata.AllowedConsumers.Contains("*", StringComparer.Ordinal);
    }

    private static byte[] LoadOrCreateKey(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);
        var path = Path.Combine(rootDirectory, "vault.key");
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length >= 32)
            {
                return existing[..32];
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, key);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return key;
    }

    private async Task AuditAsync(string action, RequestContext ctx, string secretId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(secretId, "vault", "secret"), "vault", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class VaultState
    {
        public Dictionary<string, SecretState> Secrets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class SecretState
    {
        public SecretMetadata Metadata { get; set; } = new("", "", "", "1", Classification.Private, "", [], "", null, []);
        public int VersionNumber { get; set; }
        public string CipherText { get; set; } = "";
    }
}
