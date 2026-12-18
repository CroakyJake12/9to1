using System.Security.Cryptography;
using System.Text;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Local identity, session, device-binding and recovery authority backed by durable salted credentials.</summary>
public sealed class IdentityService : IIdentityService
{
    private const int Pbkdf2Iterations = 60_000;
    private readonly JsonState<IdentityState> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IdentityService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<IdentityState>(rootDirectory, "trust.identity");
        _audit = audit;
    }

    public async Task<PrincipalRegistrationReceipt> RegisterPrincipalAsync(PrincipalRegistration registration, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(registration, nameof(registration));
        V10Guard.Required(registration.PrincipalId, nameof(registration.PrincipalId));
        V10Guard.Required(registration.DisplayName, nameof(registration.DisplayName));
        if (string.IsNullOrWhiteSpace(registration.Password) || registration.Password.Length < 8)
        {
            throw V10Guard.Validation("trust.password_policy", "F-TRUST", "A password of at least eight characters is required.");
        }

        var recoveryCode = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (state.Principals.ContainsKey(registration.PrincipalId))
                {
                    throw V10Guard.Conflict("trust.principal_exists", "F-TRUST", "The principal is already registered.", ctx.TraceId);
                }

                var salt = RandomNumberGenerator.GetBytes(16);
                var hash = HashPassword(registration.Password, salt);
                var recoverySalt = RandomNumberGenerator.GetBytes(16);
                var recoveryHash = HashPassword(recoveryCode, recoverySalt);
                var principal = new Principal(
                    registration.PrincipalId,
                    registration.Kind,
                    registration.DisplayName,
                    "active",
                    DateTimeOffset.UtcNow,
                    registration.RecoveryContactRef);
                state.Principals[registration.PrincipalId] = new PrincipalState
                {
                    Principal = principal,
                    Salt = Convert.ToBase64String(salt),
                    PasswordHash = Convert.ToBase64String(hash),
                    RecoverySalt = Convert.ToBase64String(recoverySalt),
                    RecoveryHash = Convert.ToBase64String(recoveryHash)
                };
                return new PrincipalRegistrationReceipt(principal, recoveryCode);
            }, ct).ConfigureAwait(false);
            await AuditAsync("identity.principal_registered", ctx, registration.PrincipalId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AuthResult> AuthenticateAsync(AuthenticationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.PrincipalId, nameof(request.PrincipalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Principals.TryGetValue(request.PrincipalId, out var stored))
                {
                    return new AuthResult(false, null, "authenticator rejected", new ErrorEnvelope("trust.unauthenticated", ErrorCategory.Permission, "Authentication was not accepted.", false, "F-TRUST", [], ctx.TraceId ?? "local"));
                }

                if (stored.Principal.Status != "active")
                {
                    return new AuthResult(false, null, "principal inactive", new ErrorEnvelope("trust.unauthenticated", ErrorCategory.Permission, "The principal is not active.", false, "F-TRUST", [], ctx.TraceId ?? "local"));
                }

                var salt = Convert.FromBase64String(stored.Salt);
                var actual = HashPassword(request.Proof, salt);
                var expected = Convert.FromBase64String(stored.PasswordHash);
                if (!CryptographicOperations.FixedTimeEquals(actual, expected))
                {
                    return new AuthResult(false, null, "authenticator rejected", new ErrorEnvelope("trust.unauthenticated", ErrorCategory.Permission, "Authentication was not accepted.", false, "F-TRUST", [], ctx.TraceId ?? "local"));
                }

                var now = DateTimeOffset.UtcNow;
                var scope = new Scope(
                    ctx.Scope.TenantId,
                    request.WorkspaceId ?? ctx.Scope.WorkspaceId,
                    request.PrincipalId,
                    ctx.Scope.Purpose,
                    request.DeviceId);
                var session = new Session(
                    $"session-{Guid.NewGuid():N}",
                    request.PrincipalId,
                    request.Authenticator,
                    request.DeviceId,
                    now,
                    request.RequestedExpiry ?? now.AddHours(12),
                    request.Authenticator.Contains("mfa", StringComparison.OrdinalIgnoreCase) ? "mfa" : "single-factor",
                    scope,
                    request.Authenticator.Contains("mfa", StringComparison.OrdinalIgnoreCase) ? "verified" : "not-required");
                state.Sessions[session.SessionId] = session;
                return new AuthResult(true, session, null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ValidateSessionAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
                state.Sessions.TryGetValue(sessionId, out var session) &&
                session.IsActive(DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeSessionAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var session))
                {
                    throw V10Guard.NotFound("trust.session_not_found", "F-TRUST", "The requested session does not exist.");
                }

                if (!string.Equals(session.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) && ctx.Principal.Kind != PrincipalKind.Organisation)
                {
                    throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "Only the session owner or an organisation authority can revoke this session.", ctx.TraceId);
                }

                if (session.RevokedAt is null)
                {
                    state.Sessions[sessionId] = session with { RevokedAt = DateTimeOffset.UtcNow };
                }

                return new RevocationReceipt($"revoke-{Guid.NewGuid():N}", sessionId, "identity", true, DateTimeOffset.UtcNow, reason);
            }, ct).ConfigureAwait(false);
            await AuditAsync("identity.session_revoked", ctx, sessionId, "revoked", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IdentityBindingReceipt> BindDeviceAsync(string principalId, string deviceId, string proof, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(principalId, nameof(principalId));
        V10Guard.Required(deviceId, nameof(deviceId));
        V10Guard.Required(proof, nameof(proof));
        if (string.IsNullOrWhiteSpace(ctx.SessionId))
        {
            throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", "A device binding requires an authenticated session.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(ctx.SessionId!, out var session) ||
                    !session.IsActive(DateTimeOffset.UtcNow) ||
                    !string.Equals(session.PrincipalId, principalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", "The session is not active for the stated principal.", ctx.TraceId);
                }

                if (!state.Principals.ContainsKey(principalId))
                {
                    throw V10Guard.NotFound("trust.principal_not_found", "F-TRUST", "The principal is not registered.");
                }

                if (!string.Equals(proof, "session-consent", StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "The device-binding proof was not accepted.", ctx.TraceId);
                }

                state.DeviceBindings[$"{principalId}|{deviceId}"] = new DeviceBindingRecord(principalId, deviceId, DateTimeOffset.UtcNow, "bound");
                return new IdentityBindingReceipt($"binding-{Guid.NewGuid():N}", principalId, deviceId, DateTimeOffset.UtcNow, true);
            }, ct).ConfigureAwait(false);
            await AuditAsync("identity.device_bound", ctx, deviceId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RecoveryChallenge> StartRecoveryAsync(RecoveryRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.PrincipalId, nameof(request.PrincipalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var challenge = await _state.MutateAsync(state =>
            {
                if (!state.Principals.TryGetValue(request.PrincipalId, out var stored))
                {
                    throw V10Guard.NotFound("trust.principal_not_found", "F-TRUST", "The principal is not registered.");
                }

                if (string.IsNullOrWhiteSpace(stored.Principal.RecoveryContactRef) ||
                    !string.Equals(stored.Principal.RecoveryContactRef, request.RecoveryContactRef, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "The recovery contact does not match the registered recovery authority.", ctx.TraceId);
                }

                var created = new RecoveryChallengeState($"recovery-{Guid.NewGuid():N}", request.PrincipalId, DateTimeOffset.UtcNow.AddMinutes(10), request.RecoveryContactRef);
                state.Challenges[created.ChallengeId] = created;
                return new RecoveryChallenge(created.ChallengeId, created.PrincipalId, created.ExpiresAt, created.Delivery);
            }, ct).ConfigureAwait(false);
            await AuditAsync("identity.recovery_started", ctx, request.PrincipalId, "allowed", ct).ConfigureAwait(false);
            return challenge;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RecoveryReceipt> CompleteRecoveryAsync(RecoveryCompletion completion, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(completion, nameof(completion));
        V10Guard.Required(completion.ChallengeId, nameof(completion.ChallengeId));
        if (string.IsNullOrWhiteSpace(completion.NewPassword) || completion.NewPassword.Length < 8)
        {
            throw V10Guard.Validation("trust.password_policy", "F-TRUST", "A new password of at least eight characters is required.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Challenges.TryGetValue(completion.ChallengeId, out var challenge))
                {
                    throw V10Guard.NotFound("trust.recovery_not_found", "F-TRUST", "The recovery challenge does not exist.");
                }

                if (challenge.ExpiresAt <= DateTimeOffset.UtcNow || challenge.Completed)
                {
                    throw V10Guard.Denied("trust.recovery_required", "F-TRUST", "The recovery challenge is expired or already completed.", ctx.TraceId);
                }

                if (!state.Principals.TryGetValue(challenge.PrincipalId, out var stored))
                {
                    throw V10Guard.NotFound("trust.principal_not_found", "F-TRUST", "The principal is not registered.");
                }

                var actual = HashPassword(completion.RecoveryCode, Convert.FromBase64String(stored.RecoverySalt));
                if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(stored.RecoveryHash)))
                {
                    throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", "The recovery authority challenge was not accepted.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var salt = RandomNumberGenerator.GetBytes(16);
                stored.Salt = Convert.ToBase64String(salt);
                stored.PasswordHash = Convert.ToBase64String(HashPassword(completion.NewPassword, salt));
                var revoked = 0;
                foreach (var pair in state.Sessions.ToList())
                {
                    if (pair.Value.PrincipalId == challenge.PrincipalId && pair.Value.RevokedAt is null)
                    {
                        state.Sessions[pair.Key] = pair.Value with { RevokedAt = now };
                        revoked++;
                    }
                }

                state.Challenges[challenge.ChallengeId] = challenge with { Completed = true };
                return new RecoveryReceipt($"recovery-{Guid.NewGuid():N}", challenge.PrincipalId, true, revoked, now);
            }, ct).ConfigureAwait(false);
            await AuditAsync("identity.recovery_completed", ctx, completion.ChallengeId, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static byte[] HashPassword(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);

    private async Task AuditAsync(string action, RequestContext ctx, string targetId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(targetId, "identity", "identity"), "identity", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class IdentityState
    {
        public Dictionary<string, PrincipalState> Principals { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Session> Sessions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, DeviceBindingRecord> DeviceBindings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, RecoveryChallengeState> Challenges { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PrincipalState
    {
        public Principal Principal { get; set; } = new("", PrincipalKind.User, "", "active", DateTimeOffset.MinValue);
        public string Salt { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public string RecoverySalt { get; set; } = "";
        public string RecoveryHash { get; set; } = "";
    }

    private sealed record DeviceBindingRecord(string PrincipalId, string DeviceId, DateTimeOffset BoundAt, string State);
    private sealed record RecoveryChallengeState(string ChallengeId, string PrincipalId, DateTimeOffset ExpiresAt, string Delivery, bool Completed = false);
}
