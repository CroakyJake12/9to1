using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Structured clipboard payloads with native/text paste paths,
/// stripped non-executed scripts, no unauthorised source fetch or grant,
/// and retention-scoped availability after the source view closes.</summary>
public sealed class ClipboardPayloadService : IClipboardPayloadService
{
    private static readonly string[] TargetKinds = ["work-editor", "text-field"];

    private readonly JsonState<ClipboardStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ClipboardPayloadService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<ClipboardStore>(rootDirectory, "info.clipboard-payloads");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ClipboardPayloadView> CopyAsync(ClipboardCopyRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CopyId, nameof(request.CopyId));
        V10Guard.Required(request.SourceApp, nameof(request.SourceApp));
        V10Guard.NotNull(request.StructuredContent, nameof(request.StructuredContent));
        if (string.IsNullOrWhiteSpace(request.PlainTextFallback))
        {
            throw V10Guard.Validation("clipboard.plain_text_required", "F-INFO",
                "A clipboard payload requires a suitable plain-text fallback for text fields.");
        }

        var blockedSources = new List<string>();
        foreach (var source in request.SourcesToFetch ?? [])
        {
            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                    source.WithoutRevision(), ctx.Scope, ["read"], EffectClass.LocalRead),
                ctx,
                ct).ConfigureAwait(false);
            if (decision.Kind != PolicyDecisionKind.Allow)
            {
                blockedSources.Add(source.WithoutRevision().IdentityKey);
            }
        }

        var scripts = request.EmbeddedScripts ?? [];
        var view = new ClipboardPayloadView(
            request.CopyId,
            ctx.Principal.PrincipalId,
            request.SourceApp.Trim(),
            request.StructuredContent,
            request.Styles is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(request.Styles, StringComparer.Ordinal),
            (request.Assets ?? []).Distinct(StringComparer.Ordinal).ToArray(),
            (request.ReferenceMetadata ?? []).Select(item => item.WithoutRevision()).ToArray(),
            request.PlainTextFallback,
            request.ImageFallback,
            Retained: request.RetentionAllowed,
            RetentionState: request.RetentionAllowed ? "retained" : "view-scoped",
            IsOpenForPaste: true,
            ScriptsStripped: scripts.Count > 0,
            ScriptExecuted: false,
            UnauthorisedSourceFetched: false,
            GrantedSourcePermission: false,
            blockedSources.Distinct(StringComparer.Ordinal).ToArray(),
            AssetsRetainedAfterViewClose: false,
            request.SourceViewId,
            SourceViewClosedAt: null,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Payloads.ContainsKey(view.CopyId))
                {
                    throw V10Guard.Conflict("clipboard.exists", "F-INFO",
                        "A clipboard payload with this identity already exists.", ctx.TraceId);
                }

                state.Payloads[view.CopyId] = view;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("clipboard.copied", ctx, view, view.ScriptsStripped ? "scripts-stripped" : "copied", ct).ConfigureAwait(false);
        return view;
    }

    public async Task<ClipboardPayloadView> CloseSourceViewAsync(string copyId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(copyId, nameof(copyId));
        var updated = await UpdateOwnedAsync(copyId, ctx, current =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!current.Retained)
            {
                return current with
                {
                    IsOpenForPaste = false,
                    RetentionState = "not-retained",
                    AssetsRetainedAfterViewClose = false,
                    SourceViewClosedAt = now
                };
            }

            return current with
            {
                IsOpenForPaste = true,
                RetentionState = "retained-after-view-close",
                AssetsRetainedAfterViewClose = current.Assets.Count > 0,
                SourceViewClosedAt = now
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("clipboard.source_view_closed", ctx, updated, updated.RetentionState, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<ClipboardPasteResult> PasteAsync(string copyId, string targetId, string targetKind,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(copyId, nameof(copyId));
        V10Guard.Required(targetId, nameof(targetId));
        V10Guard.Required(targetKind, nameof(targetKind));
        if (!TargetKinds.Contains(targetKind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("clipboard.target_invalid", "F-INFO",
                "Clipboard paste targets must be a compatible Work editor or a text field.");
        }

        var payload = await ReadOwnedAsync(copyId, ctx, ct).ConfigureAwait(false);
        if (!payload.IsOpenForPaste)
        {
            throw V10Guard.Conflict("clipboard.not_retained", "F-INFO",
                "The source view is closed and retention is not permitted; this clipboard payload is no longer available for paste.", ctx.TraceId);
        }

        var result = targetKind == "work-editor"
            ? new ClipboardPasteResult(
                copyId,
                targetId,
                targetKind,
                "native-editable",
                payload.StructuredContent,
                new Dictionary<string, string>(payload.Styles, StringComparer.Ordinal),
                payload.Assets,
                payload.ReferenceMetadata,
                payload.ImageFallback,
                payload.AssetsRetainedAfterViewClose,
                ScriptsExecuted: false,
                UnauthorisedSourceFetched: false,
                GrantedSourcePermission: false,
                DateTimeOffset.UtcNow)
            : new ClipboardPasteResult(
                copyId,
                targetId,
                targetKind,
                "plain-text",
                payload.PlainTextFallback,
                new Dictionary<string, string>(StringComparer.Ordinal),
                [],
                [],
                null,
                AssetsRetainedAfterViewClose: false,
                ScriptsExecuted: false,
                UnauthorisedSourceFetched: false,
                GrantedSourcePermission: false,
                DateTimeOffset.UtcNow);
        await AuditAsync("clipboard.pasted", ctx, payload, result.Mode, ct).ConfigureAwait(false);
        return result;
    }

    public async Task<ClipboardPayloadView> InspectAsync(string copyId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(copyId, nameof(copyId));
        return await ReadOwnedAsync(copyId, ctx, ct).ConfigureAwait(false);
    }

    private async Task<ClipboardPayloadView> ReadOwnedAsync(string copyId, RequestContext ctx, CancellationToken ct)
    {
        var payload = await _state.ReadAsync(state =>
            state.Payloads.TryGetValue(copyId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (payload is null)
        {
            throw V10Guard.NotFound("clipboard.not_found", "F-INFO", "The clipboard payload does not exist.");
        }

        if (!string.Equals(payload.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("clipboard.permission_denied", "F-INFO",
                "The clipboard payload belongs to another principal.", ctx.TraceId);
        }

        return payload;
    }

    private async Task<ClipboardPayloadView> UpdateOwnedAsync(string copyId, RequestContext ctx,
        Func<ClipboardPayloadView, ClipboardPayloadView> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Payloads.TryGetValue(copyId, out var current))
                {
                    throw V10Guard.NotFound("clipboard.not_found", "F-INFO", "The clipboard payload does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("clipboard.permission_denied", "F-INFO",
                        "The clipboard payload belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                state.Payloads[copyId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ClipboardPayloadView payload, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(payload.CopyId, payload.PrincipalId, "clipboard.payload"), payload.PrincipalId,
                ctx.Scope, outcome, null, null,
                new Dictionary<string, string>
                {
                    ["scripts.stripped"] = payload.ScriptsStripped ? "true" : "false",
                    ["scripts.executed"] = "false",
                    ["sources.fetched"] = "false",
                    ["source.grants"] = "none"
                }),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ClipboardStore
    {
        public Dictionary<string, ClipboardPayloadView> Payloads { get; set; } = new(StringComparer.Ordinal);
    }
}
