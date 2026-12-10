using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Issued only by the Linux Chromium adapter after an unsuccessful
/// pre-handshake launch exited naturally and all acquired startup sources drained.</summary>
internal sealed class ChromiumPreHandshakeUnavailable(Exception original)
    : InvalidOperationException("Chromium could not start its local renderer.", original);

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
