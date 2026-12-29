using Avalonia.Threading;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private const string OpenSavedBoardLocationCommand = "9to1.Browse.OpenSavedBoardLocation";
    private Func<BrowseAppContentRequest, AppContentAddress?>? _resolveOriginalSavedBoardFolder;
    private CancellationToken _savedBoardLocationAppLifetime, _savedBoardLocationWindowLifetime;

    /// <summary>The actual desktop composition binds its existing canonical
    /// Files folder address projector once, before the scene mounts. It grants
    /// no access; the original Files app factory still authorizes every route.</summary>
    public void BindOriginalSavedBoardLocation(Func<BrowseAppContentRequest, AppContentAddress?> resolveOriginalFolder,
        CancellationToken appLifetime, CancellationToken windowLifetime)
    {
        Dispatcher.UIThread.VerifyAccess(); ArgumentNullException.ThrowIfNull(resolveOriginalFolder);
        if (_ready || _resolveOriginalSavedBoardFolder is not null || !appLifetime.CanBeCanceled || !windowLifetime.CanBeCanceled)
            throw new InvalidOperationException("Bind the original saved Board location owner before publishing the workspace.");
        _resolveOriginalSavedBoardFolder = resolveOriginalFolder;
        _savedBoardLocationAppLifetime = appLifetime; _savedBoardLocationWindowLifetime = windowLifetime;
    }

    internal sealed record SavedBoardLocationAction(object TabTarget, BrowseChrome.SavedLocationSource Source,
        AppContentAddress Destination);

    private bool CanUseSavedBoardLocation => IsReady && _resolveOriginalSavedBoardFolder is not null &&
        !_savedBoardLocationAppLifetime.IsCancellationRequested && !_savedBoardLocationWindowLifetime.IsCancellationRequested &&
        _originalActionAvailability("9to1.Browse.Navigate");

    internal SavedBoardLocationAction? CaptureSavedBoardLocationAction(BrowseTabSnapshot selected)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanUseSavedBoardLocation || _snapshot.SelectedTabId != selected.Id ||
            _allTabRows.FirstOrDefault(row => row.Target is TabSelection target && target.TabId == selected.Id) is not { } current ||
            !IsCurrentTabTarget(current.Target) ||
            _chrome.CaptureMissingSavedBoardLocation(selected) is not { } source ||
            _resolveOriginalSavedBoardFolder!(source.Request) is not { } destination) return null;
        return new(current.Target, source, destination);
    }

    private bool IsCurrentSavedBoardLocationAction(object? parameter)
    {
        if (parameter is not SavedBoardLocationAction action || action.TabTarget is not TabSelection target ||
            target.TabId != _snapshot.SelectedTabId || !IsCurrentTabTarget(target)) return false;
        var current = CaptureSavedBoardLocationAction(_snapshot.SelectedTab);
        return current is not null && ReferenceEquals(action.TabTarget, current.TabTarget) && action == current;
    }

    // An exact retained but unavailable Files destination is not a fresh
    // admission opportunity. Offer plain guidance rather than a button which
    // could only refuse; the destination's own normal selection owns restore.
    internal bool SavedBoardLocationNeedsManualSelection(SavedBoardLocationAction action) =>
        IsCurrentSavedBoardLocationAction(action) &&
        _snapshot.Tabs.Any(tab => tab.Id != action.Source.Request.TabId &&
            tab.Address.Equals(action.Destination) && tab.ProfileId == action.Source.Request.ProfileId &&
            tab.Privacy == action.Source.Request.Privacy && tab.EngineState != BrowseEngineState.NativeApp);

    internal bool CanOpenSavedBoardLocationAction(SavedBoardLocationAction action) =>
        !_busy && IsCurrentSavedBoardLocationAction(action) && !SavedBoardLocationNeedsManualSelection(action);

    internal ValueTask OpenSavedBoardLocationAsync(SavedBoardLocationAction action) =>
        DispatchAsync(OpenSavedBoardLocationCommand, action);

    private async Task<string?> RunSavedBoardLocationAsync(object? parameter, CancellationToken token)
    {
        // The ordinary retained command reserved _busy at dispatch and verified
        // the exact issued row. Repeat after its start gate, before creating any
        // native transition. The core rechecks its original runtime witness at
        // the actual insertion and selection boundary, not just this snapshot.
        if (!IsCurrentSavedBoardLocationAction(parameter) || parameter is not SavedBoardLocationAction action)
            return "The original saved Board changed. Select its current unavailable card and choose again.";
        if (SavedBoardLocationNeedsManualSelection(action))
            return "This Files location already has a tab but isn’t ready. Select that Files tab to open its location.";
        var result = await Operation(() => _chrome.OpenMissingSavedBoardLocationAsync(action.Source, action.Destination,
            _resolveOriginalSavedBoardFolder!, _savedBoardLocationAppLifetime, _savedBoardLocationWindowLifetime, token));
        if (result.SelectedTabId != action.Source.Request.TabId &&
            result.SelectedTab.Address.Equals(action.Destination) &&
            result.SelectedTab.ProfileId == action.Source.Request.ProfileId &&
            result.SelectedTab.Privacy == action.Source.Request.Privacy)
            _addressDraft = false;
        return null;
    }
}
