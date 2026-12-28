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
    private sealed record Entry(
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> Resume,
        Action? Cancel);
    private readonly ConcurrentDictionary<Guid, Entry> _continuations = new();

    public bool Contains(Guid remediationId) => _continuations.ContainsKey(remediationId);

    public void Register(
        Guid remediationId,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> continuation) =>
        Register(remediationId, continuation, null);

    public void Register(Guid remediationId,
        Func<RemediationResolution, CancellationToken, Task<RemediationContinuationResult>> continuation,
        Action? cancel)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        if (!_continuations.TryAdd(remediationId, new(continuation, cancel)))
            throw new InvalidOperationException("A continuation is already registered for this remediation.");
    }

    public void Remove(Guid remediationId) => _continuations.TryRemove(remediationId, out _);

    /// <summary>Retire this exact continuation without invoking its resume path. An older
    /// continuation may ignore an approval boolean, so denial must never call Resume.</summary>
    public bool TryCancel(Guid remediationId)
    {
        if (!_continuations.TryRemove(remediationId, out var continuation)) return false;
        continuation.Cancel?.Invoke();
        return true;
    }

    public async Task<RemediationContinuationResult?> TryResumeAsync(
        Guid remediationId,
        RemediationResolution resolution,
        CancellationToken cancellationToken)
    {
        if (!_continuations.TryRemove(remediationId, out var continuation)) return null;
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
