using Haven.Core;

namespace Haven.Application;

/// <summary>Only plain, non-secret clarification. These objects are process-local and
/// deliberately not records: their default string representation contains no text.</summary>
internal sealed class OriginalUserChoiceDefinition
{
    internal const string NonSecretInputNotice = "Answer the question without entering passwords, credentials or other secrets.";
    internal const int MaximumAnswerLength = 2000;
    internal sealed class Option(Guid id, string label)
    {
        internal Guid Id { get; } = id;
        internal string Label { get; } = label;
    }

    internal OriginalUserChoiceDefinition(string question, IReadOnlyList<string> optionLabels, bool allowWrittenAnswer)
    {
        Question = RequireNonSecretText(question, 1024, allowLines: true);
        ArgumentNullException.ThrowIfNull(optionLabels);
        if (optionLabels.Count > 8 || optionLabels.Count == 1 || optionLabels.Count == 0 && !allowWrittenAnswer)
            throw new ArgumentException("A question needs two to eight distinct options or a written answer.", nameof(optionLabels));
        var options = optionLabels.Take(9).Select(label => new Option(Guid.NewGuid(),
            RequireNonSecretText(label, 160, allowLines: false).Trim())).ToArray();
        if (options.Length > 8 || options.Length == 1 || options.Length == 0 && !allowWrittenAnswer ||
            options.Select(option => option.Id).Distinct().Count() != options.Length ||
            options.Select(option => option.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Length)
            throw new ArgumentException("A question needs distinct bounded options.", nameof(optionLabels));
        Options = Array.AsReadOnly(options);
        AllowWrittenAnswer = allowWrittenAnswer;
    }

    internal string Question { get; }
    internal IReadOnlyList<Option> Options { get; }
    internal bool AllowWrittenAnswer { get; }

    internal static string RequireNonSecretText(string value, int maximum, bool allowLines)
    {
        // This is a plain-text shape check, not a claim to identify every secret.
        // There is no credential input/handling here; the live presentation must
        // clearly expose NonSecretInputNotice before offering a written answer.
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum ||
            value.Any(character => char.IsControl(character) &&
                !(allowLines && (character is '\r' or '\n' or '\t'))))
            throw new ArgumentException("A bounded plain-text, non-secret question or answer is required.");
        return value;
    }

    internal void Validate(OriginalUserChoiceAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.OptionId is { } optionId)
        {
            if (answer.WrittenText is not null || !Options.Any(option => option.Id == optionId))
                throw new InvalidOperationException("This question does not offer the selected option.");
        }
        else if (!AllowWrittenAnswer || answer.WrittenText is null)
            throw new InvalidOperationException("This question does not offer a written answer.");
    }
}

/// <summary>An explicit answer, never an approval, a generic action, or a credential.</summary>
internal sealed class OriginalUserChoiceAnswer
{
    private OriginalUserChoiceAnswer(Guid? optionId, string? writtenText)
    { OptionId = optionId; WrittenText = writtenText; }

    internal Guid? OptionId { get; }
    internal string? WrittenText { get; }

    internal static OriginalUserChoiceAnswer Select(Guid optionId) => optionId != Guid.Empty
        ? new(optionId, null) : throw new ArgumentException("An issued choice identity is required.", nameof(optionId));

    internal static OriginalUserChoiceAnswer Write(string text) => new(null,
        OriginalUserChoiceDefinition.RequireNonSecretText(text, OriginalUserChoiceDefinition.MaximumAnswerLength, allowLines: true));
}

// Expected original-owner refusal before any durable decision is distinct
// from a faulted read/write or an ambiguous/postcommit outcome. Default is
// deliberately refusal; it can never synthesize a current admission.
internal enum OriginalUserChoiceAdmission { RefusedBeforeCommit, Current }
internal enum OriginalUserChoiceCommandDisposition { RefusedBeforeCommit, Acknowledged }

internal sealed class OriginalUserChoiceIssueOutcome
{
    private OriginalUserChoiceIssueOutcome(OriginalUserChoice? original) => Original = original;
    internal OriginalUserChoice? Original { get; }
    internal OriginalUserChoiceCommandDisposition Disposition => Original is null
        ? OriginalUserChoiceCommandDisposition.RefusedBeforeCommit : OriginalUserChoiceCommandDisposition.Acknowledged;
    internal static OriginalUserChoiceIssueOutcome RefusedBeforeCommit() => new(null);
    internal static OriginalUserChoiceIssueOutcome Acknowledged(OriginalUserChoice original) =>
        new(original ?? throw new ArgumentNullException(nameof(original)));
}

