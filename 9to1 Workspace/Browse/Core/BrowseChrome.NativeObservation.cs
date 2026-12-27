using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Optional installed-factory observation: one available backend must
/// not falsely certify a different engine. Existing factories remain compatible.</summary>
public interface IBrowseEngineAvailability
{
    bool IsEngineSupported(BrowseEngineKind engine);
    string UnsupportedReasonFor(BrowseEngineKind engine);
}

/// <summary>Actual native page completion, using the existing BrowserSnapshot
/// contract. A requested URL alone is not a committed visit.</summary>
public interface IBrowseEngineRetirementGuard
{
    void DemandExternalJoin();
}

public interface IBrowseOriginalPageCommitSource
{
    event EventHandler<BrowserSnapshot>? PageCommitted;

    /// <summary>A page can finish loading before a newly launched host is attached.
    /// Return only a completed, still-current main-frame address, never an intent.</summary>
    Uri? CompletedMainFrame => null;
}

public sealed partial class BrowseChrome
{
    /// <summary>Observes the SAME source-owned engine object for a current tab.
    /// This is an identity observation, not permission to create another renderer
    /// or access another profile. Browse retains engine lifetime ownership.</summary>
    private static readonly AsyncLocal<BrowseChrome?> LogicalNativeSource = new();
    private readonly object _nativeSourceGate = new();
    private readonly List<Task> _originalNativeSources = [];
    private bool _nativeRetiring;
    private Task? _originalChromeClose, _lastOriginalPageCommit;
    public Task? OriginalClose { get { lock (_nativeSourceGate) return _originalChromeClose; } }
    public IReadOnlyList<Task> OriginalNativeSources { get { lock (_nativeSourceGate) return _originalNativeSources.ToArray(); } }
    private void ObserveOriginalNativeState(TabRuntime tab, IBrowseEngineTab original, BrowserSnapshot snapshot)
    {
        if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab)) return;
        ApplyHostState(tab, snapshot);
        if (snapshot.IsLoading) tab.HasOriginalCommittedPage = false;
        _status = tab.Status; Publish();
    }
    private void CaptureOriginalNativeCallback(TabRuntime tab, IBrowseEngineTab original, Func<Task> callback)
    {
        lock (_nativeSourceGate)
        {
            if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab)) return;
            _originalNativeSources.RemoveAll(source => source.IsCompletedSuccessfully && !_contractSources.Contains(source));
            PruneAdmissionRefusalsLocked(_originalNativeSources);
            if (_originalNativeSources.Count >= 128) throw new InvalidOperationException("Browse retains unresolved original native callbacks.");
            ContentTransition admission;
            try { admission = AdmitContentTransition(); }
            catch (Exception refusal)
            {
                // This actual callback was refused by the reversible barrier. Keep
                // its explicit admission fault; never silently drop acquired work.
                _originalNativeSources.Add(Task.FromException(refusal));
                return;
            }
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var driver = RunOriginalNativeCallbackAsync(start.Task, callback, admission);
            _originalNativeSources.Add(driver); start.SetResult();
        }
    }
    private async Task RunOriginalNativeCallbackAsync(Task start, Func<Task> callback, ContentTransition admission)
    {
        var prior = LogicalNativeSource.Value; LogicalNativeSource.Value = this;
        try
        {
            await start.ConfigureAwait(false);
            var original = callback() ?? throw new InvalidOperationException("The native callback did not issue its original task.");
            lock (_nativeSourceGate) _originalNativeSources.Add(original);
            await original.ConfigureAwait(false);
        }
        finally { LogicalNativeSource.Value = prior; admission.Dispose(); }
    }
    private void CaptureOriginalPageCommit(TabRuntime tab, IBrowseEngineTab original, BrowserSnapshot snapshot)
    {
        if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab) ||
            snapshot.IsLoading || snapshot.Address is not { Scheme: "http" or "https" }) return;
        var originalTabState = CaptureStandardTabs();
        var originalClosedTabState = CaptureClosedTabs(originalTabState.Select(item => item.Id).ToHashSet());
        TaskCompletionSource start;
        lock (_nativeSourceGate)
        {
            if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab)) return;
            _originalNativeSources.RemoveAll(source => source.IsCompletedSuccessfully && !_contractSources.Contains(source));
            PruneAdmissionRefusalsLocked(_originalNativeSources);
            if (_originalNativeSources.Count >= 128) throw new InvalidOperationException("Browse retains unresolved native history sources.");
            start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            tab.HasOriginalCommittedPage = true;
            tab.ZoomPercent = 100;
            var driver = PersistOriginalCommitAsync(start.Task, _lastOriginalPageCommit, snapshot, tab.Privacy,
                originalTabState, originalClosedTabState, PersistedSelectedTabId());
            _lastOriginalPageCommit = driver;
            _originalNativeSources.Add(driver);
        }
        // Publish outside the gate: StateChanged observers may read OriginalClose /
        // OriginalNativeSources from another thread, and those getters take this
        // gate. Publishing while holding it inverted the lock order and blocked
        // cross-thread lifetime observation until the observer returned.
        try { Publish(); }
        catch (Exception failure) { start.SetException(failure); throw; }
        finally { start.TrySetResult(); }
    }
    private async Task PersistOriginalCommitAsync(Task start, Task? previousOriginalCommit, BrowserSnapshot snapshot, Haven.Core.BrowserTabPrivacy privacy,
        BrowserTabState[] originalTabState, IReadOnlyList<BrowseClosedTabProjection> originalClosedTabState, Guid? selectedTabId)
    {
        await start.ConfigureAwait(false);
        if (previousOriginalCommit is not null) await previousOriginalCommit.ConfigureAwait(false);
        var originalVisit = _data.RecordVisitAsync(snapshot.Title, snapshot.Address!.ToString(), privacy == Haven.Core.BrowserTabPrivacy.Private, CancellationToken.None);
        lock (_nativeSourceGate) _originalNativeSources.Add(originalVisit);
        await originalVisit.ConfigureAwait(false);
        var originalSession = SaveTabProjectionAsync(originalTabState, selectedTabId,
            originalClosedTabState, CancellationToken.None);
        lock (_nativeSourceGate) _originalNativeSources.Add(originalSession);
        await originalSession.ConfigureAwait(false);
        if (!_nativeRetiring && !_disposed) Publish();
    }
    private bool IsEngineAvailable(BrowseEngineKind engine) => EngineAvailable &&
        (_engineFactory is not IBrowseEngineAvailability availability || availability.IsEngineSupported(engine));
    private string EngineUnavailableReason(BrowseEngineKind engine) =>
        _engineFactory is IBrowseEngineAvailability availability ? availability.UnsupportedReasonFor(engine) : EngineUnsupportedReason;

    /// <summary>The first message line of a retained failure, for tab status. Restore close-outs
    /// promised "retain the exact cause"; without this the owner could only see that something
    /// failed, never why, and the loop could not diagnose the real admission fault.</summary>
    internal static string FirstLine(Exception failure)
    {
        while (failure is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
            failure = aggregate.InnerExceptions[0];
        var line = failure?.Message ?? "an unknown failure";
        var first = line.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? failure?.GetType().Name ?? "Unknown error";
        return SimplifyNestedErrorText(first);
    }

    private static string SimplifyNestedErrorText(string text)
    {
        var current = text.Trim();
        // Peel repeated AggregateException wrappers serialized inside Message strings.
        for (var i = 0; i < 6; i++)
        {
            const string prefix = "One or more errors occurred. (";
            if (current.StartsWith(prefix, StringComparison.Ordinal) && current.EndsWith(")", StringComparison.Ordinal))
            {
                current = current[prefix.Length..^1].Trim();
                continue;
            }
            var idx = current.IndexOf(" (" + prefix, StringComparison.Ordinal);
            if (idx > 0 && current.EndsWith(")", StringComparison.Ordinal))
            {
                var inner = current[(idx + 2 + prefix.Length)..^1].Trim();
                if (!string.IsNullOrWhiteSpace(inner))
                {
                    current = inner;
                    continue;
                }
            }
            break;
        }
        return current;
    }

    // Native failures can contain personal paths, URIs and provider payloads.
    // Keep the exception with its owner. Diagnostics show the category and a
    // bounded component code, never the original provider or document text.
    private static string DescribeAppFailure(Exception failure)
    {
        var cause = failure.GetBaseException();
        var line = FirstLine(cause);
        var code = System.Text.RegularExpressions.Regex.Match(line, @"\bCUI[A-Z]?\d{3,4}\b",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (code.Success) return $"A control in the app couldn’t load ({code.Value}).";
        return cause switch
        {
            FileNotFoundException or DirectoryNotFoundException => "The saved location is no longer available.",
            UnauthorizedAccessException => "The app couldn’t verify access for the current profile.",
            OperationCanceledException => "Opening the app was cancelled.",
            NotSupportedException => "This app cannot open the selected location.",
            InvalidDataException => "The app couldn’t read its saved data.",
            _ => $"The app couldn’t start ({cause.GetType().Name})."
        };
    }

    internal static string BuildRestoreFailureStatus(Exception failure) => DescribeAppFailure(failure);

    /// <summary>Appends a cleanup failure reason to the status string, deduplicating
    /// when the cleanup reason matches or already contains the start reason. Extracted from
    /// InitializeRuntimeContentAsync for testability.</summary>
    internal static string AppendCleanupFailure(string status, Exception startFailure, Exception cleanupFailure)
    {
        var startLine = FirstLine(startFailure);
        var cleanupLine = FirstLine(cleanupFailure);
        if (cleanupLine != startLine && !cleanupLine.Contains(startLine, StringComparison.Ordinal)
            && !startLine.Contains(cleanupLine, StringComparison.Ordinal))
            status += " The app also had trouble closing.";
        return status;
    }

    /// <summary>Read-only per-engine capability probe: true only when the
    /// installed factory exposes typed <see cref="IBrowseEngineAvailability"/> and
    /// reports that EXACT engine supported. Fail-closed — a factory without a
    /// per-engine capability signal is treated as unknown, never as a basis for a
    /// fallback offer. Legacy private admission semantics are untouched.</summary>
    public bool QueryEngineCapability(BrowseEngineKind engine) =>
        _engineFactory is IBrowseEngineAvailability availability && availability.IsEngineSupported(engine);

    public BrowserSitePermissionDecision ObserveOriginPermission(Guid tabId, IBrowseEngineTab originalEngine,
        Uri origin, BrowserSitePermissionKind kind)
    {
        ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(origin);
        if (_nativeRetiring) return BrowserSitePermissionDecision.Deny;
        var tab = RequireTab(tabId);
        if (!ReferenceEquals(tab.Host, originalEngine) || tab.EngineState != BrowseEngineState.Ready ||
            origin.Scheme is not ("http" or "https") || !tab.Address.IsWeb ||
            !string.Equals(origin.GetLeftPart(UriPartial.Authority), tab.Address.WebUri!.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return BrowserSitePermissionDecision.Deny;
        return GetPermission(tab, kind);
    }

    public IBrowseEngineTab? ObserveOriginalEngine(Guid tabId)
    {
        ThrowIfDisposed();
        var tab = RequireTab(tabId);
        return tab.Host;
    }

    public bool TryObserveOriginalEngine(Guid tabId, out IBrowseEngineTab? engine)
    {
        lock (_nativeSourceGate)
        {
            if (_disposed || _tabs.FirstOrDefault(tab => tab.Id == tabId) is not { } tab)
            {
                engine = null;
                return false;
            }
            engine = tab.Host;
            return true;
        }
    }
}
