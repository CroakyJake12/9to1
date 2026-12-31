using Haven.Browser;
using System.Runtime.ExceptionServices;

namespace HavenOS.Apps.Browse;

/// <summary>
/// A ref-counted handle on a shared Chromium connection for one canonical profile.
/// Disposal returns the handle to the pool, which terminates the owned process
/// only after the final attached tab has retired.
/// </summary>
internal sealed class ChromiumLease : IAsyncDisposable
{
    private readonly ChromiumProfilePool _pool;
    private readonly string _profile;
    private readonly IChromiumEndpoint _connection;
    private readonly ChromiumProfilePool.Entry _entry;
    private int _disposed;

    internal ChromiumLease(ChromiumProfilePool pool, string profile, IChromiumEndpoint connection, ChromiumProfilePool.Entry entry)
    {
        _pool = pool;
        _profile = profile;
        _connection = connection;
        _entry = entry;
    }

    internal IChromiumEndpoint Connection => _connection;
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal ChromiumProfilePool.Selection Select(string target, string session, Func<bool> current, Func<Task> activate)
        => _entry.Select(this, target, session, current, activate);
    internal void WithdrawSelection() => _entry.Withdraw(this);
    internal Task<bool> ActivateSelectedAsync(ChromiumProfilePool.Selection selection, CancellationToken token)
        => _entry.ActivateSelectedAsync(this, selection, token);
    internal Task BootstrapActivationAsync(Func<Task> original, CancellationToken token)
        => _entry.BootstrapActivationAsync(this, original, token);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        _entry.Withdraw(this);
        return _pool.ReleaseAsync(_profile);
    }
}

