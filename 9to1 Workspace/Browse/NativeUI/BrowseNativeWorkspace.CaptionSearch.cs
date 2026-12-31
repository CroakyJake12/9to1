using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace HavenOS.Apps.Browse;

/// <summary>The native window owner supplies actual geometry and its user-close entry.
/// Browse never owns a replacement window or bypasses the App close preflight.</summary>
public interface IBrowseNativeWindowControls
{
    bool IsAvailable { get; }
    bool CanMinimize { get; }
    bool CanMaximize { get; }
    bool IsMaximized { get; }
    event EventHandler? StateChanged;
    void Minimize();
    void ToggleMaximize();
    void RequestClose();
    void BeginMoveDrag(PointerPressedEventArgs args);
    // Keep the platform caption available if the authored scene cannot mount.
    void SetCaptionReady(bool ready) { }
}

public sealed partial class BrowseNativeWorkspace
{
    private readonly IBrowseNativeWindowControls? _windowControls;
    private readonly Func<string>? _tabSearchShortcut;
    private TabRow[] _allTabRows = [], _tabSearchRows = [];
    private string _tabSearchQuery = string.Empty;
    private bool _tabSearchOpen, _windowMenuOpen;
    private double _searchViewportWidth = 420, _searchViewportHeight = 520;
    internal bool TabSearchOpen => _tabSearchOpen;
    internal bool RestoreFocusAfterTabSearch { get; private set; }
    internal string TabSearchShortcut => ShortcutText("9to1.Browse.ToggleTabSearch", _tabSearchShortcut?.Invoke() ?? "Ctrl+Shift+A");
    private Dictionary<string, string>? _hostShortcuts;
    private Dictionary<KeyGesture, string>? _shortcutCommands;
    public bool CanUseHostShortcuts => IsReady && !HasOpenTransientMenu;

