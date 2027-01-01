using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Separate capture choices and permissions for microphone, camera, screen and
/// retention. The indicator reflects only actually active sources; Stop/End detaches at
/// the source; closing the Voice Overlay can keep a deliberate Voice session running
/// with a persistent indicator; no active model stream is left undisclosed.</summary>
public sealed class CapturePermissionService : ICapturePermissionService
{
    private static readonly string[] Sources = ["microphone", "camera", "screen", "retention"];
    private static readonly string[] CaptureSources = ["microphone", "camera", "screen"];

    private readonly JsonState<CapturePermissionStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CapturePermissionService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<CapturePermissionStore>(rootDirectory, "trust.capture-permissions");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<CapturePermissionState> ConfigureAsync(CapturePermissionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.SessionId, nameof(request.SessionId));
        if (request.Choices is null || request.Choices.Count != Sources.Length || request.Choices.Any(choice => choice is null) ||
            request.Choices.Select(choice => choice.Source).Distinct(StringComparer.Ordinal).Count() != Sources.Length ||
            request.Choices.Any(choice => !Sources.Contains(choice.Source, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("capture.choice_invalid", "F-TRUST",
                "A capture session must separately choose microphone, camera, screen and retention exactly once.");
        }

        var principalId = ctx.Principal.PrincipalId;
        var target = new ResourceRef(request.SessionId, principalId, "capture-session");
        var stated = new List<CaptureSourceState>();
        foreach (var source in Sources)
        {
            var choice = request.Choices.Single(choice => choice.Source == source);
            var chosen = choice.Chosen;
            var granted = false;
            var state = "off";
            if (chosen)
            {
                var decision = await _permissions.EvaluateAsync(
                    new AuthorizationRequest(ctx.Principal, ctx.SessionId, "capture." + source, V10Contract.Version,
                        target, ctx.Scope, ["use"], EffectClass.LocalWrite),
                    ctx,
                    ct).ConfigureAwait(false);
                granted = decision.Kind == PolicyDecisionKind.Allow;
                state = granted
                    ? source == "retention" ? "enabled" : "active"
                    : decision.ReasonCode == "capability_unregistered" ? "unavailable" : "denied";
            }

            stated.Add(new CaptureSourceState(source, chosen, granted, state, principalId, DateTimeOffset.UtcNow,
                granted && !string.IsNullOrWhiteSpace(choice.SourceId) ? choice.SourceId.Trim() : null));
        }

        CapturePermissionState saved;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            saved = await _state.MutateAsync(state =>
            {
                state.Sessions.TryGetValue(request.SessionId, out var existing);
                if (existing is not null && existing.PrincipalId != principalId)
                    throw V10Guard.Denied("capture.session_denied", "F-TRUST",
                        "The capture session belongs to another principal.", ctx.TraceId);
                var conversation = string.IsNullOrWhiteSpace(request.ConversationId) ? null : request.ConversationId.Trim();
                if (existing?.ConversationId is not null && existing.ConversationId != conversation)
                    throw V10Guard.Conflict("capture.conversation_changed", "F-TRUST",
                        "Use a new capture session for a different conversation.");
                var overlayOpen = existing?.OverlayOpen ?? true;
                var running = existing?.VoiceSessionRunning == true &&
                    stated.Any(item => item.Source == "microphone" && item.State == "active");
                var created = new CapturePermissionState(
                    request.SessionId,
                    principalId,
                    stated,
                    BuildIndicator(request.SessionId, stated, overlayOpen, running),
                    overlayOpen,
                    running,
                    DateTimeOffset.UtcNow,
                    conversation);
                state.Sessions[request.SessionId] = created;
                return created;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("capture.configured", ctx, target, "configured", ct).ConfigureAwait(false);
        return saved;
    }

    public async Task<CapturePermissionState> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        var session = await ReadOwnedAsync(sessionId, ctx, ct).ConfigureAwait(false);
        return session;
    }

    public async Task<CaptureStopResult> StopAsync(string sessionId, string? source, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        if (source is not null && !CaptureSources.Contains(source, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("capture.stop_source_invalid", "F-TRUST", "Only microphone, camera or screen capture can be stopped; omit the source to end all capture.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var session))
                {
                    throw V10Guard.NotFound("capture.session_not_found", "F-TRUST", "The capture session does not exist.");
                }

                if (!string.Equals(session.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("capture.session_denied", "F-TRUST", "The capture session belongs to another principal.", ctx.TraceId);
                }

                var active = session.Sources.Where(item => item.State == "active" && item.Source != "retention")
                    .Select(item => item.Source).ToArray();
                var detached = new List<string>();
                var updatedSources = new List<CaptureSourceState>();
                foreach (var item in session.Sources)
                {
                    if (item.State == "active" && item.Source != "retention" &&
                        (source is null || string.Equals(item.Source, source, StringComparison.Ordinal)))
                    {
                        updatedSources.Add(item with { Chosen = false, State = "off", SourceId = null });
                        detached.Add(item.Source);
                    }
                    else
                    {
                        updatedSources.Add(item);
                    }
                }

                var stillActive = updatedSources.Where(item => item.State == "active" && item.Source != "retention")
                    .Select(item => item.Source).ToArray();
                var voiceRunning = session.VoiceSessionRunning && stillActive.Length > 0;
                var indicator = BuildIndicator(sessionId, updatedSources, session.OverlayOpen, voiceRunning);
                var updated = session with
                {
                    Sources = updatedSources,
                    Indicator = indicator,
                    VoiceSessionRunning = voiceRunning,
                    At = DateTimeOffset.UtcNow
                };
                state.Sessions[sessionId] = updated;
                var outcome = detached.Count > 0 ? "stopped" : "unchanged";
                var feedActive = stillActive.Length > 0 && indicator.Visible;
                return new CaptureStopResult(outcome, sessionId, detached, stillActive,
                    indicator.Visible, voiceRunning, feedActive, indicator,
                    source is null && detached.Count == 0 ? "No active capture source was running." : null);
            }, ct).ConfigureAwait(false);
            await AuditAsync("capture.stopped", ctx, new ResourceRef(sessionId, ctx.Principal.PrincipalId, "capture-session"),
                result.Outcome, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CaptureIndicator> SetVoiceOverlayAsync(string sessionId, bool open, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var indicator = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var session))
                {
                    throw V10Guard.NotFound("capture.session_not_found", "F-TRUST", "The capture session does not exist.");
                }

                if (!string.Equals(session.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("capture.session_denied", "F-TRUST", "The capture session belongs to another principal.", ctx.TraceId);
                }

                var built = BuildIndicator(sessionId, session.Sources, open, session.VoiceSessionRunning);
                state.Sessions[sessionId] = session with { OverlayOpen = open, Indicator = built, At = DateTimeOffset.UtcNow };
                return built;
            }, ct).ConfigureAwait(false);
            await AuditAsync("capture.voice_overlay_changed", ctx, new ResourceRef(sessionId, ctx.Principal.PrincipalId, "capture-session"),
                indicator.Mode, ct).ConfigureAwait(false);
            return indicator;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CapturePermissionState> SetVoiceSessionAsync(string sessionId, bool running, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var session))
                {
                    throw V10Guard.NotFound("capture.session_not_found", "F-TRUST", "The capture session does not exist.");
                }

                if (!string.Equals(session.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("capture.session_denied", "F-TRUST", "The capture session belongs to another principal.", ctx.TraceId);
                }

                var microphoneActive = session.Sources.Any(item => item.Source == "microphone" && item.State == "active");
                if (running && !microphoneActive)
                {
                    throw V10Guard.Validation("capture.voice_microphone_required", "F-TRUST",
                        "A deliberately active Voice session requires an active microphone capture.");
                }

                var next = session with
                {
                    VoiceSessionRunning = running,
                    Indicator = BuildIndicator(sessionId, session.Sources, session.OverlayOpen, running),
                    At = DateTimeOffset.UtcNow
                };
                state.Sessions[sessionId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("capture.voice_session_changed", ctx, new ResourceRef(sessionId, ctx.Principal.PrincipalId, "capture-session"),
                running ? "running" : "stopped", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CapturePermissionState> ReadOwnedAsync(string sessionId, RequestContext ctx, CancellationToken ct)
    {
        var session = await _state.ReadAsync(state => state.Sessions.TryGetValue(sessionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (session is null)
        {
            throw V10Guard.NotFound("capture.session_not_found", "F-TRUST", "The capture session does not exist.");
        }

        if (!string.Equals(session.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("capture.session_denied", "F-TRUST", "The capture session belongs to another principal.", ctx.TraceId);
        }

        return session;
    }

    private static CaptureIndicator BuildIndicator(string sessionId, IReadOnlyList<CaptureSourceState> sources,
        bool overlayOpen, bool voiceRunning)
    {
        var active = sources.Where(item => item.State == "active" && item.Source != "retention")
            .OrderBy(item => Array.IndexOf(CaptureSources, item.Source))
            .Select(item => item.Source)
            .ToArray();
        var visible = active.Length > 0 || voiceRunning;
        var label = active.Length > 0 ? Label(active) : "Voice session active";
        var persistent = visible && !overlayOpen;
        var mode = !visible ? "off" : !overlayOpen ? (voiceRunning ? "overlay-closed-voice-active" : "persistent") : "visible";
        return new CaptureIndicator(sessionId, active, visible, label, persistent, mode, DateTimeOffset.UtcNow);
    }

    private static string Label(IReadOnlyList<string> active)
    {
        var joined = active.Count switch
        {
            1 => active[0],
            2 => $"{active[0]} and {active[1]}",
            _ => string.Join(", ", active.Take(active.Count - 1)) + $" and {active[^1]}"
        };
        return char.ToUpperInvariant(joined[0]) + joined[1..] + " active";
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class CapturePermissionStore
    {
        public Dictionary<string, CapturePermissionState> Sessions { get; set; } = new(StringComparer.Ordinal);
    }
}
