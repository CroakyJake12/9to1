using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Optional media overlays on semantic capture. Microphone, camera and
/// screen are separately opted-in and permissioned with visible status; no
/// opt-in still states 'No microphone or camera'. Media failure leaves the
/// complete semantic checkpoint valid, and semantic capture never grants call
/// or private-screen recording permission.</summary>
public sealed class OptionalMediaService : IOptionalMediaService
{
    private static readonly string[] MediaSources = ["microphone", "camera", "screen"];

    private readonly JsonState<OptionalMediaStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OptionalMediaService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<OptionalMediaStore>(rootDirectory, "trust.optional-media");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<SemanticCaptureState> StartAsync(SemanticCaptureRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CaptureId, nameof(request.CaptureId));
        V10Guard.Required(request.ThreadId, nameof(request.ThreadId));
        V10Guard.NotNull(request.SemanticContent, nameof(request.SemanticContent));
        V10Guard.NotNull(request.OptInSources, nameof(request.OptInSources));
        if (request.OptInSources.Any(source => !MediaSources.Contains(source, StringComparer.Ordinal)) ||
            request.OptInSources.Distinct(StringComparer.Ordinal).Count() != request.OptInSources.Count)
        {
            throw V10Guard.Validation("media.source_invalid", "F-TRUST",
                "Optional media choices must separately name microphone, camera or screen without duplicates.");
        }

        var target = new ResourceRef(request.CaptureId, ctx.Principal.PrincipalId, "semantic-capture");
        var microphone = "off";
        var camera = "off";
        var screen = "off";
        foreach (var source in request.OptInSources)
        {
            if (!request.MediaAvailable)
            {
                switch (source)
                {
                    case "microphone": microphone = "failed"; break;
                    case "camera": camera = "failed"; break;
                    case "screen": screen = "failed"; break;
                }

                continue;
            }

            if (source == "screen" && (request.CallContext || request.PrivateScreenContext))
            {
                screen = "not-permitted";
                continue;
            }

            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "capture." + source, V10Contract.Version,
                    target, ctx.Scope, ["use"], EffectClass.LocalWrite),
                ctx,
                ct).ConfigureAwait(false);
            var granted = decision.Kind == PolicyDecisionKind.Allow;
            var status = granted ? "active" : decision.ReasonCode == "capability_unregistered" ? "unavailable" : "denied";
            switch (source)
            {
                case "microphone": microphone = status; break;
                case "camera": camera = status; break;
                case "screen": screen = status; break;
            }
        }

        var active = new List<string>();
        if (microphone == "active") active.Add("microphone");
        if (camera == "active") active.Add("camera");
        var mediaStatus = active.Count == 0
            ? "No microphone or camera"
            : active.Count == 1
                ? (active[0] == "microphone" ? "Microphone active" : "Camera active")
                : "Microphone and camera active";
        if (screen == "active" && active.Count == 0)
        {
            mediaStatus = "Screen active";
        }
        else if (screen == "not-permitted" && active.Count == 0)
        {
            mediaStatus = "No microphone or camera";
        }

        var mediaFailed = !request.MediaAvailable && request.OptInSources.Count > 0;
        var message = request.CallContext || request.PrivateScreenContext
            ? "Semantic capture does not imply or grant permission to record a call or private screen."
            : active.Count == 0 && screen != "active"
                ? "Semantic capture is active with no optional media; status: No microphone or camera."
                : "Optional media is separately opted in with visible status.";
        var state = new SemanticCaptureState(
            request.CaptureId,
            ctx.Principal.PrincipalId,
            request.ThreadId,
            request.SemanticContent,
            mediaStatus,
            microphone,
            camera,
            screen,
            MediaOptIn: request.OptInSources.Count > 0,
            MediaFailed: mediaFailed,
            mediaFailed ? "Optional media was unavailable at capture start; the semantic checkpoint remains complete." : null,
            "complete",
            CheckpointComplete: true,
            SemanticCheckpointValid: true,
            CallRecordingRequested: request.CallContext,
            PrivateScreenRecordingRequested: request.PrivateScreenContext,
            CallRecordingAllowed: false,
            PrivateScreenRecordingAllowed: false,
            message,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Captures.ContainsKey(state.CaptureId))
                {
                    throw V10Guard.Conflict("media.capture_exists", "F-TRUST",
                        "A semantic capture with this identity already exists.", ctx.TraceId);
                }

                persisted.Captures[state.CaptureId] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("media.semantic_capture_started", ctx, state, state.MediaStatus, ct).ConfigureAwait(false);
        return state;
    }

    public async Task<SemanticCaptureState> RecordMediaFailureAsync(string captureId, string source, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(source, nameof(source));
        V10Guard.Required(reason, nameof(reason));
        if (!MediaSources.Contains(source, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("media.source_invalid", "F-TRUST",
                "Optional media failure must identify microphone, camera or screen.");
        }

        var updated = await UpdateOwnedAsync(captureId, ctx, current =>
        {
            var microphone = current.MicrophoneStatus;
            var camera = current.CameraStatus;
            var screen = current.ScreenStatus;
            if (source == "microphone") microphone = "failed";
            else if (source == "camera") camera = "failed";
            else screen = "failed";
            var active = new List<string>();
            if (microphone == "active") active.Add("microphone");
            if (camera == "active") active.Add("camera");
            var mediaStatus = active.Count == 0
                ? "No microphone or camera"
                : active.Count == 1
                    ? (active[0] == "microphone" ? "Microphone active" : "Camera active")
                    : "Microphone and camera active";
            if (active.Count == 0 && screen == "active")
            {
                mediaStatus = "Screen active";
            }

            return current with
            {
                MediaStatus = mediaStatus,
                MicrophoneStatus = microphone,
                CameraStatus = camera,
                ScreenStatus = screen,
                MediaFailed = true,
                MediaFailure = source + ": " + reason,
                CheckpointState = "complete",
                CheckpointComplete = true,
                SemanticCheckpointValid = true,
                CallRecordingAllowed = false,
                PrivateScreenRecordingAllowed = false,
                Message = "Optional media failure did not invalidate the complete semantic checkpoint; the original semantic content is retained.",
                At = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("media.failure_recorded", ctx, updated, source + ":failed", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<SemanticCaptureState> InspectAsync(string captureId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        var state = await _state.ReadAsync(persisted =>
            persisted.Captures.TryGetValue(captureId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("media.capture_not_found", "F-TRUST", "The semantic capture does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("media.permission_denied", "F-TRUST",
                "The semantic capture belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<SemanticCaptureState> UpdateOwnedAsync(string captureId, RequestContext ctx,
        Func<SemanticCaptureState, SemanticCaptureState> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Captures.TryGetValue(captureId, out var current))
                {
                    throw V10Guard.NotFound("media.capture_not_found", "F-TRUST", "The semantic capture does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("media.permission_denied", "F-TRUST",
                        "The semantic capture belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Captures[captureId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, SemanticCaptureState state, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(state.CaptureId, state.PrincipalId, "semantic-capture"), state.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class OptionalMediaStore
    {
        public Dictionary<string, SemanticCaptureState> Captures { get; set; } = new(StringComparer.Ordinal);
    }
}
