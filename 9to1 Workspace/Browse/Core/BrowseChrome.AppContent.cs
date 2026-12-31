using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>A failed start whose exact returned owner subsequently released its resources.
/// The original fault remains inspectable and never becomes a successful launch.</summary>
public sealed record BrowseDrainedStartupFailure(BrowseAppContentRequest Request, Task OriginalInitialization);

public sealed partial class BrowseChrome
{
    private static readonly AppContentAddress HomeAddress = AppContentAddress.Parse("browse://home");
    private static readonly AppContentAddress NewTabAddress = AppContentAddress.Parse("browse://newtab");
    private readonly IBrowseAppContentFactory? _appContentFactory;
    private readonly IBrowseInternalContentFactory? _internalContentFactory;
    private readonly string _homeProfileId;

    private sealed class AppContentOwner(IBrowseAppContentSession session, BrowseAppContentRequest request,
        ContentTransition? admission)
    {
        public IBrowseAppContentSession Session { get; } = session;
        public BrowseAppContentRequest Request { get; } = request;
        public ContentTransition? Admission { get; } = admission;
        public Task? Initialization, Close;
        public Task? ReportedInitialization, ReportedClose;
        public Exception? CloseContractFailure;
        public EventHandler? Changed;
        public bool Published;
        public ContentCloseAttempt? Preparation;
    }

    private readonly List<(BrowseDrainedStartupFailure Record, ContentTransition? Admission)> _drainedStartupFailures = [];
    public IReadOnlyList<BrowseDrainedStartupFailure> DrainedStartupFailures
    { get { lock (_nativeSourceGate) return _drainedStartupFailures.Select(item => item.Record).ToArray(); } }

    private void ArchiveDrainedStartupFailure(AppContentOwner owner)
    {
        if (owner.Initialization is not { IsFaulted: true } original ||
            !ReferenceEquals(original, owner.ReportedInitialization) ||
            owner.Close is not { IsCompletedSuccessfully: true } ||
            !ReferenceEquals(owner.Close, owner.ReportedClose) || owner.CloseContractFailure is not null ||
            !owner.Session.CanRetireOriginalView) return;
        lock (_nativeSourceGate)
        {
            if (_contractSources.Contains(original) ||
                _drainedStartupFailures.Any(item => ReferenceEquals(item.Record.OriginalInitialization, original))) return;
            _drainedStartupFailures.Add((new(owner.Request, original), owner.Admission));
        }
    }

    // Only the completed failure of this exact admission, after proven cleanup, may
    // leave a retirement set. Replayed exceptions, cleanup siblings and contract
    // faults still block. The failed original remains in DrainedStartupFailures.
    private bool IsDrainedStartupSourceLocked(Task source)
    {
        if (source is not { IsFaulted: true } || source.Exception is not { } graph || _contractSources.Contains(source)) return false;
        foreach (var (record, admission) in _drainedStartupFailures)
        {
            if (!ReferenceEquals(source, record.OriginalInitialization) && !IsOwnedByAdmissionChain(admission, source)) continue;
            var originalLeaves = StartupFailureLeaves(record.OriginalInitialization.Exception!);
            var sourceLeaves = StartupFailureLeaves(graph);
            if (sourceLeaves.Count != 0 && sourceLeaves.All(originalLeaves.Contains)) return true;
        }
        foreach (var (settledSource, settledFailure, settledAdmission) in _settledEngineStartups)
        {
            if (ReferenceEquals(source, settledSource)) return true;
            if (!IsOwnedByAdmissionChain(settledAdmission, source)) continue;
            var sourceLeaves = StartupFailureLeaves(graph);
            if (sourceLeaves.Count != 0 && sourceLeaves.All(leaf => ReferenceEquals(leaf, settledFailure))) return true;
        }
        return false;
    }

