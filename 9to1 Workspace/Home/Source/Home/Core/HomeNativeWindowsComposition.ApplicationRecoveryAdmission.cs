using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeNativeWindowsComposition
{
    private Task<bool>? _originalLinuxApplicationRecoveryAdmission;
    private HomeNativeSessionLease? _originalLinuxApplicationRecoveryLease;
    private AuthenticatedResourceActor? _originalLinuxApplicationRecoveryActor;

    /// <summary>
    /// A process-local Linux App reserves its actual original Home lease before writing
    /// a recovery run. The exact composed OS principal, profile authority and captured
    /// host paths acquire the same lease that its Home bootstrap will borrow later.
    /// A competing live process is an expected refusal, not an unclean startup.
    /// No caller supplies a path, lease, identity or permission grant.
    /// </summary>
    public Task<bool> TryAdmitOriginalLinuxApplicationRecoveryAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux() || _originalBorrowedHomeExpected)
            throw new UnauthorizedAccessException("Only the actual process-local Linux Home can admit its application recovery.");
        TaskCompletionSource begin;
        Task<bool> actual;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closing || _originalProcessRetiring, this);
            if (_start is not null) throw new InvalidOperationException("Application recovery admission must precede original Home startup.");
            if (_originalLinuxApplicationRecoveryAdmission is { } existing) return existing;
            begin = new(TaskCreationOptions.RunContinuationsAsynchronously);
            actual = _originalLinuxApplicationRecoveryAdmission = AcquireOriginalApplicationRecoveryAsync(begin.Task, cancellationToken);
        }
        begin.SetResult();
        return actual;
    }

    private async Task<bool> AcquireOriginalApplicationRecoveryAsync(Task begin, CancellationToken cancellationToken)
    {
        await begin.ConfigureAwait(false);
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        // Use the actual App startup original's cancellation token, not a
        // replacement linked-token fault that its owning retirement cannot identify.
        var token = cancellationToken;
        token.ThrowIfCancellationRequested();
        _process.Token.ThrowIfCancellationRequested();
        var actor = await Profiles.GetCurrentAsync(RunOriginalHomeProcessSource, RetainOriginalHomeProcessSource, token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original OS-local Home profile is unavailable.");
        if (actor.AccountId is not null || actor.OrganisationId is not null || string.IsNullOrWhiteSpace(actor.ProfileId))
            throw new UnauthorizedAccessException("Linux application recovery requires its actual local OS profile.");
        var lease = await HomeNativeSessionLease.TryAcquireAsync(Profiles, _paths, token).ConfigureAwait(false);
        if (lease is null) return false;
        try
        {
            if (!lease.IsHeldForOriginal(Profiles, _paths, actor) || actor != await Profiles.GetCurrentAsync(
                RunOriginalHomeProcessSource, RetainOriginalHomeProcessSource, token).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The actual Home actor changed before application recovery admission.");
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_closing || _originalProcessRetiring, this);
                _process.Token.ThrowIfCancellationRequested();
                _originalLinuxApplicationRecoveryActor = actor;
                _originalLinuxApplicationRecoveryLease = lease;
            }
            return true;
        }
        catch { lease.Dispose(); throw; }
    }

    /// <summary>
    /// The owning App calls this after its genuine original Home/provider drain AND
    /// final recovery completion (or explicit no-run drain). Until then the same lease
    /// remains held, including across bootstrap cleanup. A crashed process naturally
    /// releases its OS handle, leaving the existing unclean recovery record intact.
    /// </summary>
    public void ReleaseOriginalLinuxApplicationRecoveryAfterDrain(Task actualApplicationDrain)
    {
        ArgumentNullException.ThrowIfNull(actualApplicationDrain);
        HomeNativeSessionLease? lease;
        lock (_sync)
        {
            if (_originalLinuxApplicationRecoveryAdmission is null) return;
            if (!actualApplicationDrain.IsCompletedSuccessfully || _close is not { IsCompletedSuccessfully: true })
                throw new InvalidOperationException("Release the original Home recovery lease only after its actual application and Home drain.");
            lease = _originalLinuxApplicationRecoveryLease;
            _originalLinuxApplicationRecoveryLease = null;
            _originalLinuxApplicationRecoveryActor = null;
        }
        lease?.Dispose();
    }
}
