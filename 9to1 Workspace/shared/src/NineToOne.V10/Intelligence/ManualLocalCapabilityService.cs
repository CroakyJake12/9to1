using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Manual/local-first behaviour when optional services are unavailable:
/// local authoring, opening, saving and recovery still work; an action that needs a
/// missing model/account/network identifies that dependency beside the action and
/// keeps unrelated controls and local work usable.</summary>
public sealed class ManualLocalCapabilityService : IManualLocalCapabilityService
{
    private static readonly string[] LocalActions = ["open-local", "manual-author", "save-local", "recover"];
    private static readonly string[] ModelActions = ["summarize", "generate"];
    private static readonly string[] AccountActions = ["connect-account"];
    private static readonly string[] NetworkActions = ["publish-online"];
    private static readonly string[] LocalControls = ["manual-author", "open-local", "save-local", "recover", "settings", "history"];

    private readonly JsonState<ManualLocalStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ManualLocalCapabilityService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ManualLocalStore>(rootDirectory, "intel.manual-local");
        _audit = audit;
    }

    public Task<ManualActionDecision> EvaluateAsync(ManualActionRequest request, ServiceAvailability availability,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Action, nameof(request.Action));
        if (request.Action == "save-local")
        {
            return Task.FromResult(UnavailableDependency(request, "The save-local action requires a draft identity; unrelated local authoring/opening/recovery remain available.", ctx));
        }

        if (LocalActions.Contains(request.Action, StringComparer.Ordinal))
        {
            return Task.FromResult(new ManualActionDecision(true, request.Action, "allowed", null, true, true,
                LocalControls, "Manual local work is available without an optional model, account connection or network service.",
                At: DateTimeOffset.UtcNow));
        }

        if (ModelActions.Contains(request.Action, StringComparer.Ordinal))
        {
            return Task.FromResult(availability.ModelAvailable
                ? new ManualActionDecision(true, request.Action, "allowed", null, true, true, LocalControls,
                    "The optional model service is available; manual local work remains available.", At: DateTimeOffset.UtcNow)
                : new ManualActionDecision(false, request.Action, "unavailable", "model", true, true, LocalControls,
                    "The optional model service is unavailable; manual authoring, local opening, saving and recovery remain available.",
                    At: DateTimeOffset.UtcNow));
        }

        if (AccountActions.Contains(request.Action, StringComparer.Ordinal))
        {
            return Task.FromResult(availability.AccountAvailable
                ? new ManualActionDecision(true, request.Action, "allowed", null, true, true, LocalControls,
                    "The account connection is available; manual local work remains available.", At: DateTimeOffset.UtcNow)
                : new ManualActionDecision(false, request.Action, "unavailable", "account", true, true, LocalControls,
                    "The account connection is unavailable; manual authoring, local opening, saving and recovery remain available.",
                    At: DateTimeOffset.UtcNow));
        }

        if (NetworkActions.Contains(request.Action, StringComparer.Ordinal))
        {
            return Task.FromResult(availability.NetworkAvailable
                ? new ManualActionDecision(true, request.Action, "allowed", null, true, true, LocalControls,
                    "The network service is available; manual local work remains available.", At: DateTimeOffset.UtcNow)
                : new ManualActionDecision(false, request.Action, "unavailable", "network", true, true, LocalControls,
                    "The network service is unavailable; manual authoring, local opening, saving and recovery remain available.",
                    At: DateTimeOffset.UtcNow));
        }

        throw V10Guard.Validation("manual.action_invalid", "F-INTEL",
            "The action must be open-local, manual-author, save-local, recover, summarize, generate, connect-account or publish-online.");
    }

    public async Task<ManualActionDecision> SaveLocalAsync(string draftId, string content, ServiceAvailability availability,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        V10Guard.NotNull(content, nameof(content));
        _ = availability;
        ManualDraft saved;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            saved = await _state.MutateAsync(persisted =>
            {
                var draft = new ManualDraft(draftId, ctx.Principal.PrincipalId, content, "saved_local", DateTimeOffset.UtcNow);
                persisted.Drafts[Key(ctx.Principal.PrincipalId, draftId)] = draft;
                return draft;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("manual.local_saved", ctx, draftId, "saved_local", ct).ConfigureAwait(false);
        return new ManualActionDecision(true, "save-local", "saved_local", null, true, true, LocalControls,
            "Saved the local draft without requiring an optional model, account connection or network service.",
            saved, DateTimeOffset.UtcNow);
    }

    public async Task<ManualActionDecision> RecoverAsync(string draftId, ServiceAvailability availability,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        _ = availability;
        var draft = await InspectDraftAsync(draftId, ctx, ct).ConfigureAwait(false);
        if (draft is null)
        {
            throw V10Guard.NotFound("manual.draft_not_found", "F-INTEL", "The local draft does not exist.");
        }

        await AuditAsync("manual.local_recovered", ctx, draftId, "recovered", ct).ConfigureAwait(false);
        return new ManualActionDecision(true, "recover", "recovered", null, true, true, LocalControls,
            "Recovered the local draft; optional model, account and network services were not required.",
            draft, DateTimeOffset.UtcNow);
    }

    public async Task<ManualDraft?> InspectDraftAsync(string draftId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        return await _state.ReadAsync(persisted =>
            persisted.Drafts.TryGetValue(Key(ctx.Principal.PrincipalId, draftId), out var draft) ? draft : null, ct).ConfigureAwait(false);
    }

    private static ManualActionDecision UnavailableDependency(ManualActionRequest request, string message, RequestContext ctx)
    {
        _ = ctx;
        return new ManualActionDecision(false, request.Action, "unavailable", "draft", true, true, LocalControls,
            message, At: DateTimeOffset.UtcNow);
    }

    private static string Key(string principalId, string draftId) => principalId + "|" + draftId;

    private async Task AuditAsync(string action, RequestContext ctx, string draftId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(draftId, ctx.Principal.PrincipalId, "manual.draft"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ManualLocalStore
    {
        public Dictionary<string, ManualDraft> Drafts { get; set; } = new(StringComparer.Ordinal);
    }
}
