using Haven.Core;

namespace Haven.Application;

/// <summary>Display-only option from one original question. An ID or copied label is
/// not an answer. The option instance is issued by the same live presentation.</summary>
public sealed class OriginalChatQuestionOptionObservation
{
    internal OriginalChatQuestionOptionObservation(OriginalUserChoiceDefinition.Option option)
    { Id = option.Id; Label = option.Label; }

    public Guid Id { get; }
    public string Label { get; }
}

/// <summary>Readonly native display data; not an authority, permission, or cold resume
/// capability. No public constructor, provider call payload, or answer is exposed.</summary>
public sealed class OriginalChatQuestionObservation
{
    internal OriginalChatQuestionObservation(OriginalUserChoice original, long presentationGeneration)
    {
        RequestId = original.Request.Id;
        OperationId = original.Request.ExecutionId;
        Origin = original.Request.UserChoiceOrigin ?? throw new InvalidOperationException("The original question identity is missing.");
        PresentationGeneration = presentationGeneration;
        Question = original.Definition.Question;
        Options = Array.AsReadOnly(original.Definition.Options.Select(option => new OriginalChatQuestionOptionObservation(option)).ToArray());
        AllowWrittenAnswer = original.Definition.AllowWrittenAnswer;
        ExpiresAt = original.Request.ExpiresAt ?? throw new InvalidOperationException("The original question has no deadline.");
    }

    public Guid RequestId { get; }
    public Guid OperationId { get; }
    public RemediationUserChoiceOrigin Origin { get; }
    public long PresentationGeneration { get; }
    public string Question { get; }
    public IReadOnlyList<OriginalChatQuestionOptionObservation> Options { get; }
    public bool AllowWrittenAnswer { get; }
    public DateTimeOffset ExpiresAt { get; }
    public string NonSecretInputNotice => OriginalUserChoiceDefinition.NonSecretInputNotice;
    public static int MaximumWrittenLength => OriginalUserChoiceDefinition.MaximumAnswerLength;

    /// <summary>The same shape validation as the original typed answer. This is
    /// ordinary input feedback only, not actual source/actor admission.</summary>
    public bool IsWrittenAnswerValid(string? value)
    {
        if (!AllowWrittenAnswer || value is null) return false;
        try { _ = OriginalUserChoiceAnswer.Write(value); return true; }
        catch (ArgumentException) { return false; }
    }
}

public enum OriginalChatQuestionDecisionDisposition { Received, Cancelled, RefusedBeforeCommit }

/// <summary>Source-issued outcome of one exact decision, without answer text,
/// permission approval or provider-consumption semantics. RefusedBeforeCommit
/// is the known negative outcome, never an acknowledged answer or cancellation.</summary>
public sealed class OriginalChatQuestionDecisionReceipt
{
    internal OriginalChatQuestionDecisionReceipt(OriginalChatQuestionObservation observation, OriginalChatQuestionDecisionDisposition disposition)
    { Observation = observation; Disposition = disposition; }

    public OriginalChatQuestionObservation Observation { get; }
    public OriginalChatQuestionDecisionDisposition Disposition { get; }
}

/// <summary>Separate opaque capability for the exact original live question. A future
/// actual native Chat source issues one only after its admitted input, actor/branch/turn,
/// provider call and real Ready mounted presentation have been checked. A displayed or
/// serialized observation cannot recreate this capability. There is no issuer or live
/// consumer in this change.</summary>
public sealed class OriginalChatQuestionPresentationCapability
{
    private readonly OriginalUserChoice _original;
    private readonly ChatOrdinaryOriginalInvocation _originalOwner;
    private readonly object _nativeOwnerReceipt;
    private readonly Func<object, OriginalChatQuestionObservation, CancellationToken, Task<OriginalUserChoiceAdmission>> _validateNativeOwner;
    private readonly object _decisionGate = new();
    private DecisionAttempt? _attempt;
    private bool _decisionClosed;

