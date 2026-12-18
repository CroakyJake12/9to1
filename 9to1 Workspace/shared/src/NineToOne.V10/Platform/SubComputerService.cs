using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Bounded delegated compute computers over shared Compute admission and durable ownership.</summary>
public sealed class SubComputerService : ISubComputerService
{
    private static readonly HashSet<string> WorkloadKinds = new(StringComparer.Ordinal) { "cpu", "gpu", "memory", "accelerator" };
    private static readonly HashSet<string> ProfileStates = new(StringComparer.Ordinal) { "active", "disabled", "revoked" };

    private readonly JsonState<SubComputerStore> _state;
    private readonly IComputeService _compute;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SubComputerService(string rootDirectory, IComputeService compute, IAuditService audit)
    {
        _state = new JsonState<SubComputerStore>(rootDirectory, "platform.subcomputer");
        _compute = compute;
        _audit = audit;
    }

    public async Task<SubComputerProfile> RegisterAsync(SubComputerProfileRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var computerId = V10Guard.Required(request.ComputerId, nameof(request.ComputerId));
        var owner = V10Guard.Required(request.OwnerPrincipalId, nameof(request.OwnerPrincipalId));
        var workloadClass = V10Guard.Required(request.WorkloadClass, nameof(request.WorkloadClass));
        var isolation = V10Guard.Required(request.Isolation, nameof(request.Isolation));
        V10Guard.NotNull(request.Scope, nameof(request.Scope));
        V10Guard.NotNull(request.AllowedKinds, nameof(request.AllowedKinds));
        V10Guard.NotNull(request.AllowedCapabilities, nameof(request.AllowedCapabilities));
        if (!string.Equals(owner, ctx.Principal.PrincipalId, StringComparison.Ordinal) && ctx.Principal.Kind != PrincipalKind.Organisation)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal cannot register a Sub-Computer for another owner.", ctx.TraceId);
        }

        if (request.AllowedKinds.Count == 0 || request.AllowedKinds.Any(kind => !WorkloadKinds.Contains(kind)))
        {
            throw V10Guard.Validation("platform.subcomputer_kinds_invalid", "F-PLAT", "A Sub-Computer must allow at least one eligible workload kind.");
        }

