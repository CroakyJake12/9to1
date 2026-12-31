using Haven.Browser;
using Haven.Core;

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

    // This is a receipt of the already observed original native main-document
    // commit, not a claim that the engine paused popup creation or that a page
    // event originated from a human. Retain the existing canonical site policy.
    private sealed record OriginalPopupDocument(Uri Address, long Epoch);
    private sealed record OriginalPopupAdmission(TabRuntime Opener, IBrowseEngineTab Host, Uri RequestedAddress,
        OriginalPopupDocument? Document, long NavigationGeneration, string ProfileId, BrowserTabPrivacy Privacy,
        BrowseEngineKind Engine, string Group, BrowserSitePermissionDecision? IssuedDecision = null,
        BrowserSitePermissionStore? PermissionStore = null);
    private sealed class OriginalPopupAdoptionRefused(OriginalPopupAdmission admission, BrowserPopupAssessment assessment)
        : InvalidOperationException(assessment.Reason)
    {
        internal OriginalPopupAdmission Admission { get; } = admission;
        internal BrowserPopupAssessment Assessment { get; } = assessment;
    }

    private static void InvalidateOriginalPopupDocumentLocked(TabRuntime tab)
    {
        ++tab.OriginalPopupDocumentEpoch;
        tab.OriginalPopupPage = null;
    }

    private static void RecordOriginalPopupDocumentLocked(TabRuntime tab, Uri address)
        => tab.OriginalPopupPage = new(address, ++tab.OriginalPopupDocumentEpoch);

    // A fragment-only transition on the same committed document does not change
    // its origin or path/query (Gecko observes that without another load commit).
    // A changed path/query without an actual new commit is not a new receipt.
    private static bool MatchesOriginalPopupDocumentAddress(Uri? observed, Uri committed) =>
        observed is { IsAbsoluteUri: true } && observed.Scheme is ("http" or "https") &&
        committed.IsAbsoluteUri && observed.GetLeftPart(UriPartial.Query) == committed.GetLeftPart(UriPartial.Query);

    private bool IsOriginalPopupCurrentLocked(OriginalPopupAdmission notice) =>
        !_nativeRetiring && !_disposed && _tabs.Contains(notice.Opener) &&
        ReferenceEquals(notice.Opener.Host, notice.Host) && notice.Opener.OriginalHostClose is null &&
        notice.Document is { } document && ReferenceEquals(notice.Opener.OriginalPopupPage, document) &&
        notice.Opener.OriginalPopupDocumentEpoch == document.Epoch &&
        notice.Opener.HasOriginalCommittedPage && !notice.Opener.IsLoading &&
        notice.Opener.EngineState == BrowseEngineState.Ready &&
        MatchesOriginalPopupDocumentAddress(notice.Opener.Address.WebUri, document.Address) &&
        notice.Opener.NavigationGeneration == notice.NavigationGeneration &&
        notice.Opener.ProfileId == notice.ProfileId && notice.Opener.Privacy == notice.Privacy &&
        notice.Opener.Engine == notice.Engine && notice.Opener.Group == notice.Group;

    private static bool PopupHostStateMatches(OriginalPopupAdmission notice, BrowserSnapshot? state) =>
        notice.Document is { } document && state is { IsLoading: false, Address: { } address } &&
        MatchesOriginalPopupDocumentAddress(address, document.Address);

    private BrowserSnapshot? ObserveOriginalPopupHostState(OriginalPopupAdmission notice)
    {
        lock (_nativeSourceGate) if (!IsOriginalPopupCurrentLocked(notice)) return null;
        // Do not hold the Chrome gate while reading the renderer's own state lock.
        // The canonical receipt is revalidated under the gate at actual tab admission.
        try { return notice.Host.State; }
        catch (ObjectDisposedException)
        {
            lock (_nativeSourceGate) if (!IsOriginalPopupCurrentLocked(notice)) return null;
            throw;
        }
    }

    private static BrowserPopupAssessment RefuseStaleOriginalPopup() => new(BrowserPopupDisposition.BlockUnsafe,
        "Popup blocked because its original committed page is unavailable or has changed.");

    private BrowserPopupAssessment AssessOriginalPopupLocked(OriginalPopupAdmission notice, BrowserSnapshot? state)
    {
        if (!IsOriginalPopupCurrentLocked(notice) || !PopupHostStateMatches(notice, state) ||
            notice.Document is not { } document)
            return RefuseStaleOriginalPopup();
        if (notice.IssuedDecision is not { } issued)
            return new(BrowserPopupDisposition.BlockAsk,
                "Popup blocked because the original page's site permission receipt is unavailable. Reopen its tab and retry the action.");
        var originalDecision = BrowserNativeRequestPolicy.AssessPopup(document.Address, notice.RequestedAddress, issued);
        if (!originalDecision.IsAllowed) return originalDecision; // never upgrade a previously refused notice
        // Exact original tab-local private permission or the already resolved
        // original profile's existing permission store. No selected-tab lookup.
        var current = notice.Privacy == BrowserTabPrivacy.Private
            ? ReadPrivatePermission(notice.Opener, document.Address, BrowserSitePermissionKind.WindowManagement)
            : notice.PermissionStore?.GetDecision(document.Address, BrowserSitePermissionKind.WindowManagement)
                ?? BrowserSitePermissionDecision.Ask;
        return BrowserNativeRequestPolicy.AssessPopup(document.Address, notice.RequestedAddress, current);
    }

    private BrowserPopupAssessment AssessOriginalPopup(OriginalPopupAdmission notice)
    {
        var state = ObserveOriginalPopupHostState(notice);
        lock (_nativeSourceGate) return AssessOriginalPopupLocked(notice, state);
    }

    private void CaptureOriginalPopupCallback(TabRuntime tab, IBrowseEngineTab original, Uri requestedAddress)
    {
        OriginalPopupAdmission notice;
        lock (_nativeSourceGate)
        {
            if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab)) return;
            notice = new(tab, original, requestedAddress, tab.OriginalPopupPage, tab.NavigationGeneration,
                tab.ProfileId, tab.Privacy, tab.Engine, tab.Group);
        }
        try
        {
            if (notice.Document is { } document && PopupHostStateMatches(notice, ObserveOriginalPopupHostState(notice)))
            {
                // An unsafe destination/requester cannot require a store lookup.
                // Capture only an already resolved canonical profile store; lazy
                // opening can quarantine a corrupt store and must not happen in
                // this unsolicited native notice before managed admission.
                var preflight = BrowserNativeRequestPolicy.AssessPopup(document.Address, requestedAddress,
                    BrowserSitePermissionDecision.Ask);
                if (preflight.Disposition == BrowserPopupDisposition.BlockUnsafe)
                    notice = notice with { IssuedDecision = BrowserSitePermissionDecision.Ask };
                else if (notice.Privacy == BrowserTabPrivacy.Private)
                    notice = notice with { IssuedDecision = ReadPrivatePermission(tab, document.Address, BrowserSitePermissionKind.WindowManagement) };
                else if (AlreadyResolvedPermissionStore(notice.ProfileId) is { } store)
                    notice = notice with { IssuedDecision = store.GetDecision(document.Address, BrowserSitePermissionKind.WindowManagement), PermissionStore = store };
            }
        }
        catch (Exception failure)
        {
            // A real permission/host source error is retained as an actual fault,
            // not mislabeled as a harmless stale/denied result.
            CaptureOriginalNativeCallback(tab, original, () => Task.FromException(failure));
            return;
        }
        CaptureOriginalNativeCallback(tab, original, () => HandlePopupFromAsync(notice));
    }

    public Task? OriginalClose { get { lock (_nativeSourceGate) return _originalChromeClose; } }
    public IReadOnlyList<Task> OriginalNativeSources { get { lock (_nativeSourceGate) return _originalNativeSources.ToArray(); } }
    private void ObserveOriginalNativeState(TabRuntime tab, IBrowseEngineTab original, BrowserSnapshot snapshot)
    {
        lock (_nativeSourceGate)
        {
            if (_nativeRetiring || _disposed || !ReferenceEquals(tab.Host, original) || !_tabs.Contains(tab)) return;
            // Loading or a changed/unavailable main address cannot keep an old
            // document's popup permission receipt. Same-URI reload also retires it.
            if (snapshot.IsLoading || (tab.OriginalPopupPage is { } page &&
                !MatchesOriginalPopupDocumentAddress(snapshot.Address, page.Address)))
                InvalidateOriginalPopupDocumentLocked(tab);
            ApplyHostState(tab, snapshot);
            if (snapshot.IsLoading) tab.HasOriginalCommittedPage = false;
            _status = tab.Status;
        }
        Publish();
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
            // Every actual observed commit has a new receipt, including a same-URI
            // document replacement. A stale commit must not mint popup authority.
            if (tab.OriginalHostClose is null && !tab.IsLoading &&
                MatchesOriginalPopupDocumentAddress(tab.Address.WebUri, snapshot.Address))
                RecordOriginalPopupDocumentLocked(tab, snapshot.Address);
            else InvalidateOriginalPopupDocumentLocked(tab);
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
    private bool IsEngineAvailable(BrowseEngineKind engine) => HasRuntimeFor(engine) || EngineAvailable &&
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
        HasRuntimeFor(engine) || _engineFactory is IBrowseEngineAvailability availability && availability.IsEngineSupported(engine);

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
