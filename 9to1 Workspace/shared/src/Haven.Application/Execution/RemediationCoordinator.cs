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
    private readonly ConcurrentDictionary<Guid, ChatApprovalWait> _chatWaits = new();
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
        ArgumentNullException.ThrowIfNull(request);
        RefuseGenericUserChoice(request);
        if (IsExtendedChatWait(request) || _chatWaits.ContainsKey(request.Id))
            throw new InvalidOperationException("An interactive approval requires its original Chat turn.");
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

    public bool CanResume(Guid remediationId) => _continuations.Contains(remediationId) &&
        (!_chatWaits.TryGetValue(remediationId, out var wait) || wait.Live);

    private static bool IsUserChoice(RemediationRequest request) =>
        request.Type == RemediationType.UserChoice || request.UserChoiceOrigin is not null;

    private static void RefuseGenericUserChoice(RemediationRequest request)
    {
        if (IsUserChoice(request))
            throw new InvalidOperationException("This conversation question requires its exact live original Chat. A saved question cannot be resumed.");
    }

    /// <summary>Internal prerequisite only; this change has no producer. Future ordinary
    /// Chat must join the actual operation and validate its original input, authenticated
    /// Space actor/policy, provider call and Ready native presentation in validateOriginalOwner.
    /// The input receipt and non-content metadata alone are not authority.</summary>
    internal async Task<OriginalUserChoiceIssueOutcome> RequestUserChoiceAsync(PersistedChatInputReceipt input,
        IConversationPendingInput originalBranch, Guid executionId, Guid actionId, Guid assistantMessageId,
        IQuestionTurnOwner originalOwner, string providerCallId, OriginalUserChoiceDefinition definition,
        Func<IConversationPendingInput, PersistedChatInputReceipt, CancellationToken, Task<OriginalUserChoiceAdmission>> validateOriginalOwner,
        CancellationToken originalCancellation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(originalBranch);
        ArgumentNullException.ThrowIfNull(originalOwner);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(validateOriginalOwner);
        if (input.Conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat,
                IsTemporary: false, IsArchived: false, ContainerId: null, LessonId: null } conversation ||
            conversation.SpaceId != SpaceRegistry.ChatSpaceId || conversation.Id == Guid.Empty ||
            input.BranchId == Guid.Empty || input.TurnId == Guid.Empty ||
            input.Message is not { Role: MessageRole.User } message || message.ConversationId != conversation.Id ||
            message.Id == Guid.Empty || assistantMessageId == Guid.Empty || assistantMessageId == message.Id ||
            executionId == Guid.Empty || actionId == Guid.Empty || !originalOwner.OwnsOriginalQuestionToken(originalCancellation) ||
            string.IsNullOrWhiteSpace(providerCallId) || providerCallId.Length > 512 ||
            providerCallId != providerCallId.Trim() || providerCallId.Any(char.IsControl))
            throw new InvalidOperationException("An exact live saved built-in Chat input and provider question call are required.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(originalCancellation, cancellationToken);
        var token = linked.Token;
        if (token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
            return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
        var id = Guid.NewGuid();
        var gate = RequestLock(id);
        if (!await TryEnterOriginalQuestionGateAsync(gate, token).ConfigureAwait(false))
            return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
        OriginalUserChoice? original = null;
        var registered = false;
        try
        {
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
                return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
            if (await repository.GetAsync(id, token).ConfigureAwait(false) is not null)
                throw new InvalidOperationException("The original question identity is already occupied.");
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1
                || await validateOriginalOwner(originalBranch, input, token).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current
                || token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
                return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
            // The user cannot extend a participant's remaining time by
            // editing the answer. Include time spent publishing the card.
            var issuedTimestamp = _time.GetTimestamp();
            var now = _time.GetUtcNow();
            var idle = RecoveryPolicyDefaults.InitialUserInteractionTimeout;
            var maximum = RecoveryPolicyDefaults.MaximumInteractiveWait;
            var remaining = originalOwner.RemainingQuestionTime(maximum);
            if (remaining <= TimeSpan.Zero) return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
            var request = new RemediationRequest(id, executionId, actionId, RemediationType.UserChoice,
                "Answer requested", "The original Chat turn needs clarification. Answer in its live Chat card. Do not enter secrets.",
                "conversation-user-choice", "Conversation question", null, [], [], RemediationSensitivity.Normal,
                false, true, idle, maximum, RemediationState.Waiting, now, now, now + remaining)
            {
                UserChoiceOrigin = new(SpaceRegistry.ChatSpaceId, conversation.Id, input.BranchId, input.TurnId,
                    message.Id, assistantMessageId)
            };
            Validate(request);
            original = new(this, request, originalOwner, input, originalBranch, providerCallId, definition,
                validateOriginalOwner, originalCancellation) { IssuedTimestamp = issuedTimestamp };
            _continuations.RegisterUserChoice(original);
            registered = true;
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
            {
                RetireUserChoice(original, OriginalUserChoiceDisposition.Withdrawn);
                return OriginalUserChoiceIssueOutcome.RefusedBeforeCommit();
            }
            await repository.UpsertAsync(request, token).ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) == 1 || !_continuations.ContainsUserChoice(original))
                throw new InvalidOperationException("The original question owner ended before publication.");
            // An acknowledged row can outlive its source. Return the exact receipt even
            // on late caller cancellation so the original can join/withdraw it.
            events.TryPublish(new ExecutionEvent(Guid.NewGuid(), request.ExecutionId, Guid.NewGuid(), request.ActionId,
                ExecutionOrigin.Haven, ExecutionActionType.UserActionRequired, ExecutionActionStatus.UserActionRequired,
                request.Title, null, request.Explanation, request.RequestingComponentId, now, RemediationId: request.Id));
            StartIdleWatch(request, original);
            return OriginalUserChoiceIssueOutcome.Acknowledged(original);
        }
        catch
        {
            if (registered && original is not null)
            {
                RetireUserChoice(original, OriginalUserChoiceDisposition.Unavailable);
                StopWaiter(id);
            }
            // No retry on ambiguous storage outcome and no answer is delivered.
            throw;
        }
        finally { gate.Release(); }
    }

    private void DemandUserChoiceIdentity(OriginalUserChoice original, object originalOwner,
        IConversationPendingInput originalBranch)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!ReferenceEquals(original.Issuer, this) || !ReferenceEquals(original.OriginalOwner, originalOwner) ||
            !ReferenceEquals(original.OriginalBranch, originalBranch))
            throw new InvalidOperationException("The original conversation question does not belong to this source.");
    }

    private static bool SameWaitingUserChoice(OriginalUserChoice original, RemediationRequest? request)
    {
        var expected = original.Request;
        return request is not null && request.Id == expected.Id && request.ExecutionId == expected.ExecutionId &&
            request.ActionId == expected.ActionId && request.Type == RemediationType.UserChoice &&
            request.UserChoiceOrigin == expected.UserChoiceOrigin && request.UserChoiceOrigin is not null &&
            request.Title == expected.Title && request.Explanation == expected.Explanation &&
            request.RequestingComponentId == expected.RequestingComponentId &&
            request.RequestingComponentName == expected.RequestingComponentName && request.ProviderName is null &&
            request.RequiredInputs?.Count == 0 && request.AllowedActions?.Count == 0 &&
            request.Sensitivity == RemediationSensitivity.Normal && !request.CanRetry && request.CanResume &&
            request.State == RemediationState.Waiting && request.CreatedAt == expected.CreatedAt &&
            request.LastActivityAt == expected.LastActivityAt && request.ExpiresAt == expected.ExpiresAt &&
            request.IdleTimeout == expected.IdleTimeout && request.MaximumWait == expected.MaximumWait &&
            request.CredentialReference is null && request.SecretProviderId is null && request.SecretName is null;
    }

    // Only cancellation of this actual semaphore wait with this exact token is a
    // known no-write refusal. No repository or callback exception is reclassified.
    private static async Task<bool> TryEnterOriginalQuestionGateAsync(SemaphoreSlim gate, CancellationToken token)
    {
        var actual = gate.WaitAsync(token);
        try { await actual.ConfigureAwait(false); return true; }
        catch (OperationCanceledException cause) when (actual.IsCanceled && token.IsCancellationRequested && cause.CancellationToken == token)
        { return false; }
    }

    private bool IsLiveUserChoice(OriginalUserChoice original, CancellationToken token) =>
        !token.IsCancellationRequested && !original.OriginalCancellation.IsCancellationRequested &&
        Volatile.Read(ref _disposed) != 1 && _continuations.ContainsUserChoice(original) &&
        original.RemainingAnswerTime(_time) > TimeSpan.Zero;

    private void RetireUserChoice(OriginalUserChoice original, OriginalUserChoiceDisposition disposition)
    {
        if (_continuations.TryTakeUserChoice(original))
            original.TrySettle(OriginalUserChoiceSettlement.WithoutAnswer(disposition));
    }

    /// <summary>Only the first durable answer can reach this exact original waiter.
    /// No generic permission resolution, provider output, replay or Applied claim.</summary>
    internal async Task<OriginalUserChoiceDecisionOutcome> AnswerUserChoiceAsync(OriginalUserChoice original,
        object originalOwner, IConversationPendingInput originalBranch, OriginalUserChoiceAnswer answer,
        CancellationToken cancellationToken)
    {
        DemandUserChoiceIdentity(original, originalOwner, originalBranch);
        original.Definition.Validate(answer);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.OriginalCancellation, cancellationToken);
        var token = linked.Token;
        var gate = RequestLock(original.Request.Id);
        RemediationRequest received;
        var writing = false;
        var claimed = false;
        if (!await TryEnterOriginalQuestionGateAsync(gate, token).ConfigureAwait(false))
            return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
        try
        {
            if (!IsLiveUserChoice(original, token)) return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            if (!SameWaitingUserChoice(original, await repository.GetAsync(original.Request.Id, token).ConfigureAwait(false)))
            {
                RetireUserChoice(original, OriginalUserChoiceDisposition.Unavailable);
                StopWaiter(original.Request.Id);
                return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            }
            if (!IsLiveUserChoice(original, token) ||
                await original.ValidateOriginalAsync(token).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current ||
                !IsLiveUserChoice(original, token)) return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            if (!SameWaitingUserChoice(original, await repository.GetAsync(original.Request.Id, token).ConfigureAwait(false)))
            {
                RetireUserChoice(original, OriginalUserChoiceDisposition.Unavailable);
                StopWaiter(original.Request.Id);
                return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            }
            if (!IsLiveUserChoice(original, token)) return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            var now = _time.GetUtcNow();
            received = original.Request with { State = RemediationState.Completed, LastActivityAt = now, ExpiresAt = null };
            writing = true;
            await repository.UpsertAsync(received, token).ConfigureAwait(false);
            // Only this first acknowledged decision can claim the exact living waiter.
            claimed = _continuations.TryTakeUserChoice(original);
            if (!claimed)
                throw new InvalidOperationException("The answer was received but the original is no longer available.");
            StopWaiter(received.Id);
        }
        catch
        {
            if (writing)
            {
                // A failed/ambiguous write or owner withdrawal never becomes replay.
                if (claimed)
                    original.TrySettle(OriginalUserChoiceSettlement.WithoutAnswer(OriginalUserChoiceDisposition.Unavailable));
                else
                    RetireUserChoice(original, OriginalUserChoiceDisposition.Unavailable);
                StopWaiter(original.Request.Id);
            }
            throw;
        }
        finally { gate.Release(); }

        // Card/action cancellation after durable receipt never replays the answer.
        // The original still owns all follow-up admission and must recheck itself.
        if (original.OriginalCancellation.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
        {
            original.TrySettle(OriginalUserChoiceSettlement.WithoutAnswer(OriginalUserChoiceDisposition.Withdrawn));
            throw new InvalidOperationException("The answer was received but the original turn ended. No follow-up was confirmed.");
        }
        if (!original.TrySettle(OriginalUserChoiceSettlement.Received(answer)))
            throw new InvalidOperationException("The answer was received but the original is no longer available.");
        events.TryPublish(new ExecutionEvent(Guid.NewGuid(), received.ExecutionId, Guid.NewGuid(), received.ActionId,
            ExecutionOrigin.Haven, ExecutionActionType.UserActionRequired, ExecutionActionStatus.Completed,
            "Answer received", "The user answered the original question. Provider consumption is not yet confirmed.",
            null, received.RequestingComponentId, received.LastActivityAt, RemediationId: received.Id));
        return OriginalUserChoiceDecisionOutcome.Acknowledged(received);
    }

    internal Task<OriginalUserChoiceDecisionOutcome> CancelUserChoiceAsync(OriginalUserChoice original, object originalOwner,
        IConversationPendingInput originalBranch, CancellationToken token) =>
        CloseUserChoiceAsync(original, originalOwner, originalBranch, userCancelled: true, token);

    // The actual source joins this cleanup even after its work token ends. The
    // independent cleanup token cannot supply an answer or call a provider.
    internal Task WithdrawUserChoiceAsync(OriginalUserChoice original, object originalOwner,
        IConversationPendingInput originalBranch, CancellationToken token) =>
        CloseUserChoiceAsync(original, originalOwner, originalBranch, userCancelled: false, token);

    private async Task<OriginalUserChoiceDecisionOutcome> CloseUserChoiceAsync(OriginalUserChoice original, object originalOwner,
        IConversationPendingInput originalBranch, bool userCancelled, CancellationToken cancellationToken)
    {
        DemandUserChoiceIdentity(original, originalOwner, originalBranch);
        var gate = RequestLock(original.Request.Id);
        using var linked = userCancelled
            ? CancellationTokenSource.CreateLinkedTokenSource(original.OriginalCancellation, cancellationToken) : null;
        var token = linked?.Token ?? cancellationToken;
        if (userCancelled)
        {
            if (!await TryEnterOriginalQuestionGateAsync(gate, token).ConfigureAwait(false))
                return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
        }
        else await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_continuations.ContainsUserChoice(original))
                return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit(); // Never rewrite acknowledged answer on cleanup.

            // A stale caller cannot cancel another original's request. Source withdrawal
            // itself needs no affirmative authority or live actor validation.
            if (userCancelled)
            {
                // A failed or withdrawn UI admission is not itself a cancellation.
                if (!IsLiveUserChoice(original, token) ||
                    await original.ValidateOriginalAsync(token).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current ||
                    !IsLiveUserChoice(original, token)) return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
            }
            var disposition = OriginalUserChoiceDisposition.Unavailable;
            var closing = !userCancelled;
            try
            {
                if (!SameWaitingUserChoice(original, await repository.GetAsync(original.Request.Id, token).ConfigureAwait(false)))
                {
                    closing = true; // The actual persisted request is gone or changed.
                    return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
                }
                if (userCancelled && !IsLiveUserChoice(original, token))
                    return OriginalUserChoiceDecisionOutcome.RefusedBeforeCommit();
                var now = _time.GetUtcNow();
                closing = true;
                var cancelled = original.Request with { State = RemediationState.Cancelled, LastActivityAt = now, ExpiresAt = null };
                await repository.UpsertAsync(cancelled, token).ConfigureAwait(false);
                disposition = userCancelled ? OriginalUserChoiceDisposition.Cancelled : OriginalUserChoiceDisposition.Withdrawn;
                events.TryPublish(new ExecutionEvent(Guid.NewGuid(), cancelled.ExecutionId, Guid.NewGuid(), cancelled.ActionId,
                    ExecutionOrigin.Haven, ExecutionActionType.UserActionRequired, ExecutionActionStatus.Cancelled,
                    "Question closed without an answer", null, "No answer was submitted to the original turn.",
                    cancelled.RequestingComponentId, now, RemediationId: cancelled.Id));
                return OriginalUserChoiceDecisionOutcome.Acknowledged(cancelled);
            }
            finally
            {
                // No-answer settlement retires even an ambiguous storage completion;
                // the original may not subsequently accept or replay a positive answer.
                if (closing)
                {
                    RetireUserChoice(original, disposition);
                    StopWaiter(original.Request.Id);
                }
            }
        }
        finally { gate.Release(); }
    }

    public async Task RecordInteractionAsync(Guid remediationId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var gate = RequestLock(remediationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
            RefuseGenericUserChoice(request);
            // Hovering or viewing an approval cannot renew its fixed deadline.
            if (IsExtendedChatWait(request) || _chatWaits.ContainsKey(remediationId)) return;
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
        RefuseGenericUserChoice(request);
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
        RefuseGenericUserChoice(request);
        if (request.Type is not (RemediationType.PermissionRequest or RemediationType.Confirmation) ||
            !request.AllowedActions.Any(candidate => candidate.Equals(action, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("This remediation does not expose the requested permission action.");
        if (action.Equals("Cancel", StringComparison.OrdinalIgnoreCase) || IsConversationApprovalNamespace(request) && action == "Deny")
            return await CancelAsync(remediationId, cancellationToken).ConfigureAwait(false);
        return await CompletePermissionAsync(remediationId, action, cancellationToken, request).ConfigureAwait(false);
    }

    private const string ConversationApprovalPrefix = "conversation-approval:";

    // The original producer awaits its own deadline. The saved row is neither
    // a resumable lease after restart nor authority to publish an answer.
    private static bool IsExtendedChatWait(RemediationRequest request) =>
        IsConversationApprovalNamespace(request) && request.MaximumWait > request.IdleTimeout;

    private sealed class ChatApprovalWait(RemediationRequest request, TimeProvider clock,
        ConversationToolApproval permit, Func<CancellationToken, Task> validate, CancellationToken lifetime)
    {
        internal RemediationResolution? Decision { get; set; }
        internal RemediationRequest? CommitAttempt { get; set; }
        internal CancellationToken Lifetime => lifetime;
        internal bool Live => !lifetime.IsCancellationRequested && !permit.Approved.IsCompleted &&
            request.ExpiresAt > clock.GetUtcNow();

        internal bool Matches(RemediationRequest current) =>
            SameConversationApprovalDefinition(request, current) &&
            current is { CredentialReference: null, SecretName: null, SecretProviderId: null, UserChoiceOrigin: null };

        internal void Withdraw()
        {
            if (!permit.Approved.IsCompleted) permit.Refuse("The original Chat approval is no longer available.");
        }

        internal async Task CheckAsync(RemediationRequest current, CancellationToken token)
        {
            try
            {
                if (!Live || current.State != RemediationState.Waiting || current.ExpiresAt != request.ExpiresAt ||
                    current.LastActivityAt != request.LastActivityAt || !Matches(current))
                    throw new InvalidOperationException("The original Chat approval changed or expired.");
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
                await validate(linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                if (!Live) throw new InvalidOperationException("The original Chat is no longer waiting.");
            }
            catch
            {
                Withdraw();
                throw;
            }
        }
    }

    internal async Task WaitForOriginalChatApprovalAsync(RemediationRequest request,
        RemediationContinuationRegistry registry, ConversationToolApproval permit, OriginalChatApprovalSource source,
        Func<CancellationToken, Task> validate,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> resume, Action cancel)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (!ReferenceEquals(registry, _continuations) || permit.RequestId != request.Id ||
            request.RequestingComponentId != ConversationApprovalPrefix + permit.Snapshot.ConversationId.ToString("N"))
            throw new InvalidOperationException("This approval does not belong to the original Chat.");
        _ = ReadConversationApprovalAction(request, "Approve once");
        var id = request.Id;
        var gate = RequestLock(id);
        var maximum = RecoveryPolicyDefaults.MaximumInteractiveWait;
        var now = _time.GetUtcNow();
        // The monotonic timer also bounds a backwards wall-clock change. It
        // ends the wait only, never an already admitted tool's own lifetime.
        var remaining = source.RemainingApprovalTime(maximum);
        if (remaining <= TimeSpan.Zero)
        {
            permit.Refuse("The assistant's time limit was reached. The tool did not run.");
            return;
        }
        var expires = now + remaining;
        using var deadline = new CancellationTokenSource(remaining, _time);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(permit.Token, deadline.Token);
        var waiting = request with
        {
            CreatedAt = now, LastActivityAt = now, MaximumWait = maximum, ExpiresAt = expires,
            Explanation = request.Explanation + (remaining < maximum
                ? $" Respond by {expires.ToLocalTime():HH:mm:ss} before the assistant's time runs out."
                : $" You have up to {maximum.TotalMinutes:0} minutes to respond."),
            AllowedActions = Array.AsReadOnly(request.AllowedActions.ToArray())
        };
        Validate(waiting);
        var hold = new ChatApprovalWait(waiting, _time, permit, validate, lifetime.Token);
        var registered = false;
        try
        {
            await gate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                if (await repository.GetAsync(id, lifetime.Token).ConfigureAwait(false) is not null)
                    throw new InvalidOperationException("The original Chat approval identity is already occupied.");
                await hold.CheckAsync(waiting, lifetime.Token).ConfigureAwait(false);
                _continuations.Register(id, ResumeOriginalAsync, cancel);
                registered = true;
                if (!_chatWaits.TryAdd(id, hold)) throw new InvalidOperationException("This Chat is already waiting.");
                await repository.UpsertAsync(waiting, lifetime.Token).ConfigureAwait(false);
                if (!Current() || !_continuations.Contains(id) || !source.Publish(waiting))
                    throw new InvalidOperationException("This Chat can no longer show the original approval.");
            }
            finally { gate.Release(); }

            events.TryPublish(new ExecutionEvent(Guid.NewGuid(), waiting.ExecutionId, Guid.NewGuid(), waiting.ActionId,
                ExecutionOrigin.Haven, ExecutionActionType.UserActionRequired, ExecutionActionStatus.UserActionRequired,
                waiting.Title, null, waiting.Explanation, waiting.RequestingComponentId, now, RemediationId: id));
            // Only the actual decision wait can retire this way. A cancelled
            // publication, durable write or cleanup still has to report its own
            // outcome. The finally block settles the saved card before return.
            var decision = permit.Approved.WaitAsync(lifetime.Token);
            try { await decision.ConfigureAwait(false); }
            catch (OperationCanceledException stopped) when (decision.IsCanceled && lifetime.IsCancellationRequested &&
                stopped.CancellationToken == lifetime.Token) { }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !permit.Token.IsCancellationRequested)
        {
            // The decision and terminal withdrawal are serialized below.
        }
        finally
        {
            if (!registered && !permit.Approved.IsCompleted)
                permit.Refuse("The original Chat could not start its approval wait.");
            if (registered)
            {
                await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    ((ICollection<KeyValuePair<Guid, ChatApprovalWait>>)_chatWaits).Remove(new(id, hold));
                    _continuations.Remove(id);
                    if (!permit.ExplicitlyApproved)
                    {
                        var expired = deadline.IsCancellationRequested || _time.GetUtcNow() >= waiting.ExpiresAt;
                        if (!permit.Approved.IsCompleted)
                            permit.Refuse(expired ? "Approval expired. The tool did not run." :
                                "The approval wait ended before the tool ran.");
                        var saved = await repository.GetAsync(id, CancellationToken.None).ConfigureAwait(false);
                        // A timeout can race the durable decision write. An
                        // unacknowledged permit must never leave a live row.
                        if (saved is not null && hold.Matches(saved) &&
                            (saved.State == RemediationState.Waiting && saved.ExpiresAt == waiting.ExpiresAt ||
                             saved.State == RemediationState.Completed && hold.CommitAttempt?.LastActivityAt == saved.LastActivityAt))
                        {
                            var ended = saved with
                            {
                                State = expired ? RemediationState.Expired : RemediationState.Cancelled,
                                LastActivityAt = _time.GetUtcNow(), ExpiresAt = null
                            };
                            await repository.UpsertAsync(ended, CancellationToken.None).ConfigureAwait(false);
                            events.TryPublish(new ExecutionEvent(Guid.NewGuid(), ended.ExecutionId, Guid.NewGuid(), ended.ActionId,
                                ExecutionOrigin.Haven, ExecutionActionType.UserActionRequired, ExecutionActionStatus.Cancelled,
                                expired ? "Chat approval expired" : "Chat approval withdrawn",
                                "The tool was not dispatched.", null, ended.RequestingComponentId, ended.LastActivityAt,
                                RemediationId: id));
                        }
                    }
                }
                finally { gate.Release(); }
            }
        }

        bool Current() => Volatile.Read(ref _disposed) == 0 && hold.Live &&
            _chatWaits.TryGetValue(id, out var active) && ReferenceEquals(active, hold);

        async Task<RemediationContinuationResult> ResumeOriginalAsync(RemediationResolution answer, CancellationToken token)
        {
            Task<RemediationContinuationResult> completion;
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (!Current() || !ReferenceEquals(answer, hold.Decision) || hold.CommitAttempt is not { } receipt)
                {
                    hold.Withdraw();
                    return new(false, "The original Chat action was not approved.");
                }
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                var recorded = await repository.GetAsync(id, linked.Token).ConfigureAwait(false);
                if (recorded is not { State: RemediationState.Completed, ExpiresAt: null } ||
                    recorded.LastActivityAt != receipt.LastActivityAt || !hold.Matches(recorded) ||
                    linked.IsCancellationRequested || !Current())
                {
                    hold.Withdraw();
                    return new(false, "The original Chat decision is no longer current.");
                }
                // Only claim the live permit here. Its producer rechecks the call,
                // policy, tools and branch again before any tool can be dispatched.
                completion = resume(answer, token);
            }
            catch
            {
                hold.Withdraw();
                throw;
            }
            finally { gate.Release(); }
            return await completion.ConfigureAwait(false);
        }
    }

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
            !(request.AllowedActions.SequenceEqual(new[] { "Deny", "Allow Once" }, StringComparer.Ordinal) ||
              request.AllowedActions.SequenceEqual(new[] { "Deny", "Allow Once", "Allow in this Thread", "Always Allow" },
                  StringComparer.Ordinal)))
            throw new InvalidOperationException("The original conversation approval request no longer matches its declared actions.");

        // The legacy ApproveAndResolve entry is an explicit one-action
        // decision, not a broader policy selection. Resolve its exact declared
        // label only on this maintained conversation request.
        var intent = requestedAction is null or "Approve once" ? "Allow Once" : requestedAction;
        var chosen = request.AllowedActions.SingleOrDefault(candidate =>
            candidate.Equals(intent, StringComparison.OrdinalIgnoreCase));
        return chosen is "Allow Once" or "Allow in this Thread" or "Always Allow"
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
        RemediationResolution? originalDecision = null;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = await RequireAsync(remediationId, cancellationToken).ConfigureAwait(false);
            RefuseGenericUserChoice(request);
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
                _chatWaits.TryGetValue(remediationId, out var hold);
                if (hold is not null || IsExtendedChatWait(request))
                {
                    if (hold is null || !conversationApproval || !IsExtendedChatWait(request))
                        throw new InvalidOperationException("The live Chat turn has ended. No approval was granted.");
                    await hold.CheckAsync(request, cancellationToken).ConfigureAwait(false);
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                }
                var now = _time.GetUtcNow();
                completed = request with { State = RemediationState.Completed, LastActivityAt = now, ExpiresAt = null };
                if (hold is null) await repository.UpsertAsync(completed, cancellationToken).ConfigureAwait(false);
                else
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, hold.Lifetime);
                    try
                    {
                        hold.CommitAttempt = completed;
                        await repository.UpsertAsync(completed, linked.Token).ConfigureAwait(false);
                        linked.Token.ThrowIfCancellationRequested();
                        if (!hold.Live || Volatile.Read(ref _disposed) == 1)
                            throw new InvalidOperationException("The original Chat turn ended before approval. The tool did not run.");
                        originalDecision = new RemediationResolution(Approved: true, Action: selectedAction);
                        hold.Decision = originalDecision;
                    }
                    catch
                    {
                        hold.Withdraw();
                        throw;
                    }
                }
                StopWaiter(remediationId);
                var once = selectedAction is null or "Approve once" or "Allow Once";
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
                    originalDecision ?? new RemediationResolution(Approved: true, Action: selectedAction), cancellationToken).ConfigureAwait(false);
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
        request.AllowedActions.Any(action => action.Equals("Cancel", StringComparison.OrdinalIgnoreCase) ||
            IsConversationApprovalNamespace(request) && action == "Deny");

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
            RefuseGenericUserChoice(request);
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
        RefuseGenericUserChoice(request);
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

    private void StartIdleWatch(RemediationRequest request, OriginalUserChoice? originalChoice = null)
    {
        StopWaiter(request.Id);
        var waiter = new CancellationTokenSource();
        _waiters[request.Id] = waiter;
        _ = WatchIdleAsync(request.Id, request.ExpiresAt ?? _time.GetUtcNow() + request.IdleTimeout, waiter, originalChoice);
        if (originalChoice is not null && (Volatile.Read(ref _disposed) == 1 || !_continuations.ContainsUserChoice(originalChoice)))
            StopWaiter(request.Id);
    }

    private async Task WatchIdleAsync(Guid remediationId, DateTimeOffset expiresAt, CancellationTokenSource waiter,
        OriginalUserChoice? originalChoice)
    {
        var cancellationToken = waiter.Token;
        try
        {
            var delay = originalChoice?.RemainingAnswerTime(_time) ?? (expiresAt - _time.GetUtcNow());
            if (originalChoice is not null && delay > TimeSpan.Zero && delay < TimeSpan.FromMilliseconds(1))
                delay = TimeSpan.FromMilliseconds(1);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            var gate = RequestLock(remediationId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = await repository.GetAsync(remediationId, cancellationToken).ConfigureAwait(false);
                if (originalChoice is not null)
                {
                    if (!_continuations.ContainsUserChoice(originalChoice)) return;
                    if (!SameWaitingUserChoice(originalChoice, current))
                    {
                        RetireUserChoice(originalChoice, OriginalUserChoiceDisposition.Unavailable);
                        return;
                    }
                    var now = _time.GetUtcNow();
                    // An early timer can only wait out the original remaining
                    // budget. It cannot renew the question or move its deadline.
                    if (originalChoice.RemainingAnswerTime(_time) > TimeSpan.Zero)
                    {
                        StartIdleWatch(originalChoice.Request, originalChoice);
                        return;
                    }
                    var expired = originalChoice.Request with { State = RemediationState.Expired, LastActivityAt = now, ExpiresAt = null };
                    await repository.UpsertAsync(expired, cancellationToken).ConfigureAwait(false);
                    RetireUserChoice(originalChoice, OriginalUserChoiceDisposition.Expired);
                    events.TryPublish(new ExecutionEvent(Guid.NewGuid(), expired.ExecutionId, Guid.NewGuid(), expired.ActionId,
                        ExecutionOrigin.Haven, ExecutionActionType.Warning, ExecutionActionStatus.Cancelled,
                        "Question expired without an answer", null, "The original answer wait ended; the question cannot be replayed.",
                        expired.RequestingComponentId, now, RemediationId: expired.Id));
                    return;
                }
                if (current is null || IsUserChoice(current) || current.State is not (RemediationState.Waiting or RemediationState.InProgress) || current.ExpiresAt > _time.GetUtcNow()) return;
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
        catch (Exception) when (originalChoice is not null)
        {
            // A storage/owner fault ends the actual wait without supplying an answer
            // or pretending expiry was durably recorded. The original sees Unavailable.
            RetireUserChoice(originalChoice, OriginalUserChoiceDisposition.Unavailable);
        }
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
        foreach (var pending in _chatWaits.Values) pending.Withdraw();
        foreach (var id in _waiters.Keys.ToArray()) StopWaiter(id);
        _continuations.WithdrawUserChoicesOwnedBy(this);
    }
}
