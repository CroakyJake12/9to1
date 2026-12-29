using System.Collections.Concurrent;
using Haven.Core;

namespace Haven.Application;

public sealed record RemediationResolution(
    bool Approved = false,
    string? CredentialReference = null,
    string? Action = null);

public sealed record RemediationContinuationResult(bool Succeeded, string SafeSummary, string? SafeError = null);

/// <summary>
/// Keeps resumable actions in memory without persisting raw tool arguments. Continuations are one-shot and can survive
/// the remediation idle timeout for as long as the Haven process remains alive.
/// </summary>
public sealed class RemediationContinuationRegistry
{
    private abstract class Entry { }
    private sealed class LegacyEntry(Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> resume,
        Action? cancel) : Entry
    {
        internal Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> Resume { get; } = resume;
        internal Action? Cancel { get; } = cancel;
    }
    private sealed class UserChoiceEntry(OriginalUserChoice choice) : Entry
    {
        internal OriginalUserChoice Choice { get; } = choice;
    }
    private readonly ConcurrentDictionary<Guid, Entry> _continuations = new();
    private readonly object _choiceAdmissionGate = new();

    // A generic permission/retry caller cannot discover or consume a live answer entry.
    public bool Contains(Guid remediationId) => _continuations.TryGetValue(remediationId, out var entry) && entry is LegacyEntry;

    private bool TryRemoveExact(Guid id, Entry entry) =>
        ((ICollection<KeyValuePair<Guid, Entry>>)_continuations).Remove(new(id, entry));

    internal void RegisterUserChoice(OriginalUserChoice choice)
    {
        lock (_choiceAdmissionGate)
        {
            // The same live original or exact persisted turn cannot have two waiting
            // questions. The real provider loop must also reject repeated call IDs.
            if (_continuations.Values.OfType<UserChoiceEntry>().Any(entry =>
                    ReferenceEquals(entry.Choice.OriginalOwner, choice.OriginalOwner) ||
                    SamePendingTurn(entry.Choice.Request.UserChoiceOrigin, choice.Request.UserChoiceOrigin)) ||
                !_continuations.TryAdd(choice.Request.Id, new UserChoiceEntry(choice)))
                throw new InvalidOperationException("The original turn already has a waiting question.");
        }
    }

    private static bool SamePendingTurn(RemediationUserChoiceOrigin? left, RemediationUserChoiceOrigin? right) =>
        left is not null && right is not null && left.SpaceId == right.SpaceId && left.ConversationId == right.ConversationId &&
        left.BranchId == right.BranchId && left.TurnId == right.TurnId && left.InputMessageId == right.InputMessageId;

    internal bool ContainsUserChoice(OriginalUserChoice choice) =>
        _continuations.TryGetValue(choice.Request.Id, out var entry) && entry is UserChoiceEntry typed &&
        ReferenceEquals(typed.Choice, choice);

    internal bool TryTakeUserChoice(OriginalUserChoice choice) =>
        _continuations.TryGetValue(choice.Request.Id, out var entry) && entry is UserChoiceEntry typed &&
        ReferenceEquals(typed.Choice, choice) && TryRemoveExact(choice.Request.Id, entry);

    internal void WithdrawUserChoicesOwnedBy(RemediationCoordinator issuer)
    {
        foreach (var entry in _continuations.Values.OfType<UserChoiceEntry>())
            if (ReferenceEquals(entry.Choice.Issuer, issuer) && TryTakeUserChoice(entry.Choice))
                entry.Choice.TrySettle(OriginalUserChoiceSettlement.WithoutAnswer(OriginalUserChoiceDisposition.Withdrawn));
    }

    public void Register(
        Guid remediationId,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> continuation) =>
        Register(remediationId, continuation, null);

    public void Register(Guid remediationId,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> continuation,
        Action? cancel)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        if (!_continuations.TryAdd(remediationId, new LegacyEntry(continuation, cancel)))
            throw new InvalidOperationException("A continuation is already registered for this remediation.");
    }

    public void Remove(Guid remediationId)
    {
        if (_continuations.TryGetValue(remediationId, out var entry) && entry is LegacyEntry)
            TryRemoveExact(remediationId, entry);
    }

    /// <summary>Retire this exact continuation without invoking its resume path. An older
    /// continuation may ignore an approval boolean, so denial must never call Resume.</summary>
    public bool TryCancel(Guid remediationId)
    {
        if (!_continuations.TryGetValue(remediationId, out var entry) || entry is not LegacyEntry continuation ||
            !TryRemoveExact(remediationId, entry)) return false;
        continuation.Cancel?.Invoke();
        return true;
    }

    public async Task<RemediationContinuationResult?> TryResumeAsync(
        Guid remediationId,
        RemediationResolution resolution,
        CancellationToken cancellationToken)
    {
        if (!_continuations.TryGetValue(remediationId, out var entry) || entry is not LegacyEntry continuation ||
            !TryRemoveExact(remediationId, entry)) return null;
        try
        {
            return await continuation.Resume(resolution, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _continuations.TryAdd(remediationId, continuation);
            throw;
        }
        catch (Exception ex)
        {
            return new RemediationContinuationResult(false, "The blocked action could not be resumed.", SensitiveTextRedactor.Redact(ex.Message, 1_000));
        }
    }
}