    // Acquired is published from the actual original source ledger before
    // Start is opened. A scope may refuse AFTER the actual task was returned:
    // retain that exact task but give it a false start, never an answer.
    private sealed class DecisionAttempt
    {
        internal TaskCompletionSource<bool> Start { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Task<OriginalChatQuestionDecisionReceipt>?> Acquired { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ObserveActual(Task<OriginalChatQuestionDecisionReceipt> actual)
        {
            if (!Acquired.TrySetResult(actual)) throw new InvalidOperationException("The original question decision was already acquired.");
        }
        internal bool CanRearm => Acquired.Task.IsCompletedSuccessfully &&
            Acquired.Task.Result is { IsCompletedSuccessfully: true } actual &&
            actual.Result.Disposition == OriginalChatQuestionDecisionDisposition.RefusedBeforeCommit;
    }

    internal OriginalChatQuestionPresentationCapability(OriginalUserChoice original, long presentationGeneration,
        object nativeOwnerReceipt, Func<object, OriginalChatQuestionObservation, CancellationToken, Task<OriginalUserChoiceAdmission>> validateNativeOwner)
    {
        _original = original ?? throw new ArgumentNullException(nameof(original));
        _originalOwner = original.OriginalOwner;
        if (!_originalOwner.OwnsOriginalQuestionToken(original.OriginalCancellation))
            throw new InvalidOperationException("The question does not belong to this original ordinary send.");
        _nativeOwnerReceipt = nativeOwnerReceipt ?? throw new ArgumentNullException(nameof(nativeOwnerReceipt));
        _validateNativeOwner = validateNativeOwner ?? throw new ArgumentNullException(nameof(validateNativeOwner));
        if (presentationGeneration < 0) throw new ArgumentOutOfRangeException(nameof(presentationGeneration));
        Observation = new(original, presentationGeneration);
    }

    public OriginalChatQuestionObservation Observation { get; }

    private void DemandExactPresentationIdentity(OriginalChatQuestionObservation observed, object nativeOwnerReceipt)
    {
        if (!ReferenceEquals(observed, Observation) || !ReferenceEquals(nativeOwnerReceipt, _nativeOwnerReceipt))
            throw new InvalidOperationException("This decision has a different original question presentation.");
    }

    private bool IsLive(CancellationToken token) =>
        !token.IsCancellationRequested && !_original.OriginalCancellation.IsCancellationRequested &&
        !_original.Settlement.IsCompleted;

    private OriginalChatQuestionDecisionReceipt Refused() =>
        new(Observation, OriginalChatQuestionDecisionDisposition.RefusedBeforeCommit);

    private bool StillAdmitted(DecisionAttempt attempt, CancellationToken token)
    {
        lock (_decisionGate) return !_decisionClosed && ReferenceEquals(_attempt, attempt) && IsLive(token);
    }

    /// <summary>Only an explicit issued option from the exact current question. Successful
    /// acknowledgement is answer received; it is not provider consumption, permission or completion.</summary>
    public Task<OriginalChatQuestionDecisionReceipt> SubmitOptionAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        OriginalChatQuestionOptionObservation option, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(option);
        DemandExactPresentationIdentity(observed, nativeOwnerReceipt);
        if (!Observation.Options.Any(candidate => ReferenceEquals(candidate, option)))
            throw new InvalidOperationException("This question did not issue the selected option.");
        return StartDecision(OriginalUserChoiceAnswer.Select(option.Id), cancel: false, token);
    }

    public Task<OriginalChatQuestionDecisionReceipt> SubmitWrittenAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        string writtenAnswer, CancellationToken token)
    {
        DemandExactPresentationIdentity(observed, nativeOwnerReceipt);
        if (!Observation.AllowWrittenAnswer)
            throw new InvalidOperationException("This question does not offer a written answer.");
        return StartDecision(OriginalUserChoiceAnswer.Write(writtenAnswer), cancel: false, token);
    }

