using Avalonia.Threading;
using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>An app may contribute one current action from its original native view.</summary>
public interface IBrowseNativePageCommandSource : IBrowseNativeAppContentSession
{
    BrowsePageCommandSlot PageCommandSlot { get; }
}

public sealed record BrowsePageCommand(string Label, Func<CancellationToken, Task> Invoke, string? IconSource = null);

public sealed class BrowsePageCommandSlot
{
    internal BrowsePageCommand? Command { get; private set; }
    internal bool Enabled { get; private set; }
    public bool IsHosted { get; private set; }
    public bool IsSelected { get; private set; }
    public event EventHandler? HostChanged;
    internal event EventHandler? Changed;

    public void Update(BrowsePageCommand? command, bool enabled)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (ReferenceEquals(Command, command) && Enabled == enabled) return;
        Command = command;
        Enabled = enabled;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void SetHosted(bool hosted, bool selected = false)
    {
        if (hosted == IsHosted && selected == IsSelected) return;
        IsHosted = hosted;
        IsSelected = selected;
        HostChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed partial class BrowseNativeWorkspace
{
    private sealed record PageCommandTarget(Guid Tab, long Visit, IBrowseNativePageCommandSource Source, BrowsePageCommand Command);
    private IBrowseNativePageCommandSource? _selectedPageCommands;
    private PageCommandTarget? _pageCommand;
    private Guid? _observedPageTab;
    private long _pageVisit;
    private bool _toolbarMounted, _pageCommandFits;

    // Chrome notifications may coalesce before the renderer repaints. Every actual selection
    // change still expires an already-issued target, including a rapid return to the same tab.
    private void ObservePageVisit(Guid tab)
    {
        lock (_sourceGate)
        {
            if (_observedPageTab == tab) return;
            _observedPageTab = tab;
            Interlocked.Increment(ref _pageVisit);
        }
    }

    /// <summary>Read-only witness of the SAME actual selected native app and its
    /// original monotonic visit. A saved tab ID or visible retained view cannot
    /// recreate it, and it gives no access/action or navigation authority.</summary>
    public sealed class OriginalSelectedNativeAppVisit
    {
        internal OriginalSelectedNativeAppVisit(BrowseNativeWorkspace owner, Guid tabId, string profileId,
            long visit, IBrowseNativeAppContentSession session, AppContentAddress address)
        { Owner = owner; TabId = tabId; ProfileId = profileId; Visit = visit; Session = session; Address = address; }
        internal BrowseNativeWorkspace Owner { get; }
        internal long Visit { get; }
        public Guid TabId { get; }
        public string ProfileId { get; }
        public IBrowseAppContentSession Session { get; }
        public AppContentAddress Address { get; }
    }

    private bool TryReadPageVisit(Guid tabId, out long visit)
    {
        // No chrome/session callback while the source gate is held. Reuse the
        // same visit advanced by each actual selection, not a second counter.
        lock (_sourceGate)
        {
            visit = Interlocked.Read(ref _pageVisit);
            return _observedPageTab == tabId;
        }
    }

    private bool IsOriginalVisitProjectionCurrent(Guid tabId, string profileId, AppContentAddress address) =>
        _snapshot.SelectedTabId == tabId && _snapshot.PaneTabIds.Count <= 1 &&
        _snapshot.SelectedTab is { EngineState: BrowseEngineState.NativeApp, Privacy: BrowserTabPrivacy.Standard } tab &&
        string.Equals(tab.ProfileId, profileId, StringComparison.Ordinal) && tab.Address == address;

    // The first consumer is the ordinary selected single-pane route, not a split
    // pane which can remain visible while another pane owns focus. No selection
    // or layout changes are made to satisfy an observation.
    public OriginalSelectedNativeAppVisit? CaptureOriginalSelectedNativeAppVisit(Guid tabId, string profileId)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsReady || OriginalClose is not null || _pendingTabSelections != 0 || tabId == Guid.Empty ||
            string.IsNullOrWhiteSpace(profileId) || !TryReadPageVisit(tabId, out var visit) ||
            !_chrome.TryCaptureState(out var state) || state is null || state.SelectedTabId != tabId || state.PaneTabIds.Count > 1 ||
            state.SelectedTab is not { EngineState: BrowseEngineState.NativeApp, Privacy: BrowserTabPrivacy.Standard } tab ||
            !string.Equals(tab.ProfileId, profileId, StringComparison.Ordinal) ||
            !IsOriginalVisitProjectionCurrent(tabId, profileId, tab.Address) ||
            !_chrome.TryObserveOriginalAppContent(tabId, out var original) || original is not IBrowseNativeAppContentSession session ||
            !session.IsPublicationCurrent || session.OriginalInitialization is not { IsCompletedSuccessfully: true } ||
            session.OriginalClose is not null || session.Address != tab.Address) return null;
        // The exact registered session and visit must still be current after all
        // observations of the source. A rapid leave/return cannot revive the visit.
        if (!IsReady || OriginalClose is not null || _pendingTabSelections != 0 ||
            !_chrome.TryCaptureState(out var final) || final is null || final.SelectedTabId != tabId || final.PaneTabIds.Count > 1 ||
            final.SelectedTab is not { EngineState: BrowseEngineState.NativeApp, Privacy: BrowserTabPrivacy.Standard } finalTab ||
            !string.Equals(finalTab.ProfileId, profileId, StringComparison.Ordinal) || finalTab.Address != tab.Address ||
            !IsOriginalVisitProjectionCurrent(tabId, profileId, tab.Address) ||
            !_chrome.TryObserveOriginalAppContent(tabId, out var current) || !ReferenceEquals(current, session) ||
            !session.IsPublicationCurrent || session.OriginalClose is not null || session.Address != tab.Address ||
            !TryReadPageVisit(tabId, out var finalVisit) || finalVisit != visit) return null;
        return new(this, tabId, profileId, visit, session, tab.Address);
    }

