using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Application;

/// <summary>Persists resumable blockers while ensuring expensive work is not held open.</summary>
public sealed class RemediationCoordinator(
    IRemediationRepository repository,
    IProviderSecretStore secrets,
    IExecutionEventSink events,
    RemediationContinuationRegistry? continuations = null,
    TimeProvider? timeProvider = null) : IDisposable
{
    public const string ProviderConnectionSetupRequired =
        "Model provider credentials must be configured by the connection owner. Open Home > Models or Settings > Connections, then retry the original task after setup.";

    private readonly IModelProviderRegistry? _modelProviders;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly RemediationContinuationRegistry _continuations = continuations ?? new RemediationContinuationRegistry();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _waiters = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _requestLocks = new();
    private int _disposed;

    // Existing composition already registers the actual local identity registry. Keep the earlier
    // constructor/signature for existing direct callers; the registered service can supply this
    // longer overload without introducing a second provider catalogue or probing any provider.
    public RemediationCoordinator(IModelProviderRegistry modelProviders,
        IRemediationRepository repository, IProviderSecretStore secrets, IExecutionEventSink events,
        RemediationContinuationRegistry? continuations = null, TimeProvider? timeProvider = null)
        : this(repository, secrets, events, continuations, timeProvider)
    {
        _modelProviders = modelProviders ?? throw new ArgumentNullException(nameof(modelProviders));
    }

    /// <summary>
    /// Determines whether a declared secret target belongs to the actual model connection owner.
    /// A generic tool remediation has no authenticated provider/endpoint/revision setup intent.
    /// Look up the existing registry identity only; do not enumerate models or touch its vault.
    /// The view uses this same predicate to avoid offering an unavailable secret action. The
    /// coordinator repeats it against the actual stored request and exact effective field.
    /// </summary>
    public bool RequiresProviderConnectionSetup(RemediationRequest request, string secretName)
    {
        ArgumentNullException.ThrowIfNull(request);
        var storageName = request.SecretName ?? secretName;
        bool Targets(Func<string?, bool> matches) => matches(storageName)
            || request.SecretName is null && request.RequiredInputs?.Any(input =>
                input.Sensitivity == RemediationSensitivity.Secret && matches(input.Key)) == true;
        // Versioned credential slots are reserved across all platform owners, not just the Linux
        // vault that already implements immutable slot custody. Completion/retry is request-wide:
        // a different submitted field must not bypass another protected declared secret.
        if (Targets(name => name?.StartsWith("api-key.v1.", StringComparison.OrdinalIgnoreCase) == true))
            return true;

        // An implicit extension-scoped credential remains the declared extension's own field.
        // All explicit actual model provider namespaces (including case aliases) require the
        // connection owner rather than arbitrary generic credential repair.
        if (request.SecretProviderId is not { Length: > 0 } providerId)
            return false;
        if (_modelProviders is not null)
            return _modelProviders.Find(providerId) is not null;

        // Existing direct/compatibility constructors without the registered identity owner
        // cannot prove an explicit bare api-key target is not a model provider. Refuse that
        // reserved target only; do not alter scoped extension or existing connector/OAuth names.
        return Targets(name => string.Equals(name, "api-key", StringComparison.OrdinalIgnoreCase))
            && providerId.Length <= 80
            && providerId.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.');
    }

    private SemaphoreSlim RequestLock(Guid id) => _requestLocks.GetOrAdd(id, static _ => new(1, 1));

    public Task<RemediationRequest> RequestAsync(RemediationRequest request, CancellationToken cancellationToken) =>
        RequestAsync(request, null, cancellationToken);

    public Task<RemediationRequest> RequestAsync(
        RemediationRequest request,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>>? continuation,
        CancellationToken cancellationToken) => RequestAsync(request, continuation, null, cancellationToken);

    public async Task<RemediationRequest> RequestAsync(
        RemediationRequest request,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>>? continuation,
        Action? cancel,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        Validate(request);
        if (continuation is not null && !request.CanResume)
            throw new InvalidOperationException("A continuation requires CanResume=true.");
        var now = _time.GetUtcNow();
        var waiting = request with
        {
            State = RemediationState.Waiting,
            LastActivityAt = now,
            ExpiresAt = now + request.IdleTimeout,
            CredentialReference = null
        };
        if (continuation is not null) _continuations.Register(waiting.Id, continuation, cancel);
        try
        {
            await repository.UpsertAsync(waiting, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (continuation is not null) _continuations.Remove(waiting.Id);
            throw;
        }
        events.TryPublish(new ExecutionEvent(
            Guid.NewGuid(), waiting.ExecutionId, Guid.NewGuid(), waiting.ActionId, ExecutionOrigin.Haven,
            ExecutionActionType.UserActionRequired, ExecutionActionStatus.UserActionRequired,
            waiting.Title, null, waiting.Explanation, waiting.RequestingComponentId, now,
            RemediationId: waiting.Id));
        StartIdleWatch(waiting);
        return waiting;
    }

    public bool CanResume(Guid remediationId) => _continuations.Contains(remediationId);

    public async Task RecordInteractionAsync(Guid remediationId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var gate = RequestLock(remediationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
            if (request.State is not (RemediationState.Waiting or RemediationState.InProgress)) return;
            var now = _time.GetUtcNow();
            var maximum = request.CreatedAt + request.MaximumWait;
            var expires = now + request.IdleTimeout;
            if (expires > maximum) expires = maximum;
            var updated = request with { State = RemediationState.InProgress, LastActivityAt = now, ExpiresAt = expires };
            await repository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
            StartIdleWatch(updated);
        }
        finally { gate.Release(); }
    }

    public async Task<RemediationRequest> SaveSecretAndResolveAsync(
        Guid remediationId,
        string secretName,
        string secretValue,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
        // Even a previously completed registered provider request must not replay an unbound
        // credential continuation. Refuse the exact actual stored target before any vault read,
        // write, rollback, state change or resume. Generic extension/connector fields retain
        // their existing declared-field and completion behavior.
        if (RequiresProviderConnectionSetup(request, secretName))
            throw new UnauthorizedAccessException(ProviderConnectionSetupRequired);
        if (request.State == RemediationState.Completed)
        {
            if (CanResume(request.Id))
                await ResumeContinuationAsync(request, new RemediationResolution(CredentialReference: request.CredentialReference), cancellationToken).ConfigureAwait(false);
            return request;
        }
        EnsureResolvable(request);
        if (request.Type != RemediationType.SecretInput || request.Sensitivity != RemediationSensitivity.Secret)
            throw new InvalidOperationException("This remediation is not a host-owned secret request.");
        if (string.IsNullOrWhiteSpace(secretValue)) throw new ArgumentException("A secret value is required.", nameof(secretValue));
        if (!request.RequiredInputs.Any(input => input.Key.Equals(secretName, StringComparison.Ordinal)
                                                  && input.Sensitivity == RemediationSensitivity.Secret))
            throw new UnauthorizedAccessException("The requested secret field was not declared by this remediation.");
        var providerKey = request.SecretProviderId ?? $"extension:{request.RequestingComponentId}";
        var storageSecretName = request.SecretName ?? secretName;
        var previous = await secrets.GetAsync(providerKey, storageSecretName, cancellationToken).ConfigureAwait(false);
        await secrets.SetAsync(providerKey, storageSecretName, secretValue, cancellationToken).ConfigureAwait(false);
        var credentialReference = CreateCredentialReference(providerKey, storageSecretName);
        var now = _time.GetUtcNow();
        var completed = request with
        {
            State = RemediationState.Completed,
            LastActivityAt = now,
            ExpiresAt = null,
            CredentialReference = credentialReference
        };
        try { await repository.UpsertAsync(completed, cancellationToken).ConfigureAwait(false); }
        catch
        {
            if (previous is null) await secrets.DeleteAsync(providerKey, storageSecretName, CancellationToken.None).ConfigureAwait(false);
            else await secrets.SetAsync(providerKey, storageSecretName, previous, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        StopWaiter(remediationId);
        events.TryPublish(new ExecutionEvent(
            Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId, ExecutionOrigin.Haven,
            ExecutionActionType.AutomaticRepair, ExecutionActionStatus.Completed, "Credential configured",
            "The required credential was stored by 9to1's secure credential service.", null,
            request.RequestingComponentId, now, now, now, RecoveryOfActionId: request.ActionId,
            RemediationId: request.Id));
        await ResumeContinuationAsync(completed, new RemediationResolution(CredentialReference: credentialReference), cancellationToken).ConfigureAwait(false);
        return completed;
    }

    public Task<RemediationRequest> ApproveAndResolveAsync(Guid remediationId, CancellationToken cancellationToken) =>
        CompletePermissionAsync(remediationId, null, cancellationToken);

    /// <summary>Resolves a declared permission action without inventing a second approval store.
    /// The continuation receives the exact action so the conversation policy owner can apply
    /// conversation-scoped or always-allow semantics after the current action completes.</summary>
    public async Task<RemediationRequest> ResolveActionAsync(
        Guid remediationId, string action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
        if (request.Type is not (RemediationType.PermissionRequest or RemediationType.Confirmation) ||
            !request.AllowedActions.Any(candidate => candidate.Equals(action, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("This remediation does not expose the requested permission action.");
        if (action.Equals("Cancel", StringComparison.OrdinalIgnoreCase))
            return await CancelAsync(remediationId, cancellationToken).ConfigureAwait(false);
        return await CompletePermissionAsync(remediationId, action, cancellationToken, request).ConfigureAwait(false);
    }

    private const string ConversationApprovalPrefix = "conversation-approval:";

    private static bool IsConversationApprovalNamespace(RemediationRequest request) =>
        request.RequestingComponentId?.StartsWith(ConversationApprovalPrefix, StringComparison.Ordinal) == true;

    // Recognize the maintained conversation decision shape only to RESTRICT
    // this path. Metadata is not authority: its original live permit still
    // binds the exact call digest, policy revision, scope and cancellation.
    private static string ReadConversationApprovalAction(RemediationRequest request, string? requestedAction)
    {
        if (request.Type != RemediationType.PermissionRequest ||
            !Guid.TryParseExact(request.RequestingComponentId[ConversationApprovalPrefix.Length..], "N", out var conversationId) ||
            conversationId == Guid.Empty || request.Id == Guid.Empty || request.ExecutionId == Guid.Empty ||
            request.ActionId == Guid.Empty || request.RequestingComponentName != "Conversation approval" ||
            request.ProviderName is not null || request.RequiredInputs.Count != 0 ||
            request.Sensitivity != RemediationSensitivity.Normal || request.CanRetry || !request.CanResume ||
            !(request.AllowedActions.SequenceEqual(new[] { "Approve once", "Cancel" }, StringComparer.Ordinal) ||
              request.AllowedActions.SequenceEqual(new[] { "Approve once", "Allow for this conversation", "Always allow", "Cancel" },
                  StringComparer.Ordinal)))
            throw new InvalidOperationException("The original conversation approval request no longer matches its declared actions.");

        // The legacy ApproveAndResolve entry is an explicit one-action
        // decision, not a broader policy selection. Resolve its exact declared
        // label only on this maintained conversation request.
        var chosen = request.AllowedActions.SingleOrDefault(candidate =>
            candidate.Equals(requestedAction ?? "Approve once", StringComparison.OrdinalIgnoreCase));
        return chosen is "Approve once" or "Allow for this conversation" or "Always allow"
            ? chosen : throw new InvalidOperationException("This original conversation approval does not expose that positive action.");
    }

    private static bool SameConversationApprovalDefinition(RemediationRequest observed, RemediationRequest current) =>
        observed.Id == current.Id && observed.ExecutionId == current.ExecutionId && observed.ActionId == current.ActionId &&
        observed.Type == current.Type && observed.RequestingComponentId == current.RequestingComponentId &&
        observed.RequestingComponentName == current.RequestingComponentName && observed.Title == current.Title &&
        observed.Explanation == current.Explanation && observed.ProviderName == current.ProviderName &&
        observed.Sensitivity == current.Sensitivity && observed.CanRetry == current.CanRetry && observed.CanResume == current.CanResume &&
        observed.CreatedAt == current.CreatedAt && observed.IdleTimeout == current.IdleTimeout &&
        observed.MaximumWait == current.MaximumWait && observed.RequiredInputs.SequenceEqual(current.RequiredInputs) &&
        observed.AllowedActions.SequenceEqual(current.AllowedActions, StringComparer.Ordinal);

    private async Task<RemediationRequest> CompletePermissionAsync(
        Guid remediationId, string? action, CancellationToken cancellationToken,
        RemediationRequest? observed = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var gate = RequestLock(remediationId);
        RemediationRequest completed;
        bool newlyApproved;
        bool conversationApproval;
        string? selectedAction;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
            conversationApproval = IsConversationApprovalNamespace(request);
            if (conversationApproval || observed is not null && IsConversationApprovalNamespace(observed))
            {
                if (!conversationApproval || request.Id != remediationId || observed is not null &&
                    !SameConversationApprovalDefinition(observed, request))
                    throw new InvalidOperationException("The original conversation permission request changed. Review its current actions.");
                selectedAction = ReadConversationApprovalAction(request, action);
            }
            else
            {
                // Preserve the earlier generic permission-owner semantics.
                selectedAction = action?.Equals("Approve once", StringComparison.OrdinalIgnoreCase) == true ? null : action;
            }

            if (request.State == RemediationState.Completed)
            {
                if (conversationApproval)
                {
                    // A committed explicit decision cannot be re-selected,
                    // including in the interval before the first caller enters
                    // its continuation. Old generic duplicate observation is
                    // metadata only. Never replay with another scope.
                    if (action is not null)
                        throw new InvalidOperationException("This conversation approval was already decided. Review the original action.");
                    return request;
                }
                completed = request;
                newlyApproved = false;
            }
            else
            {
                newlyApproved = true;
                EnsureResolvable(request);
                if (request.Type is not (RemediationType.PermissionRequest or RemediationType.Confirmation))
                    throw new InvalidOperationException("This remediation does not support permission approval.");
                if (conversationApproval && !_continuations.Contains(request.Id))
                    throw new InvalidOperationException("The original conversation action is no longer waiting. No approval was recorded; retry the original action when ready.");
                var now = _time.GetUtcNow();
                completed = request with { State = RemediationState.Completed, LastActivityAt = now, ExpiresAt = null };
                await repository.UpsertAsync(completed, cancellationToken).ConfigureAwait(false);
                StopWaiter(remediationId);
                var once = selectedAction is null or "Approve once";
                events.TryPublish(new ExecutionEvent(
                    Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId, ExecutionOrigin.Haven,
                    ExecutionActionType.UserActionRequired, ExecutionActionStatus.Completed,
                    once ? "Action approved once" : "Permission action recorded",
                    once
                        ? "The user approved only this blocked action; global permissions were not changed."
                        : $"The user chose '{selectedAction}' for this permission request.", null,
                    request.RequestingComponentId, now, now, now, RecoveryOfActionId: request.ActionId, RemediationId: request.Id));
            }
        }
        finally { gate.Release(); }
        // Approval has linearized against cancellation. Do not retain the request lock
        // while the original action reports completion or calls another owner.
        if (conversationApproval)
        {
            // Only the first committed decision reached here. Pass the exact
            // declared label, not null (a source-specific Ask accepts once
            // only). A caller cancellation may reinsert the registry entry;
            // retire that same unique request rather than replay a decision
            // whose original work or completion may already have started.
            try
            {
                await ResumeContinuationAsync(completed,
                    new RemediationResolution(Approved: true, Action: selectedAction), cancellationToken).ConfigureAwait(false);
            }
            finally { _continuations.Remove(completed.Id); }
        }
        else if (newlyApproved || CanResume(completed.Id))
            await ResumeContinuationAsync(completed, new RemediationResolution(Approved: true, Action: selectedAction), cancellationToken).ConfigureAwait(false);
        return completed;
    }

    public static bool CanCancel(RemediationRequest request) =>
        request.Type is RemediationType.PermissionRequest or RemediationType.Confirmation &&
        request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended &&
        request.AllowedActions.Any(action => action.Equals("Cancel", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The blocked connection-setup card cannot save or resume a provider credential. Its
    /// explicitly declared cancellation is still meaningful. This is not generic SecretInput
    /// cancellation or a permission approval: reclassify the same actual stored target.
    /// </summary>
    public bool CanCancelProviderConnectionSetup(RemediationRequest request) =>
        request.Type == RemediationType.SecretInput
        && (request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended)
        && request.AllowedActions.Any(action => action.Equals("Cancel", StringComparison.OrdinalIgnoreCase))
        && RequiresProviderConnectionSetup(request,
            request.RequiredInputs.FirstOrDefault(input => input.Sensitivity == RemediationSensitivity.Secret)?.Key ?? string.Empty);

    public async Task<RemediationRequest> CancelAsync(Guid remediationId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var gate = RequestLock(remediationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
            if (request.State == RemediationState.Cancelled)
            {
                _continuations.TryCancel(request.Id);
                return request;
            }
            if (!CanCancel(request) && !CanCancelProviderConnectionSetup(request))
                throw new InvalidOperationException("This pending remediation does not expose cancellation.");
            var now = _time.GetUtcNow();
            var cancelled = request with { State = RemediationState.Cancelled, LastActivityAt = now, ExpiresAt = null };
            await repository.UpsertAsync(cancelled, cancellationToken).ConfigureAwait(false);
            StopWaiter(remediationId);
            // Only after durable cancellation retire the exact original. A generic resume
            // callback is never invoked with a negative approval decision.
            _continuations.TryCancel(request.Id);
            events.TryPublish(new ExecutionEvent(
                Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId, ExecutionOrigin.Haven,
                ExecutionActionType.UserActionRequired, ExecutionActionStatus.Cancelled, "Pending action cancelled",
                "The user cancelled this approval request. The tool was not approved or replayed.", null,
                request.RequestingComponentId, now, now, now, RecoveryOfActionId: request.ActionId, RemediationId: request.Id));
            return cancelled;
        }
        finally { gate.Release(); }
    }

    public async Task<RemediationRequest> RetryResolvedAsync(Guid remediationId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
        if (!request.CanRetry || !request.CanResume)
            throw new InvalidOperationException("This remediation does not expose a resumable retry.");
        if (request.Type is RemediationType.PermissionRequest or RemediationType.Confirmation)
            throw new InvalidOperationException("Permission remediations require explicit one-action approval.");
        if (request.Type == RemediationType.SecretInput)
            throw new InvalidOperationException("Secret remediations must save the declared secret before retrying.");
        if (request.State != RemediationState.Completed) EnsureResolvable(request);
        var now = _time.GetUtcNow();
        var completed = request.State == RemediationState.Completed
            ? request
            : request with { State = RemediationState.Completed, LastActivityAt = now, ExpiresAt = null };
        if (request.State != RemediationState.Completed)
        {
            await repository.UpsertAsync(completed, cancellationToken).ConfigureAwait(false);
            StopWaiter(remediationId);
        }
        await ResumeContinuationAsync(completed, new RemediationResolution(), cancellationToken).ConfigureAwait(false);
        return completed;
    }

    private async Task ResumeContinuationAsync(RemediationRequest request, RemediationResolution resolution, CancellationToken cancellationToken)
    {
        if (!request.CanResume) return;
        var result = await _continuations.TryResumeAsync(request.Id, resolution, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (result is null)
        {
            events.TryPublish(new ExecutionEvent(
                Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId, ExecutionOrigin.Haven,
                ExecutionActionType.Warning, ExecutionActionStatus.Suspended, "Automatic resume unavailable", null,
                "The blocker was resolved, but the original in-memory action is no longer available. Retry it from the task.",
                request.RequestingComponentId, now, RecoveryOfActionId: request.ActionId, RemediationId: request.Id));
            return;
        }
        var status = result.Succeeded ? ExecutionActionStatus.Completed : ExecutionActionStatus.Failed;
        var failure = result.Succeeded ? null : new ExecutionFailure(
            "REMEDIATION_RETRY_FAILED", "Retry failed", result.SafeError ?? result.SafeSummary, AffectedComponent: request.RequestingComponentId);
        events.TryPublish(new ExecutionEvent(
            Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId, ExecutionOrigin.Haven,
            ExecutionActionType.AutomaticRepair, status, result.Succeeded ? "Blocked action resumed" : "Retry failed",
            result.SafeSummary, result.SafeError, request.RequestingComponentId, now, now, now,
            RecoveryOfActionId: request.ActionId, RemediationId: request.Id, Failure: failure));
    }

    private static void EnsureResolvable(RemediationRequest request)
    {
        if (request.State is not (RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended))
            throw new InvalidOperationException($"Remediation in state {request.State} cannot be resolved.");
    }

    private void StartIdleWatch(RemediationRequest request)
    {
        StopWaiter(request.Id);
        var waiter = new CancellationTokenSource();
        _waiters[request.Id] = waiter;
        _ = WatchIdleAsync(request.Id, request.ExpiresAt ?? _time.GetUtcNow() + request.IdleTimeout, waiter);
    }

    private async Task WatchIdleAsync(Guid remediationId, DateTimeOffset expiresAt, CancellationTokenSource waiter)
    {
        var cancellationToken = waiter.Token;
        try
        {
            var delay = expiresAt - _time.GetUtcNow();
            if (delay > TimeSpan.Zero) await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            var gate = RequestLock(remediationId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = await repository.GetAsync(remediationId, cancellationToken).ConfigureAwait(false);
                if (current is null || current.State is not (RemediationState.Waiting or RemediationState.InProgress) || current.ExpiresAt > _time.GetUtcNow()) return;
                var suspended = current with { State = RemediationState.Suspended, LastActivityAt = _time.GetUtcNow() };
                await repository.UpsertAsync(suspended, cancellationToken).ConfigureAwait(false);
                events.TryPublish(new ExecutionEvent(
                    Guid.NewGuid(), current.ExecutionId, Guid.NewGuid(), current.ActionId, ExecutionOrigin.Haven,
                    ExecutionActionType.Warning, ExecutionActionStatus.Suspended, "Waiting timed out", null,
                    $"9to1 stopped waiting after {(int)current.IdleTimeout.TotalSeconds} seconds. Resolve and resume later.",
                    current.RequestingComponentId, _time.GetUtcNow(), RemediationId: current.Id));
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            ((ICollection<KeyValuePair<Guid, CancellationTokenSource>>)_waiters)
                .Remove(new KeyValuePair<Guid, CancellationTokenSource>(remediationId, waiter));
            waiter.Dispose();
        }
    }

    private async Task<RemediationRequest> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await repository.GetAsync(id, cancellationToken).ConfigureAwait(false)
        ?? throw new KeyNotFoundException("Remediation was not found.");

    private void StopWaiter(Guid id)
    {
        if (!_waiters.TryRemove(id, out var waiter)) return;
        waiter.Cancel();
        waiter.Dispose();
    }

    private static void Validate(RemediationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.IdleTimeout < TimeSpan.FromSeconds(30) || request.IdleTimeout > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(request), "Interactive idle timeout must be between 30 and 60 seconds.");
        if (request.MaximumWait < request.IdleTimeout || request.MaximumWait > RecoveryPolicyDefaults.MaximumInteractiveWait)
            throw new ArgumentOutOfRangeException(nameof(request), "Maximum wait must be bounded and at least the idle timeout.");
        if (request.Sensitivity == RemediationSensitivity.Secret && request.Type != RemediationType.SecretInput)
            throw new InvalidOperationException("Secret remediation must use the host-owned secret input type.");
    }

    private static string CreateCredentialReference(string providerKey, string secretName)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(providerKey + "\n" + secretName));
        return "credential-ref:" + Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        foreach (var id in _waiters.Keys.ToArray()) StopWaiter(id);
    }
}