    public Task<OriginalChatQuestionDecisionReceipt> CancelAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        CancellationToken token)
    {
        DemandExactPresentationIdentity(observed, nativeOwnerReceipt);
        return StartDecision(null, cancel: true, token);
    }

    private Task<OriginalChatQuestionDecisionReceipt> StartDecision(OriginalUserChoiceAnswer? answer, bool cancel,
        CancellationToken token)
    {
        DecisionAttempt attempt;
        lock (_decisionGate)
        {
            if (_decisionClosed || !IsLive(token) || _attempt is { CanRearm: false })
                return Task.FromResult(Refused());
            _attempt = attempt = new DecisionAttempt();
        }
        try
        {
            var actual = _originalOwner.CaptureQuestionDecision(
                () => DecideOriginalAsync(attempt, answer, cancel, token), attempt.ObserveActual);
            lock (_decisionGate)
                attempt.Start.TrySetResult(!_decisionClosed && ReferenceEquals(_attempt, attempt) && IsLive(token));
            return actual;
        }
        catch
        {
            // A genuine acquisition failure is retained by the original ledger,
            // never classified as a retryable negative decision. The already
            // published actual task (if any) is still joinable with a false start.
            lock (_decisionGate) _decisionClosed = true;
            attempt.Acquired.TrySetResult(null);
            attempt.Start.TrySetResult(false);
            throw;
        }
    }

    private async Task<OriginalChatQuestionDecisionReceipt> DecideOriginalAsync(DecisionAttempt attempt,
        OriginalUserChoiceAnswer? answer, bool cancel, CancellationToken token)
    {
        if (!await attempt.Start.Task.ConfigureAwait(false) || !StillAdmitted(attempt, token)) return Refused();
        // Keep this genuine read on the original business token, not the
        // independent native action token. Only cancellation of this exact
        // read with the same original business token is a no-write outcome;
        // any fault or different cancellation stays retained by the ledger.
        var business = _original.OriginalCancellation;
        var actualRead = _originalOwner.Read(() => _validateNativeOwner(_nativeOwnerReceipt, Observation, business), business);
        OriginalUserChoiceAdmission admitted;
        try { admitted = await actualRead.ConfigureAwait(false); }
        catch (OperationCanceledException cause) when (actualRead.IsCanceled && business.IsCancellationRequested &&
            cause.CancellationToken == business)
        { return Refused(); }
        if (admitted != OriginalUserChoiceAdmission.Current || !StillAdmitted(attempt, token)) return Refused();

        // The native command also joins this outer task. The inner actual
        // coordinator task belongs to the SAME ordinary send source ledger.
        // Its waiter may be signalled shortly before this actual task settles.
        var result = await _originalOwner.WriteResult(() => cancel
            ? _original.Issuer.CancelUserChoiceAsync(_original, _originalOwner, _original.OriginalBranch, token)
            : _original.Issuer.AnswerUserChoiceAsync(_original, _originalOwner, _original.OriginalBranch,
                answer ?? throw new InvalidOperationException("An explicit original answer is missing."), token)).ConfigureAwait(false);
        if (result.Disposition == OriginalUserChoiceCommandDisposition.RefusedBeforeCommit) return Refused();

        var exact = result.AcknowledgedRequest;
        if (exact is null || exact.Id != Observation.RequestId || exact.ExecutionId != Observation.OperationId ||
            exact.ActionId != _original.Request.ActionId || exact.Type != RemediationType.UserChoice ||
            exact.UserChoiceOrigin != Observation.Origin || exact.State != (cancel ? RemediationState.Cancelled : RemediationState.Completed))
            throw new InvalidOperationException("The original question did not return its exact decision acknowledgement.");
        return new(Observation, cancel ? OriginalChatQuestionDecisionDisposition.Cancelled : OriginalChatQuestionDecisionDisposition.Received);
    }

    /// <summary>The original body joins this SAME native decision task before
    /// considering any provider follow-up; TCS answer delivery alone is not task
    /// or durable-decision settlement. No self/full original ledger join.</summary>
    internal async Task JoinDecisionForSettlementAsync(OriginalUserChoiceSettlement settlement)
    {
        if (!_original.Settlement.IsCompletedSuccessfully || !ReferenceEquals(_original.Settlement.Result, settlement))
            throw new InvalidOperationException("The observed question settlement belongs to another source.");
        if (settlement.Disposition is not (OriginalUserChoiceDisposition.Received or OriginalUserChoiceDisposition.Cancelled)) return;

        DecisionAttempt attempt;
        lock (_decisionGate)
        {
            _decisionClosed = true;
            attempt = _attempt ?? throw new InvalidOperationException("The original question decision task is unavailable.");
        }
        var actual = await attempt.Acquired.Task.ConfigureAwait(false) ??
            throw new InvalidOperationException("The original question decision task was not acquired.");
        var receipt = await actual.ConfigureAwait(false);
        var expected = settlement.Disposition == OriginalUserChoiceDisposition.Received
            ? OriginalChatQuestionDecisionDisposition.Received : OriginalChatQuestionDecisionDisposition.Cancelled;
        if (!ReferenceEquals(receipt.Observation, Observation) || receipt.Disposition != expected)
            throw new InvalidOperationException("The exact original question decision did not acknowledge this settlement.");
    }

    /// <summary>Withdraw new decision admission and join any already-acquired
    /// native decision without manufacturing an answer/cancel or replaying it.
    /// The original body still owns actual coordinator withdrawal and cleanup.</summary>
    internal async Task CloseDecisionAdmissionAndJoinAsync()
    {
        DecisionAttempt? attempt;
        lock (_decisionGate) { _decisionClosed = true; attempt = _attempt; }
        if (attempt is not null && await attempt.Acquired.Task.ConfigureAwait(false) is { } actual)
            await actual.ConfigureAwait(false);
    }
}