    // An omitted entry in a supplied layout is disabled. The dispatcher still
    // owns the supported command list and rechecks availability at invocation.
    public void ApplyHostShortcuts(IReadOnlyDictionary<string, string> gestures)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _retiring) return;
        var commands = gestures.ToDictionary(item => KeyGesture.Parse(item.Value), item => item.Key);
        _hostShortcuts = new(gestures, StringComparer.Ordinal);
        _shortcutCommands = commands;
        Changed();
    }

    public string? HostShortcut(KeyEventArgs args) =>
        _shortcutCommands?.GetValueOrDefault(new KeyGesture(args.Key, args.KeyModifiers));

    private string ShortcutText(string command, string fallback) =>
        _hostShortcuts == null ? fallback : _hostShortcuts.GetValueOrDefault(command) ?? "";

    private string WithShortcut(string title, string command, string fallback) =>
        ShortcutText(command, fallback) is { Length: > 0 } chord ? $"{title} ({chord})" : title;

    internal bool AddressGesture(KeyEventArgs args) => _hostShortcuts == null
        ? args.Key == Key.L && args.KeyModifiers == KeyModifiers.Control
        : HostShortcut(args) == "FocusAddress";

    internal string? TabGesture(KeyEventArgs args)
    {
        if (_hostShortcuts != null)
        {
            var command = HostShortcut(args);
            return command is "9to1.Browse.NextTab" or "9to1.Browse.PreviousTab" ? command : null;
        }
        if (args.Key != Key.Tab) return null;
        if (args.KeyModifiers == KeyModifiers.Control) return "9to1.Browse.NextTab";
        return args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ? "9to1.Browse.PreviousTab" : null;
    }

    private bool TryGetCaptionSearchBinding(string path, out object? value)
    {
        var available = IsOriginalPublicationCurrent && _windowControls?.IsAvailable == true;
        value = path switch
        {
            "WindowControlsVisible" => available,
            "WindowCanMinimize" => available && _windowControls!.CanMinimize,
            "WindowCanMaximize" => available && _windowControls!.CanMaximize,
            "WindowCanClose" => available,
            "WindowMaximizeLabel" => _windowControls?.IsMaximized == true ? "Restore window" : "Maximize window",
            "WindowMaximizeIcon" => ChromeIcon(_windowControls?.IsMaximized == true ? "restore" : "maximize"),
            "WindowMenuOpen" => available && _windowMenuOpen,
            "TabSearchOpen" => _tabSearchOpen,
            "TabSearchQuery" => _tabSearchQuery,
            "TabSearchRows" => _tabSearchRows,
            "TabSearchEmpty" => _tabSearchRows.Length == 0,
            "TabSearchSummary" => $"{_tabSearchRows.Length} of {_allTabRows.Length} open tabs · this window",
            "NewTabShortcutHint" => WithShortcut("New tab", "9to1.Browse.NewTab", "Ctrl+T"),
            "BackShortcutHint" => WithShortcut("Go back", "9to1.Browse.Back", "Alt+Left"),
            "ForwardShortcutHint" => WithShortcut("Go forward", "9to1.Browse.Forward", "Alt+Right"),
            "TabSearchTooltip" => string.IsNullOrWhiteSpace(TabSearchShortcut) ? "Search open tabs" : $"Search open tabs ({TabSearchShortcut})",
            "TabSearchWidth" => Math.Max(0, Math.Min(390, _searchViewportWidth - 30)),
            "TabSearchMaxHeight" => Math.Max(0, Math.Min(480, _searchViewportHeight - 60)),
            "Browse.TabClusterMaximumWidth" => Math.Max(130, _searchViewportWidth - (available ? 96 : 0) - 120),
            _ => null
        };
        return value is not null;
    }

    internal void SetSearchViewport(double width, double height)
    {
        if (width <= 0 || height <= 0 || (_searchViewportWidth == width && _searchViewportHeight == height)) return;
        _searchViewportWidth = width; _searchViewportHeight = height; Changed();
    }

    private void IssueTabSearchRows()
    {
        var query = _tabSearchQuery.Trim();
        // Only issued tab titles and the same allowed destination display as the address bar.
        // This never examines document contents, messages, history or closed tabs.
        _tabSearchRows = _allTabRows.Where(row => query.Length == 0 ||
            row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.SearchDestination.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal void CloseTabSearch(bool restoreFocus)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_tabSearchOpen) return;
        RestoreFocusAfterTabSearch = restoreFocus;
        _tabSearchOpen = false;
        Changed();
    }

    private void ToggleTabSearch()
    {
        if (_tabSearchOpen) { CloseTabSearch(restoreFocus: true); return; }
        DismissTransientMenus();
        RestoreFocusAfterTabSearch = false;
        _tabSearchOpen = true;
        IssueTabSearchRows();
        Changed();
    }

    internal object? FirstTabSearchTarget => _tabSearchRows.FirstOrDefault()?.Target;

    internal bool HandleCaptionPointer(PointerPressedEventArgs args)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOriginalPublicationCurrent || _windowControls?.IsAvailable != true) return false;
        var properties = args.GetCurrentPoint(null).Properties;
        if (properties.IsRightButtonPressed)
        {
            DismissTransientMenus();
            _windowMenuOpen = true;
            Changed();
            return true;
        }
        // A disabled tab or nested button can hit its containing panel while
        // a command settles. Only the dedicated empty caption can start a move.
        if (!properties.IsLeftButtonPressed || properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            args.Source is not Control source || source.GetSelfAndVisualAncestors().OfType<Control>()
                .FirstOrDefault(control => control.Name == "BrowseCaptionDragRegion") is not { } region ||
            source.GetSelfAndVisualAncestors().TakeWhile(control => control != region)
                .Any(control => control is Button or TextBox or MenuItem)) return false;
        DismissTransientMenus();
        if (args.ClickCount == 2)
        {
            if (_windowControls.CanMaximize) _windowControls.ToggleMaximize();
        }
        else if (args.ClickCount == 1) AwaitCaptionDrag(region, args);
        return true;
    }

    private void AwaitCaptionDrag(Control region, PointerPressedEventArgs press)
    {
        var start = press.GetPosition(region);
        var pointer = press.Pointer;
        if (!region.IsAttachedToVisualTree() || !region.IsEffectivelyVisible) return;
        pointer.Capture(region);
        if (pointer.Captured != region) return;
        region.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
        region.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
        region.PointerCaptureLost += Lost;
        region.DetachedFromVisualTree += Detached;

        void Stop()
        {
            region.RemoveHandler(InputElement.PointerMovedEvent, Moved);
            region.RemoveHandler(InputElement.PointerReleasedEvent, Released);
            region.PointerCaptureLost -= Lost;
            region.DetachedFromVisualTree -= Detached;
            if (pointer.Captured == region) pointer.Capture(null);
        }

        void Released(object? sender, PointerReleasedEventArgs release)
        {
            if (release.Pointer == pointer) Stop();
        }
        void Lost(object? sender, PointerCaptureLostEventArgs lost)
        {
            if (lost.Pointer == pointer) Stop();
        }
        void Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs detached) => Stop();

        void Moved(object? sender, PointerEventArgs move)
        {
            if (move.Pointer != pointer) return;
            var current = move.GetCurrentPoint(region);
            if (!current.Properties.IsLeftButtonPressed || pointer.Captured != region ||
                !region.IsEffectivelyVisible || !IsOriginalPublicationCurrent || _windowControls?.IsAvailable != true)
            { Stop(); return; }
            var delta = current.Position - start;
            if (delta.X * delta.X + delta.Y * delta.Y < 36) return;
            // Keep the original press for the platform's move contract, but
            // admit only a synchronous motion while that same pointer is held.
            move.Handled = true;
            try { _windowControls.BeginMoveDrag(press); }
            finally { Stop(); }
        }
    }

    internal void RunNativeWindowControl(string action)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOriginalPublicationCurrent || _windowControls?.IsAvailable != true) return;
        DismissTransientMenus();
        switch (action)
        {
            case "minimize" when _windowControls.CanMinimize: _windowControls.Minimize(); break;
            case "maximize" when _windowControls.CanMaximize: _windowControls.ToggleMaximize(); break;
            // Called by an actionless authored native Button. The App can now join all
            // executing Browse originals without attempting to join this close callback.
            case "close": _windowControls.RequestClose(); break;
        }
    }

    private void OnWindowControlsChanged(object? sender, EventArgs args)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_disposed) Changed();
    }
}