    public bool IsOriginalSelectedNativeAppVisitCurrent(OriginalSelectedNativeAppVisit original)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(original);
        if (!ReferenceEquals(original.Owner, this)) return false;
        return CaptureOriginalSelectedNativeAppVisit(original.TabId, original.ProfileId) is { } current &&
            current.Visit == original.Visit && ReferenceEquals(current.Session, original.Session) && current.Address == original.Address;
    }

    private void ObservePageCommand()
    {
        var tab = _snapshot.SelectedTab;
        var source = _toolbarMounted && IsOriginalPublicationCurrent && tab.EngineState == BrowseEngineState.NativeApp
            ? _chrome.ObserveOriginalAppContent(tab.Id) as IBrowseNativePageCommandSource : null;
        if (!ReferenceEquals(_selectedPageCommands, source))
        {
            if (_selectedPageCommands is not null) _selectedPageCommands.PageCommandSlot.Changed -= OnPageCommandChanged;
            _selectedPageCommands = source;
            if (source is not null) source.PageCommandSlot.Changed += OnPageCommandChanged;
        }
        var command = source?.IsPublicationCurrent == true ? source.PageCommandSlot.Command : null;
        var visit = Interlocked.Read(ref _pageVisit);
        if (command is null) _pageCommand = null;
        else if (_pageCommand?.Tab != tab.Id || _pageCommand.Visit != visit || !ReferenceEquals(_pageCommand.Command, command)
            || !ReferenceEquals(_pageCommand.Source, source))
            _pageCommand = new(tab.Id, visit, source!, command);
    }

    private void OnPageCommandChanged(object? sender, EventArgs args)
    {
        if (!IsOriginalPublicationCurrent || !ReferenceEquals(sender, _selectedPageCommands?.PageCommandSlot)) return;
        ObservePageCommand();
        Changed();
    }

    private bool CanRunPageCommand(object? target) => _toolbarMounted && IsOriginalPublicationCurrent &&
        target is PageCommandTarget issued && ReferenceEquals(issued, _pageCommand) &&
        issued.Visit == Interlocked.Read(ref _pageVisit) && _chrome.State.SelectedTabId == issued.Tab &&
        ReferenceEquals(_chrome.ObserveOriginalAppContent(issued.Tab), issued.Source) && issued.Source.IsPublicationCurrent &&
        issued.Source.PageCommandSlot.Enabled && ReferenceEquals(issued.Source.PageCommandSlot.Command, issued.Command);

    private async Task RunPageCommandAsync(object? target, CancellationToken token)
    {
        if (!CanRunPageCommand(target)) return;
        var issued = (PageCommandTarget)target!;
        var original = issued.Command.Invoke(token) ?? throw new InvalidOperationException("The page action returned no operation.");
        lock (_sourceGate) Retain(_originalOperations, original);
        await original;
    }
}
