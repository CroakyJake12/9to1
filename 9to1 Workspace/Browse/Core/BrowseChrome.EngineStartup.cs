using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Implemented only by an engine adapter that proved a failed pre-handshake
/// startup drained every process/session source it acquired. The message is truthful
/// user guidance for the tab's retained destination or restored previous engine.</summary>
internal interface IEnginePreHandshakeUnavailable
{
    string Guidance { get; }
}

/// <summary>Issued only by the Linux Chromium adapter after an unsuccessful
/// pre-handshake launch exited naturally and all acquired startup sources drained.</summary>
internal sealed class ChromiumPreHandshakeUnavailable(Exception original, bool sandboxUnavailable = false)
    : InvalidOperationException("Chromium could not start its local renderer.", original), IEnginePreHandshakeUnavailable
{
    internal string Guidance => sandboxUnavailable
        ? "Chromium couldn’t start its security sandbox. Repair or update the 9to1 installation, then retry. Your address has been kept."
        : "Chromium stopped before the page could open. Retry or choose another available engine.";
    string IEnginePreHandshakeUnavailable.Guidance => Guidance;
}

public sealed partial class BrowseChrome
{
    // Keep the exact failed operation inspectable, but not a shutdown obstacle
    // after its factory proved cleanup and this tab restored its prior engine.
    private readonly List<(Task Source, Exception Failure)> _drainedEngineStartups = [];
    public IReadOnlyList<Task> DrainedEngineStartupFailures
    {
        get { lock (_nativeSourceGate) return _drainedEngineStartups.Select(item => item.Source).ToArray(); }
    }

    private sealed class EngineStartupAttempt
    {
        public Task<IBrowseEngineTab>? Factory { get; set; }
    }

    // Generic counterpart for any engine factory that faulted before returning a host:
    // once the previous backend is restored and the caller receives the exact failure,
    // the attempt stays inspectable here but must not poison a later close. Preference
    // persistence failures are not settled (the factory task did not fault with them).
    private readonly List<(Task Source, Exception Failure, ContentTransition? Admission)> _settledEngineStartups = [];
    public IReadOnlyList<Task> SettledEngineStartupFailures
    {
        get { lock (_nativeSourceGate) return _settledEngineStartups.Select(item => item.Source).ToArray(); }
    }

    // The exact factory task must still be the retained startup source, its complete
    // task fault graph must be the single genuine failure instance the caller observed,
    // and (when an admission is live) the admission must own the retained source.
    private bool CanSettleEngineStartupLocked(EngineStartupAttempt? startup, Exception failure,
        out Task source, out ContentTransition? admission)
    {
        source = null!;
        admission = _executingContentTransition.Value;
        if (startup?.Factory is not { Exception: { InnerExceptions.Count: 1 } graph } actual ||
            !ReferenceEquals(graph.InnerExceptions[0], failure) ||
            _contractSources.Contains(actual) ||
            !_originalContentTransitions.Contains(actual) ||
            admission is not null && !admission.Retained.Contains(actual)) return false;
        source = actual;
        return true;
    }

    private bool TrySettleRestoredEngineStartup(EngineStartupAttempt? startup, Exception failure)
    {
        // The general path requires a restored previous host. Never settle
        // an aggregate that can carry a distinct cleanup or rollback failure.
        if (startup?.Factory is null || failure is AggregateException or OperationCanceledException ||
            _executingContentTransition.Value is null) return false;
        lock (_nativeSourceGate)
        {
            if (!CanSettleEngineStartupLocked(startup, failure, out var source, out var admission) ||
                _settledEngineStartups.Count >= 128 ||
                _settledEngineStartups.Any(item => ReferenceEquals(item.Source, source))) return false;
            _settledEngineStartups.Add((source, failure, admission));
            _originalContentTransitions.Remove(source);
            _originalNativeSources.Remove(source);
            return true;
        }
    }

    // A pre-handshake failure proved the adapter drained every acquired source. It is
    // settled both as a drained diagnostic and as a generic restored startup, so any
    // outer action task carrying only this exact failure never poisons close.
    private bool TrySettleDrainedEngineStartup(EngineStartupAttempt? startup, Exception failure)
    {
        if (startup?.Factory is null || failure is not IEnginePreHandshakeUnavailable) return false;
        lock (_nativeSourceGate)
        {
            if (!CanSettleEngineStartupLocked(startup, failure, out var source, out var admission) ||
                _drainedEngineStartups.Count >= 128 ||
                _drainedEngineStartups.Any(item => ReferenceEquals(item.Source, source) ||
                    ReferenceEquals(item.Failure, failure)) ||
                _settledEngineStartups.Count >= 128 ||
                _settledEngineStartups.Any(item => ReferenceEquals(item.Source, source))) return false;
            _settledEngineStartups.Add((source, failure, admission));
            _drainedEngineStartups.Add((source, failure));
            _originalContentTransitions.Remove(source);
            _originalNativeSources.Remove(source);
            return true;
        }
    }
}