    private static HashSet<Exception> StartupFailureLeaves(Exception graph)
    {
        var leaves = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Exception>(); pending.Push(graph);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current)) continue;
            if (current is AggregateException aggregate)
            {
                // An empty aggregate is still a distinct fault, never an empty proof.
                if (aggregate.InnerExceptions.Count == 0) leaves.Add(current);
                else foreach (var inner in aggregate.InnerExceptions) pending.Push(inner);
            }
            else leaves.Add(current);
        }
        return leaves;
    }

    private static bool IsHomeAddress(AppContentAddress address) => address.Namespace == AppContentNamespace.Browse
        && address.Authority == "home" && address.ResourceSegments.Count == 0;
    private bool IsOwnedCanvas(AppContentAddress address) => address.Namespace == AppContentNamespace.Browse
        && ((address.Authority is "home" or "newtab" && address.ResourceSegments.Count == 0)
            || BrowseOmniboxSearchRoute.TryParseView(address, out _, out _, out _)
            || (address.Authority == "home" && address.ResourceSegments.SequenceEqual(new[] { "library", "boards" }, StringComparer.Ordinal))
            || ((address.Authority == "home" && address.ResourceSegments is ["settings", _] or
                 ["settings", "settings-compaction", _] or ["hubs"] or ["hubs", "customise"] or ["explore"] or ["apps"] or ["briefing"] or ["specialists"] ||
                 address.Authority == "newtab" && address.ResourceSegments is ["customise"]) &&
                _internalContentFactory?.RecognizesNestedCanvas(address) == true)
            || (address.Authority == "home" && address.ResourceSegments.Count == 1
                && address.ResourceSegments[0] is "dashboard" or "models" or "events" or "settings" or "library"));
    private static bool TryStoredAddress(string value, out AppContentAddress? address)
    {
        if (string.Equals(value, "about:blank", StringComparison.OrdinalIgnoreCase))
        { address = NewTabAddress; return true; }
        if (!AppContentAddress.TryParse(value, out address)) return false;
        address = AppContentRouteMigration.Canonicalize(address!); return true;
    }

    public IBrowseAppContentSession? ObserveOriginalAppContent(Guid tabId)
    { ThrowIfDisposed(); return RequireTab(tabId).AppOwner?.Session; }
    public bool TryObserveOriginalAppContent(Guid tabId, out IBrowseAppContentSession? session)
    {
        lock (_nativeSourceGate)
        {
            if (_disposed || _tabs.FirstOrDefault(tab => tab.Id == tabId) is not { } tab)
            {
                session = null;
                return false;
            }
            session = tab.AppOwner?.Session;
            return true;
        }
    }
    public bool HasAppContent => _tabs.Any(tab => tab.AppOwner is not null);

    private readonly HashSet<Task> _contractSources = [];
    private void PinContractSource(Task? source)
    { if (source is not null) lock (_nativeSourceGate) { _contractSources.Add(source); _originalNativeSources.Add(source); } }
    private void RetainAppSource(Task source, ContentTransition? fence = null)
    { lock (_nativeSourceGate) { (fence ?? _executingContentTransition.Value)?.Retained.Add(source); _originalNativeSources.RemoveAll(task => task.IsCompletedSuccessfully && !_contractSources.Contains(task)); PruneAdmissionRefusalsLocked(_originalNativeSources); _originalNativeSources.Add(source); } }

    private bool RequiresPreview(AppContentAddress address) =>
        address.Namespace == AppContentNamespace.NativeApp && _appContentFactory?.PreviewRequired(address.Authority) == true;

    private const string PreviewGuidance = "Turn on Preview apps in Home → Apps, then reload this tab.";

    private async Task<AppContentOwner?> InitializeAppOwnerAsync(TabRuntime tab, AppContentAddress address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ThrowIfCannotAccept();
        if (RequiresPreview(address)) return null;
        if (_tabs.Sum(item => item.AppOwners.Count) >= 128)
            throw new InvalidOperationException("Browse retains unresolved original app owners. Retire this host before opening another app.");
        var request = new BrowseAppContentRequest(tab.Id, address, tab.ProfileId, tab.Privacy)
        {
            BoardPageRestoreHint = _tabSessionPersistence is not null && tab.Privacy == BrowserTabPrivacy.Standard &&
                tab.BoardPageRestoreHint is { } hint && hint.Matches(tab.Id, tab.ProfileId, address) ? hint : null
        };
        IBrowseAppContentSession? session;
        try
        {
            session = address.Namespace switch
            {
                AppContentNamespace.NativeApp => _appContentFactory?.CreateSession(request),
                AppContentNamespace.Browse when IsOwnedCanvas(address) => _internalContentFactory?.CreateSession(request),
                _ => throw new NotSupportedException("The content route is not registered in this host.")
            };
        }
        catch (Exception refusal)
        {
            // Witnessed by this chrome: this exact CreateSession call for this exact
            // request returned no session, so a trusted missing-binding proof acquired
            // nothing to retire. Every other route rejection and factory fault keeps its
            // ordinary conservative handling.
            TryWitnessAdmissionRefusal(refusal, request);
            throw;
        }
        if (session is null) return null;
        if (_tabs.SelectMany(item => item.AppOwners).Any(owner => ReferenceEquals(owner.Session, session)))
            throw new InvalidOperationException("The app factory reused an existing tab's content owner.");
        var owner = new AppContentOwner(session, request, _executingContentTransition.Value);
        tab.AppOwners.Add(owner); // retain before inspecting or starting the acquired owner
        if (session.Address != address) throw new UnauthorizedAccessException("The app changed the admitted content address.");
        session.StateChanged += owner.Changed = (_, _) => ObserveAppContentState(tab, owner);
        owner.Initialization = session.InitializeAsync(token) ?? throw new InvalidOperationException("The app supplied no original initialization task.");
        RetainAppSource(owner.Initialization);
        owner.ReportedInitialization = session.OriginalInitialization;
        if (owner.ReportedInitialization is not null) RetainAppSource(owner.ReportedInitialization);
        if (!ReferenceEquals(owner.Initialization, owner.ReportedInitialization))
        {
            PinContractSource(owner.Initialization); PinContractSource(owner.ReportedInitialization);
            throw new InvalidOperationException("The app did not retain its original initialization task.");
        }
        await owner.Initialization.ConfigureAwait(false);
        DemandContentAdmission(token);
        if (_nativeRetiring || _disposed || !_tabs.Contains(tab) || !session.IsPublicationCurrent)
            throw new UnauthorizedAccessException("The original app admission changed before publication.");
        if (session.Address.Namespace != address.Namespace || session.Address.Authority != address.Authority)
            throw new UnauthorizedAccessException("The app changed its owning content namespace.");
        return owner;
    }

    private async Task AttachAppContentAsync(TabRuntime tab, AppContentAddress address, CancellationToken token)
    {
        var owner = await InitializeAppOwnerAsync(tab, address, token).ConfigureAwait(false);
        ApplyAppContent(tab, address, owner);
    }

    /// <summary>Re-runs the selected native/tab-app content session through the exact same
    /// ownership chain. Web tabs still use the engine path; this is specifically for
    /// NativeApp content, where a host restart or a failed prepare made the view stale.</summary>
    public Task<BrowseChromeSnapshot> ReloadSelectedAppContentAsync(CancellationToken cancellationToken = default) =>
        RetainContentTransition(async () =>
        {
            var tab = SelectedRuntime();
            if (tab.Address.IsWeb) throw new InvalidOperationException("Web tabs still reload through the selected engine.");
            if (RequiresPreview(tab.Address))
            {
                _status = PreviewGuidance;
                return Publish();
            }
            // Reuse navigation's reversible save/preparation lease and acquire
            // a fresh same-factory owner before retiring the current view.
            await ReplaceAppContentAsync(tab, tab.Address, cancellationToken).ConfigureAwait(false);
            _status = tab.Status;
            return Publish();
        }, cancellationToken);

    private void ApplyAppContent(TabRuntime tab, AppContentAddress address, AppContentOwner? owner)
    {
        tab.ExpiredRestoredStacksFile = false;
        tab.AppOwner = owner; tab.Address = owner?.Session.Address ?? address;
        tab.BoardPageRestoreHint = owner is not null ? CaptureBoardPageHint(tab, owner.Session, tab.Address)
            : tab.BoardPageRestoreHint is { } retained && retained.Matches(tab.Id, tab.ProfileId, tab.Address) ? retained : null;
        tab.NativePage = Haven.Browser.BrowserNativePage.None;
        tab.Title = owner?.Session.Title ?? RegisteredAppTitle(address) ?? (IsHomeAddress(address) ? "Home" : address == NewTabAddress ? "New tab" : FormatAuthorityTitle(address.Authority));
        tab.IconKey = owner?.Session.IconKey ?? (IsHomeAddress(address) ? "home" : "apps");
        tab.EngineState = owner is null ? BrowseEngineState.Unsupported : BrowseEngineState.NativeApp;
        tab.CanGoBack = false; tab.CanGoForward = false; tab.IsLoading = false;
        tab.FindQuery = string.Empty; tab.ZoomPercent = 100; tab.HasOriginalCommittedPage = false;
        tab.Status = owner is null ? "This native content is not registered in the current host. Its route is retained." : tab.Title;
        tab.PausedPreview = owner is null && RequiresPreview(address) ? address : null;
        tab.RestoreGuidance = tab.PausedPreview is null ? null : PreviewGuidance;
        if (tab.RestoreGuidance is not null) tab.Status = "Preview apps are off.";
        if (owner is not null) owner.Published = true;
    }

    private BoardPageRestoreHint? CaptureBoardPageHint(TabRuntime tab,
        IBrowseAppContentSession session, AppContentAddress address)
    {
        if (_tabSessionPersistence is null || address.Namespace != AppContentNamespace.NativeApp || address.Authority != "boards" ||
            tab.Privacy != BrowserTabPrivacy.Standard || !session.IsPublicationCurrent ||
            session is not IBrowseBoardPageRestoreSource source) return null;
        var hint = source.BoardPageRestoreHint;
        return hint is not null && hint.Matches(tab.Id, tab.ProfileId, address) &&
            session.IsPublicationCurrent && session.Address == address ? hint : null;
    }

    private void ObserveAppContentState(TabRuntime tab, AppContentOwner owner)
    {
        if (_nativeRetiring || _disposed || !owner.Published || !ReferenceEquals(tab.AppOwner, owner) || !_tabs.Contains(tab)) return;
        var session = owner.Session;
        var persistedBefore = (tab.Address.Value, tab.Title, tab.BoardPageRestoreHint);
        if (!session.IsPublicationCurrent)
        {
            tab.EngineState = BrowseEngineState.Unsupported;
            tab.Status = (session as IBrowseAppUnavailableStatus)?.UnavailableStatus
                ?? "The original native app is no longer available. Its owner is retained.";
        }
        else
        {
            var address = session.Address;
            if (address.Namespace != tab.Address.Namespace || address.Authority != tab.Address.Authority) return;
            var hint = CaptureBoardPageHint(tab, session, address);
            if (!owner.Published || !ReferenceEquals(tab.AppOwner, owner) || !_tabs.Contains(tab) ||
                !session.IsPublicationCurrent || session.Address != address) return;
            tab.Address = address; tab.Title = session.Title; tab.IconKey = session.IconKey;
            tab.BoardPageRestoreHint = hint;
            tab.EngineState = BrowseEngineState.NativeApp; tab.Status = session.Title;
            tab.RestoreGuidance = null;
        }
        // Native presentation (for example a Chat model change) still publishes,
        // but must not rewrite the saved tab session when its persisted fields
        // are unchanged. Same-page block/caret updates do not persist Board metadata.
        if (persistedBefore != (tab.Address.Value, tab.Title, tab.BoardPageRestoreHint))
        {
            var originalSave = SaveTabsAsync(CancellationToken.None);
            RetainAppSource(originalSave);
        }
        Publish();
    }

    /// <summary>A bool-only observer cannot own a reversible lease. Acquire and
    /// abort it before returning, keeping the legacy caller safely retryable.</summary>
    public async Task<bool> TryPrepareToCloseAsync(CancellationToken token = default)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        var entries = new List<ContentCloseAttempt>();
        var failures = new List<Exception>();
        var accepted = true;
        try
        {
            foreach (var tab in _tabs.ToArray())
            {
                var entry = await AcquireContentCloseAsync(tab, token).ConfigureAwait(false);
                if (entry is null) { accepted = false; break; }
                entries.Add(entry);
            }
        }
        catch (Exception failure) { failures.Add(failure); }
        foreach (var entry in entries) await AbortContentCloseAsync(entry, failures).ConfigureAwait(false);
        ThrowCloseCauses(failures);
        return accepted;
    }

    private async Task ReleaseContentAsync(TabRuntime tab, AppContentOwner? retainedOwner = null, bool preservePendingHosts = false)
    {
        var failures = new List<Exception>();
        var pendingJoins = new List<Task>();
        try { pendingJoins.Add(ReleaseHostAsync(tab)); } catch (Exception failure) { failures.Add(failure); }
        if (!preservePendingHosts)
            foreach (var pending in tab.PendingHosts.ToArray())
            {
                try
                {
                    if (!tab.PendingHostCloses.TryGetValue(pending, out var close))
                    { close = pending.DisposeAsync().AsTask(); tab.PendingHostCloses.Add(pending, close); RetainAppSource(close); }
                    pendingJoins.Add(close);
                }
                catch (Exception failure) { failures.Add(failure); }
            }
        var owners = tab.AppOwners.Where(owner => !ReferenceEquals(owner, retainedOwner)).ToArray();
        // Start every actual close before awaiting any initialization or close:
        // an owner may release its pending initialization only when close begins.
        foreach (var owner in owners)
        {
            try
            {
                if (owner.Close is null)
                {
                    owner.Published = false;
                    if (owner.Changed is not null) owner.Session.StateChanged -= owner.Changed;
                    owner.Close = owner.Session.CloseAndDrainAsync() ?? throw new InvalidOperationException("The app supplied no original close task.");
                    RetainAppSource(owner.Close);
                    try
                    {
                        owner.ReportedClose = owner.Session.OriginalClose;
                        if (owner.ReportedClose is not null) RetainAppSource(owner.ReportedClose);
                        if (!ReferenceEquals(owner.Close, owner.ReportedClose))
                            owner.CloseContractFailure = new InvalidOperationException("The app did not retain its original close task.");
                    }
                    catch (Exception failure) { owner.CloseContractFailure = failure; }
                }
                pendingJoins.Add(owner.Close);
                if (owner.ReportedClose is not null) pendingJoins.Add(owner.ReportedClose);
                if (owner.CloseContractFailure is not null) failures.Add(owner.CloseContractFailure);
            }
            catch (Exception failure) { failures.Add(failure); }
        }
        foreach (var source in pendingJoins.Distinct())
            try { await source.ConfigureAwait(false); } catch (Exception failure) { AddCloseCauses(failures, source, failure); }
        foreach (var owner in owners)
            if (owner.Close is { IsCompletedSuccessfully: true } && owner.CloseContractFailure is null)
            {
                if (!owner.Session.CanRetireOriginalView) failures.Add(new InvalidOperationException("The original app still owns its native view after close."));
                else { ArchiveDrainedStartupFailure(owner); tab.AppOwners.Remove(owner); }
            }
        if (!preservePendingHosts)
            foreach (var pending in tab.PendingHostCloses.Where(pair => pair.Value.IsCompletedSuccessfully).Select(pair => pair.Key).ToArray())
            { tab.PendingHosts.Remove(pending); tab.PendingHostCloses.Remove(pending); }
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Browse retained original content retirement failures.", failures);
        tab.AppOwner = null;
    }
}