/// <summary>
/// Shares one owned Chromium process across every standard tab that uses the same
/// canonical engine-isolated profile directory. Tab targets are distinct CDP page
/// targets inside that process, so closing one tab never kills another. Each
/// private tab already owns a distinct canonical profile root and therefore gets
/// its own process. The last lease release closes the process.
/// </summary>
internal sealed class ChromiumProfilePool
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Task> _closing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, IReadOnlyList<BrowserContentPackage>, CancellationToken, Task<IChromiumEndpoint>> _connect;

    internal ChromiumProfilePool(Func<string, CancellationToken, Task<IChromiumEndpoint>>? connect = null,
                                 ChromiumRuntimeResolver? resolver = null)
    {
        var r = resolver ?? ChromiumRuntimeResolver.Instance;
        if (connect != null) _connect = (profile, _, token) => connect(profile, token);
        else _connect = (profile, packages, token) => ChromiumConnection.StartAsync(
            profile,
            r.Find() ?? throw new PlatformNotSupportedException(
                "No Chromium runtime is available (bundled stage verification failed or no installed Chromium)."),
            token, packages);
    }

    // One entry already owns all leases of this exact browser process. Activation
    // is process-wide, not a per-tab viewport effect. Keep one immutable current
    // original selection and serialize every actual foreground-changing command
    // (including the initial blank-target bootstrap) in this same entry.
    internal sealed record Selection(ChromiumLease Owner, string Target, string Session,
        long Generation, Func<bool> Current, Func<Task> Activate);

    internal sealed class Entry
    {
        public int RefCount;
        public string? RuntimeManifest;
        public Task<IChromiumEndpoint>? Connecting;
        private readonly object _selectionGate = new();
        private readonly SemaphoreSlim _activationSerial = new(1, 1);
        private Selection? _selected;
        private long _selectionGeneration;

        internal Selection Select(ChromiumLease owner, string target, string session, Func<bool> current, Func<Task> activate)
        {
            ArgumentException.ThrowIfNullOrEmpty(target);
            ArgumentException.ThrowIfNullOrEmpty(session);
            lock (_selectionGate)
            {
                ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
                return _selected = new(owner, target, session, ++_selectionGeneration, current, activate);
            }
        }

        internal void Withdraw(ChromiumLease owner)
        {
            lock (_selectionGate)
            {
                // A delayed hide/close of A cannot invalidate the new selected B.
                if (!ReferenceEquals(_selected?.Owner, owner)) return;
                _selected = null;
                ++_selectionGeneration;
            }
        }

        private bool IsSelected(Selection request)
        {
            bool Matches()
            {
                lock (_selectionGate)
                    return ReferenceEquals(_selected, request) && _selectionGeneration == request.Generation &&
                        !request.Owner.IsDisposed;
            }
            // Never invoke a tab callback while holding the entry's selection gate.
            return Matches() && request.Current() && Matches();
        }

        private async Task<bool> ActivateCurrentWithinSerialAsync(Selection request)
        {
            if (!IsSelected(request)) return false;
            // The original correlated CDP command, once admitted, must settle before
            // a newer target can activate; don't cancel that observation and assume
            // a late foreground effect cannot arrive. Caller's selection may change
            // meanwhile, so its receipt is checked again after the actual command.
            await request.Activate().ConfigureAwait(false);
            return IsSelected(request);
        }

        internal async Task<bool> ActivateSelectedAsync(ChromiumLease owner, Selection request, CancellationToken token)
        {
            if (!ReferenceEquals(request.Owner, owner))
                throw new UnauthorizedAccessException("Retain the original Chromium selection lease.");
            await _activationSerial.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                return await ActivateCurrentWithinSerialAsync(request).ConfigureAwait(false);
            }
            finally { _activationSerial.Release(); }
        }

        // Target.createTarget creates a foreground target, and init must establish
        // capture on its own stable blank page before navigating. Neither temporary
        // step becomes a selection grant. Restore the latest actual selected sibling
        // before releasing this shared activation serial; any newer selection that
        // arrived during an in-flight command queues behind it and wins.
        internal async Task BootstrapActivationAsync(ChromiumLease owner, Func<Task> original, CancellationToken token)
        {
            await _activationSerial.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
                Exception? primary = null, restore = null;
                try { await original().ConfigureAwait(false); }
                catch (Exception failure) { primary = failure; }

                Selection? latest;
                lock (_selectionGate) latest = _selected;
                if (latest is not null && !ReferenceEquals(latest.Owner, owner))
                {
                    try { await ActivateCurrentWithinSerialAsync(latest).ConfigureAwait(false); }
                    catch (Exception failure) { restore = failure; }
                }
                if (primary is not null && restore is not null)
                    throw new AggregateException("Chromium original bootstrap and selected target restoration failed.", primary, restore);
                if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
                if (restore is not null) ExceptionDispatchInfo.Capture(restore).Throw();
                token.ThrowIfCancellationRequested();
            }
            finally { _activationSerial.Release(); }
        }
    }

    private async Task<IChromiumEndpoint> ConnectAfterCloseAsync(string profile, Task close,
        IReadOnlyList<BrowserContentPackage> packages, string? runtimeManifest, CancellationToken token)
    {
        await close.WaitAsync(token).ConfigureAwait(false);
        if (runtimeManifest != null)
        {
            var binary = await Task.Run(() => ExplicitChromiumRuntime.Find(runtimeManifest, requirePin: true), token)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("The attached Chromium package could not be verified.");
            return await ChromiumConnection.StartAsync(profile, binary, token, packages).ConfigureAwait(false);
        }
        return await _connect(profile, packages, token).ConfigureAwait(false);
    }

    public async Task<ChromiumLease> AcquireAsync(string profileDirectory, CancellationToken cancellationToken,
        IReadOnlyList<BrowserContentPackage>? packages = null, string? runtimeManifest = null)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("A canonical engine profile is required.", nameof(profileDirectory));
        var normalized = Path.GetFullPath(profileDirectory);
        Task<IChromiumEndpoint> connecting;
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(normalized, out var existing))
            {
                entry = new Entry { RuntimeManifest = runtimeManifest };
                _entries[normalized] = entry;
            }
            else entry = existing;
            if (entry.RuntimeManifest != runtimeManifest)
                throw new InvalidOperationException("Close Chromium tabs before switching packages.");
            entry.RefCount++;
            connecting = entry.Connecting ??= ConnectAfterCloseAsync(normalized,
                _closing.GetValueOrDefault(normalized, Task.CompletedTask), packages ?? [], runtimeManifest, cancellationToken);
        }

        try
        {
            var endpoint = await connecting.ConfigureAwait(false);
            return new ChromiumLease(this, normalized, endpoint, entry);
        }
        catch
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(normalized, out var retained) && ReferenceEquals(retained, entry) && ReferenceEquals(retained.Connecting, connecting))
                {
                    retained.RefCount--;
                    if (retained.RefCount <= 0) _entries.Remove(normalized);
                }
            }
            throw;
        }
    }

    internal async ValueTask ReleaseAsync(string profile)
    {
        IChromiumEndpoint? toClose = null;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_entries.TryGetValue(profile, out var entry))
            {
                entry.RefCount--;
                if (entry.RefCount <= 0)
                {
                    _entries.Remove(profile);
                    if (entry.Connecting is { IsCompletedSuccessfully: true })
                    {
                        toClose = entry.Connecting.Result;
                        _closing[profile] = released.Task;
                    }
                }
            }
        }
        if (toClose is null) return;
        try { await toClose.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            lock (_gate) _closing.Remove(profile);
            released.TrySetResult();
        }
    }
}
