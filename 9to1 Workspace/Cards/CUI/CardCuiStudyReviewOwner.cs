namespace HavenOS.Apps.Cards.CUI;

/// <summary>
/// Connects the real Cards scene to the canonical private review / Study
/// orchestration. Home must supply the SAME current actor, Files, private
/// review and Study services used by other surfaces. A pending request is
/// retained only for this adapter's lifetime: this is not crash durability or
/// a parallel private review store. Authoritative results stay with the owner.
/// </summary>
public sealed class CardCuiStudyReviewOwner(
    CardStudyReviewCoordinator coordinator, ICardTrustedCallerSource callers)
    : ICardCuiReviewOwner
{
    private readonly object _pendingLock = new();
    private readonly SemaphoreSlim _dispatch = new(1, 1);
    private PendingReview? _pending;

    public bool HasPendingReview
    {
        get { lock (_pendingLock) return _pending is not null; }
    }

    public async Task<CardReviewWriteReceipt> RateCurrentAsync(
        Guid setId, Guid cardId, int expectedCardRevision, CardReviewRating rating,
        CancellationToken cancellationToken)
    {
        if (setId == Guid.Empty || cardId == Guid.Empty || expectedCardRevision < 1
            || !Enum.IsDefined(rating))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "Choose an existing set and a revealed card revision with a known rating.");

        // Authenticate before publishing intent. A failed/cancelled caller
        // lookup must not leave an unbound operation for a later learner.
        CardTrustedCaller caller = await ResolveCallerAsync(cancellationToken).ConfigureAwait(false);
        PendingReview operation;
        lock (_pendingLock)
        {
            if (_pending is { } pending)
            {
                RequireCapturedPrincipal(pending, caller);
                if (pending.Request.SetId != setId
                    || pending.Request.CardId != cardId
                    || pending.Request.ExpectedCardRevision != expectedCardRevision
                    || pending.Request.Rating != rating)
                    return PendingReceipt(pending);
            }

            operation = _pending ??= new PendingReview(new CardReviewRequest(
                Guid.NewGuid().ToString("D"), setId, cardId, rating, expectedCardRevision)
            {
                ExpectedPrincipalId = caller.PrincipalId,
            });
        }
        return await SubmitAsync(operation, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CardReviewWriteReceipt> CheckPendingAsync(CancellationToken cancellationToken)
    {
        CardTrustedCaller caller = await ResolveCallerAsync(cancellationToken).ConfigureAwait(false);
        PendingReview? operation;
        lock (_pendingLock)
        {
            operation = _pending;
            if (operation is not null) RequireCapturedPrincipal(operation, caller);
        }
        return operation is null
            ? new CardReviewWriteReceipt(false, "ReviewNotPending")
            : await SubmitAsync(operation, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CardReviewWriteReceipt> SubmitAsync(
        PendingReview operation, CancellationToken cancellationToken)
    {
        await _dispatch.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CardReviewOutcome outcome;
            try
            {
                outcome = await coordinator.RateAsync(operation.Request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or TimeoutException or HttpRequestException)
            {
                // A failed acknowledgement does not prove that the private
                // write failed. Do not publish its private rating to a learner
                // who signed in while the owner call was awaiting a result.
                RequireCapturedPrincipal(operation,
                    await ResolveCallerAsync(cancellationToken).ConfigureAwait(false));
                return PendingReceipt(operation);
            }

            // The owner may finish after the live scene changes accounts.
            // Recheck before both publishing the result and releasing the
            // captured operation; failed reauthentication leaves it pending.
            RequireCapturedPrincipal(operation,
                await ResolveCallerAsync(cancellationToken).ConfigureAwait(false));
            if (outcome.ReviewSaved || outcome.ReviewStatus is
                CardPrivateReviewStatus.Denied or CardPrivateReviewStatus.RevisionConflict)
            {
                lock (_pendingLock)
                    if (ReferenceEquals(_pending, operation)) _pending = null;
            }

            // Concurrent calls that captured this same operation before its
            // completion keep its ID, even if a later intent is now pending.
            return !outcome.ReviewSaved && HasPending(operation)
                ? PendingReceipt(operation)
                : new CardReviewWriteReceipt(outcome.ReviewSaved, outcome.ReviewCode, outcome.StudyState)
                {
                    Rating = operation.Request.Rating,
                    ReviewedAt = outcome.ReviewedAtUtc,
                };
        }
        finally { _dispatch.Release(); }
    }

    private async ValueTask<CardTrustedCaller> ResolveCallerAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CardTrustedCaller? caller = await callers.ResolveAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (caller is null || string.IsNullOrWhiteSpace(caller.PrincipalId)
            || string.IsNullOrWhiteSpace(caller.SessionEvidenceId))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "A live authenticated reviewer is required.");
        return caller;
    }

    private static void RequireCapturedPrincipal(PendingReview operation, CardTrustedCaller caller)
    {
        if (!StringComparer.Ordinal.Equals(operation.Request.ExpectedPrincipalId, caller.PrincipalId))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "The authenticated reviewer changed after this operation was captured.");
    }

    private bool HasPending(PendingReview operation)
    {
        lock (_pendingLock) return ReferenceEquals(_pending, operation);
    }

    private static CardReviewWriteReceipt PendingReceipt(PendingReview operation) =>
        new(false, "ReviewPending") { Rating = operation.Request.Rating };

    private sealed class PendingReview(CardReviewRequest request)
    {
        public CardReviewRequest Request { get; } = request;
    }
}