        if (request.MaxUnits <= 0 || request.MaxConcurrentSessions <= 0 || request.SessionTtlSeconds <= 0 ||
            request.MaxLifetimeSeconds < request.SessionTtlSeconds || request.MaxLifetimeSeconds > 31 * 24 * 3600)
        {
            throw V10Guard.Validation("platform.subcomputer_limits_invalid", "F-PLAT", "Sub-Computer limits and lifetimes must be positive and bounded.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var profile = await _state.MutateAsync(state =>
            {
                if (state.Profiles.ContainsKey(computerId))
                {
                    throw V10Guard.Conflict("platform.subcomputer_exists", "F-PLAT", "A Sub-Computer with that identity already exists.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var created = new SubComputerProfile(
                    computerId,
                    owner,
                    request.Scope,
                    workloadClass,
                    request.AllowedKinds.Distinct(StringComparer.Ordinal).ToArray(),
                    request.MaxUnits,
                    isolation,
                    request.MaxConcurrentSessions,
                    request.SessionTtlSeconds,
                    request.MaxLifetimeSeconds,
                    request.AllowedCapabilities.Distinct(StringComparer.Ordinal).ToArray(),
                    "active",
                    now,
                    now);
                state.Profiles[computerId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.registered", ctx, new ResourceRef(profile.ComputerId, profile.OwnerPrincipalId, "subcomputer"), "allowed", ct).ConfigureAwait(false);
            return profile;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerProfile> SetProfileStateAsync(string computerId, string state, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(computerId, nameof(computerId));
        var nextState = V10Guard.Required(state, nameof(state));
        if (!ProfileStates.Contains(nextState))
        {
            throw V10Guard.Validation("platform.subcomputer_state_invalid", "F-PLAT", "The Sub-Computer profile state is not supported.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await _state.ReadAsync(store => new
            {
                Profile = GetProfileCore(store, computerId, ctx),
                Sessions = store.Sessions.Values
                    .Where(session => session.ComputerId == computerId && session.State is "running" or "suspended")
                    .OrderBy(session => session.SessionId, StringComparer.Ordinal)
                    .ToArray()
            }, ct).ConfigureAwait(false);
            foreach (var session in snapshot.Sessions.Where(session => session.ComputeLeaseId is not null))
            {
                await ReleaseComputeAsync(session.ComputeLeaseId!, "subcomputer.profile_" + nextState, ctx, ct).ConfigureAwait(false);
            }

            var updated = await _state.MutateAsync(store =>
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var session in snapshot.Sessions)
                {
                    if (nextState == "revoked")
                    {
                        store.Sessions[session.SessionId] = session with
                        {
                            State = "released",
                            ComputeLeaseId = null,
                            ReleasedAt = now,
                            Reason = "profile_revoked:" + reason
                        };
                    }
                    else if (nextState == "disabled" && session.State == "running")
                    {
                        store.Sessions[session.SessionId] = session with
                        {
                            State = "suspended",
                            ComputeLeaseId = null,
                            SuspendedAt = now,
                            Reason = "profile_disabled:" + reason
                        };
                    }
                }

                var changed = snapshot.Profile with { State = nextState, UpdatedAt = now };
                store.Profiles[computerId] = changed;
                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.profile_" + nextState, ctx, new ResourceRef(computerId, snapshot.Profile.OwnerPrincipalId, "subcomputer"), "allowed", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerAdmission> AdmitAsync(SubComputerStartRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ComputerId, nameof(request.ComputerId));
        V10Guard.Required(request.Objective, nameof(request.Objective));
        V10Guard.Required(request.Kind, nameof(request.Kind));
        var requestId = V10Guard.Required(request.RequestId, nameof(request.RequestId));
        V10Guard.NotNull(request.Capabilities, nameof(request.Capabilities));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await _state.ReadAsync(store => new
            {
                Profile = GetProfileCore(store, request.ComputerId, ctx),
                Existing = store.Admissions.TryGetValue(requestId, out var existing) ? existing : null,
                Concurrency = store.Sessions.Values.Count(session => session.ComputerId == request.ComputerId && session.State is "running" or "suspended")
            }, ct).ConfigureAwait(false);
            if (snapshot.Existing is not null)
            {
                return snapshot.Existing with { Reason = snapshot.Existing.Reason + " (idempotent replay)" };
            }

            var profile = snapshot.Profile;
            if (profile.State != "active")
            {
                var denied = new SubComputerAdmission(false, profile.State == "revoked" ? "revoked" : "disabled", null, 0, "The Sub-Computer profile is not accepting new work.", "platform.subcomputer_disabled");
                await RecordAdmissionAsync(requestId, denied, ct).ConfigureAwait(false);
                return denied;
            }

            if (!WorkloadKinds.Contains(request.Kind) || !profile.AllowedKinds.Contains(request.Kind, StringComparer.Ordinal))
            {
                var denied = new SubComputerAdmission(false, "rejected", null, 0, "The workload kind is not allowed on this Sub-Computer.", "platform.subcomputer_kind_denied");
                await RecordAdmissionAsync(requestId, denied, ct).ConfigureAwait(false);
                return denied;
            }

            if (request.Units <= 0 || request.Units > profile.MaxUnits)
            {
                var denied = new SubComputerAdmission(false, "rejected", null, 0, "The workload exceeds this Sub-Computer's unit allowance.", "platform.subcomputer_units_denied");
                await RecordAdmissionAsync(requestId, denied, ct).ConfigureAwait(false);
                return denied;
            }

            if (request.Capabilities.Any(capability => !profile.AllowedCapabilities.Contains(capability, StringComparer.Ordinal)))
            {
                var denied = new SubComputerAdmission(false, "rejected", null, 0, "The workload asks for a capability outside this Sub-Computer's allowance.", "platform.subcomputer_capability_denied");
                await RecordAdmissionAsync(requestId, denied, ct).ConfigureAwait(false);
                return denied;
            }

            if (snapshot.Concurrency >= profile.MaxConcurrentSessions)
            {
                var denied = new SubComputerAdmission(false, "queued", null, 1, "The Sub-Computer concurrency allowance is in use.", "platform.subcomputer_busy");
                await RecordAdmissionAsync(requestId, denied, ct).ConfigureAwait(false);
                return denied;
            }

            var computeDecision = await _compute.SubmitAsync(
                new ManagedWorkloadRequest(
                    profile.OwnerPrincipalId,
                    profile.WorkloadClass,
                    request.Kind,
                    request.Units,
                    request.Priority,
                    request.Background,
                    profile.Scope),
                ctx,
                ct).ConfigureAwait(false);
            if (!computeDecision.Admitted || computeDecision.LeaseId is null)
            {
                var queued = new SubComputerAdmission(false, computeDecision.State, null, computeDecision.QueuePosition, computeDecision.Reason, computeDecision.ErrorCode);
                await RecordAdmissionAsync(requestId, queued, ct).ConfigureAwait(false);
                return queued;
            }

            var now = DateTimeOffset.UtcNow;
            var session = new SubComputerSession(
                $"subcomputer-session-{Guid.NewGuid():N}",
                profile.ComputerId,
                profile.OwnerPrincipalId,
                request.Objective,
                request.Kind,
                request.Units,
                request.Priority,
                request.Background,
                profile.Isolation,
                "running",
                computeDecision.LeaseId,
                now,
                now.AddSeconds(profile.SessionTtlSeconds),
                ConfirmedEffects: [],
                PendingEffects: [request.Objective]);
            var admitted = new SubComputerAdmission(true, "running", session.SessionId, 0, "Sub-Computer workload admitted with a bounded shared Compute lease.");
            await _state.MutateAsync(store =>
            {
                store.Sessions[session.SessionId] = session;
                store.Admissions[requestId] = admitted;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.session_admitted", ctx, new ResourceRef(session.SessionId, session.OwnerPrincipalId, "subcomputer-session"), "allowed", ct).ConfigureAwait(false);
            return admitted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerSession> HeartbeatAsync(string sessionId, int extendSeconds, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        if (extendSeconds <= 0 || extendSeconds > 24 * 3600)
        {
            throw V10Guard.Validation("platform.subcomputer_heartbeat_invalid", "F-PLAT", "A heartbeat extension must be positive and bounded.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(store =>
            {
                if (!store.Sessions.TryGetValue(sessionId, out var session))
                {
                    throw V10Guard.NotFound("platform.subcomputer_session_not_found", "F-PLAT", "The Sub-Computer session does not exist.");
                }

                EnsureSessionAccess(session, ctx);
                var profile = GetProfileCore(store, session.ComputerId, ctx);
                if (session.State != "running")
                {
                    throw V10Guard.Conflict("platform.subcomputer_session_not_running", "F-PLAT", "Only a running Sub-Computer session can heartbeat.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var cap = session.StartedAt.AddSeconds(profile.MaxLifetimeSeconds);
                var proposed = now.AddSeconds(extendSeconds);
                var expiry = proposed < cap ? proposed : cap;
                if (expiry < session.ExpiresAt)
                {
                    expiry = session.ExpiresAt;
                }

                var changed = session with { ExpiresAt = expiry };
                store.Sessions[sessionId] = changed;
                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.session_heartbeat", ctx, new ResourceRef(sessionId, updated.OwnerPrincipalId, "subcomputer-session"), "allowed", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerSession> SuspendAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await _state.ReadAsync(store =>
            {
                if (!store.Sessions.TryGetValue(sessionId, out var found))
                {
                    throw V10Guard.NotFound("platform.subcomputer_session_not_found", "F-PLAT", "The Sub-Computer session does not exist.");
                }

                EnsureSessionAccess(found, ctx);
                return found;
            }, ct).ConfigureAwait(false);
            if (snapshot.State == "suspended")
            {
                return snapshot;
            }

            if (snapshot.State != "running")
            {
                throw V10Guard.Conflict("platform.subcomputer_session_not_running", "F-PLAT", "Only a running Sub-Computer session can suspend.", ctx.TraceId);
            }

            if (snapshot.ComputeLeaseId is not null)
            {
                await ReleaseComputeAsync(snapshot.ComputeLeaseId, "subcomputer.suspended:" + reason, ctx, ct).ConfigureAwait(false);
            }

            var result = await _state.MutateAsync(store =>
            {
                var current = store.Sessions[sessionId];
                if (current.State != "running")
                {
                    return current;
                }

                var changed = current with
                {
                    State = "suspended",
                    ComputeLeaseId = null,
                    SuspendedAt = DateTimeOffset.UtcNow,
                    Reason = string.IsNullOrWhiteSpace(reason) ? "suspended" : reason
                };
                store.Sessions[sessionId] = changed;
                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.session_suspended", ctx, new ResourceRef(sessionId, result.OwnerPrincipalId, "subcomputer-session"), "allowed", ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerSession> ResumeAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await _state.ReadAsync(store =>
            {
                if (!store.Sessions.TryGetValue(sessionId, out var found))
                {
                    throw V10Guard.NotFound("platform.subcomputer_session_not_found", "F-PLAT", "The Sub-Computer session does not exist.");
                }

                EnsureSessionAccess(found, ctx);
                return new { Session = found, Profile = GetProfileCore(store, found.ComputerId, ctx) };
            }, ct).ConfigureAwait(false);
            if (snapshot.Session.State == "running")
            {
                return snapshot.Session;
            }

            if (snapshot.Session.State != "suspended")
            {
                throw V10Guard.Conflict("platform.subcomputer_session_not_suspended", "F-PLAT", "Only a suspended Sub-Computer session can resume.", ctx.TraceId);
            }

            if (snapshot.Profile.State != "active")
            {
                throw V10Guard.Denied("platform.subcomputer_profile_not_active", "F-PLAT", "The Sub-Computer profile is not active; the suspended session remains inspectable and cannot resume.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            if (snapshot.Session.StartedAt.AddSeconds(snapshot.Profile.MaxLifetimeSeconds) <= now)
            {
                throw V10Guard.Conflict("platform.subcomputer_lifetime_expired", "F-PLAT", "The Sub-Computer session reached its maximum lifetime and cannot resume.", ctx.TraceId);
            }

            var decision = await _compute.SubmitAsync(
                new ManagedWorkloadRequest(
                    snapshot.Session.OwnerPrincipalId,
                    snapshot.Profile.WorkloadClass,
                    snapshot.Session.Kind,
                    snapshot.Session.Units,
                    snapshot.Session.Priority,
                    snapshot.Session.Background,
                    snapshot.Profile.Scope),
                ctx,
                ct).ConfigureAwait(false);
            if (!decision.Admitted || decision.LeaseId is null)
            {
                throw V10Guard.Unavailable("platform.subcomputer_resume_unavailable", "F-PLAT", "Shared Compute did not re-admit the suspended workload: " + decision.Reason, ctx.TraceId, true);
            }

            var updated = await _state.MutateAsync(store =>
            {
                var current = store.Sessions[sessionId];
                var cap = current.StartedAt.AddSeconds(snapshot.Profile.MaxLifetimeSeconds);
                var expiry = now.AddSeconds(snapshot.Profile.SessionTtlSeconds);
                if (expiry > cap)
                {
                    expiry = cap;
                }

                var changed = current with
                {
                    State = "running",
                    ComputeLeaseId = decision.LeaseId,
                    ExpiresAt = expiry,
                    SuspendedAt = null,
                    Reason = "resumed_without_replaying_effects",
                    ConfirmedEffects = current.ConfirmedEffects ?? [],
                    PendingEffects = current.PendingEffects ?? []
                };
                store.Sessions[sessionId] = changed;
                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.session_resumed", ctx, new ResourceRef(sessionId, updated.OwnerPrincipalId, "subcomputer-session"), "allowed", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerSession> ReleaseAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await _state.ReadAsync(store =>
            {
                if (!store.Sessions.TryGetValue(sessionId, out var found))
                {
                    throw V10Guard.NotFound("platform.subcomputer_session_not_found", "F-PLAT", "The Sub-Computer session does not exist.");
                }

                EnsureSessionAccess(found, ctx);
                return found;
            }, ct).ConfigureAwait(false);
            if (snapshot.State == "released")
            {
                return snapshot;
            }

            if (snapshot.ComputeLeaseId is not null)
            {
                await ReleaseComputeAsync(snapshot.ComputeLeaseId, "subcomputer.released:" + reason, ctx, ct).ConfigureAwait(false);
            }

            var result = await _state.MutateAsync(store =>
            {
                var current = store.Sessions[sessionId];
                if (current.State == "released")
                {
                    return current;
                }

                var changed = current with
                {
                    State = "released",
                    ComputeLeaseId = null,
                    ReleasedAt = DateTimeOffset.UtcNow,
                    Reason = string.IsNullOrWhiteSpace(reason) ? "released" : reason
                };
                store.Sessions[sessionId] = changed;
                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("subcomputer.session_released", ctx, new ResourceRef(sessionId, result.OwnerPrincipalId, "subcomputer-session"), "allowed", ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerSession> GetSessionAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (!store.Sessions.TryGetValue(sessionId, out var found))
                {
                    throw V10Guard.NotFound("platform.subcomputer_session_not_found", "F-PLAT", "The Sub-Computer session does not exist.");
                }

                EnsureSessionAccess(found, ctx);
                return found;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SubComputerSession>> ListSessionsAsync(string? computerId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (computerId is not null)
                {
                    GetProfileCore(store, computerId, ctx);
                }

                return store.Sessions.Values
                    .Where(session => computerId is null || session.ComputerId == computerId)
                    .Where(session => session.OwnerPrincipalId == ctx.Principal.PrincipalId || ctx.Principal.Kind == PrincipalKind.Organisation)
                    .OrderBy(session => session.StartedAt)
                    .ToArray();
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SubComputerRecoveryReceipt> RecoverAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var snapshots = await _state.ReadAsync(store => new
            {
                Profiles = store.Profiles.ToDictionary(pair => pair.Key, pair => pair.Value.State, StringComparer.Ordinal),
                Sessions = store.Sessions.Values.OrderBy(session => session.SessionId, StringComparer.Ordinal).ToArray()
            }, ct).ConfigureAwait(false);
            var actions = new List<(string SessionId, string Action, string Reason)>();
            foreach (var session in snapshots.Sessions)
            {
                if (session.State == "running" && session.ExpiresAt <= now)
                {
                    actions.Add((session.SessionId, "release", "ttl_expired_on_recovery"));
                }
                else if (session.State == "running" && snapshots.Profiles.GetValueOrDefault(session.ComputerId) == "revoked")
                {
                    actions.Add((session.SessionId, "release", "profile_revoked_on_recovery"));
                }
                else if (session.State == "running" && snapshots.Profiles.GetValueOrDefault(session.ComputerId) == "disabled")
                {
                    actions.Add((session.SessionId, "suspend", "profile_disabled_on_recovery"));
                }
            }

            foreach (var action in actions.Where(item => item.Action == "release"))
            {
                var session = snapshots.Sessions.First(item => item.SessionId == action.SessionId);
                if (session.ComputeLeaseId is not null)
                {
                    await ReleaseComputeAsync(session.ComputeLeaseId, "subcomputer." + action.Reason, ctx, ct).ConfigureAwait(false);
                }
            }

            if (actions.Count > 0)
            {
                await _state.MutateAsync(store =>
                {
                    foreach (var action in actions)
                    {
                        var current = store.Sessions[action.SessionId];
                        if (action.Action == "release")
                        {
                            store.Sessions[action.SessionId] = current with
                            {
                                State = "released",
                                ComputeLeaseId = null,
                                ReleasedAt = now,
                                Reason = action.Reason
                            };
                        }
                        else
                        {
                            store.Sessions[action.SessionId] = current with
                            {
                                State = "suspended",
                                ComputeLeaseId = null,
                                SuspendedAt = now,
                                Reason = action.Reason
                            };
                        }
                    }

                    return true;
                }, ct).ConfigureAwait(false);
            }

            var released = actions.Count(action => action.Action == "release");
            var suspended = actions.Count(action => action.Action == "suspend");
            var inspectable = await _state.ReadAsync(store => store.Sessions.Count, ct).ConfigureAwait(false);
            var receipt = new SubComputerRecoveryReceipt(
                $"subcomputer-recovery-{Guid.NewGuid():N}",
                released,
                suspended,
                inspectable,
                now,
                actions.Select(action => action.SessionId).ToArray());
            await AuditAsync("subcomputer.recovered", ctx, new ResourceRef(receipt.ReceiptId, ctx.Principal.PrincipalId, "subcomputer-recovery"), "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReleaseComputeAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct)
    {
        try
        {
            await _compute.ReleaseAsync(leaseId, reason, ctx, ct).ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Code == "intel.compute_lease_not_found")
        {
            // Recovery is idempotent: the shared lease may already have been released.
        }
    }

    private async Task RecordAdmissionAsync(string requestId, SubComputerAdmission admission, CancellationToken ct)
    {
        await _state.MutateAsync(store =>
        {
            store.Admissions[requestId] = admission;
            return true;
        }, ct).ConfigureAwait(false);
    }

    private static SubComputerProfile GetProfileCore(SubComputerStore store, string computerId, RequestContext ctx)
    {
        if (!store.Profiles.TryGetValue(computerId, out var profile))
        {
            throw V10Guard.NotFound("platform.subcomputer_not_found", "F-PLAT", "The Sub-Computer profile does not exist.");
        }

        if (profile.OwnerPrincipalId != ctx.Principal.PrincipalId && ctx.Principal.Kind != PrincipalKind.Organisation)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal cannot operate another owner's Sub-Computer.", ctx.TraceId);
        }

        return profile;
    }

    private static void EnsureSessionAccess(SubComputerSession session, RequestContext ctx)
    {
        if (session.OwnerPrincipalId != ctx.Principal.PrincipalId && ctx.Principal.Kind != PrincipalKind.Organisation)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal cannot inspect another owner's Sub-Computer session.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef resource, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, resource, "F-PLAT", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SubComputerStore
    {
        public Dictionary<string, SubComputerProfile> Profiles { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, SubComputerSession> Sessions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, SubComputerAdmission> Admissions { get; set; } = new(StringComparer.Ordinal);
    }
}
