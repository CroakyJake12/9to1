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

public enum OriginalChatQuestionDecisionDisposition { Received, Cancelled }

/// <summary>Source-issued acknowledgement of one exact decision, without answer text,
/// permission approval or provider-consumption semantics.</summary>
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
    private readonly object _nativeOwnerReceipt;
    private readonly Func<object, OriginalChatQuestionObservation, CancellationToken, Task> _validateNativeOwner;

    internal OriginalChatQuestionPresentationCapability(OriginalUserChoice original, long presentationGeneration,
        object nativeOwnerReceipt, Func<object, OriginalChatQuestionObservation, CancellationToken, Task> validateNativeOwner)
    {
        _original = original ?? throw new ArgumentNullException(nameof(original));
        _nativeOwnerReceipt = nativeOwnerReceipt ?? throw new ArgumentNullException(nameof(nativeOwnerReceipt));
        _validateNativeOwner = validateNativeOwner ?? throw new ArgumentNullException(nameof(validateNativeOwner));
        if (presentationGeneration < 0) throw new ArgumentOutOfRangeException(nameof(presentationGeneration));
        Observation = new(original, presentationGeneration);
    }

    public OriginalChatQuestionObservation Observation { get; }

    private void DemandExactLivePresentation(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _original.OriginalCancellation.ThrowIfCancellationRequested();
        if (!ReferenceEquals(observed, Observation) || !ReferenceEquals(nativeOwnerReceipt, _nativeOwnerReceipt) ||
            _original.Settlement.IsCompleted)
            throw new InvalidOperationException("The original question presentation is no longer available.");
    }

    private async Task ValidateAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt, CancellationToken token)
    {
        DemandExactLivePresentation(observed, nativeOwnerReceipt, token);
        await _validateNativeOwner(nativeOwnerReceipt, observed, token).ConfigureAwait(false);
        DemandExactLivePresentation(observed, nativeOwnerReceipt, token);
    }

    /// <summary>Only an explicit issued option from the exact current question. Successful
    /// return is answer received; it is not provider consumption, permission or completion.
    /// The original coordinator rechecks its own live source before recording the answer.</summary>
    public async Task<OriginalChatQuestionDecisionReceipt> SubmitOptionAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        OriginalChatQuestionOptionObservation option, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (!Observation.Options.Any(candidate => ReferenceEquals(candidate, option)))
            throw new InvalidOperationException("This question did not issue the selected option.");
        await ValidateAsync(observed, nativeOwnerReceipt, token).ConfigureAwait(false);
        var received = await _original.Issuer.AnswerUserChoiceAsync(_original, _original.OriginalOwner, _original.OriginalBranch,
            OriginalUserChoiceAnswer.Select(option.Id), token).ConfigureAwait(false);
        return Receive(observed, received);
    }

    public async Task<OriginalChatQuestionDecisionReceipt> SubmitWrittenAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt,
        string writtenAnswer, CancellationToken token)
    {
        if (!Observation.AllowWrittenAnswer)
            throw new InvalidOperationException("This question does not offer a written answer.");
        var answer = OriginalUserChoiceAnswer.Write(writtenAnswer);
        await ValidateAsync(observed, nativeOwnerReceipt, token).ConfigureAwait(false);
        var received = await _original.Issuer.AnswerUserChoiceAsync(_original, _original.OriginalOwner, _original.OriginalBranch,
            answer, token).ConfigureAwait(false);
        return Receive(observed, received);
    }

    private OriginalChatQuestionDecisionReceipt Receive(OriginalChatQuestionObservation observed, RemediationRequest received)
    {
        if (!ReferenceEquals(observed, Observation) || received.Id != observed.RequestId || received.ExecutionId != observed.OperationId ||
            received.Type != RemediationType.UserChoice || received.State != RemediationState.Completed || received.UserChoiceOrigin != observed.Origin)
            throw new InvalidOperationException("The original question did not return its exact answer receipt.");
        return new(observed, OriginalChatQuestionDecisionDisposition.Received);
    }

    public async Task<OriginalChatQuestionDecisionReceipt> CancelAsync(OriginalChatQuestionObservation observed, object nativeOwnerReceipt, CancellationToken token)
    {
        await ValidateAsync(observed, nativeOwnerReceipt, token).ConfigureAwait(false);
        await _original.Issuer.CancelUserChoiceAsync(_original, _original.OriginalOwner, _original.OriginalBranch, token).ConfigureAwait(false);
        return new(observed, OriginalChatQuestionDecisionDisposition.Cancelled);
    }
}