internal sealed class OriginalUserChoiceDecisionOutcome
{
    private OriginalUserChoiceDecisionOutcome(RemediationRequest? acknowledged) => AcknowledgedRequest = acknowledged;
    internal RemediationRequest? AcknowledgedRequest { get; }
    internal OriginalUserChoiceCommandDisposition Disposition => AcknowledgedRequest is null
        ? OriginalUserChoiceCommandDisposition.RefusedBeforeCommit : OriginalUserChoiceCommandDisposition.Acknowledged;
    internal static OriginalUserChoiceDecisionOutcome RefusedBeforeCommit() => new(null);
    internal static OriginalUserChoiceDecisionOutcome Acknowledged(RemediationRequest request) =>
        new(request ?? throw new ArgumentNullException(nameof(request)));
}

internal enum OriginalUserChoiceDisposition { Received, Cancelled, Withdrawn, Expired, Unavailable }

/// <summary>Received is an actual accepted answer, not evidence of provider consumption.</summary>
internal sealed class OriginalUserChoiceSettlement
{
    private OriginalUserChoiceSettlement(OriginalUserChoiceDisposition disposition, OriginalUserChoiceAnswer? answer)
    { Disposition = disposition; Answer = answer; }

    internal OriginalUserChoiceDisposition Disposition { get; }
    internal OriginalUserChoiceAnswer? Answer { get; }

    internal static OriginalUserChoiceSettlement Received(OriginalUserChoiceAnswer answer) =>
        new(OriginalUserChoiceDisposition.Received, answer ?? throw new ArgumentNullException(nameof(answer)));

    internal static OriginalUserChoiceSettlement WithoutAnswer(OriginalUserChoiceDisposition disposition) =>
        disposition != OriginalUserChoiceDisposition.Received ? new(disposition, null)
            : throw new ArgumentException("Receipt of an answer requires that actual answer.", nameof(disposition));
}

/// <summary>Exact single live original. A saved remediation row is not this object and
/// cannot reconstruct it. Only the registry's exact entry and its issuing coordinator
/// can settle the answer; a future real Chat producer must supply and revalidate its
/// original actor, branch, provider call, native presentation and parent work custody.</summary>
internal sealed class OriginalUserChoice
{
    private readonly Func<IConversationPendingInput, PersistedChatInputReceipt, CancellationToken, Task<OriginalUserChoiceAdmission>> _validateOriginalOwner;
    private readonly TaskCompletionSource<OriginalUserChoiceSettlement> _settlement =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal OriginalUserChoice(RemediationCoordinator issuer, RemediationRequest request,
        IQuestionTurnOwner originalOwner, PersistedChatInputReceipt originalInput, IConversationPendingInput originalBranch,
        string providerCallId, OriginalUserChoiceDefinition definition,
        Func<IConversationPendingInput, PersistedChatInputReceipt, CancellationToken, Task<OriginalUserChoiceAdmission>> validateOriginalOwner,
        CancellationToken originalCancellation)
    {
        Issuer = issuer;
        Request = request;
        OriginalOwner = originalOwner;
        OriginalInput = originalInput;
        OriginalBranch = originalBranch;
        ProviderCallId = providerCallId;
        Definition = definition;
        _validateOriginalOwner = validateOriginalOwner;
        OriginalCancellation = originalCancellation;
    }

    // Only this live original carries a monotonic start. A restored waiting row
    // cannot recreate the deadline or authorize an answer.
    internal required long IssuedTimestamp { get; init; }
    private int _deadlineReached;

    internal TimeSpan RemainingAnswerTime(TimeProvider clock)
    {
        if (Volatile.Read(ref _deadlineReached) != 0) return TimeSpan.Zero;
        var elapsed = clock.GetElapsedTime(IssuedTimestamp);
        if (elapsed >= TimeSpan.Zero && elapsed < Request.MaximumWait && Request.ExpiresAt is { } deadline)
        {
            var untilDeadline = deadline - clock.GetUtcNow();
            var issued = deadline - Request.CreatedAt;
            var budget = (issued < Request.MaximumWait ? issued : Request.MaximumWait) - elapsed;
            if (budget > TimeSpan.Zero && untilDeadline > TimeSpan.Zero)
                return untilDeadline < budget ? untilDeadline : budget;
        }
        // Once observed, expiry cannot be undone by setting the clock back.
        Interlocked.Exchange(ref _deadlineReached, 1);
        return TimeSpan.Zero;
    }

    internal RemediationCoordinator Issuer { get; }
    internal RemediationRequest Request { get; }
    internal IQuestionTurnOwner OriginalOwner { get; }
    internal PersistedChatInputReceipt OriginalInput { get; }
    internal IConversationPendingInput OriginalBranch { get; }
    internal string ProviderCallId { get; }
    internal OriginalUserChoiceDefinition Definition { get; }
    internal CancellationToken OriginalCancellation { get; }
    internal Task<OriginalUserChoiceSettlement> Settlement => _settlement.Task;

    internal Task<OriginalUserChoiceAdmission> ValidateOriginalAsync(CancellationToken token) => _validateOriginalOwner(OriginalBranch, OriginalInput, token);
    internal bool TrySettle(OriginalUserChoiceSettlement disposition) => _settlement.TrySetResult(disposition);
}
