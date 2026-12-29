using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseChrome
{
    /// <summary>Opaque witness for this chrome's exact selected, drained, missing saved Board.
    /// Identity metadata is not a Files read capability or a request to open a revision.</summary>
    public sealed record SavedLocationSource
    {
        internal SavedLocationSource(BrowseAppContentRequest request, object runtime,
            BrowseDrainedStartupFailure failure, long generation, long selection, long paneRevision, string group)
        {
            Request = request; Runtime = runtime; Failure = failure;
            Generation = generation; Selection = selection; PaneRevision = paneRevision; Group = group;
        }

        public BrowseAppContentRequest Request { get; }
        internal object Runtime { get; }
        internal BrowseDrainedStartupFailure Failure { get; }
        internal long Generation { get; }
        internal long Selection { get; }
        internal long PaneRevision { get; }
        internal string Group { get; }
    }

    private sealed record SavedLocationOpening(SavedLocationSource Source, AppContentAddress Destination,
        Func<BrowseAppContentRequest, AppContentAddress?> ResolveOriginalFolder,
        CancellationToken AppLifetime, CancellationToken WindowLifetime);

    private sealed class SavedLocationRefused(SavedLocationOpening opening) : Exception
    {
        internal SavedLocationOpening Opening { get; } = opening;
    }

    /// <summary>Only the actual failed deferred restoration with verified drained startup
    /// provenance qualifies. No displayed error text, cached row or generic fault is authority.</summary>
    public SavedLocationSource? CaptureMissingSavedBoardLocation(BrowseTabSnapshot selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        lock (_nativeSourceGate)
        {
            if (_disposed || _nativeRetiring || _windowPreparation is not null ||
                _selectedTabId != selected.Id || selected.EngineState != BrowseEngineState.Unsupported ||
                _tabs.FirstOrDefault(tab => tab.Id == selected.Id) is not { } tab ||
                !tab.Address.Equals(selected.Address) || tab.ProfileId != selected.ProfileId ||
                tab.Privacy != selected.Privacy || FindMissingSavedBoardFailureLocked(tab) is not { } failure)
                return null;
            return new(failure.Request, tab, failure, tab.NavigationGeneration,
                Volatile.Read(ref _selectionRequestVersion), _paneLayoutRevision, tab.Group);
        }
    }

    private BrowseDrainedStartupFailure? FindMissingSavedBoardFailureLocked(TabRuntime tab)
    {
        var address = tab.Address;
        // Only the original cold restore, not a later replacement/navigation, can
        // carry this proof. The canonical desktop resolver validates the full URI.
        if (tab.NavigationGeneration != 0 || tab.IsDeferredRestore || tab.RestoreInProgress ||
            tab.OriginalDeferredInitialization is not { IsCompletedSuccessfully: true } restored ||
            tab.EngineState != BrowseEngineState.Unsupported || tab.IsLoading ||
            tab.NativePage != BrowserNativePage.None || tab.Privacy != BrowserTabPrivacy.Standard ||
            tab.AppOwner is not null || tab.AppOwners.Count != 0 || tab.Host is not null || tab.PendingHosts.Count != 0 ||
            address.Namespace != AppContentNamespace.NativeApp || address.Authority != "boards" ||
            address.ResourceSegments is not (["files-open", ..] or ["files-edit", ..]))
            return null;

        // ArchiveDrainedStartupFailure proves the original initialization really
        // faulted and that its exact session/view then closed successfully.
        // The restoration task was retained by the same actual content admission.
        var record = _drainedStartupFailures.LastOrDefault(item =>
            item.Admission?.Retained.Contains(restored) == true && item.Record.Request.TabId == tab.Id &&
            item.Record.Request.Address.Equals(address) && item.Record.Request.ProfileId == tab.ProfileId &&
            item.Record.Request.Privacy == tab.Privacy).Record;
        if (record?.OriginalInitialization.Exception is not { } graph) return null;
        var leaves = StartupFailureLeaves(graph);
        return leaves.Count == 1 && leaves.Single() is FileNotFoundException ? record : null;
    }

    // Pure in-memory owner and selection observations under the same admission
    // gate as the real tab insertion. The composed folder resolver must be a pure
    // identity projection; the actual Files factory performs all read admission.
    private bool IsSavedLocationCurrentLocked(SavedLocationOpening opening)
    {
        var source = opening.Source;
        var request = source.Request;
        var from = request.Address.ResourceSegments;
        var to = opening.Destination.ResourceSegments;
        return !_nativeRetiring && !_disposed && _windowPreparation is null &&
            !opening.AppLifetime.IsCancellationRequested && !opening.WindowLifetime.IsCancellationRequested &&
            _selectedTabId == request.TabId && Volatile.Read(ref _selectionRequestVersion) == source.Selection &&
            _paneLayoutRevision == source.PaneRevision &&
            _tabs.FirstOrDefault(tab => tab.Id == request.TabId) is { } tab &&
            ReferenceEquals(tab, source.Runtime) && tab.NavigationGeneration == source.Generation &&
            tab.Group == source.Group && tab.Address.Equals(request.Address) &&
            tab.ProfileId == request.ProfileId && tab.Privacy == request.Privacy &&
            ReferenceEquals(FindMissingSavedBoardFailureLocked(tab), source.Failure) &&
            request.Privacy == BrowserTabPrivacy.Standard &&
            opening.Destination.Namespace == AppContentNamespace.NativeApp &&
            opening.Destination.Authority == "files" && from.Count >= 5 && to is ["store", _, "folder", _] &&
            from[1] == to[1] && from[2] == to[3] &&
            // Cannot start/activate from a competing native transition.
            !_contentTransitions.Any(transition => !IsSameSavedLocationTransition(transition));
    }

    private bool IsSameSavedLocationTransition(ContentTransition transition)
    {
        var current = _executingContentTransition.Value;
        if (current is null) return false;
        for (var fence = transition; fence is not null; fence = fence.Parent)
            if (ReferenceEquals(fence, current)) return true;
        for (var fence = current; fence is not null; fence = fence.Parent)
            if (ReferenceEquals(fence, transition)) return true;
        return false;
    }

    // The actual bound composition resolver is observed before taking the
    // core gate, never as a callback in the monitor. The same app and window
    // lifetime tokens and exact native owner are checked inside the gate.
    private static bool ResolvesOriginalFolder(SavedLocationOpening opening) =>
        opening.Destination.Equals(opening.ResolveOriginalFolder(opening.Source.Request));

    private bool IsSavedLocationCurrent(SavedLocationOpening opening)
    {
        if (!ResolvesOriginalFolder(opening)) return false;
        lock (_nativeSourceGate) return IsSavedLocationCurrentLocked(opening);
    }

    private bool TryFindExistingSavedLocation(SavedLocationOpening opening, out TabRuntime? existing)
    {
        existing = null;
        if (!ResolvesOriginalFolder(opening)) return false;
        lock (_nativeSourceGate)
        {
            if (!IsSavedLocationCurrentLocked(opening)) return false;
            existing = _tabs.FirstOrDefault(tab => IsExactSavedLocationDestination(opening, tab));
            return true;
        }
    }

    private static bool IsExactSavedLocationDestination(SavedLocationOpening opening, TabRuntime tab) =>
        tab.Id != opening.Source.Request.TabId && tab.Address.Equals(opening.Destination) &&
        tab.ProfileId == opening.Source.Request.ProfileId && tab.Privacy == opening.Source.Request.Privacy;

    private bool TrySelectSavedLocationDestination(SavedLocationOpening opening, TabRuntime destination,
        bool existing, out bool needsManualSelection)
    {
        needsManualSelection = false;
        if (!ResolvesOriginalFolder(opening)) return false;
        // Observe the existing original session without holding the core gate;
        // its actual publication getter may use its own owner monitor.
        var observed = existing ? destination.AppOwner : null;
        var active = !existing || observed?.Session.IsPublicationCurrent == true &&
            observed.Session.Address.Equals(opening.Destination);
        lock (_nativeSourceGate)
        {
            if (!IsSavedLocationCurrentLocked(opening) || !_tabs.Contains(destination) ||
                !IsExactSavedLocationDestination(opening, destination))
                return false;
            // Do not start a dormant/restored Files owner as a side effect of
            // another tab's recovery. Its own normal selection can admit it.
            if (existing && (!active || destination.IsDeferredRestore || destination.RestoreInProgress ||
                destination.EngineState != BrowseEngineState.NativeApp ||
                !ReferenceEquals(destination.AppOwner, observed) ||
                destination.AppOwner is not { Published: true, Close: null }))
            {
                needsManualSelection = true;
                return false;
            }
            SelectTabPresentation(destination.Id);
            return true;
        }
    }

    private BrowseChromeSnapshot SavedLocationNeedsManualSelection()
    {
        _status = "This Files location already has a tab but isn’t ready. Select that Files tab to open its location.";
        return Publish();
    }

    private BrowseChromeSnapshot SavedLocationChanged()
    {
        _status = "The saved Board or its Files tab changed. Select the current unavailable card and choose again.";
        return Publish();
    }

    /// <summary>Uses the standard new-tab navigator, never replacing or retrying
    /// the failed revision. No direct read, write, grant or resolved Board row.</summary>
    public Task<BrowseChromeSnapshot> OpenMissingSavedBoardLocationAsync(SavedLocationSource source,
        AppContentAddress destination, Func<BrowseAppContentRequest, AppContentAddress?> resolveOriginalFolder,
        CancellationToken appLifetime, CancellationToken windowLifetime, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(resolveOriginalFolder); token.ThrowIfCancellationRequested();
        if (!appLifetime.CanBeCanceled || !windowLifetime.CanBeCanceled)
            throw new ArgumentException("Retain the original Home app and window lifetimes.");
        var opening = new SavedLocationOpening(source, destination, resolveOriginalFolder, appLifetime, windowLifetime);
        return RetainContentTransition(async () =>
        {
            if (!IsSavedLocationCurrent(opening)) return SavedLocationChanged();
            try
            {
                return await OpenContentCoreAsync(destination, true, source.Request.TabId, token,
                    savedLocation: opening).ConfigureAwait(false);
            }
            catch (SavedLocationRefused refused) when (ReferenceEquals(refused.Opening, opening))
            {
                // Exact refusal before speculative tab insertion. No acquired
                // owner/effect exists. Never swallow an actual factory error.
                return SavedLocationChanged();
            }
        }, token, blocksRetirement: true);
    }
}
