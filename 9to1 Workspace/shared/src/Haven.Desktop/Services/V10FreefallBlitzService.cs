using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the pinned Freefall donor grammar bridge and
/// canonical Blitz computer-use sessions. Donor identity, translation, review
/// requirements, unsupported refusal, Guardian permission, receipts and session
/// state are owned by rt.FreefallBlitz/rt.Blitz.</summary>
internal sealed class V10FreefallBlitzService
{
    private readonly V10FoundationService _foundation;

    public V10FreefallBlitzService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<BlitzSessionHandle> OpenNoRecordingSessionAsync(string threadId, string targetId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.OpenAsync(threadId, "user:local-owner",
            new ComputerTarget(targetId, "desktop", "device-synthetic-1", "acct-synthetic-1", null, "rev-1"),
            new SessionPolicy("policy-no-recording", ["observe", "act"], AllowRecording: false, AllowFallback: false),
            "synthetic-model", ["screenshot"], ["screenshot"], "native", null, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task SetDenyLayerAsync(bool deny, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        await runtime.Permissions.SetPolicyLayersAsync(deny
            ? [new PolicyLayer("synthetic-deny", [], Deny: true)]
            : [], runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<(string ApprovalId, string ParametersHash, string State)> CreateSyntheticApprovalAsync(
        string command, string revision, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var translation = await runtime.FreefallBlitz.TranslateAsync(command, revision, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        var target = new ResourceRef("target-synthetic-1", "F-INTEL", "blitz.target", revision);
        var request = await runtime.Permissions.RequestApprovalAsync(new ApprovalInput(
            runtime.OwnerContext.Principal, "blitz.action", V10Contract.Version, [target], [revision],
            runtime.OwnerContext.Scope, "Synthetic Blitz " + translation.Kind + " for " + command,
            translation.RequiresReview ? ApprovalRisk.High : ApprovalRisk.Medium, translation.PayloadDigest,
            DateTimeOffset.UtcNow.AddMinutes(5), SingleUse: true), runtime.OwnerContext, token).ConfigureAwait(false);
        var decided = await runtime.Permissions.DecideApprovalAsync(request.ApprovalId, true, null,
            runtime.OwnerContext, token).ConfigureAwait(false);
        return (decided.ApprovalId, translation.PayloadDigest, decided.State.ToString());
    }

    public async Task<(string ThreadId, string Title)> CreateSyntheticThreadAsync(string title,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var thread = await runtime.Threads.CreateThreadAsync(new CreateThreadRequest(title, ThreadMode.Pal, Storage: "local"),
            runtime.OwnerContext, token).ConfigureAwait(false);
        return (thread.ThreadId, thread.Title);
    }

    public async Task<FreefallDonorIdentity> DonorAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return runtime.FreefallBlitz.Donor;
    }

    public async Task<FreefallBlitzTranslation> TranslateAsync(string commandLine, string expectedRevision,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.FreefallBlitz.TranslateAsync(commandLine, expectedRevision, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<ActionAck> ExecuteAsync(string sessionId, string commandLine, string? approvalRef,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.FreefallBlitz.ExecuteAsync(sessionId, commandLine, approvalRef, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<BlitzSessionHandle> OpenAsync(string threadId, string participantId, ComputerTarget target,
        SessionPolicy policy, string effectiveModelId, IReadOnlyList<string> requestedRepresentations,
        IReadOnlyList<string> admittedRepresentations, string? fallbackStatus, string? fallbackReason,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.OpenAsync(threadId, participantId, target, policy, effectiveModelId,
            requestedRepresentations, admittedRepresentations, fallbackStatus, fallbackReason, runtime.OwnerContext,
            token).ConfigureAwait(false);
    }

    public async Task<ObservationFrame> ObserveAsync(string sessionId, ObservationRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.ObserveAsync(sessionId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ActionAck> ActAsync(string sessionId, TypedAction action, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.ActAsync(sessionId, action, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ActionAck> InterruptAsync(string sessionId, string reason, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.InterruptAsync(sessionId, reason, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<BlitzSessionHandle> TakeoverAsync(string sessionId, string participantId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.TakeoverAsync(sessionId, participantId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<BlitzSessionHandle> CloseSessionAsync(string sessionId, string mode,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.CloseAsync(sessionId, mode, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<BlitzSessionHandle> SetRecordingAsync(string sessionId, bool enabled, string classification,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.SetRecordingAsync(sessionId, enabled, classification, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<BlitzSessionHandle> InspectSessionAsync(string sessionId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Blitz.InspectAsync(sessionId, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
