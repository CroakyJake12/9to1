using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Issued only by the Linux Chromium adapter after an unsuccessful
/// pre-handshake launch exited naturally and all acquired startup sources drained.</summary>
internal sealed class ChromiumPreHandshakeUnavailable(Exception original, bool sandboxUnavailable = false)
    : InvalidOperationException("Chromium could not start its local renderer.", original)
{
    internal string Guidance => sandboxUnavailable
        ? "Chromium couldn’t start its security sandbox. Repair or update the 9to1 installation, then retry. Your address has been kept."
        : "Chromium stopped before the page could open. Retry or choose another available engine.";
}

public sealed partial class BrowseChrome
{
    // Keep the exact failed operation inspectable, but not a shutdown obstacle
    // after its factory proved cleanup and this tab restored its prior engine.
    private readonly List<(Task Source, ChromiumPreHandshakeUnavailable Failure)> _drainedEngineStartups = [];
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

    private bool TrySettleRestoredEngineStartup(EngineStartupAttempt? startup, Exception failure)
    {
        if (startup?.Factory is null) return false;
        lock (_nativeSourceGate)
        {
            if (_executingContentTransition.Value is not { } admission ||
                startup.Factory is not { Exception: { InnerExceptions.Count: 1 } graph } source ||
                !ReferenceEquals(graph.InnerExceptions[0], failure) ||
                !admission.Retained.Contains(source) || !_originalContentTransitions.Contains(source) ||
                _contractSources.Contains(source) || _settledEngineStartups.Count >= 128 ||
                _settledEngineStartups.Any(item => ReferenceEquals(item.Source, source))) return false;
            _settledEngineStartups.Add((source, failure, admission));
            _originalContentTransitions.Remove(source);
            return true;
        }
    }

    // ReplaceAppContentAsync also retains the factory task via RetainAppSource;
    // a settled drained startup must leave that list too, or close would
    // re-fault on a failure the factory already drained cleanly.
    private bool TrySettleDrainedChromiumStartup(EngineStartupAttempt startup, ChromiumPreHandshakeUnavailable failure)
    {
        if (!TrySettleRestoredChromiumStartup(startup, failure)) return false;
        lock (_nativeSourceGate)
        {
            if (startup.Factory is { } source) _originalNativeSources.Remove(source);
        }
        return true;
    }

    private bool TrySettleRestoredChromiumStartup(EngineStartupAttempt startup, ChromiumPreHandshakeUnavailable failure)
    {
        lock (_nativeSourceGate)
        {
            if (_executingContentTransition.Value is not { } admission ||
                startup.Factory is not { Exception: { InnerExceptions.Count: 1 } graph } source ||
                !ReferenceEquals(graph.InnerExceptions[0], failure) ||
                !admission.Retained.Contains(source) || !_originalContentTransitions.Contains(source) ||
                _contractSources.Contains(source) || _drainedEngineStartups.Count >= 128 ||
                _drainedEngineStartups.Any(item => ReferenceEquals(item.Failure, failure))) return false;
            _drainedEngineStartups.Add((source, failure));
            _originalContentTransitions.Remove(source);
            return true;
        }
    }
}
